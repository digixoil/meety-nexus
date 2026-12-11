namespace Meety.Nexus.Server.Hosting;

/// <summary>Container health probe: <c>dotnet Meety.Nexus.Server.dll --probe</c> calls the local
/// liveness endpoint and exits 0 or 1. The runtime image has no shell or curl.</summary>
public static class HealthProbe
{
    public const string Argument = "--probe";

    public static async Task<int> RunAsync()
    {
        int port = Port(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"));
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using HttpResponseMessage response = await client
                .GetAsync(new Uri($"http://127.0.0.1:{port}/health/live"))
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }

    /// <summary>The port for clients: the first one that is configured, or the one of the server itself.</summary>
    internal static int Port(string? addresses) =>
        addresses?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() is { } first
            ? BindingAddress.Parse(first).Port
            : Listening.DefaultPort;
}
