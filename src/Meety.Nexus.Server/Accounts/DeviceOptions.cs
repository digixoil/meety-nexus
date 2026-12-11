using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Settings under <c>Nexus:Devices</c>.</summary>
public sealed class DeviceOptions
{
    public const string SectionName = "Nexus:Devices";

    /// <summary>Devices without contact for so many days are signed out. Empty: devices stay until somebody
    /// removes them.</summary>
    [Range(1, 3650)]
    public int? RemoveAfterUnusedDays { get; set; }
}
