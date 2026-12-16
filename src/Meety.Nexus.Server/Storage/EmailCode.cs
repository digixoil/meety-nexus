namespace Meety.Nexus.Server.Storage;

/// <summary>What a code that was sent by e-mail is good for.</summary>
public enum EmailCodePurpose
{
    /// <summary>The user wants this address.</summary>
    Confirm,

    /// <summary>Somebody wants to sign in with the address of the user.</summary>
    SignIn,
}

/// <summary>A code that was sent by e-mail and not used yet. Apart from <see cref="EnrolmentCode"/>, because anybody
/// who knows an address can have one sent: that must not touch the code that an administrator has given out. For
/// the same reason several codes for signing in can be valid at once.</summary>
public sealed class EmailCode
{
    /// <summary>SHA-256 of the code in its plain form, without hyphens.</summary>
    public required byte[] CodeHash { get; init; }

    public required Guid UserId { get; init; }

    public required EmailCodePurpose Purpose { get; init; }

    /// <summary>Where it was sent.</summary>
    public required string Email { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }
}
