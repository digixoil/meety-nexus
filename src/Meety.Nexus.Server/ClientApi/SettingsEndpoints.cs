using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>What clients remember for their user.</summary>
public static class SettingsEndpoints
{
    /// <param name="Version">Grows with every change. Compare it with <c>settingsVersion</c> in the answers about calls.</param>
    /// <param name="Settings">Values by key. Ignore keys and values you do not know, and leave them as they are.</param>
    public sealed record SettingsAnswer(long Version, IReadOnlyDictionary<string, string> Settings);

    /// <param name="Settings">Only what changes: new values by key, <c>null</c> to remove a setting.</param>
    public sealed record SettingsRequest(IReadOnlyDictionary<string, string?>? Settings);

    internal static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", GetAsync).WithName("Settings").WithSummary("The settings of the own user")
            .WithDescription("Keys and values that clients keep for their user on all devices. The server does not know what they mean.");
        api.MapPatch("/settings", ChangeAsync).WithName("ChangeSettings").WithSummary("Change some of the settings")
            .WithDescription("Settings that are not named stay as they are. All named ones are changed, or none. "
                + $"A key has 1 to {UserSetting.MaxKeyLength} letters, digits, dots, hyphens or underscores and begins with a letter; "
                + $"a value has at most {UserSetting.MaxValueLength} characters; a user has at most {SettingsService.MaxCount} settings. "
                + "Do not store secrets here.")
            .Produces<SettingsAnswer>().ProducesProblem(StatusCodes.Status400BadRequest);
    }

    private static async Task<SettingsAnswer> GetAsync(SettingsService settings, HttpContext context) =>
        Answer(await settings.GetAsync(context.Device(), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ChangeAsync(SettingsRequest request, SettingsService settings, HttpContext context)
    {
        if (request.Settings is not { } wanted)
        {
            return Refused("Say which settings to change.");
        }

        (UserSettings? now, SettingsRefusal? refusal) = await settings.ChangeAsync(context.Device(), wanted, context.RequestAborted).ConfigureAwait(false);
        return refusal switch
        {
            null => TypedResults.Ok(Answer(now!)),
            SettingsRefusal.InvalidKey => Refused($"A key has 1 to {UserSetting.MaxKeyLength} letters, digits, dots, hyphens or underscores and begins with a letter."),
            SettingsRefusal.InvalidValue => Refused($"A value is a text with at most {UserSetting.MaxValueLength} characters."),
            _ => Refused($"A user can have {SettingsService.MaxCount} settings."),
        };

        static IResult Refused(string title) => Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidSettings, title);
    }

    private static SettingsAnswer Answer(UserSettings settings) => new(settings.Version, settings.Values);
}
