using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Meety.Nexus.AppHost;

/// <summary>The address LiveKit gives to browsers for sound and video: this machine's address in
/// its network. Browsers never send media to 127.0.0.1.</summary>
internal static class MediaAddress
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The configured address (LiveKit:MediaAddress), else the detected one.</summary>
    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return IsUsable(configured.Trim())
                ? configured.Trim()
                : throw new InvalidOperationException($"LiveKit:MediaAddress '{configured}' is not a LAN IPv4 address of this machine (loopback does not work for media).");
        }

        string? detected = IsWsl() && IsDockerDesktop() ? WindowsAddress() : DefaultRouteAddress();
        return detected is not null && IsUsable(detected)
            ? detected
            : throw new InvalidOperationException(
                "Could not find this machine's LAN IPv4 address for LiveKit media. Set it: "
                + "dotnet user-secrets --project src/Meety.Nexus.AppHost set LiveKit:MediaAddress <address>");
    }

    private static bool IsUsable(string value) =>
        IPAddress.TryParse(value, out IPAddress? address)
        && address.AddressFamily == AddressFamily.InterNetwork
        && !IPAddress.IsLoopback(address);

    /// <summary>The IPv4 address of an active interface with a default gateway (virtual bridges such
    /// as Docker's have none).</summary>
    private static string? DefaultRouteAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(network => network.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            ?.ToString();

    private static bool IsWsl() =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is { Length: > 0 };

    /// <summary>In WSL, Docker Desktop opens the ports of containers on Windows; a Docker engine
    /// installed in WSL itself opens them in WSL.</summary>
    private static bool IsDockerDesktop() =>
        Output("docker", "info", "--format", "{{.OperatingSystem}}")?.Contains("Docker Desktop", StringComparison.OrdinalIgnoreCase) == true;

    private static string? WindowsAddress() => Output(
        "powershell.exe", "-NoProfile", "-Command",
        "(Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -ne $null -and $_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1).IPv4Address.IPAddress");

    /// <summary>What the program prints; null if it cannot be started or does not end in time.</summary>
    private static string? Output(string program, params string[] arguments)
    {
        ProcessStartInfo start = new(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using Process process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(CommandTimeout))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return output.GetAwaiter().GetResult().Trim();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
