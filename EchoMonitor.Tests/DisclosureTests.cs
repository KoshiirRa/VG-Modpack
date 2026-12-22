using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace EchoMonitor.Tests;

/// <summary>
/// Issue #44, M11: settings with host details were served to any client, and a failing request sent the exception
/// message to the client.
/// </summary>
public sealed class DisclosureTests
{
    [Fact]
    public async Task SettingsWithHostDetails_AreServedOnlyToTheGamePc()
    {
        using var server = new TestServer();
        using var http = server.Client();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/alerts/config")).StatusCode);

        var proxied = new HttpRequestMessage(HttpMethod.Get, "api/alerts/config");
        proxied.Headers.Add("X-Forwarded-For", "203.0.113.7");
        var resp = await http.SendAsync(proxied);
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.DoesNotContain("siegeMentionUserIds", await resp.Content.ReadAsStringAsync());

        var llm = new HttpRequestMessage(HttpMethod.Get, "api/enhanced/nl/config");
        llm.Headers.Add("Forwarded", "for=203.0.113.7");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(llm)).StatusCode);
    }

    [Fact]
    public void LocalClient_MeansLoopbackWithoutProxyHeaders()
    {
        Assert.True(HttpSecurity.IsLocalClient(IPAddress.Loopback, null, null));
        Assert.True(HttpSecurity.IsLocalClient(IPAddress.IPv6Loopback, "", " "));
        Assert.False(HttpSecurity.IsLocalClient(IPAddress.Parse("192.168.1.20"), null, null));
        Assert.False(HttpSecurity.IsLocalClient(IPAddress.Loopback, "203.0.113.7", null));
        Assert.False(HttpSecurity.IsLocalClient(null, null, null));
    }

    [Fact]
    public async Task AFailingRequest_ReturnsAGenericError_WithoutTheExceptionText()
    {
        using var server = new TestServer();
        server.Server.RegisterRoute("GET", "/api/test/boom", _ => throw new InvalidOperationException(@"C:\Users\someone\secret.json is locked"));
        using var http = server.Client();

        var resp = await http.GetAsync("api/test/boom");
        string body = await resp.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.DoesNotContain("secret", body);
        Assert.DoesNotContain("Users", body);
        Assert.Contains("BepInEx log", body);
    }
}
