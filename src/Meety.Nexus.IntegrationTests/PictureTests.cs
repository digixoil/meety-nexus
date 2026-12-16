using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Pictures of users.</summary>
public sealed class PictureTests(PostgresServer postgres)
{
    [Fact]
    public async Task Picture_IsSeenWhereverThePersonIsNamed_AndOthersLearnOfIt()
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
        await scene.Bob.PutAsync($"/api/v1/directory/{scene.Alice.User}");
        Guid call = (await scene.Alice.CallAsync(scene.Carol)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await using Listener bob = await scene.Bob.ListenAsync();
        long before = await scene.Bob.RevisionAsync();

        byte[] file = Png(256, 256);
        Accounts.Answer set = await SendAsync(scene.Alice, file, "image/png");
        string version = set.Body.GetProperty("picture").GetString()!;
        await bob.UntilRevisionAsync(before + 1);
        Assert.Equal(version, (await scene.Bob.GetAsync("/api/v1/directory")).Body.GetProperty("users")[0].GetProperty("picture").GetString());
        Assert.Equal(version, (await scene.Bob.GetAsync("/api/v1/users?search=alice")).Body.GetProperty("users")[0].GetProperty("picture").GetString());
        Assert.Equal(version, (await scene.Alice.GetAsync("/api/v1/me")).Body.GetProperty("user").GetProperty("picture").GetString());
        Assert.Equal(version, (await scene.Carol.SituationAsync()).GetProperty("current").GetProperty("otherUser").GetProperty("picture").GetString());
        await scene.Alice.ActAsync(call, "cancel");
        Assert.Equal(version, (await scene.Carol.GetAsync("/api/v1/calls")).Body.GetProperty("calls")[0].GetProperty("otherUser").GetProperty("picture").GetString());

        using (HttpResponseMessage picture = await FetchAsync(scene, scene.Bob.Token, scene.Alice.User, version))
        {
            Assert.Equal((HttpStatusCode.OK, "image/png"), (picture.StatusCode, picture.Content.Headers.ContentType?.MediaType));
            Assert.Equal((true, true, "nosniff"), (picture.Headers.CacheControl!.Private, picture.Headers.CacheControl.MaxAge > TimeSpan.Zero, picture.Headers.GetValues("X-Content-Type-Options").Single()));
            Assert.Equal(file, await picture.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        using HttpResponseMessage stranger = await FetchAsync(scene, null, scene.Alice.User, version);
        using HttpResponseMessage wrong = await FetchAsync(scene, scene.Bob.Token, scene.Alice.User, "0000");
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.NotFound), (stranger.StatusCode, wrong.StatusCode));

        // Another one has another address. The first one is gone.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(scene.Alice, Jpeg(200, 200), "image/jpeg")).Status);
        using HttpResponseMessage old = await FetchAsync(scene, scene.Bob.Token, scene.Alice.User, version);
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.Equal(1L, await scene.CountAsync("pictures"));
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync("/api/v1/account/picture")).Status);
        Assert.Equal(0L, await scene.CountAsync("pictures"));
        Assert.Null((await scene.Alice.GetAsync("/api/v1/me")).Body.GetProperty("user").GetProperty("picture").GetString());
    }

    [Fact]
    public async Task WhatIsNoSmallPicture_IsRefused()
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), arguments: ["--Nexus:Accounts:CodesPerMinute=100"]);
        byte[] tooLong = [.. Png(256, 256), .. new byte[PictureService.MaxBytes]];
        byte[][] files = [[], "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "GIF89a"u8.ToArray(), Png(50_000, 50_000), Png(513, 1), Png(0, 10), Jpeg(256, 600), Png(1, 1)[..20], Jpeg(9, 9)[..8], tooLong, new byte[200_000]];
        foreach (byte[] file in files)
        {
            Accounts.Answer refused = await SendAsync(scene.Alice, file, "image/png"); // Whatever it says about itself.
            Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidPicture), (refused.Status, refused.Type));
        }

        Assert.Equal(0L, await scene.CountAsync("pictures"));
    }

    [Fact]
    public async Task Administrator_SeesAndRemovesIt()
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
        await SendAsync(scene.Alice, Png(1, 1), "image/png");
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        Assert.Equal(16, (await page.GetAsync($"users/{scene.Alice.User}")).Body.GetProperty("picture").GetString()!.Length);
        Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Delete, $"users/{scene.Alice.User}/picture")).Status);
        Assert.Null((await page.GetAsync($"users/{scene.Alice.User}")).Body.GetProperty("picture").GetString());
        Assert.Contains("removePicture", (await page.GetAsync("audit")).Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Gravatar_IsAskedWithTheHashOfTheOwnAddress_OnlyWhenTheUserWantsIt()
    {
        await using FakeMailServer mail = new();
        using Gravatar gravatar = new(Jpeg(256, 256));
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            mail.Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Pictures:Gravatar", "true")]);
            builder.Services.AddSingleton(provider => new GravatarClient(
                provider.GetRequiredService<IOptions<PictureOptions>>(), NullLogger<GravatarClient>.Instance, gravatar));
        });
        Assert.Equal(Problems.PictureNotFound, (await scene.Alice.GetAsync("/api/v1/account/gravatar")).Type); // No address.
        await scene.Server.CommandAsync("user", "edit", "alice", "--email", "Alice@Example.test");
        Assert.Empty(gravatar.Asked);

        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.GetAsync("/api/v1/account/gravatar")).Status);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("alice@example.test"u8));
        Assert.Equal($"https://gravatar.com/avatar/{hash}?s=256&d=404&r=g", Assert.Single(gravatar.Asked));
        Assert.Equal(0L, await scene.CountAsync("pictures")); // Only shown.

        gravatar.Content = "<html>"u8.ToArray();
        Assert.Equal(Problems.PictureNotFound, (await scene.Alice.GetAsync("/api/v1/account/gravatar")).Type);
        gravatar.Content = null;
        Assert.Equal(Problems.Unavailable, (await scene.Alice.GetAsync("/api/v1/account/gravatar")).Type);
    }

    private static Task<Accounts.Answer> SendAsync(Device device, byte[] file, string type)
    {
        ByteArrayContent content = new(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return device.PutAsync("/api/v1/account/picture", content);
    }

    private static async Task<HttpResponseMessage> FetchAsync(Scene scene, string? token, Guid user, string version)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"/api/v1/users/{user}/picture/{version}", UriKind.Relative));
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return await scene.Server.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Only the beginning. The server does not look further.</summary>
    private static byte[] Png(int width, int height)
    {
        byte[] file = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, .. new byte[17]];
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(20), height);
        return file;
    }

    /// <summary>With a part before the size, as cameras write it.</summary>
    private static byte[] Jpeg(ushort width, ushort height)
    {
        byte[] file = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 2, 0xFF, 0xC2, 0, 11, 8, 0, 0, 0, 0, 1, 1, 0x11, 0];
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(13), height);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(15), width);
        return file;
    }

    private sealed class Gravatar(byte[]? content) : HttpMessageHandler
    {
        public byte[]? Content { get; set; } = content;

        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(Content is null
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) });
        }
    }
}
