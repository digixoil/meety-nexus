using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

public sealed class LocalSocketException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>Prepares the socket's folder before the server listens.</summary>
public sealed class LocalSocket(IOptions<AdminOptions> options) : IHostedLifecycleService
{
    private const UnixFileMode OnlyOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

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
