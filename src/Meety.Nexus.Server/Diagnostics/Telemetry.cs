using System.Diagnostics;
using Meety.Nexus.Server.Storage;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>Logs, traces and metrics for OpenTelemetry. Nothing is exported unless the operator
/// names a receiver with the standard variables. A receiver that is away never delays a request.
/// <para>What may leave the server is limited here, not at each place that writes: names, codes,
/// tokens, search texts, links and addresses never do.</para></summary>
public static class Telemetry
{
    private const string EventStreamPath = "/api/v1/events";

    private static readonly string[] Endpoints =
    [
        "OTEL_EXPORTER_OTLP_ENDPOINT",
        "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT",
        "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT",
        "OTEL_EXPORTER_OTLP_LOGS_ENDPOINT",
    ];

    /// <summary>Everything else on the trace of a request is removed, also what a later version of
    /// the library adds: path, query, browser and address of the caller.</summary>
    private static readonly HashSet<string> RequestAttributes = new(StringComparer.Ordinal)
    {
        "http.request.method", "http.route", "http.response.status_code",
        "url.scheme", "server.address", "server.port", "network.protocol.version", "error.type",
        Traces.CallId, Traces.CallState,
    };

    public static bool IsExportConfigured(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return !string.Equals(configuration["OTEL_SDK_DISABLED"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            && Endpoints.Any(name => !string.IsNullOrWhiteSpace(configuration[name]));
    }

    public static void AddNexusTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Nexus begins its own traces: what a browser sends is not taken over or passed on.
        builder.Services.AddSingleton<DistributedContextPropagator>(new NothingFromOutside());

        // These write the path and query of every request, whatever level is set for the rest.
        foreach (string category in (string[])["Microsoft.AspNetCore.Hosting.Diagnostics", "Microsoft.AspNetCore.Routing.EndpointMiddleware"])
        {
            builder.Logging.AddFilter(category, LogLevel.Warning);
        }

        if (!IsExportConfigured(builder.Configuration))
        {
            return;
        }

        // A receiver that is away may delay the stop by this much, not by the library's 10 s.
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_TIMEOUT"]))
        {
            builder.Configuration.AddInMemoryCollection([new("OTEL_EXPORTER_OTLP_TIMEOUT", "3000")]);
        }

        Sdk.SetDefaultTextMapPropagator(new OpenTelemetry.Context.Propagation.CompositeTextMapPropagator([]));
        builder.Logging.AddOpenTelemetry(logs => logs.IncludeFormattedMessage = true);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: builder.Configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } name ? name : "meety-nexus",
                serviceVersion: ComponentIdentity.Current.Version,
                autoGenerateServiceInstanceId: false,
                // Aspire gives the instance in OTEL_RESOURCE_ATTRIBUTES; otherwise the host's name.
                serviceInstanceId: builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"]?.Contains("service.instance.id=", StringComparison.Ordinal) == true
                    ? null
                    : Environment.MachineName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = false;
                    // A stream of events would be recorded when the page is closed, hours later.
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health") && context.Request.Path != EventStreamPath;
                })
                .AddSource(Traces.SourceName, StorageRegistration.TelemetryName)
                .SetSampler(new ParentBasedSampler(new OwnWorkOnly()))
                .AddProcessor(new RequestCleaner()))
            .WithMetrics(metrics => metrics.AddMeter(
                "Microsoft.AspNetCore.Hosting",
                "Microsoft.AspNetCore.Server.Kestrel",
                "System.Runtime",
                StorageRegistration.TelemetryName,
                Metrics.MeterName))
            .UseOtlpExporter();
    }

    /// <summary>A database call is recorded as part of a request or another piece of work. On its
    /// own it is the server asking every few seconds whether it still owns the database.</summary>
    private sealed class OwnWorkOnly : Sampler
    {
        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
            new(samplingParameters.Kind == ActivityKind.Client ? SamplingDecision.Drop : SamplingDecision.RecordAndSample);
    }

    private sealed class RequestCleaner : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (data.Kind != ActivityKind.Server)
            {
                return;
            }

            foreach (string attribute in data.TagObjects.Select(tag => tag.Key).Where(key => !RequestAttributes.Contains(key)).ToArray())
            {
                data.SetTag(attribute, null);
            }

            data.SetStatus(data.Status); // Without the description, which can hold the text of an exception.
        }
    }

    /// <summary>The framework's own "no output" variant still takes over the caller's trace.</summary>
    private sealed class NothingFromOutside : DistributedContextPropagator
    {
        public override IReadOnlyCollection<string> Fields { get; } = [];

        public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
        {
        }

        public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState) =>
            (traceId, traceState) = (null, null);

        public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
    }
}
