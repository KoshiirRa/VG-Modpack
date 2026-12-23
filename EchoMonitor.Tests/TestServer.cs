using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using BepInEx.Configuration;

namespace EchoMonitor.Tests;

/// <summary>A real EchoMonitor <see cref="HttpServer"/> on a free loopback port, with stub game callbacks.</summary>
internal sealed class TestServer : IDisposable
{
    private readonly string _cfgPath = Path.Combine(Path.GetTempPath(), "echomonitor-test-" + Guid.NewGuid().ToString("N") + ".cfg");

    public EchoConfig Config { get; }
    public HttpServer Server { get; }
    public int Port { get; }
    public Uri BaseUri => new Uri($"http://127.0.0.1:{Port}/");
    public int ControlCalls;

    public TestServer(Action<EchoConfig> configure = null)
    {
        Config = new EchoConfig(new ConfigFile(_cfgPath, false));
        Port = FreePort();
        Config.Port.Value = Port;
        configure?.Invoke(Config);
        Server = new HttpServer(
            Config,
            () => "{\"telemetry\":1}",
            () => "[]",
            () => "[]",
            () => "[]",
            () => "{\"ok\":true}",
            () => { ControlCalls++; return "{\"ok\":true}"; },
            () => "{\"ok\":true}",
            () => "{\"ok\":true}",
            () => "{\"ok\":true}",
            () => "{\"ok\":true}",
            () => "{\"ok\":true}",
            _ => "{\"ok\":true}");
        Server.Start();
    }

    public HttpClient Client(CookieContainer cookies = null)
    {
        var handler = new HttpClientHandler { CookieContainer = cookies ?? new CookieContainer(), UseCookies = true, AllowAutoRedirect = false };
        return new HttpClient(handler) { BaseAddress = BaseUri, Timeout = TimeSpan.FromSeconds(10) };
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        try { Server.Dispose(); } catch { }
        try { File.Delete(_cfgPath); } catch { }
    }
}
