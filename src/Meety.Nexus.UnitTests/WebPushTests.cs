using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Notifications;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.UnitTests;

public sealed class WebPushTests
{
    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://web.push.apple.com/QGx", true)]
    [InlineData("https://wns2-db5p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]
    [InlineData("https://user@fcm.googleapis.com/abc", false)]
    [InlineData("https://push.services.mozilla.com.evil.test/abc", false)]
    [InlineData("https://evilpush.services.mozilla.com/abc", false)]
    [InlineData("https://127.0.0.1/abc", false)]
    [InlineData("https://nexus.example.test/api", false)]
    [InlineData("fcm.googleapis.com/abc", false)]
    public void Endpoint_OnlyOfAnAllowedPushService(string endpoint, bool allowed)
    {
        using WebPushProvider provider = Provider();
        Assert.Equal(allowed, provider.Allowed(endpoint) is not null);
        Assert.Equal(allowed, provider.Read(JsonSerializer.SerializeToElement(new { endpoint, keys = new { auth = "a" } })) is not null);
    }

    [Fact]
    public void Registration_KeepsOnlyTheEndpoint()
    {
        using WebPushProvider provider = Provider();
        ProviderRegistration? read = provider.Read(JsonSerializer.SerializeToElement(new
        {
            endpoint = "https://fcm.googleapis.com/fcm/send/abc",
            keys = new { p256dh = "secret-p256dh", auth = "secret-auth" },
        }));
        Assert.NotNull(read);
        Assert.Equal("https://fcm.googleapis.com/fcm/send/abc", read.Destination);
        Assert.DoesNotContain("secret", read.Stored, StringComparison.Ordinal);
        Assert.Null(provider.Read(JsonSerializer.SerializeToElement(new { endpoint = 7 })));
        Assert.Null(provider.Read(JsonSerializer.SerializeToElement("https://fcm.googleapis.com/x")));
        Assert.Null(provider.Read(JsonSerializer.SerializeToElement(new { endpoint = "https://fcm.googleapis.com/" + new string('a', 2_048) })));
    }

    [Fact]
    public void Key_MustBeAbleToSign_AndOfP256()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (string usable in (string[])[Convert.ToBase64String(key.ExportPkcs8PrivateKey()), Convert.ToBase64String(key.ExportECPrivateKey()), key.ExportPkcs8PrivateKeyPem()])
        {
            using ECDsa? read = WebPushOptions.ReadKey(usable);
            Assert.NotNull(read);
        }

        // A public key alone would only fail at the first wake.
        Assert.Null(WebPushOptions.ReadKey(key.ExportSubjectPublicKeyInfoPem()));
        Assert.Null(WebPushOptions.ReadKey(other.ExportPkcs8PrivateKeyPem()));
        Assert.Null(WebPushOptions.ReadKey("not a key"));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2001:4860:4860::8888", true)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    public void Address_MustBePublic(string address, bool isPublic) => Assert.Equal(isPublic, WebPushProvider.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Key_IsReadInEachFormat_AndOnlyForP256()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (string text in new[] { Convert.ToBase64String(key.ExportPkcs8PrivateKey()), Convert.ToBase64String(key.ExportECPrivateKey()), key.ExportECPrivateKeyPem() })
        {
            using ECDsa? read = WebPushOptions.ReadKey(text);
            Assert.NotNull(read);
        }

        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Null(WebPushOptions.ReadKey(Convert.ToBase64String(other.ExportPkcs8PrivateKey())));
        Assert.Null(WebPushOptions.ReadKey("not a key"));
        Assert.Null(WebPushOptions.ReadKey(string.Empty));
    }

    [Fact]
    public void Settings_AreCheckedOnlyWhenSwitchedOn()
    {
        WebPushOptionsValidator validator = new();
        Assert.True(validator.Validate(null, new WebPushOptions { PrivateKey = "nonsense" }).Succeeded);
        ValidateOptionsResult refused = validator.Validate(null, new WebPushOptions
        {
            Enabled = true,
            PrivateKey = "nonsense",
            Subject = "operator@example.test",
            Hosts = ["https://push.test"],
        });
        Assert.Equal(3, refused.Failures?.Count());
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.True(validator.Validate(null, new WebPushOptions
        {
            Enabled = true,
            PrivateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey()),
            Subject = "mailto:operator@example.test",
            Hosts = ["*.push.test"],
        }).Succeeded);
    }

    [Fact]
    public void Token_IsSignedForTheOriginOfThePushService_AndReused()
    {
        using WebPushProvider provider = Provider();
        string token = provider.Token(new Uri("https://fcm.googleapis.com/fcm/send/abc"));
        Assert.Equal(token, provider.Token(new Uri("https://fcm.googleapis.com/fcm/send/other")));
        Assert.NotEqual(token, provider.Token(new Uri("https://web.push.apple.com/x")));
        string claims = token.Split('.')[1];
        using JsonDocument read = JsonDocument.Parse(Convert.FromBase64String(claims.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (claims.Length % 4)) % 4)));
        Assert.Equal(("https://fcm.googleapis.com", "https://nexus.example.test"), (read.RootElement.GetProperty("aud").GetString(), read.RootElement.GetProperty("sub").GetString()));
        Assert.Equal(65, Convert.FromBase64String(Pad(provider.ClientOptions["applicationServerKey"])).Length);
    }

    [Fact]
    public void Providers_NeedUniqueValidIds()
    {
        using WebPushProvider first = Provider();
        using WebPushProvider second = Provider();
        Assert.Throws<InvalidOperationException>(() => new NotificationProviders([first, second]));
        Assert.Empty(new NotificationProviders([]).Working());
        NotificationProviders one = new([first]);
        Assert.True(one.Break(WebPushProvider.ProviderId));
        Assert.False(one.Break(WebPushProvider.ProviderId));
        Assert.Empty(one.Working());
    }

    private static string Pad(string text) => text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (text.Length % 4)) % 4);

    private static WebPushProvider Provider()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new WebPushProvider(
            Options.Create(new WebPushOptions { Enabled = true, PrivateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey()) }),
            new PublicAddress(Options.Create(new NexusOptions { PublicBaseUrl = "https://nexus.example.test" })),
            TimeProvider.System);
    }
}
