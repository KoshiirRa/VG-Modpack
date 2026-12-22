using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace EchoMonitor
{
    /// <summary>
    /// One Server-Sent Events client: a bounded queue drained by the client's own writer task (issue #44, M4).
    /// <see cref="Enqueue"/> never blocks, so a broadcast from Unity's thread costs only a queue insert however slow
    /// the client is. A client whose queue overflows, or whose write misses the deadline, is closed: <see cref="OnClose"/>
    /// aborts the connection, which also ends a write the stream itself cannot cancel.
    /// </summary>
    public sealed class SseChannel : IDisposable
    {
        public const int DefaultCapacity = 64;
        public static readonly TimeSpan DefaultWriteTimeout = TimeSpan.FromSeconds(5);

        private readonly ConcurrentQueue<byte[]> _queue = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        private readonly Stream _output;
        private readonly int _capacity;
        private readonly TimeSpan _writeTimeout;
        private int _count;
        private int _closing;

        public SseChannel(Stream output, int capacity = DefaultCapacity, TimeSpan? writeTimeout = null)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _capacity = Math.Max(1, capacity);
            _writeTimeout = writeTimeout ?? DefaultWriteTimeout;
        }

        /// <summary>Called once when the channel closes, from whichever thread closed it. Should abort the connection.</summary>
        public Action OnClose { get; set; }

        public bool IsClosed => _closed.IsCancellationRequested;
        public string CloseReason { get; private set; }
        public int Pending => Volatile.Read(ref _count);

        /// <summary>Queues a message without blocking. False (and the client is dropped) when it is closed or too far behind.</summary>
        public bool Enqueue(byte[] payload)
        {
            if (payload == null || IsClosed) return false;
            if (Interlocked.Increment(ref _count) > _capacity)
            {
                Interlocked.Decrement(ref _count);
                Close("the client fell too far behind");
                return false;
            }
            _queue.Enqueue(payload);
            _signal.Release();
            return true;
        }

        public void Close(string reason)
        {
            if (Interlocked.Exchange(ref _closing, 1) != 0) return;
            CloseReason = reason;
            try { _closed.Cancel(); } catch { }
            try { OnClose?.Invoke(); } catch { }
        }

        /// <summary>
        /// Writes queued messages until the channel closes or <paramref name="ct"/> is cancelled. Every
        /// <paramref name="periodicInterval"/> it also writes <paramref name="periodic"/> (the state snapshot), if any.
        /// </summary>
        public async Task RunAsync(Func<byte[]> periodic, TimeSpan periodicInterval, CancellationToken ct)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            var token = linked.Token;
            DateTime nextPeriodic = DateTime.UtcNow;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    TimeSpan wait = nextPeriodic - DateTime.UtcNow;
                    if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
                    if (await _signal.WaitAsync(wait, token).ConfigureAwait(false) && _queue.TryDequeue(out var queued))
                    {
                        Interlocked.Decrement(ref _count);
                        await WriteAsync(queued, token).ConfigureAwait(false);
                    }
                    if (DateTime.UtcNow >= nextPeriodic)
                    {
                        // Always move the deadline on, or an empty queue would make WaitAsync(0) spin.
                        nextPeriodic = DateTime.UtcNow + periodicInterval;
                        var payload = periodic?.Invoke();
                        if (payload != null) await WriteAsync(payload, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException
                                       || ex.GetType().Name == "HttpListenerException")
            {
                Close("the client disconnected");
            }
        }

        /// <summary>Waits up to <paramref name="timeout"/> for the queue to empty (used to flush a shutdown event).</summary>
        public bool WaitDrained(TimeSpan timeout)
        {
            var until = DateTime.UtcNow + timeout;
            while (Pending > 0 && !IsClosed)
            {
                if (DateTime.UtcNow >= until) return false;
                Thread.Sleep(10);
            }
            return Pending == 0;
        }

        private async Task WriteAsync(byte[] payload, CancellationToken token)
        {
            Task write = WriteAndFlushAsync(payload, token);
            Task finished = await Task.WhenAny(write, Task.Delay(_writeTimeout, token)).ConfigureAwait(false);
            if (finished != write)
            {
                token.ThrowIfCancellationRequested();
                Close("a write took longer than " + _writeTimeout.TotalSeconds.ToString("0.#") + " s");
                _ = write.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // observe the abandoned write
                throw new OperationCanceledException();
            }
            await write.ConfigureAwait(false);
        }

        private async Task WriteAndFlushAsync(byte[] payload, CancellationToken token)
        {
            await _output.WriteAsync(payload, 0, payload.Length, token).ConfigureAwait(false);
            await _output.FlushAsync(token).ConfigureAwait(false);
        }

        public void Dispose() => Close("closed");
    }
}
