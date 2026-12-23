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
/// Issue #44, H3: with auth on, the dashboard signs in once and then every fetch, the event stream and its
/// reconnects work from a same-origin session cookie; state-changing calls need the dashboard's request header;
/// tokens in URLs are not accepted.
/// </summary>
public sealed class SessionAuthTests
{
    private static StringContent Json(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage> Login(HttpClient client, string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "api/login") { Content = Json("{\"token\":\"" + token + "\"}") };
        req.Headers.Add(HttpSession.RequestHeader, "1");
        return await client.SendAsync(req);
    }

    private static async Task<string> FirstSseFrame(HttpClient client)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var res = await client.GetAsync("api/events", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        string line;
        while ((line = await reader.ReadLineAsync(cts.Token)) != null)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal)) return line.Substring(6);
        }
        return null;
    }

    [Fact]
    public async Task Unauthenticated_PageShowsSignIn_ApiIs401()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client();

        var page = await client.GetAsync("");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("api/login", await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/events")).StatusCode);
    }

    [Fact]
    public async Task Login_ThenTelemetry_EventStream_Reconnect_AndAControlAction()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        var cookies = new CookieContainer();
        using var client = server.Client(cookies);

        var login = await Login(client, server.Config.AuthToken.Value);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        string setCookie = string.Join(";", login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("HttpOnly", setCookie);
        Assert.Contains("SameSite=Strict", setCookie);
        Assert.DoesNotContain(server.Config.AuthToken.Value, setCookie);

        // Dashboard page and telemetry
        var page = await client.GetAsync("");
        Assert.DoesNotContain("api/login", await page.Content.ReadAsStringAsync());
        var state = await client.GetAsync("api/state");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.Contains("telemetry", await state.Content.ReadAsStringAsync());

        // Event stream, then a reconnect with the same session
        Assert.Contains("telemetry", await FirstSseFrame(client));
        Assert.Contains("telemetry", await FirstSseFrame(client));

        // A control action needs the dashboard's request header
        var bare = await client.PostAsync("api/recovery/warp-safe-station", Json("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, bare.StatusCode);
        Assert.Equal(0, server.ControlCalls);

        var req = new HttpRequestMessage(HttpMethod.Post, "api/recovery/warp-safe-station") { Content = Json("{}") };
        req.Headers.Add(HttpSession.RequestHeader, "1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req)).StatusCode);
        Assert.Equal(1, server.ControlCalls);
    }

    [Fact]
    public async Task WrongToken_DoesNotSignIn()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        var cookies = new CookieContainer();
        using var client = server.Client(cookies);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode);
        Assert.Equal(0, cookies.Count);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/state")).StatusCode);
    }

    [Fact]
    public async Task TokenInTheUrl_IsNotAccepted()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client();
        var res = await client.GetAsync("api/state?token=" + server.Config.AuthToken.Value);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task CrossSiteLogin_IsRejected()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client();
        var req = new HttpRequestMessage(HttpMethod.Post, "api/login") { Content = Json("{\"token\":\"" + server.Config.AuthToken.Value + "\"}") };
        req.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Logout_EndsTheSession()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client(new CookieContainer());
        await Login(client, server.Config.AuthToken.Value);

        var req = new HttpRequestMessage(HttpMethod.Post, "api/logout");
        req.Headers.Add(HttpSession.RequestHeader, "1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/state")).StatusCode);
    }

    [Fact]
    public async Task BearerClients_DoNotNeedTheRequestHeader()
    {
        using var server = new TestServer(c => c.RequireAuth.Value = true);
        using var client = server.Client();
        var req = new HttpRequestMessage(HttpMethod.Post, "api/recovery/warp-safe-station") { Content = Json("{}") };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", server.Config.AuthToken.Value);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public void SessionStore_ExpiresAndRevokes()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var store = new SessionStore(TimeSpan.FromMinutes(10), () => now);
        string id = store.Create();
        Assert.True(store.IsValid(id));
        Assert.False(store.IsValid(id + "x"));
        now = now.AddMinutes(11);
        Assert.False(store.IsValid(id));

        string second = store.Create();
        store.Revoke(second);
        Assert.False(store.IsValid(second));
    }

    [Theory]
    [InlineData("a=1; echomonitor_session=abc; b=2", "abc")]
    [InlineData("echomonitor_session=", null)]
    [InlineData("other=1", null)]
    [InlineData(null, null)]
    public void ReadCookie_FindsTheSession(string header, string expected)
        => Assert.Equal(expected, HttpSession.ReadCookie(header, HttpSession.SessionCookieName));
}
