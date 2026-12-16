namespace Meety.Nexus.Server.Storage;

/// <summary>The picture of a user. Not in the row of the user, because that is read all the time.</summary>
public sealed class Picture
{
    public const int MaxVersionLength = 16;

    public required Guid UserId { get; init; }

    /// <summary><c>image/png</c> or <c>image/jpeg</c>, found out from the content.</summary>
    public required string Type { get; set; }

    public required byte[] Content { get; set; }
}
