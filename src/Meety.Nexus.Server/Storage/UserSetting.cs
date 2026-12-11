namespace Meety.Nexus.Server.Storage;

/// <summary>Something a client remembers for its user. The server does not know what it means.</summary>
public sealed class UserSetting
{
    public const int MaxKeyLength = 64;
    public const int MaxValueLength = 2048;

    public required Guid UserId { get; init; }

    public required string Key { get; init; }

    public required string Value { get; set; }
}
