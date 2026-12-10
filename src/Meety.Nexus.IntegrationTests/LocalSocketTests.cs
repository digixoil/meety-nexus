using System.Net.Sockets;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The socket for commands: who can open it, and what a crash leaves behind.</summary>
public sealed class LocalSocketTests(PostgresServer postgres)
{
    [Fact]
    public async Task Folder_IsCreatedForTheOwnerOnly_AndTheSocketIsGoneAfterwards()
    {
        RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync());
        string path = server.SocketPath;
        Assert.True(File.Exists(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
        }

        await server.DisposeAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SocketOfARunningServer_IsNotTakenOver_ButALeftoverIs()
    {
        await using RunningServer first = await RunningServer.StartReadyAsync(await postgres.CreateDatabaseAsync());
        LocalSocketException refused = await Assert.ThrowsAsync<LocalSocketException>(() => StartAtAsync(first.SocketPath));
        Assert.Equal(ExitCodes.AnotherInstance, refused.ExitCode);
        await first.CreateUserAsync("alice"); // The first one is not disturbed.

        string path = Path.Combine(Directory.CreateTempSubdirectory("nexus-").FullName, "admin.sock");
        using (Socket crashed = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            crashed.Bind(new UnixDomainSocketEndPoint(path)); // Nobody listens.
            await using RunningServer second = await StartAtAsync(path);
            await second.UntilAsync(() => second.Owner.Current is not null);
            await second.CreateUserAsync("alice");
        }
    }

    [Fact]
    public async Task FolderOpenToOthers_IsRefused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no file modes.");
        string folder = Directory.CreateTempSubdirectory("nexus-").FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        LocalSocketException refused = await Assert.ThrowsAsync<LocalSocketException>(() => StartAtAsync(Path.Combine(folder, "admin.sock")));
        Assert.Equal(ExitCodes.SettingsRefused, refused.ExitCode);
        Directory.Delete(folder);
    }

    private async Task<RunningServer> StartAtAsync(string path) => await RunningServer.StartAsync(
        await postgres.CreateDatabaseAsync(),
        configure: builder => builder.Configuration.AddInMemoryCollection([new("Nexus:Admin:SocketPath", path)]));
}
