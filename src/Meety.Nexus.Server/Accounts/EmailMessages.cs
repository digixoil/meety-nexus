using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;

namespace Meety.Nexus.Server.Accounts;

/// <summary>The texts of all mails. They contain no name that somebody has chosen, so nobody can write to others
/// through them.</summary>
public sealed class EmailMessages(PublicAddress address)
{
    public MailMessage Confirm(string to, string code, int minutes, DateTimeOffset expiresAt) => new(to, "Confirm your e-mail address", $"""
        Your code for Meety Nexus at {address.Origin}:

        {code}

        Enter it in the settings within {minutes} minutes. If you did not ask for it, ignore this mail.
        """, expiresAt);

    public MailMessage SignIn(string to, string code, int minutes, DateTimeOffset expiresAt) => new(to, "Your code to sign in", $"""
        Your code to sign in to Meety Nexus at {address.Origin}:

        {code}

        Or open this link on the device that you want to sign in:
        {address.SignInLink(code)}

        It works once, within {minutes} minutes. Give it to nobody. If you did not ask for it, ignore this mail.
        """, expiresAt);

    public MailMessage Changed(string to, DateTimeOffset expiresAt) => new(to, "Your e-mail address was changed", $"""
        This address no longer belongs to your account of Meety Nexus at {address.Origin}.

        If that was not you, tell the operator.
        """, expiresAt);

    public MailMessage Test(string to, DateTimeOffset expiresAt) => new(to, "Test of Meety Nexus", $"""
        Meety Nexus at {address.Origin} can send mail.
        """, expiresAt);
}
