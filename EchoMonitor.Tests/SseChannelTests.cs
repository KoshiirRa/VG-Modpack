using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace EchoMonitor.Tests;

/// <summary>
/// Issue #44, M4: a broadcast from Unity's thread used to wait up to 250 ms per client for a lock and then write and
/// flush synchronously. Events now go to a bounded per-client queue, and a stalled client is dropped.
/// </summary>
public sealed class SseChannelTests
{
    /// <summary>A client that never reads: every write hangs and ignores cancellation, like a full socket.</summary>
    private sealed class StalledStream : Stream
    {
        private readonly TaskCompletionSource<bool> _never = new TaskCompletionSource<bool>();
        public int Writes;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Interlocked.Increment(ref Writes);
            return _never.Task;
        }
        public override void Write(byte[] buffer, int offset, int count) => _never.Task.Wait();
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }
    }

    private static byte[] Msg(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public async Task StalledClient_EnqueueNeverBlocks_AndTheClientIsDroppedAtTheDeadline()
    {
        var stream = new StalledStream();
        var channel = new SseChannel(stream, capacity: 1000, writeTimeout: TimeSpan.FromMilliseconds(200));
        int aborted = 0;
        channel.OnClose = () => Interlocked.Increment(ref aborted);
        var run = channel.RunAsync(null, TimeSpan.FromHours(1), CancellationToken.None);

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) channel.Enqueue(Msg("event: x\ndata: {}\n\n"));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 100, $"100 broadcasts took {sw.ElapsedMilliseconds} ms");

        Assert.True(await Task.WhenAny(run, Task.Delay(5000)) == run, "the writer did not give up on the stalled client");
        Assert.True(channel.IsClosed);
        Assert.Contains("write took longer", channel.CloseReason);
        Assert.Equal(1, aborted);
        Assert.False(channel.Enqueue(Msg("late")));
    }

    [Fact]
    public void ClientTooFarBehind_IsDropped()
    {
        var channel = new SseChannel(new MemoryStream(), capacity: 3);
        int aborted = 0;
        channel.OnClose = () => aborted++;

        Assert.True(channel.Enqueue(Msg("1")));
        Assert.True(channel.Enqueue(Msg("2")));
        Assert.True(channel.Enqueue(Msg("3")));
        Assert.False(channel.Enqueue(Msg("4")));

        Assert.True(channel.IsClosed);
        Assert.Contains("too far behind", channel.CloseReason);
        Assert.Equal(1, aborted);
    }

    [Fact]
    public async Task HealthyClient_GetsEventsInOrder_AndThePeriodicState()
    {
        var stream = new MemoryStream();
        var channel = new SseChannel(stream);
        using var cts = new CancellationTokenSource();
        channel.Enqueue(Msg("A;"));
        channel.Enqueue(Msg("B;"));
        var run = channel.RunAsync(() => Msg("S;"), TimeSpan.FromHours(1), cts.Token);

        Assert.True(channel.WaitDrained(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);
        cts.Cancel();
        await run;

        string written = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("S;", written);
        Assert.True(written.IndexOf("A;", StringComparison.Ordinal) < written.IndexOf("B;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Server_DeliversABroadcastToAConnectedClient_AndStopIsBounded()
    {
        var server = new TestServer();
        try
        {
            using var http = server.Client();
            using var resp = await http.GetAsync("api/events", HttpCompletionOption.ResponseHeadersRead);
            Assert.True(resp.IsSuccessStatusCode, ((int)resp.StatusCode).ToString());
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync());

            Assert.Equal("data: {\"telemetry\":1}", await ReadLineWithin(reader, 5000));

            server.Server.BroadcastEvent("craftOrder", "{\"id\":7}");
            string line;
            do line = await ReadLineWithin(reader, 5000);
            while (line != "event: craftOrder");
            Assert.Equal("data: {\"id\":7}", await ReadLineWithin(reader, 5000));

            var sw = Stopwatch.StartNew();
            server.Server.Stop();
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Stop took {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            server.Dispose();
        }
    }

    private static async Task<string> ReadLineWithin(StreamReader reader, int ms)
    {
        var read = reader.ReadLineAsync();
        Assert.True(await Task.WhenAny(read, Task.Delay(ms)) == read, "timed out waiting for an SSE line");
        return await read;
    }
}
