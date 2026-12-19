namespace Meety.Nexus.Server.Storage;

/// <summary>How a provider of notifications can wake one device, for example a Web Push subscription. The same
/// table serves every provider: what the provider needs is in <see cref="Registration"/>, in its own format, and
/// encrypted. Everything that Nexus itself decides by is a typed column.</summary>
public sealed class NotificationBinding
{
    public const int MaxProviderLength = 32;

    /// <summary>Of the encrypted registration.</summary>
    public const int MaxRegistrationLength = 8_192;

    public required Guid Id { get; init; }

    /// <summary>Removing the device removes its bindings.</summary>
    public required Guid DeviceId { get; init; }

    /// <summary>The stable name of the provider, such as <c>web-push</c>. A device has at most one binding per
    /// provider.</summary>
    public required string Provider { get; init; }

    /// <summary>The version of the provider's format of <see cref="Registration"/>.</summary>
    public required int Format { get; set; }

    /// <summary>Grows with every replacement, so that the outcome of an older delivery cannot remove a newer
    /// registration.</summary>
    public required long Generation { get; set; }

    /// <summary>Encrypted; only the provider understands it. It can contain a secret of the device.</summary>
    public required string Registration { get; set; }

    /// <summary>SHA-256 of provider and destination. Unique per provider: one destination wakes one device of one
    /// user, never two.</summary>
    public required byte[] Fingerprint { get; set; }

    /// <summary>Calls that began before only get what they had: nothing.</summary>
    public required DateTimeOffset CreatedAt { get; set; }
}
