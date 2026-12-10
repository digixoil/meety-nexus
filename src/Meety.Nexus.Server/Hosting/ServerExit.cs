namespace Meety.Nexus.Server.Hosting;

/// <summary>Exit codes of the server. The health probe has its own: 0 healthy, 1 not.</summary>
public static class ExitCodes
{
    public const int Stopped = 0;

    /// <summary>A mistake in the server; the log has the details.</summary>
    public const int Unexpected = 1;

    /// <summary>A setting is missing or wrong; the log names it.</summary>
    public const int SettingsRefused = 2;

    /// <summary>The database could not be reached or used at the start.</summary>
    public const int DatabaseUnavailable = 3;

    /// <summary>Another instance is running on the same database.</summary>
    public const int AnotherInstance = 4;

    /// <summary>The tables do not fit this version.</summary>
    public const int SchemaMismatch = 5;
}

/// <summary>Why the server stops by itself.</summary>
public sealed class ServerExit(IHostApplicationLifetime lifetime)
{
    private int _code = ExitCodes.Stopped;

    public int Code => Volatile.Read(ref _code);

    public void Stop(int code)
    {
        Interlocked.CompareExchange(ref _code, code, ExitCodes.Stopped);
        lifetime.StopApplication();
    }
}
