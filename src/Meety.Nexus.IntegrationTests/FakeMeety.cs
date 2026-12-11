using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Answers like Meety's integration API, or like a test wants it. Whether the real one does
/// the same is the question of <see cref="MeetyContractTests"/>.</summary>
internal sealed class FakeMeety : IAsyncDisposable
{
    public const string PublicUrl = "https://meet.test";
    public const string Key = "key-that-no-log-contains-0123456789";

    private readonly WebApplication _app;
    private int _created;
    private int _atOnce;
    private int _mostAtOnce;

    private FakeMeety(WebApplication app) => _app = app;

    /// <summary>Method, path, authorization and body of every request, except questions about a meeting.</summary>
    public ConcurrentQueue<string> Requests { get; } = [];

    /// <summary>The questions whether a meeting is still running.</summary>
    public ConcurrentQueue<string> Questions { get; } = [];

    public string ApiUrl => _app.Urls.Single();

    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    /// <summary>Runs instead of creating a meeting.</summary>
    public Func<HttpContext, Task>? Answer { get; set; }

    /// <summary>Answers the questions. Without it, every meeting is running.</summary>
    public Func<HttpContext, Task>? AnswerQuestion { get; set; }

    /// <param name="address">That of one that has gone, to come back in its place.</param>
    public static async Task<FakeMeety> StartAsync(string address = "http://127.0.0.1:0")
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(address);
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        FakeMeety meety = new(app);
        app.Run(meety.HandleAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return meety;
    }

    public void Configure(WebApplicationBuilder nexus) => nexus.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Nexus:Meety:ApiUrl"] = ApiUrl,
        ["Nexus:Meety:PublicUrl"] = PublicUrl,
        ["Nexus:Meety:ApiKey"] = Key,
    });

    public static Func<HttpContext, Task> Problem(int status, string? type, int? retryAfter = null) => async context =>
    {
        context.Response.StatusCode = status;
        if (status is StatusCodes.Status302Found)
        {
            context.Response.Headers.Location = "/elsewhere";
        }

        if (retryAfter is { } seconds)
        {
            context.Response.Headers.RetryAfter = $"{seconds}";
        }

        await context.Response.WriteAsJsonAsync(new { type, status }, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    };

    /// <summary>The key is the last part of the link, as Meety's documentation says.</summary>
    public static Func<HttpContext, Task> Created(string? url) => async context =>
    {
        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.WriteAsJsonAsync(new { key = url?.Split('/')[^1], url, testMeeting = false, somethingNew = new { a = 1 } });
    };

    public static Func<HttpContext, Task> Running(bool running) => context =>
        context.Response.WriteAsJsonAsync(new { running, participants = running ? 1 : 0, somethingNew = new { a = 1 } });

    public Task CreateAsync(HttpContext context) => Created($"{PublicUrl}/conference/meeting-{Interlocked.Increment(ref _created)}")(context);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync(new CancellationToken(true));
        await _app.DisposeAsync();
    }

    private async Task HandleAsync(HttpContext context)
    {
        using StreamReader body = new(context.Request.Body);
        bool question = HttpMethods.IsGet(context.Request.Method) && context.Request.Path.StartsWithSegments("/integration/v1/meetings", StringComparison.Ordinal);
        (question ? Questions : Requests).Enqueue($"{context.Request.Method} {context.Request.Path}{context.Request.QueryString} {context.Request.Headers.Authorization} [{await body.ReadToEndAsync()}]");
        if (question)
        {
            await (AnswerQuestion ?? Running(true))(context);
            return;
        }

        int now = Interlocked.Increment(ref _atOnce);
        int most;
        while (now > (most = Volatile.Read(ref _mostAtOnce)))
        {
            Interlocked.CompareExchange(ref _mostAtOnce, now, most);
        }

        try
        {
            await (Answer ?? CreateAsync)(context);
        }
        finally
        {
            Interlocked.Decrement(ref _atOnce);
        }
    }
}
