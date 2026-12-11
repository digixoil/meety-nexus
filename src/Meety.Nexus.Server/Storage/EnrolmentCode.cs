namespace Meety.Nexus.Server.Storage;

/// <summary>The unused one-time code of a user. The user is the key, so there is at most one; using
/// it deletes the row.</summary>
public sealed class EnrolmentCode
{
    public required Guid UserId { get; init; }

    /// <summary>SHA-256 of the code in its plain form, without hyphens.</summary>
    public required byte[] CodeHash { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public required DateTimeOffset ExpiresAt { get; set; }
}
