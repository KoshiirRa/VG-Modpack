using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace EchoMonitor.Tests;

/// <summary>
/// Issue #44, H4: a request whose wait timed out must not run later. Work that never started is cancelled and
/// reported as not run; work that already started is reported as indeterminate; work queued for one save does not
/// run against another. The test thread plays Unity's main thread (it created the dispatcher and calls Drain).
/// </summary>
public sealed class MainThreadDispatcherTests
{
    [Fact]
    public async Task TimedOutWork_IsCancelled_AndNeverRunsOnTheNextDrain()
    {
        var dispatcher = new MainThreadDispatcher();
        int purchases = 0;

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => Task.Run(() => dispatcher.Invoke(() => ++purchases, timeoutMs: 20)));
        Assert.IsNotType<MainThreadIndeterminateException>(ex);

        dispatcher.Drain();
        Assert.Equal(0, purchases);
    }

    [Fact]
    public async Task RetryAfterATimeout_BuysOnce()
    {
        var dispatcher = new MainThreadDispatcher();
        int purchases = 0;

        await Assert.ThrowsAsync<TimeoutException>(() => Task.Run(() => dispatcher.Invoke(() => ++purchases, timeoutMs: 20)));

        // The user retries; this time the main thread is free.
        var retry = Task.Run(() => dispatcher.Invoke(() => ++purchases, timeoutMs: 5000));
        while (!retry.IsCompleted)
        {
            dispatcher.Drain();
            await Task.Delay(5);
        }
        Assert.Equal(1, await retry);
        dispatcher.Drain();
        Assert.Equal(1, purchases);
    }

    [Fact]
    public async Task WorkThatStartedBeforeTheTimeout_IsReportedAsIndeterminate()
    {
        var dispatcher = new MainThreadDispatcher();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int runs = 0;

        var call = Task.Run(() => dispatcher.Invoke(() =>
        {
            started.Set();
            release.Wait(5000);
            return ++runs;
        }, timeoutMs: 500));

        // Main thread picks it up on another frame and is slow to finish.
        while (dispatcher.PendingCount == 0) await Task.Delay(1);
        var drain = Task.Run(() => dispatcher.Drain());
        Assert.True(started.Wait(5000));

        await Assert.ThrowsAsync<MainThreadIndeterminateException>(() => call);
        release.Set();
        await drain;
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task WorkQueuedForOneSave_DoesNotRunOnAnother()
    {
        object save = new object();
        var dispatcher = new MainThreadDispatcher(() => save);
        int runs = 0;

        var call = Task.Run(() => dispatcher.Invoke(() => ++runs, timeoutMs: 5000));
        while (dispatcher.PendingCount == 0) await Task.Delay(1);
        save = new object(); // another save loads before the main thread gets to it
        dispatcher.Drain();

        await Assert.ThrowsAsync<MainThreadSessionChangedException>(() => call);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task NormalWork_RunsAndReturns()
    {
        var dispatcher = new MainThreadDispatcher();
        var call = Task.Run(() => dispatcher.Invoke(() => 42, timeoutMs: 5000));
        while (!call.IsCompleted)
        {
            dispatcher.Drain();
            await Task.Delay(1);
        }
        Assert.Equal(42, await call);
    }

    [Fact]
    public void OnTheMainThread_RunsInline()
    {
        var dispatcher = new MainThreadDispatcher();
        Assert.Equal(7, dispatcher.Invoke(() => 7));
    }
}
