using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Notifications;

/// <summary>Wakes browsers that are closed, through the push services of their makers. Off by default.</summary>
public sealed class WebPushOptions
{
    public const string SectionName = "Nexus:Notifications:WebPush";

    /// <summary>The push services of Chrome, Edge, Firefox and Safari.</summary>
    public static readonly string[] DefaultHosts =
        ["fcm.googleapis.com", "*.push.services.mozilla.com", "web.push.apple.com", "*.notify.windows.com"];

    /// <summary>Also the switch to stop it at once: registrations stay, nothing is sent.</summary>
    public bool Enabled { get; set; }

    /// <summary>The P-256 key that signs every wake (VAPID), as Base64 of PKCS #8 or SEC 1 DER, or as PEM. A new
    /// key makes every browser register again.</summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>A <c>mailto:</c> or <c>https:</c> address where the push services can reach the operator.
    /// Empty: the public address of Nexus.</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>The push services that may be used; <c>*.</c> stands for any subdomain. Empty: <see cref="DefaultHosts"/>.</summary>
    public string[] Hosts { get; set; } = [];

    /// <summary>For tests only: also http and private addresses, from any host.</summary>
    internal bool AllowLocal { get; set; }

    internal string[] AllowedHosts => Hosts.Length > 0 ? Hosts : DefaultHosts;

    /// <returns><c>null</c> if it is not a P-256 key.</returns>
    internal static ECDsa? ReadKey(string text)
    {
        ECDsa key = ECDsa.Create();
        try
        {
            if (text.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                key.ImportFromPem(text);
            }
            else
            {
                byte[] bytes = Convert.FromBase64String(text.Trim());
                try
                {
                    key.ImportPkcs8PrivateKey(bytes, out _);
                }
                catch (CryptographicException)
                {
                    key.ImportECPrivateKey(bytes, out _);
                }
            }

            // A public key alone would be read too, and fail only at the first wake.
            if (key.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value && CanSign(key))
            {
                return key;
            }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            // Not a key.
        }

        key.Dispose();
        return null;
    }

    private static bool CanSign(ECDsa key)
    {
        try
        {
            byte[] probe = [1];
            return key.VerifyData(probe, key.SignData(probe, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

public sealed class WebPushOptionsValidator : IValidateOptions<WebPushOptions>
{
    public ValidateOptionsResult Validate(string? name, WebPushOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        List<string> failures = [];
        using (ECDsa? key = WebPushOptions.ReadKey(options.PrivateKey))
        {
            if (key is null)
            {
                failures.Add($"{WebPushOptions.SectionName}:{nameof(WebPushOptions.PrivateKey)} needs a P-256 private key.");
            }
        }

        if (options.Subject.Length > 0 && !options.Subject.StartsWith("mailto:", StringComparison.Ordinal)
            && !options.Subject.StartsWith("https://", StringComparison.Ordinal))
        {
            failures.Add($"{WebPushOptions.SectionName}:{nameof(WebPushOptions.Subject)} begins with mailto: or https://.");
        }

        if (options.Hosts.Any(host => Uri.CheckHostName(host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host) != UriHostNameType.Dns))
        {
            failures.Add($"{WebPushOptions.SectionName}:{nameof(WebPushOptions.Hosts)} contains names of hosts only.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
