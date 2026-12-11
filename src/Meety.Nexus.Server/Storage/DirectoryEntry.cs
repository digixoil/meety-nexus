namespace Meety.Nexus.Server.Storage;

/// <summary>Somebody whom a user wants to find again quickly. Only the owner sees it, and it gives nobody
/// any rights.</summary>
public sealed class DirectoryEntry
{
    public required Guid OwnerId { get; init; }

    public required Guid UserId { get; init; }
}
