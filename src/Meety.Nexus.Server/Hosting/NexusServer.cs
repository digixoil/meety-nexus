using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Builds and runs the server and its commands.</summary>
public static partial class NexusServer
{
    private const string MigrateCommand = "migrate";

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? command = args.FirstOrDefault();
        if (command == HealthProbe.Argument)
        {
            return await HealthProbe.RunAsync().ConfigureAwait(false);
        }

        bool migrate = command == MigrateCommand;
        WebApplication app = Create(migrate ? args[1..] : args);
        ComponentIdentity identity = ComponentIdentity.Current;
        await using (app.ConfigureAwait(false))
        {
            Starting(app.Logger, identity);
            try
            {
                _ = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            }
            catch (OptionsValidationException refused)
            {
                string failures = string.Join(" ", refused.Failures);
                SettingsRefused(app.Logger, failures);
                return ExitCodes.SettingsRefused;
            }

            if (migrate)
            {
                return await app.Services.GetRequiredService<DatabaseOwner>().MigrateAsync(CancellationToken.None).ConfigureAwait(false);
            }

            ServerExit exit = app.Services.GetRequiredService<ServerExit>(); // Running disposes the services.
            await app.RunAsync().ConfigureAwait(false);
            return exit.Code;
        }
    }

    /// <summary>Builds the server; tests replace settings and services with <paramref name="configure"/>.</summary>
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
        builder.Services.AddOptions<DatabaseOptions>().Bind(builder.Configuration.GetSection(DatabaseOptions.SectionName));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ServerExit>();
        builder.Services.AddProblemDetails();
        builder.AddNexusTelemetry();

        // First: hosted services stop in reverse order, so ownership is given up last.
        builder.Services.AddNexusStorage();
        builder.Services.AddHealthChecks().AddCheck<OwnershipHealthCheck>("database", tags: [DiagnosticsEndpoints.ReadyTag]);
        configure?.Invoke(builder);

        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.MapDiagnosticsEndpoints();
        return app;
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Starting {Identity}")]
    private static partial void Starting(ILogger logger, ComponentIdentity identity);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Critical, Message = "Settings refused: {Failures}")]
    private static partial void SettingsRefused(ILogger logger, string failures);
}
