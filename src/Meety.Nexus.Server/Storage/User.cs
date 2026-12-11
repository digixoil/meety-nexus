namespace Meety.Nexus.Server.Storage;

/// <summary>A person with an account. The row is also the lock for everything that belongs to the
/// person: devices, code, directory, current call and revision (see <see cref="Changes"/>).</summary>
public sealed class User
{
    public const int MaxNameLength = 64;

    public required Guid Id { get; init; }

    public required string LoginName { get; set; }

    /// <summary>Login name in the form in which names are compared; unique.</summary>
    public required string LoginKey { get; set; }

    public required string DisplayName { get; set; }

    public bool Disabled { get; set; }

    /// <summary>Grows with every change to the calls, settings, devices or directory of this user.</summary>
    public long Revision { get; set; }

    public long SettingsVersion { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
}
