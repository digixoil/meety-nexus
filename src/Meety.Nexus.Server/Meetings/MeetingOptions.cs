using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Settings under <c>Nexus:Meetings</c>: meetings that users create themselves, without a call.</summary>
public sealed class MeetingOptions
{
    public const string SectionName = "Nexus:Meetings";

    /// <summary>Off: meetings exist only for calls.</summary>
    public bool OnRequest { get; set; } = true;

    /// <summary>Meetings that a user can create. They need places in Meety that calls need too.</summary>
    [Range(1, 10_000)]
    public int PerHour { get; set; } = 20;

    /// <summary>Users may mail the link of a meeting to addresses that are not their own. Off: only to their own
    /// confirmed address. The mail server of the operator sends these mails.</summary>
    public bool InviteOthers { get; set; }

    /// <summary>Mails to addresses that are not the own one, for each user in 24 hours.</summary>
    [Range(1, 10_000)]
    public int InvitationsPerDay { get; set; } = 50;
}
