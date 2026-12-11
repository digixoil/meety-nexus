using System.Net;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What clients remember for their user.</summary>
public sealed class SettingsTests(PostgresServer postgres)
{
    [Fact]
    public async Task EveryClientChangesOnlyWhatItNames_AndTheOtherDevicesAreTold()
    {
        await using Scene scene = await SceneAsync();
        JsonElement empty = await SettingsAsync(scene.Alice);
        Assert.Equal((0L, 0), (Version(empty), Values(empty).Count));
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        await using Listener listener = await phone.ListenAsync();
        (long alice, long bob) = (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync());

        Accounts.Answer changed = await ChangeAsync(scene.Alice, ("web.ringtone", "chime"), ("ring.sound", "off"));
        Assert.Equal((HttpStatusCode.OK, 1L), (changed.Status, Version(changed.Body)));
        await listener.UntilRevisionAsync(alice + 1);
        Assert.Equal(1L, (await phone.SituationAsync()).GetProperty("settingsVersion").GetInt64());

        await ChangeAsync(phone, ("android.vibration", "{\"pattern\":[1,2]} ÄÖ 🔔"));
        JsonElement both = (await ChangeAsync(phone, ("ring.sound", null), ("never.there", null))).Body;
        Assert.Equal(new Dictionary<string, string> { ["web.ringtone"] = "chime", ["android.vibration"] = "{\"pattern\":[1,2]} ÄÖ 🔔" }, Values(both));
        Assert.Equal((3L, 3L), (Version(both), Version(await SettingsAsync(scene.Alice))));
        Assert.Equal(Values(both), Values(await SettingsAsync(scene.Alice)));

        // Nothing new: nobody is told.
        Assert.Equal(3L, Version((await ChangeAsync(scene.Alice, ("web.ringtone", "chime"), ("never.there", null))).Body));
        Assert.Equal((alice + 3, bob), (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync()));
        Assert.Empty(Values(await SettingsAsync(scene.Bob)));
    }

    [Fact]
    public async Task ActionsAndRefusals_AlsoTellTheVersion()
    {
        await using Scene scene = await SceneAsync();
        await ChangeAsync(scene.Alice, ("a", "1"));
        Accounts.Answer started = await scene.Alice.CallAsync(scene.Bob);
        Assert.Equal(1L, started.Body.GetProperty("settingsVersion").GetInt64());
        Accounts.Answer refused = await scene.Alice.CallAsync(scene.Carol);
        Assert.Equal((HttpStatusCode.Conflict, 1L), (refused.Status, refused.Body.GetProperty("settingsVersion").GetInt64()));
    }

    [Fact]
    public async Task WhatCannotBeKept_IsRefused_AndChangesNothing()
    {
        await using Scene scene = await SceneAsync();
        await ChangeAsync(scene.Alice, ("kept", "yes"));
        string longest = new('x', 2048);
        foreach ((string key, string? value) in ((string, string?)[])
            [("", "x"), ("1a", "x"), ("a b", "x"), ("a\n", "x"), ("ä", "x"), (new('k', 65), "x"), (new('k', 65), null), ("a", longest + "x"), ("a", "zero\0")])
        {
            Accounts.Answer refused = await ChangeAsync(scene.Alice, ("kept", "no"), (key, value));
            Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidSettings), (refused.Status, refused.Type));
        }

        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidSettings), await StatusAsync(scene, "{}"));
        foreach (string body in (string[])["""{"settings":{"a":1}}""", """{"settings":{"a":"\ud800"}}""", """{"settings":["a"]}""", "x"])
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await StatusAsync(scene, body)).Status);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Server.SendAsync(HttpMethod.Get, "/api/v1/settings")).Status);
        JsonElement settings = await SettingsAsync(scene.Alice);
        Assert.Equal((1L, "yes"), (Version(settings), Assert.Single(Values(settings)).Value));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(scene.Alice, (new('k', 64), longest))).Status);
    }

    [Fact]
    public async Task ThereIsALimit_ButAlwaysAWayBack()
    {
        await using Scene scene = await SceneAsync();
        (string, string?)[] all = [.. Enumerable.Range(1, SettingsService.MaxCount).Select(number => ($"k{number}", (string?)"x"))];
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(scene.Alice, all)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(scene.Alice, ("one.more", "x"), ("k1", "changed"))).Status);
        Assert.Equal("x", Values(await SettingsAsync(scene.Alice))["k1"]);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(scene.Alice, ("one.more", "x"), ("k1", null))).Status);
        Assert.Equal(SettingsService.MaxCount, Values(await SettingsAsync(scene.Alice)).Count);

        await PostgresServer.ExecuteAsync(scene.Connection, "DELETE FROM users WHERE login_key = 'alice'");
        Assert.Equal(0L, await scene.CountAsync("user_settings"));
    }

    [Fact]
    public async Task TwoDevicesAtTheSameMoment_LoseNothing()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        Accounts.Answer[] answers = await Task.WhenAll(Enumerable.Range(1, 20).Select(number =>
            ChangeAsync(number % 2 == 0 ? phone : scene.Alice, ($"k{number}", "x"), ("shared", $"{number}"))));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
        JsonElement settings = await SettingsAsync(scene.Alice);
        Assert.Equal((20L, 21), (Version(settings), Values(settings).Count));
        Assert.Equal(Values(answers.MaxBy(answer => Version(answer.Body))!.Body), Values(settings));
    }

    private static async Task<JsonElement> SettingsAsync(Device device)
    {
        Accounts.Answer answer = await device.GetAsync("/api/v1/settings");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    private static Task<Accounts.Answer> ChangeAsync(Device device, params (string Key, string? Value)[] settings) => device.Server.SendAsync(
        HttpMethod.Patch, "/api/v1/settings", new { settings = settings.ToDictionary(setting => setting.Key, setting => setting.Value) }, device.Token);

    /// <summary>For bodies that no serializer writes.</summary>
    private static async Task<(HttpStatusCode Status, string? Type)> StatusAsync(Scene scene, string body)
    {
        using HttpRequestMessage request = new(HttpMethod.Patch, new Uri("/api/v1/settings", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", scene.Alice.Token);
        using HttpResponseMessage response = await scene.Server.Client.SendAsync(request, TestContext.Current.CancellationToken);
        string text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length > 0 && JsonDocument.Parse(text).RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null);
    }

    private static long Version(JsonElement settings) => settings.GetProperty("version").GetInt64();

    private static Dictionary<string, string> Values(JsonElement settings) =>
        settings.GetProperty("settings").EnumerateObject().ToDictionary(value => value.Name, value => value.Value.GetString()!);

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
}
