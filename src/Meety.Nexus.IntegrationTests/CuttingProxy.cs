using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Meety.Nexus.IntegrationTests;

public enum Cut
{
    None,

    /// <summary>PostgreSQL never receives the commit.</summary>
    BeforeCommit,

    /// <summary>PostgreSQL commits, but its answer does not arrive.</summary>
    AfterCommit,
}

/// <summary>Stands between the server and PostgreSQL and breaks the connection at an exact moment.</summary>
public sealed class CuttingProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly string _host;
    private readonly int _port;
    private readonly Task _accepting;
    private int _next;
    private int _cuts;
    private volatile bool _refuseAfterCut;
    private volatile bool _refusing;

    public CuttingProxy(string connectionString)
    {
        NpgsqlConnectionStringBuilder target = new(connectionString);
        _host = target.Host!;
        _port = target.Port;
        _listener.Start();
        target.Host = "127.0.0.1";
        target.Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        target.SslMode = SslMode.Disable; // The proxy has to see the commit.
        ConnectionString = target.ConnectionString;
        _accepting = AcceptAsync();
    }

    public string ConnectionString { get; }

    public int Cuts => Volatile.Read(ref _cuts);

    /// <summary>The next commit may come from anywhere, so use a server without background work.</summary>
    /// <param name="cut">What happens at the next commit, once.</param>
    /// <param name="refuseAfterwards">Accept no new connections after that.</param>
    public void AtNextCommit(Cut cut, bool refuseAfterwards = false)
    {
        _refuseAfterCut = refuseAfterwards;
        Volatile.Write(ref _next, (int)cut);
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stopping.Token);
                if (_refusing)
                {
                    client.Dispose();
                    continue;
                }

                _ = RelayAsync(client);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task RelayAsync(TcpClient client)
    {
        using TcpClient server = new();
        using (client)
        {
            try
            {
                await server.ConnectAsync(_host, _port, _stopping.Token);
                NetworkStream fromClient = client.GetStream();
                NetworkStream fromServer = server.GetStream();
                Task answers = fromServer.CopyToAsync(fromClient, _stopping.Token);
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = await fromClient.ReadAsync(buffer, _stopping.Token)) > 0)
                {
                    // With the end of the text, because transactions begin with "... READ COMMITTED".
                    if (buffer.AsSpan(0, read).IndexOf("COMMIT\0"u8) >= 0
                        && (Cut)Interlocked.Exchange(ref _next, (int)Cut.None) is not Cut.None and Cut cut)
                    {
                        _refusing = _refuseAfterCut;
                        Interlocked.Increment(ref _cuts);
                        client.Client.Close(0);
                        if (cut is Cut.AfterCommit)
                        {
                            await fromServer.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);
                            await Task.Delay(200, _stopping.Token); // PostgreSQL handles it and gets no farewell.
                        }

                        return;
                    }

                    await fromServer.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);
                }

                _ = answers;
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // One side has gone.
            }
        }
    }
}
