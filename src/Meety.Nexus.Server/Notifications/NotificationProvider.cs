using System.Text.Json;

namespace Meety.Nexus.Server.Notifications;

/// <summary>A way to wake a device that is not listening, for example Web Push. Nexus knows nothing else of
/// the way: its registrations and deliveries go through the same table, the same routes and the same worker
/// for every provider. A new provider is a new class and one line in the registration of services.</summary>
public interface INotificationProvider
{
    /// <summary>Stable and unique, from 1 to 32 characters a–z, 0–9 and -. It is in the routes and stored with
    /// every registration, so it never changes.</summary>
    string Id { get; }

    /// <summary>The version of the stored registration. Raise it when the format changes; registrations of
    /// another version are not used until the device registers again.</summary>
    int Format { get; }

    /// <summary>What a client needs to register, for example a public key. Nothing secret.</summary>
    IReadOnlyDictionary<string, string> ClientOptions { get; }

    /// <summary>Checks what a client sends and keeps only what a delivery needs.</summary>
    /// <returns><c>null</c> when it cannot be used.</returns>
    ProviderRegistration? Read(JsonElement registration);

    /// <summary>Wakes the device. The message carries nothing: the device asks Nexus what has happened.</summary>
    /// <param name="registration">As <see cref="Read"/> made it, in the current <see cref="Format"/>.</param>
    /// <param name="timeToLive">After this the wake is of no use.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    Task<Delivery> SendAsync(string registration, TimeSpan timeToLive, CancellationToken cancellationToken);
}

/// <param name="Stored">Kept encrypted; given back to <see cref="INotificationProvider.SendAsync"/>.</param>
/// <param name="Destination">Where wakes go. One destination belongs to one device only.</param>
public sealed record ProviderRegistration(string Stored, string Destination);

public enum DeliveryOutcome
{
    Accepted,

    /// <summary>The registration will never work again. It is removed.</summary>
    Gone,

    /// <summary>Perhaps later.</summary>
    Retry,

    /// <summary>Not this time, for this registration only; the next call tries again.</summary>
    Failed,

    /// <summary>The provider cannot work for anybody, for example because of its own settings. It is not used
    /// until the server starts again. Only for a fault that is certain to be shared: a refusal by one
    /// destination is <see cref="Failed"/>.</summary>
    Broken,
}

/// <summary>The outcome of a wake. <c>RetryAfter</c> only for <see cref="DeliveryOutcome.Retry"/>, if the service has said:
/// the worker waits at least so long. <c>Reason</c> for the log, without personal data, for example the
/// service and its status.</summary>
public sealed record Delivery(DeliveryOutcome Outcome, TimeSpan? RetryAfter = null, string? Reason = null)
{
    public static Delivery Accepted { get; } = new(DeliveryOutcome.Accepted);
}
