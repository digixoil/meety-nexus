using Microsoft.Extensions.Options;
using MimeKit;

namespace Meety.Nexus.Server.Mail;

public enum MailSecurity
{
    /// <summary>The connection begins plain and must become encrypted (usually port 587).</summary>
    StartTls,

    /// <summary>Encrypted from the beginning (usually port 465).</summary>
    Tls,

    /// <summary>Not encrypted: only for a mail server on this machine or in the same private network.</summary>
    None,
}

/// <summary>Settings under <c>Nexus:Mail</c>. Without a host there is no mail, and everything that needs it is off.</summary>
public sealed class MailOptions
{
    public const string SectionName = "Nexus:Mail";

    public string Host { get; set; } = string.Empty;

    /// <summary>Empty: the usual one for <see cref="Security"/>.</summary>
    public int? Port { get; set; }

    public MailSecurity Security { get; set; } = MailSecurity.StartTls;

    /// <summary>Empty: without signing in.</summary>
    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>The sender, like <c>nexus@example.com</c> or <c>Meety Nexus &lt;nexus@example.com&gt;</c>.</summary>
    public string From { get; set; } = string.Empty;

    internal bool IsOn => !string.IsNullOrWhiteSpace(Host);

    internal int PortOrUsual => Port ?? Security switch { MailSecurity.Tls => 465, MailSecurity.StartTls => 587, _ => 25 };
}

public sealed class MailOptionsValidator : IValidateOptions<MailOptions>
{
    public ValidateOptionsResult Validate(string? name, MailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsOn)
        {
            return ValidateOptionsResult.Success;
        }

        // The password is never named, also not a wrong one.
        List<string> failures = [];
        if (Uri.CheckHostName(options.Host) is UriHostNameType.Unknown)
        {
            failures.Add($"{MailOptions.SectionName}:{nameof(MailOptions.Host)} must be the name of a mail server, like smtp.example.com.");
        }

        if (options.Port is < 1 or > 65535)
        {
            failures.Add($"{MailOptions.SectionName}:{nameof(MailOptions.Port)} must be a port from 1 to 65535, or empty.");
        }

        if (!Enum.IsDefined(options.Security))
        {
            failures.Add($"{MailOptions.SectionName}:{nameof(MailOptions.Security)} must be StartTls, Tls or None.");
        }

        if (!MailboxAddress.TryParse(options.From, out MailboxAddress? sender) || !sender.Address.Contains('@', StringComparison.Ordinal))
        {
            failures.Add($"{MailOptions.SectionName}:{nameof(MailOptions.From)} must be the address of the sender, like nexus@example.com.");
        }

        if (options.UserName.Length == 0 != (options.Password.Length == 0))
        {
            failures.Add($"{MailOptions.SectionName}:{nameof(MailOptions.UserName)} and {nameof(MailOptions.Password)} belong together: set both or none.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
