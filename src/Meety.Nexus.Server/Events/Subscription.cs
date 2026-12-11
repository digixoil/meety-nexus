using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace Meety.Nexus.Server.Events;

/// <summary>One open event stream of a device. It keeps no queue, only the newest revision that was not written yet, so
/// ten changes in a row can become one event and nothing can overflow.</summary>
public sealed class Subscription : IDisposable
{
    private readonly EventTimes _times;
    private readonly CancellationTokenSource _ended;
    private readonly CancellationToken _end;
    private readonly Action<Subscription> _forget;
    private readonly Lock _lock = new();
    private readonly Channel<long> _news = Channel.CreateBounded<long>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private long _newest;

    internal Subscription(Guid device, Guid? id, EventTimes times, CancellationTokenSource ended, Action<Subscription> forget)
    {
        Device = device;
        Id = id;
        _times = times;
        _ended = ended;
        _end = ended.Token;
        _forget = forget;
    }

    public Guid Device { get; }

    /// <summary>Chosen by the client, the same for every attempt of one page.</summary>
    public Guid? Id { get; }

    /// <summary>Writes <c>sync</c> and then news and heartbeats until the stream is closed.</summary>
    /// <returns><c>false</c> if the client has taken nothing for too long.</returns>
    public async Task<bool> WriteToAsync(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            await WriteAsync(output, "sync", "{}").ConfigureAwait(false);
            Task<bool> news = _news.Reader.WaitToReadAsync(_end).AsTask();
            while (true)
            {
                await ((Task)news).WaitAsync(_times.Heartbeat, _end).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _end.ThrowIfCancellationRequested();
                if (!news.IsCompleted)
                {
                    await WriteAsync(output, "heartbeat", "{}").ConfigureAwait(false);
                    continue;
                }

                while (_news.Reader.TryRead(out long revision))
                {
                    await WriteAsync(output, "call", string.Create(CultureInfo.InvariantCulture, $"{{\"revision\":{revision}}}")).ConfigureAwait(false);
                }

                news = _news.Reader.WaitToReadAsync(_end).AsTask();
            }
        }
        catch (OperationCanceledException)
        {
            return _end.IsCancellationRequested;
        }
        catch (IOException)
        {
            return true; // The client has gone.
        }
    }

    public void Dispose()
    {
        _forget(this);
        lock (_lock)
        {
            _ended.Dispose();
        }
    }

    internal void Announce(long revision)
    {
        lock (_lock)
        {
            if (revision > _newest)
            {
                _newest = revision;
                _news.Writer.TryWrite(revision);
            }
        }
    }

    /// <summary>It writes nothing more, also no heartbeat. So a client notices even if the connection
    /// itself stays open.</summary>
    internal void Close()
    {
        lock (_lock)
        {
            if (!_end.IsCancellationRequested)
            {
                try
                {
                    _ended.CancelAfter(TimeSpan.Zero); // Not here, so that whoever announces never waits for a stream.
                }
                catch (ObjectDisposedException)
                {
                    // Closed already.
                }
            }
        }
    }

    private async Task WriteAsync(Stream output, string name, string data)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_end);
        limit.CancelAfter(_times.Write);
        await output.WriteAsync(Encoding.UTF8.GetBytes($"event: {name}\ndata: {data}\n\n"), limit.Token).ConfigureAwait(false);
        await output.FlushAsync(limit.Token).ConfigureAwait(false);
    }
}
