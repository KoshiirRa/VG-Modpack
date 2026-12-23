using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Xunit;

namespace EchoMonitor.Tests;

/// <summary>
/// Issue #44, H2: with remote access off the listener must stay on loopback whatever BindAddress says, a
/// non-loopback listener must always require the token, and a missing token must deny instead of allow.
/// </summary>
public sealed class BindingAndAuthTests
{
    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("0.0.0.0")]
    [InlineData("+")]
    [InlineData("*")]
    [InlineData("")]
    [InlineData("my-pc.local")]
    public void RemoteOff_AlwaysBindsLoopback(string bindAddress)
    {
        var b = HttpSecurity.ResolveBinding(bindAddress, allowRemote: false, port: 8778, requireAuth: false);
        Assert.Equal("http://127.0.0.1:8778/", b.Prefix);
        Assert.False(b.Remote);
        Assert.False(b.AuthRequired);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("::1")]
    public void RemoteOff_KeepsAnExplicitLoopbackAddress(string bindAddress)
    {
        var b = HttpSecurity.ResolveBinding(bindAddress, allowRemote: false, port: 8778, requireAuth: false);
        Assert.False(b.Remote);
        Assert.Null(b.Warning);
    }

    [Fact]
    public void RemoteOff_WarnsWhenItOverridesALanAddress()
    {
        var b = HttpSecurity.ResolveBinding("192.168.1.20", allowRemote: false, port: 8778, requireAuth: false);
        Assert.Contains("192.168.1.20", b.Warning);
    }

    [Theory]
    [InlineData("127.0.0.1", "+")]
    [InlineData("0.0.0.0", "+")]
    [InlineData("", "+")]
    [InlineData("192.168.1.20", "192.168.1.20")]
    public void RemoteOn_AlwaysRequiresAuth(string bindAddress, string host)
    {
        var b = HttpSecurity.ResolveBinding(bindAddress, allowRemote: true, port: 8778, requireAuth: false);
        Assert.Equal(host, b.Host);
        Assert.True(b.Remote);
        Assert.True(b.AuthRequired);
        Assert.NotNull(b.Warning);
    }

    [Fact]
    public void LoopbackWithRequireAuth_RequiresAuth()
    {
        var b = HttpSecurity.ResolveBinding("127.0.0.1", allowRemote: false, port: 8778, requireAuth: true);
        Assert.True(b.AuthRequired);
        Assert.False(b.Remote);
    }

    [Theory]
    [InlineData(null, "x", false)]
    [InlineData("", "", false)]
    [InlineData("", "anything", false)]
    [InlineData("secret", null, false)]
    [InlineData("secret", "secre", false)]
    [InlineData("secret", "secret2", false)]
    [InlineData("secret", "secret", true)]
    public void TokenMatches_FailsClosed(string expected, string provided, bool ok)
        => Assert.Equal(ok, HttpSecurity.TokenMatches(expected, provided));

    [Fact]
    public void FreshConfig_IsLoopbackWithAGeneratedToken()
    {
        using var server = new TestServer();
        Assert.StartsWith("http://127.0.0.1:", server.Server.Prefix);
        Assert.False(server.Server.AuthRequired);
        Assert.False(string.IsNullOrEmpty(server.Config.AuthToken.Value));
    }

    [Fact]
    public async Task LanBindAddressWithRemoteOff_IsNotReachableOnTheLanAddress_AndListensOnLoopback()
    {
        using var server = new TestServer(c => c.BindAddress.Value = "192.0.2.10");
        Assert.StartsWith("http://127.0.0.1:", server.Server.Prefix);
        using var client = server.Client();
        var res = await client.GetAsync("api/state");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task MissingToken_DeniesEveryone()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        server.Config.AuthToken.Value = string.Empty;
        using var client = server.Client();

        var anonymous = await client.GetAsync("api/state");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var req = new HttpRequestMessage(HttpMethod.Get, "api/state");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task BearerToken_IsAcceptedAndAWrongOneIsNot()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client();

        var good = new HttpRequestMessage(HttpMethod.Get, "api/state");
        good.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Config.AuthToken.Value);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(good)).StatusCode);

        var bad = new HttpRequestMessage(HttpMethod.Get, "api/state");
        bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "nope");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(bad)).StatusCode);
    }
}
