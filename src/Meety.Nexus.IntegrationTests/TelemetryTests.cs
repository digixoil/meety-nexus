using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Traces belong to the process, not to one server: these tests see the servers of all
/// tests that run at the same time, so they run alone.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public sealed class Alone;

/// <summary>What leaves the server as telemetry, and what never does.</summary>
[Collection("Alone")]
public sealed class TelemetryTests(PostgresServer postgres)
{
    private const string Secret = "unmistakable-value";
    private const string ForeignTrace = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Request_AndItsDatabaseCalls_AreOneTrace_WithoutWhatTheCallerSent()
    {
        List<Activity> spans = [];
        List<LogRecord> logs = [];
        string connection = await postgres.CreateDatabaseAsync();
        RunningServer server = await RunningServer.StartAsync(
            connection,
            // A receiver that is not there: the server works all the same.
            arguments: ["--OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:9", "--OTEL_EXPORTER_OTLP_TIMEOUT=200"],
            configure: builder => builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
                .WithLogging(logging => logging.AddInMemoryExporter(logs)),
            map: app => app.MapGet("/test/{name}", async (string name, Changes changes, HttpContext context) =>
                await changes.RunAsync([], async change => await change.Database.Users.CountAsync(user => user.LoginKey == name), context.RequestAborted)).At(Entrance.Client).AllowAnonymous());
        await using (server)
        {
            await server.UntilAsync(() => server.Owner.Current is not null);
            using HttpRequestMessage request = new(HttpMethod.Get, $"/test/{Secret}?search={Secret}");
            request.Headers.UserAgent.ParseAdd($"{Secret}/1.0");
            request.Headers.Add("traceparent", $"00-{ForeignTrace}-0123456789abcdef-01");
            request.Headers.Add("baggage", $"visitor={Secret}");
            using HttpResponseMessage response = await server.Client.SendAsync(request, Cancelled);
            response.EnsureSuccessStatusCode();
            using HttpResponseMessage unknown = await server.Client.GetAsync(new Uri($"/{Secret}?x={Secret}", UriKind.Relative), Cancelled);
            await server.StatusAsync("/api/v1/events");
            await server.StatusAsync("/health/ready");
            await Task.Delay(RunningServer.ShortTimes.Check * 3, Cancelled); // the server looks at its ownership
        }

        // The route and its database calls belong together.
        Activity answered = Assert.Single(spans, span => span.DisplayName == "GET /test/{name}");
        Assert.NotEqual(ForeignTrace, answered.TraceId.ToHexString());
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client && span.TraceId == answered.TraceId
            && span.TagObjects.Any(tag => tag.Value is string text && text.Contains("FROM users", StringComparison.Ordinal)));

        // So do the start of the server and its database calls.
        Activity started = Assert.Single(spans, span => span.DisplayName == "nexus.database.start");
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client && span.TraceId == started.TraceId);

        // Nothing else: no health checks, no event stream and no database calls that belong to no work.
        Assert.Equal(2, spans.Count(span => span.Kind == ActivityKind.Server));
        Assert.All(spans.Where(span => span.Kind == ActivityKind.Client), span => Assert.Contains(span.TraceId, (ActivityTraceId[])[answered.TraceId, started.TraceId]));

        string all = string.Join('\n', spans.Select(Describe).Concat(logs.Select(Describe)));
        Assert.Contains("belongs to this server", all, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, all, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Host=", all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Meeting_IsOneTrace_WithoutLinkKeyOrAddress()
    {
        ConcurrentDictionary<string, string> measured = [];
        using MeterListener meter = new();
        meter.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == Metrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<long>((instrument, _, labels, _) => Note(instrument, labels));
        meter.SetMeasurementEventCallback<double>((instrument, _, labels, _) => Note(instrument, labels));
        meter.Start();
        void Note(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> labels) =>
            measured[instrument.Name] = string.Join(' ', labels.ToArray().Select(label => $"{label.Key}={label.Value}"));

        List<Activity> spans = [];
        List<LogRecord> logs = [];
        await using FakeMeety meety = await FakeMeety.StartAsync();
        Guid id;
        await using (Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            meety.Configure(builder);
            builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
                .WithLogging(logging => logging.AddInMemoryExporter(logs));
        }, ["--OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:9", "--OTEL_EXPORTER_OTLP_TIMEOUT=200"]))
        {
            id = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
            await scene.Bob.ActAsync(id, "accept");
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
            while (await scene.Alice.StateAsync(id) != "ready")
            {
                await Task.Delay(20, limit.Token);
            }

            Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(id, "join")).Status);
            await scene.Alice.ActAsync(id, "hang-up");
        }

        Activity created = Assert.Single(spans, span => span.DisplayName == "nexus.meeting.create");
        Assert.Equal((id, "Created"), (created.GetTagItem("nexus.call.id"), created.GetTagItem("nexus.outcome")));
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client && span.TraceId == created.TraceId);

        // The request that accepted the call is another trace. Both name the call.
        Assert.Contains(spans, span => span.Kind == ActivityKind.Server && span.TraceId != created.TraceId
            && span.DisplayName.EndsWith("/accept", StringComparison.Ordinal) && id.Equals(span.GetTagItem(Traces.CallId)));

        Assert.Equal(("type=Audio outcome=Ended", "outcome=Created", "who=device outcome=done", string.Empty), (
            measured["nexus.calls.ended"], measured["nexus.meetings.request.duration"], measured["nexus.sign_ins"], measured["nexus.database.lock_wait"]));
        string all = string.Join('\n', spans.Select(Describe).Concat(logs.Select(Describe)));
        foreach (string secret in (string[])[FakeMeety.Key, "meeting-1", "integration/v1", "Alice", "alice"])
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", null, true)]
    [InlineData("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", null, true)]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "true", false)]
    public void Export_OnlyWithAnEndpoint(string? endpoint, string? disabled, bool expected)
    {
        Dictionary<string, string?> settings = new() { ["OTEL_SDK_DISABLED"] = disabled };
        if (endpoint is not null)
        {
            settings[endpoint] = "http://127.0.0.1:4317";
        }

        Assert.Equal(expected, Telemetry.IsExportConfigured(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()));
    }

    private static string Describe(Activity span) =>
        $"{span.DisplayName} {span.StatusDescription} "
        + string.Join(' ', span.TagObjects.Concat(span.Events.SelectMany(item => item.Tags)).Select(tag => $"{tag.Key}={tag.Value}"))
        + string.Join(' ', span.Baggage.Select(item => $"{item.Key}={item.Value}"));

    private static string Describe(LogRecord log) =>
        $"{log.CategoryName} {log.FormattedMessage} {log.Exception} " + string.Join(' ', (log.Attributes ?? []).Select(item => $"{item.Key}={item.Value}"));
}
