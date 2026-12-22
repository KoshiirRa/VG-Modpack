using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace EchoMonitor.Tests;

/// <summary>
/// Issue #44, M5: request bodies were read whole into memory, and the JSON parser recursed without a depth limit and
/// accepted partial values. All of this runs inside the game process.
/// </summary>
public sealed class RequestLimitTests
{
    private static string Nested(int depth) => new string('[', depth) + new string(']', depth);

    [Fact]
    public void Parse_AcceptsValidJson_UpToTheDepthLimit()
    {
        var obj = Assert.IsType<System.Collections.Generic.Dictionary<string, object>>(
            JsonUtil.Parse("{\"a\":[1,2.5,\"x\\u0041\",true,false,null],\"b\":{}}"));
        Assert.Equal(2, obj.Count);
        Assert.NotNull(JsonUtil.Parse(Nested(JsonUtil.MaxParseDepth)));
    }

    [Theory]
    [InlineData("{\"a\" 1}")]
    [InlineData("{\"a\":1")]
    [InlineData("[1,")]
    [InlineData("[1 2]")]
    [InlineData("tru")]
    [InlineData("nul")]
    [InlineData("{\"a\":1} trailing")]
    [InlineData("\"unterminated")]
    [InlineData("{a:1}")]
    [InlineData("[1,]")]
    [InlineData("-")]
    [InlineData("\"bad \\q escape\"")]
    public void Parse_RejectsMalformedJson(string json)
    {
        Assert.Throws<FormatException>(() => JsonUtil.Parse(json));
        Assert.False(JsonUtil.TryParse(json, out _));
    }

    [Fact]
    public void Parse_RejectsDeepNesting_WithoutOverflowingTheStack()
    {
        Assert.Throws<FormatException>(() => JsonUtil.Parse(Nested(JsonUtil.MaxParseDepth + 1)));
        Assert.Throws<FormatException>(() => JsonUtil.Parse(Nested(200_000)));
    }

    [Fact]
    public void MissionLog_SkipsADamagedLine()
    {
        Assert.Null(JsonUtil.DeserializeMissionLogEntry("{\"event\":\"accepted\""));
        Assert.NotNull(JsonUtil.DeserializeMissionLogEntry("{\"event\":\"accepted\"}"));
    }

    [Fact]
    public void JsonDepth_IgnoresBracketsInStrings()
    {
        Assert.Equal(2, HttpBody.JsonDepth("{\"a\":[\"[[[{\\\"\"]}"));
        Assert.Equal(0, HttpBody.JsonDepth("\"[[[\""));
    }

    [Fact]
    public async Task Body_OverTheCap_IsRejected_FromContentLengthOrWhileStreaming()
    {
        var big = new MemoryStream(new byte[2000]);
        var declared = await Assert.ThrowsAsync<HttpRequestRejectedException>(() => HttpBody.ReadAsync(big, 2000, Encoding.UTF8, 1000, TimeSpan.FromSeconds(5)));
        Assert.Equal(413, declared.Status);

        big.Position = 0;
        var streamed = await Assert.ThrowsAsync<HttpRequestRejectedException>(() => HttpBody.ReadAsync(big, -1, Encoding.UTF8, 1000, TimeSpan.FromSeconds(5)));
        Assert.Equal(413, streamed.Status);

        Assert.Equal("ok", await HttpBody.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes("ok")), -1, Encoding.UTF8, 1000, TimeSpan.FromSeconds(5)));
    }

    private sealed class TrickleStream : Stream
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Body_ThatNeverArrives_TimesOut()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestRejectedException>(
            () => HttpBody.ReadAsync(new TrickleStream(), -1, Encoding.UTF8, 1000, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(408, ex.Status);
    }

    [Fact]
    public async Task Server_RefusesDeepAndOversizedBodies_BeforeTheHandlerRuns()
    {
        using var server = new TestServer();
        int calls = 0;
        server.Server.RegisterRoute("POST", "/api/test/echo", body => { calls++; return "{\"ok\":true}"; });
        using var http = server.Client();

        var deep = await http.PostAsync("api/test/echo", new StringContent(Nested(HttpBody.MaxJsonDepth + 1), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, deep.StatusCode);

        var huge = await http.PostAsync("api/test/echo", new StringContent(new string(' ', HttpBody.MaxBytes + 1), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);

        var fine = await http.PostAsync("api/test/echo", new StringContent("{\"a\":1}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, fine.StatusCode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Server_RejectsAMalformedRelieveOutpostBody()
    {
        using var server = new TestServer();
        using var http = server.Client();
        var resp = await http.PostAsync("api/action/relieve-outpost", new StringContent("{\"stationGuid\":", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }
}
