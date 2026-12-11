using System.Runtime.CompilerServices;
using Meety.Nexus.Server.Meetings;

namespace Meety.Nexus.UnitTests;

public sealed class MeetingWakeUpTests
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <summary>The worker waits twice a second, also through nights without a call.</summary>
    [Fact]
    public async Task Wait_InVain_LeavesNothingBehind()
    {
        using MeetingWakeUp wakeUp = new();
        WeakReference[] waits = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => WaitInVainAsync(wakeUp)));
        for (int round = 0; round < 50 && waits.Any(wait => wait.IsAlive); round++)
        {
            await Task.Delay(20, Cancelled);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.DoesNotContain(waits, wait => wait.IsAlive);
        GC.KeepAlive(wakeUp);
    }

    [Fact]
    public async Task Wake_EndsTheWait_AlsoIfItCameBefore_AndOnlyOnce()
    {
        using MeetingWakeUp wakeUp = new();
        Task wait = wakeUp.WaitAsync(TimeSpan.FromMinutes(1), Cancelled);
        Assert.False(wait.IsCompleted);
        wakeUp.Wake();
        await wait.WaitAsync(TimeSpan.FromSeconds(10), Cancelled);

        wakeUp.Wake();
        wakeUp.Wake();
        await wakeUp.WaitAsync(TimeSpan.FromMinutes(1), Cancelled).WaitAsync(TimeSpan.FromSeconds(10), Cancelled);
        Assert.False(wakeUp.WaitAsync(TimeSpan.FromMilliseconds(200), Cancelled).IsCompleted);
    }

    [Fact]
    public async Task Wait_Cancelled_Throws()
    {
        using MeetingWakeUp wakeUp = new();
        using CancellationTokenSource stopping = new();
        Task wait = wakeUp.WaitAsync(TimeSpan.FromMinutes(1), stopping.Token);
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    /// <returns>Something that lives as long as the wait is remembered anywhere.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> WaitInVainAsync(MeetingWakeUp wakeUp)
    {
#pragma warning disable CA2000 // Disposing would hide what is left behind.
        CancellationTokenSource stopping = new();
#pragma warning restore CA2000
        await wakeUp.WaitAsync(TimeSpan.FromMilliseconds(1), stopping.Token);
        return new WeakReference(stopping);
    }
}
