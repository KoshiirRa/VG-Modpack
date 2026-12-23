using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace EchoMonitor
{
    /// <summary>
    /// The main-thread wait expired after the work had already started, so it may still finish and change the game.
    /// Callers must report an unknown outcome (and must not retry blindly), unlike a plain
    /// <see cref="TimeoutException"/>, which now always means the work never ran.
    /// </summary>
    public sealed class MainThreadIndeterminateException : TimeoutException
    {
        public MainThreadIndeterminateException(int timeoutMs)
            : base($"The game is still processing the request after {timeoutMs}ms; its outcome is unknown. Check the current state before retrying.")
        {
        }
    }

    /// <summary>The save changed between queuing a request and running it, so it was dropped without running.</summary>
    public sealed class MainThreadSessionChangedException : InvalidOperationException
    {
        public MainThreadSessionChangedException()
            : base("The loaded save changed before the request ran; nothing was done.")
        {
        }
    }

    public sealed class MainThreadDispatcher
    {
        private const int Pending = 0;
        private const int Running = 1;
        private const int Cancelled = 2;

        private sealed class WorkItem
        {
            public int State;
            public Action Run;
        }

        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        private readonly int _mainThreadId;
        private readonly Func<object> _session;

        /// <param name="session">
        /// Optional: the identity of the loaded save (e.g. the current GamePlayer). Work queued for one save is dropped
        /// if another save is loaded before it runs.
        /// </param>
        public MainThreadDispatcher(Func<object> session = null)
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _session = session;
        }

        public bool IsMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        public int PendingCount => _queue.Count;

        public void Enqueue(Action action)
        {
            if (action == null) return;
            _queue.Enqueue(new WorkItem { Run = action });
        }

        public Task<T> InvokeAsync<T>(Func<T> func) => InvokeCore(func, out _);

        private Task<T> InvokeCore<T>(Func<T> func, out WorkItem item)
        {
            if (func == null) throw new ArgumentNullException(nameof(func));
            item = null;

            if (IsMainThread)
            {
                try
                {
                    return Task.FromResult(func());
                }
                catch (Exception ex)
                {
                    return Task.FromException<T>(ex);
                }
            }

            object session = SafeSession();
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var work = new WorkItem();
            work.Run = () =>
            {
                if (_session != null && !ReferenceEquals(session, SafeSession()))
                {
                    tcs.TrySetException(new MainThreadSessionChangedException());
                    return;
                }
                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
            item = work;
            _queue.Enqueue(work);
            return tcs.Task;
        }

        /// <summary>
        /// Runs <paramref name="func"/> on the main thread and waits for it. On timeout, work that has not started is
        /// cancelled atomically and never runs (<see cref="TimeoutException"/>); work that already started throws
        /// <see cref="MainThreadIndeterminateException"/>.
        /// </summary>
        public T Invoke<T>(Func<T> func, int timeoutMs = 5000)
        {
            var task = InvokeCore(func, out var item);
            bool completed;
            try
            {
                completed = task.Wait(timeoutMs);
            }
            catch (AggregateException)
            {
                completed = true; // faulted: GetResult below rethrows the original exception
            }
            if (!completed)
            {
                if (item != null && Interlocked.CompareExchange(ref item.State, Cancelled, Pending) == Pending)
                    throw new TimeoutException($"MainThreadDispatcher timed out after {timeoutMs}ms; the request was cancelled before it ran.");
                // It started (or just finished) on the main thread: give a finished result back, otherwise the outcome is unknown.
                if (!task.IsCompleted) throw new MainThreadIndeterminateException(timeoutMs);
            }
            return task.GetAwaiter().GetResult();
        }

        public void Drain()
        {
            int processed = 0;
            const int maxPerFrame = 64;
            while (processed < maxPerFrame && _queue.TryDequeue(out var item))
            {
                if (Interlocked.CompareExchange(ref item.State, Running, Pending) != Pending)
                    continue; // cancelled by a caller that gave up waiting
                try
                {
                    item.Run();
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"MainThreadDispatcher action error: {ex}");
                }
                processed++;
            }
        }

        private object SafeSession()
        {
            if (_session == null) return null;
            try
            {
                return _session();
            }
            catch
            {
                return null;
            }
        }
    }
}
