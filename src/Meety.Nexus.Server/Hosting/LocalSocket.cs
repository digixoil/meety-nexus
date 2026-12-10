using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings under <c>Nexus:Admin</c>.</summary>
public sealed class AdminOptions
{
    public const string SectionName = "Nexus:Admin";

    /// <summary>The socket for commands on this machine. Its folder belongs to the server's user
    /// alone: whoever can open the socket may administer Nexus.</summary>
    public string SocketPath { get; set; } = DefaultSocketPath;

    private static string DefaultSocketPath =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } folder
            ? Path.Combine(folder, "meety-nexus", "admin.sock")
            : string.Empty;
}

public sealed class AdminOptionsValidator : IValidateOptions<AdminOptions>
{
    /// <summary>Operating systems allow a little more than 100 bytes.</summary>
    private const int MaxPathBytes = 100;

    private const string Setting = AdminOptions.SectionName + ":" + nameof(AdminOptions.SocketPath);

    public ValidateOptionsResult Validate(string? name, AdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !Path.IsPathFullyQualified(options.SocketPath) || Encoding.UTF8.GetByteCount(options.SocketPath) > MaxPathBytes
            ? ValidateOptionsResult.Fail($"{Setting} must be a full path with at most {MaxPathBytes} bytes.")
            : ValidateOptionsResult.Success;
    }
}

public sealed class LocalSocketException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>Prepares the socket's folder before the server listens.</summary>
public sealed class LocalSocket(IOptions<AdminOptions> options) : IHostedLifecycleService
{
    private const UnixFileMode OnlyOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Adds the socket to the addresses the server listens on.</summary>
    internal static void Listen(WebApplicationBuilder builder)
    {
        string path = builder.Configuration[$"{AdminOptions.SectionName}:{nameof(AdminOptions.SocketPath)}"] ?? new AdminOptions().SocketPath;
        if (!Path.IsPathFullyQualified(path))
        {
            return; // The validation refuses it with a message.
        }

        string? addresses = builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey);
        if (string.IsNullOrWhiteSpace(addresses))
        {
            string? ports = builder.WebHost.GetSetting(WebHostDefaults.HttpPortsKey);
            addresses = string.IsNullOrWhiteSpace(ports)
                ? "http://127.0.0.1:8090"
                : string.Join(';', ports.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(port => $"http://*:{port}"));
        }

        builder.WebHost.UseUrls($"{addresses};http://unix:{(path.StartsWith('/') ? path : "/" + path)}");
    }

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        string path = options.Value.SocketPath;
        string folder = Path.GetDirectoryName(path)!;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, OnlyOwner);
                if ((File.GetUnixFileMode(folder) & ~OnlyOwner) != UnixFileMode.None)
                {
                    throw new LocalSocketException(ExitCodes.SettingsRefused, $"The folder {folder} must be open to its owner only (mode 700).");
                }
            }

            if (File.Exists(path))
            {
                if (await AnswersAsync(path, cancellationToken).ConfigureAwait(false))
                {
                    throw new LocalSocketException(ExitCodes.AnotherInstance, $"Another server uses {path}.");
                }

                File.Delete(path); // Left behind by a crash.
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new LocalSocketException(ExitCodes.SettingsRefused, $"{path} cannot be used: {exception.Message}");
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task<bool> AnswersAsync(string path, CancellationToken cancellationToken)
    {
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
