using System.Text;
using Meety.Nexus.Server.Events;

namespace Meety.Nexus.UnitTests;

/// <summary>What one event stream writes, with a client that can stop reading.</summary>
public sealed class SubscriptionTests
{
    private static readonly EventTimes Times = new() { Heartbeat = TimeSpan.FromMilliseconds(100), Write = TimeSpan.FromMilliseconds(300) };

    [Fact]
    public async Task ManyChanges_WhileTheClientIsSlow_BecomeOneEventWithTheNewest()
    {
        using Subscription subscription = New();
        using Client client = new() { Blocked = true };
        Task<bool> writing = subscription.WriteToAsync(client);
        await UntilAsync(() => client.Waiting);
        foreach (long revision in (long[])[5, 6, 9, 8, 7])
        {
            subscription.Announce(revision);
        }

        client.Blocked = false;
        await UntilAsync(() => client.Text.Contains("heartbeat", StringComparison.Ordinal));
        subscription.Announce(9); // known already
        subscription.Announce(10);
        await UntilAsync(() => client.Text.Contains("10", StringComparison.Ordinal));
        subscription.Close("test");
        Assert.True(await writing);
        Assert.Equal(
            "event: sync\ndata: {}\n\nevent: call\ndata: {\"revision\":9}\n\nevent: call\ndata: {\"revision\":10}\n\n",
            client.Text.Replace("event: heartbeat\ndata: {}\n\n", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Change_BeforeTheFirstEvent_IsNotLost()
    {
        using Subscription subscription = New();
        subscription.Announce(3);
        using Client client = new();
        Task<bool> writing = subscription.WriteToAsync(client);
        await UntilAsync(() => client.Text.Contains("\"revision\":3", StringComparison.Ordinal));
        Assert.StartsWith("event: sync\n", client.Text, StringComparison.Ordinal);
        subscription.Close("test");
        Assert.True(await writing);
    }

    [Fact]
    public async Task ClientThatTakesNothing_IsGivenUp()
    {
        using Subscription subscription = New();
        using Client client = new() { Blocked = true };
        Assert.False(await subscription.WriteToAsync(client).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Closed_WritesNothingMore_NotEvenAHeartbeat()
    {
        using Subscription subscription = New();
        using Client client = new();
        Task<bool> writing = subscription.WriteToAsync(client);
        await UntilAsync(() => client.Text.Contains("heartbeat", StringComparison.Ordinal));
        subscription.Close("test");
        Assert.True(await writing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        string before = client.Text;
        subscription.Announce(1);
        await Task.Delay(Times.Heartbeat * 3, TestContext.Current.CancellationToken);
        Assert.Equal(before, client.Text);
        subscription.Close("test"); // again
    }

    private static Subscription New() => new(Guid.NewGuid(), null, Times, new CancellationTokenSource(), _ => { }, CancellationToken.None);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(5, limit.Token);
        }
    }

    private sealed class Client : MemoryStream
    {
        private readonly Lock _lock = new();
        private readonly StringBuilder _text = new();
        private volatile bool _blocked;
        private volatile bool _waiting;

        public bool Blocked { get => _blocked; set => _blocked = value; }

        public bool Waiting => _waiting;

        public string Text
        {
            get
            {
                lock (_lock)
                {
                    return _text.ToString();
                }
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_blocked)
            {
                _waiting = true;
                await Task.Delay(5, cancellationToken);
            }

            lock (_lock)
            {
                _text.Append(Encoding.UTF8.GetString(buffer.Span));
            }
        }
    }
}
