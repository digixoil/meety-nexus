using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Settings under <c>Nexus:Email</c>: what users can do with an e-mail address. All of it needs
/// <c>Nexus:Mail</c>.</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Nexus:Email";

    /// <summary>Whoever controls the mailbox of a user can then sign in as this user. So it is a decision of the operator.</summary>
    public bool SignIn { get; set; }

    /// <summary>How long a code that was sent is valid.</summary>
    [Range(1, 60)]
    public int CodeMinutes { get; set; } = 10;

    /// <summary>Mails to one address, whoever asks for them.</summary>
    [Range(1, 1000)]
    public int MailsPerHour { get; set; } = 6;
}
