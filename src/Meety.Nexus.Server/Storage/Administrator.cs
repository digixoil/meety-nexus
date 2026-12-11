namespace Meety.Nexus.Server.Storage;

/// <summary>Somebody who may administer Nexus. Not connected to the users: whoever is both has two
/// separate sign-ins.</summary>
public sealed class Administrator
{
    public const int MaxNameLength = 64;

    public required Guid Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The name in lower case.</summary>
    public required string NameKey { get; init; }

    /// <summary>Written by the framework's password hasher. Missing until the setup is finished.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>SHA-256 of the code in the setup link. Missing when there is none.</summary>
    public byte[]? SetupCodeHash { get; set; }

    public DateTimeOffset? SetupExpiresAt { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>One sign-in of an administrator.</summary>
public sealed class AdminSession
{
    public required Guid Id { get; init; }

    public required Guid AdministratorId { get; init; }

    /// <summary>SHA-256 of the token in the cookie.</summary>
    public required byte[] TokenHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The last request that a person has caused, with a precision of some seconds.</summary>
    public required DateTimeOffset LastUsedAt { get; set; }

    /// <summary>When the password was entered last.</summary>
    public required DateTimeOffset ConfirmedAt { get; set; }
}
