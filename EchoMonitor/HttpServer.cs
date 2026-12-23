using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EchoMonitor
{
    public sealed class HttpServer : IDisposable
    {
        private const string EmbeddedUiResourceName = "EchoMonitor.ui.index.html";

        private readonly EchoConfig _config;
        private readonly Func<string> _getStateJson;
        private readonly Func<string> _getHistoryJson;
        private readonly Func<string> _getMissionLogJson;
        private readonly Func<string> _getDepotsJson;
        private readonly Func<string> _resetSessionJson;
        private readonly Func<string> _warpSafeStationJson;
        private readonly Func<string> _resetEchoJson;
        private readonly Func<string> _toggleEchoJson;
        private readonly Func<string> _abandonMissionJson;
        private readonly Func<string> _warpDefendJson;
        private readonly Func<string> _dismissAlertsJson;
        private readonly Func<string, string> _relieveOutpostJson;

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptLoopTask;
        private byte[] _cachedUiBytes;
        private readonly SessionStore _sessions = new SessionStore();
        private readonly ConcurrentDictionary<Guid, SseChannel> _sseClients = new ConcurrentDictionary<Guid, SseChannel>();

        /// <summary>Total time <see cref="Stop"/> spends flushing the shutdown event to every client.</summary>
        internal static readonly TimeSpan ShutdownFlushBudget = TimeSpan.FromMilliseconds(300);
        private readonly ConcurrentDictionary<string, Func<string, string>> _extensionRoutes =
            new ConcurrentDictionary<string, Func<string, string>>(StringComparer.OrdinalIgnoreCase);

        public void RegisterRoute(string method, string path, Func<string, string> handler)
        {
            if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(path) || handler == null) return;
            _extensionRoutes[$"{method.Trim().ToUpperInvariant()}:{path.Trim()}"] = handler;
        }

        public void UnregisterRoute(string method, string path)
        {
            if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(path)) return;
            _extensionRoutes.TryRemove($"{method.Trim().ToUpperInvariant()}:{path.Trim()}", out _);
        }

        public HttpServer(
            EchoConfig config,
            Func<string> getStateJson,
            Func<string> getHistoryJson,
            Func<string> getMissionLogJson,
            Func<string> getDepotsJson,
            Func<string> resetSessionJson,
            Func<string> warpSafeStationJson,
            Func<string> resetEchoJson,
            Func<string> toggleEchoJson,
            Func<string> abandonMissionJson,
            Func<string> warpDefendJson,
            Func<string> dismissAlertsJson,
            Func<string, string> relieveOutpostJson)
        {
            _config = config;
            _getStateJson = getStateJson;
            _getHistoryJson = getHistoryJson;
            _getMissionLogJson = getMissionLogJson;
            _getDepotsJson = getDepotsJson;
            _resetSessionJson = resetSessionJson;
            _warpSafeStationJson = warpSafeStationJson;
            _resetEchoJson = resetEchoJson;
            _toggleEchoJson = toggleEchoJson;
            _abandonMissionJson = abandonMissionJson;
            _warpDefendJson = warpDefendJson;
            _dismissAlertsJson = dismissAlertsJson;
            _relieveOutpostJson = relieveOutpostJson;
        }

        public string Prefix { get; private set; }

        /// <summary>True when requests must carry the AuthToken (RequireAuth, or any non-loopback listener).</summary>
        public bool AuthRequired { get; private set; }

        public void Start()
        {
            LoadEmbeddedUi();
            var binding = _config.ResolveBinding();
            if (!string.IsNullOrEmpty(binding.Warning)) Plugin.Log?.LogWarning("[EchoMonitor] " + binding.Warning);
            Prefix = binding.Prefix;
            AuthRequired = binding.AuthRequired;
            if (_config.AllowRemoteSettings.Value && !AuthRequired)
                Plugin.Log?.LogWarning("[EchoMonitor] AllowRemoteSettings is ignored because requests do not need the AuthToken; set RequireAuth = true to use it.");
            _cts = new CancellationTokenSource();
            _listener = new HttpListener();
            _listener.Prefixes.Add(Prefix);
            _listener.Start();

            Plugin.Log?.LogInfo($"EchoMonitor HTTP server listening on {Prefix} (auth {(AuthRequired ? "required" : "off")})");
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            BroadcastShutdown();
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            _listener = null;
        }

        /// <summary>
        /// Queues an event for every connected client and returns at once: each client's own writer sends it, so a slow
        /// or stalled client can never hold up the caller (often Unity's main thread). A client too far behind is dropped.
        /// </summary>
        public void BroadcastEvent(string eventName, string jsonData)
        {
            if (_sseClients.IsEmpty || string.IsNullOrWhiteSpace(eventName)) return;

            string safeEvent = eventName.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
            string safeData = (jsonData ?? "{}").Replace("\r", string.Empty).Replace("\n", string.Empty);
            byte[] payload = Encoding.UTF8.GetBytes($"event: {safeEvent}\ndata: {safeData}\n\n");

            foreach (var kv in _sseClients)
            {
                if (!kv.Value.Enqueue(payload)) _sseClients.TryRemove(kv.Key, out _);
            }
        }

        /// <summary>Queues a shutdown event, gives all clients one shared, bounded window to receive it, then closes them.</summary>
        private void BroadcastShutdown()
        {
            if (_sseClients.IsEmpty) return;
            byte[] payload = Encoding.UTF8.GetBytes("event: shutdown\ndata: {\"reason\":\"clean_exit\"}\n\n");
            var clients = _sseClients.Values.ToList();
            foreach (var client in clients) client.Enqueue(payload);

            var until = DateTime.UtcNow + ShutdownFlushBudget;
            foreach (var client in clients)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                client.WaitDrained(left);
            }
            foreach (var client in clients) client.Close("server stopping");
            _sseClients.Clear();
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
        }

        private void LoadEmbeddedUi()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using var stream = asm.GetManifestResourceStream(EmbeddedUiResourceName);
                if (stream != null)
                {
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    _cachedUiBytes = ms.ToArray();
                    return;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Failed to load embedded UI resource: {ex.Message}");
            }

            _cachedUiBytes = Encoding.UTF8.GetBytes(
                "<!doctype html><html><body style='background:#0b101b;color:#e2e8f0;font-family:sans-serif;padding:2rem'>" +
                "<h1>EchoMonitor</h1><p>Embedded UI resource not found.</p></body></html>");
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx = null;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (HttpListenerException)
                {
                    if (ct.IsCancellationRequested) break;
                    continue;
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"HttpListener accept error: {ex.Message}");
                    continue;
                }

                if (ctx != null)
                {
                    _ = Task.Run(() => HandleRequestAsync(ctx, ct));
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
                if (string.IsNullOrEmpty(path)) path = "/";

                // CORS / proxy-friendly headers
                resp.Headers["X-Content-Type-Options"] = "nosniff";

                if (req.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }

                // With AllowRemoteSettings on, a remote request falls through to the token check below.
                if (HttpSecurity.IsLocalOnlyPath(path)
                    && !HttpSecurity.SettingsAccessAllowed(
                        HttpSecurity.IsLocalClient(req.RemoteEndPoint?.Address, req.Headers["X-Forwarded-For"], req.Headers["Forwarded"]),
                        _config.AllowRemoteSettings.Value, AuthRequired))
                {
                    WriteJson(resp, 403, "{\"ok\":false,\"error\":\"These settings can only be viewed or changed on the game PC.\"}");
                    return;
                }

                if (AuthRequired)
                {
                    bool isPage = req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase)
                        && (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase));
                    if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/login", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandleLoginAsync(req, resp).ConfigureAwait(false);
                        return;
                    }

                    var auth = Authenticate(req);
                    if (auth == AuthKind.None)
                    {
                        if (isPage) WriteHtml(resp, 200, LoginPageHtml);
                        else WriteJson(resp, 401, "{\"error\":\"Unauthorized\"}");
                        return;
                    }

                    // A browser session may change state only from EchoMonitor's own page script: other sites cannot add
                    // this header without a CORS preflight, which is never approved.
                    if (auth == AuthKind.Session && HttpSession.IsStateChanging(req.HttpMethod)
                        && !string.Equals(req.Headers[HttpSession.RequestHeader], "1", StringComparison.Ordinal))
                    {
                        WriteJson(resp, 403, "{\"error\":\"Missing request header; reload the dashboard.\"}");
                        return;
                    }

                    if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/logout", StringComparison.OrdinalIgnoreCase))
                    {
                        _sessions.Revoke(HttpSession.ReadCookie(req.Headers["Cookie"], HttpSession.SessionCookieName));
                        resp.Headers.Add("Set-Cookie", HttpSession.ExpiredSessionCookie(IsSecureRequest(req)));
                        WriteJson(resp, 200, "{\"ok\":true}");
                        return;
                    }
                }

                if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
                {
                    if (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
                    {
                        resp.StatusCode = 200;
                        resp.ContentType = "text/html; charset=utf-8";
                        resp.Headers["Cache-Control"] = "no-cache";
                        resp.ContentLength64 = _cachedUiBytes.Length;
                        await resp.OutputStream.WriteAsync(_cachedUiBytes, 0, _cachedUiBytes.Length, ct).ConfigureAwait(false);
                        resp.Close();
                        return;
                    }

                    if (path.Equals("/api/state", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = _getStateJson();
                        WriteJson(resp, 200, json);
                        return;
                    }
                    if (path.Equals("/api/alerts/config", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _config.GetDiscordAlertsJson());
                        return;
                    }

                    if (path.Equals("/api/history", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = _getHistoryJson();
                        WriteJson(resp, 200, json);
                        return;
                    }

                    if (path.Equals("/api/missions/log", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = _getMissionLogJson();
                        WriteJson(resp, 200, json);
                        return;
                    }

                    if (path.Equals("/api/depots", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = _getDepotsJson();
                        WriteJson(resp, 200, json);
                        return;
                    }

                    if (path.Equals("/api/events", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandleSseAsync(resp, ct).ConfigureAwait(false);
                        return;
                    }
                }
                else if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    // Browsers attach Origin to cross-site POSTs. Reject any POST whose Origin is not
                    // this server, so a page on another site cannot drive warp, abandon, or config routes.
                    // Requests without Origin (the Discord bot, curl, scripts) are unaffected. Reverse-proxy
                    // URLs listed in [Security] AllowedOrigins are accepted too.
                    if (!IsAllowedOriginPost(req))
                    {
                        WriteJson(resp, 403, CrossOriginRejectedJson(req.Headers["Origin"]));
                        return;
                    }

                    if (path.Equals("/api/session/reset", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _resetSessionJson());
                        return;
                    }
                    if (path.Equals("/api/recovery/warp-safe-station", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _warpSafeStationJson());
                        return;
                    }
                    if (path.Equals("/api/recovery/reset-echo", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _resetEchoJson());
                        return;
                    }
                    if (path.Equals("/api/recovery/toggle-echo", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _toggleEchoJson());
                        return;
                    }
                    if (path.Equals("/api/recovery/abandon-mission", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _abandonMissionJson());
                        return;
                    }
                    if (path.Equals("/api/recovery/warp-defend", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _warpDefendJson());
                        return;
                    }
                    if (path.Equals("/api/alerts/dismiss", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJson(resp, 200, _dismissAlertsJson());
                        return;
                    }
                    if (path.Equals("/api/alerts/config", StringComparison.OrdinalIgnoreCase))
                    {
                        string body = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                        WriteJson(resp, 200, _config.UpdateDiscordAlertsJson(body));
                        return;
                    }
                    if (path.Equals("/api/action/relieve-outpost", StringComparison.OrdinalIgnoreCase))
                    {
                        string stationGuid = req.QueryString["stationGuid"] ?? string.Empty;
                        if (string.IsNullOrEmpty(stationGuid) && req.HasEntityBody)
                        {
                            string body = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                            if (!JsonUtil.TryParse(body, out var parsed) || !(parsed is System.Collections.Generic.Dictionary<string, object> obj))
                                throw new HttpRequestRejectedException(400, "Expected a JSON object such as {\"stationGuid\":\"...\"}.");
                            if (obj.TryGetValue("stationGuid", out var val) && val is string guid) stationGuid = guid;
                        }
                        WriteJson(resp, 200, _relieveOutpostJson(stationGuid));
                        return;
                    }
                }

                string routeKey = $"{req.HttpMethod.ToUpperInvariant()}:{path}";
                if (_extensionRoutes.TryGetValue(routeKey, out var extHandler))
                {
                    string payload = string.Empty;
                    if (req.HasEntityBody)
                    {
                        payload = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                    }
                    else if (!string.IsNullOrEmpty(req.Url?.Query))
                    {
                        payload = req.Url.Query;
                    }
                    WriteJson(resp, 200, extHandler(payload) ?? "{}");
                    return;
                }

                WriteJson(resp, 404, "{\"error\":\"Not Found\"}");
            }
            catch (HttpRequestRejectedException rejected)
            {
                try
                {
                    WriteJson(resp, rejected.Status, "{\"ok\":false,\"error\":" + QuoteError(rejected.Message) + "}");
                }
                catch { }
            }
            catch (Exception ex)
            {
                // The details stay in the local log; the client only gets a reference to find them (issue #44, M11).
                string id = Guid.NewGuid().ToString("N").Substring(0, 8);
                Plugin.Log?.LogError($"[EchoMonitor] Request {req.HttpMethod} {req.Url?.AbsolutePath} failed (error {id}): {ex}");
                try
                {
                    WriteJson(resp, 500, "{\"ok\":false,\"error\":" + QuoteError(InternalErrorMessage(id)) + "}");
                }
                catch { }
            }
        }

        internal static string InternalErrorMessage(string id)
            => $"Internal error {id}. See the BepInEx log on the game PC.";

        /// <summary>
        /// Reads a request body within <see cref="HttpBody.MaxBytes"/> and <see cref="HttpBody.ReadTimeout"/>, and refuses
        /// JSON nested deeper than <see cref="HttpBody.MaxJsonDepth"/> before any parser (ours or an extension's) sees it.
        /// </summary>
        private static async Task<string> ReadJsonBodyAsync(HttpListenerRequest req)
        {
            if (!req.HasEntityBody) return string.Empty;
            string body = await HttpBody.ReadAsync(req.InputStream, req.ContentLength64, req.ContentEncoding, HttpBody.MaxBytes, HttpBody.ReadTimeout).ConfigureAwait(false);
            HttpBody.CheckJsonDepth(body);
            return body;
        }

        private async Task HandleSseAsync(HttpListenerResponse resp, CancellationToken ct)
        {
            resp.StatusCode = 200;
            resp.ContentType = "text/event-stream; charset=utf-8";
            resp.Headers["Cache-Control"] = "no-cache";
            resp.Headers["Connection"] = "keep-alive";
            resp.Headers["X-Accel-Buffering"] = "no";
            resp.SendChunked = true;

            var client = new SseChannel(resp.OutputStream);
            client.OnClose = () =>
            {
                // Ends a write the response stream cannot cancel.
                try { resp.Abort(); } catch { }
            };
            var clientId = Guid.NewGuid();
            _sseClients[clientId] = client;
            try
            {
                await client.RunAsync(
                    () => Encoding.UTF8.GetBytes($"data: {_getStateJson()}\n\n"),
                    TimeSpan.FromSeconds(2),
                    ct).ConfigureAwait(false);
                if (client.CloseReason != null && client.CloseReason != "server stopping" && client.CloseReason != "the client disconnected")
                    Plugin.Log?.LogInfo("[EchoMonitor] Dropped a live-update client: " + client.CloseReason + ".");
            }
            finally
            {
                _sseClients.TryRemove(clientId, out _);
                client.Close("the client disconnected");
                try { resp.Close(); } catch { }
            }
        }

        private enum AuthKind
        {
            None,
            Bearer,
            Session,
        }

        /// <summary>
        /// Bearer token (the Discord bot, scripts) or a session cookie from <c>/api/login</c> (the dashboard).
        /// Tokens in the URL are not accepted. Fails closed: with no configured token nothing is authorized.
        /// </summary>
        private AuthKind Authenticate(HttpListenerRequest req)
        {
            string expected = _config.AuthToken.Value;
            if (string.IsNullOrEmpty(expected)) return AuthKind.None;
            if (HttpSecurity.TokenMatches(expected, HttpSecurity.BearerToken(req.Headers["Authorization"])))
                return AuthKind.Bearer;
            if (_sessions.IsValid(HttpSession.ReadCookie(req.Headers["Cookie"], HttpSession.SessionCookieName)))
                return AuthKind.Session;
            return AuthKind.None;
        }

        private async Task HandleLoginAsync(HttpListenerRequest req, HttpListenerResponse resp)
        {
            if (!IsAllowedOriginPost(req))
            {
                WriteJson(resp, 403, CrossOriginRejectedJson(req.Headers["Origin"]));
                return;
            }

            string provided = null;
            if (req.HasEntityBody)
            {
                string body = await HttpBody.ReadAsync(req.InputStream, req.ContentLength64, req.ContentEncoding, 4096, HttpBody.ReadTimeout).ConfigureAwait(false);
                if (JsonUtil.TryParse(body, out var parsed) && parsed is System.Collections.Generic.Dictionary<string, object> obj
                    && obj.TryGetValue("token", out var value) && value is string s)
                {
                    provided = s.Trim();
                }
            }

            if (!HttpSecurity.TokenMatches(_config.AuthToken.Value, provided))
            {
                await Task.Delay(500).ConfigureAwait(false); // slow down guessing
                WriteJson(resp, 401, "{\"ok\":false,\"error\":\"Wrong token.\"}");
                return;
            }

            string id = _sessions.Create();
            resp.Headers.Add("Set-Cookie", HttpSession.SessionCookie(id, IsSecureRequest(req), _sessions.Lifetime));
            WriteJson(resp, 200, "{\"ok\":true}");
        }

        /// <summary>HTTPS directly or through a TLS proxy that says so; the session cookie is then marked Secure.</summary>
        private static bool IsSecureRequest(HttpListenerRequest req)
            => req.IsSecureConnection
            || string.Equals(req.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

        private static void WriteHtml(HttpListenerResponse resp, int statusCode, string html)
        {
            byte[] data = Encoding.UTF8.GetBytes(html);
            resp.StatusCode = statusCode;
            resp.ContentType = "text/html; charset=utf-8";
            resp.Headers["Cache-Control"] = "no-store";
            resp.ContentLength64 = data.Length;
            resp.OutputStream.Write(data, 0, data.Length);
            resp.Close();
        }

        private const string LoginPageHtml = @"<!doctype html>
<html lang=""en""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>EchoMonitor sign in</title>
<style>
body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:#0b101b;color:#e2e8f0;font-family:system-ui,sans-serif;padding:16px;box-sizing:border-box}
form{width:100%;max-width:360px;background:#121a2b;border:1px solid #24324d;border-radius:10px;padding:24px}
h1{font-size:20px;margin:0 0 8px}p{font-size:13px;color:#94a3b8;margin:0 0 16px;line-height:1.4}
input{width:100%;box-sizing:border-box;padding:10px;border-radius:6px;border:1px solid #334155;background:#0b101b;color:#e2e8f0;font-size:14px}
button{margin-top:12px;width:100%;padding:10px;border:0;border-radius:6px;background:#2563eb;color:#fff;font-size:14px;cursor:pointer}
#err{color:#f87171;font-size:13px;min-height:18px;margin-top:10px}
</style></head><body>
<form id=""f"" autocomplete=""off"">
<h1>EchoMonitor</h1>
<p>Enter the <code>AuthToken</code> from <code>[Security]</code> in <code>BepInEx/config/EchoMonitor.cfg</code>.</p>
<input id=""t"" type=""password"" aria-label=""Auth token"" placeholder=""Auth token"" required autofocus>
<button type=""submit"">Sign in</button>
<div id=""err"" role=""alert""></div>
</form>
<script>
document.getElementById('f').addEventListener('submit', async function (e) {
  e.preventDefault();
  var err = document.getElementById('err');
  err.textContent = '';
  try {
    var r = await fetch('./api/login', { method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-EchoMonitor-Request': '1' },
      body: JSON.stringify({ token: document.getElementById('t').value }) });
    if (r.ok) { location.replace('./'); return; }
    err.textContent = r.status === 401 ? 'Wrong token.' : 'Sign in failed (' + r.status + ').';
  } catch (x) { err.textContent = 'EchoMonitor is not reachable.'; }
});
</script>
</body></html>";

        private bool IsAllowedOriginPost(HttpListenerRequest req)
        {
            string origin = req.Headers["Origin"];
            if (string.IsNullOrEmpty(origin)) return true; // not a browser cross-site request

            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri originUri)) return false; // includes "null"
            Uri requestUri = req.Url;
            if (requestUri != null
                && string.Equals(originUri.Host, requestUri.Host, StringComparison.OrdinalIgnoreCase)
                && originUri.Port == requestUri.Port)
            {
                return true;
            }
            return _config.IsAllowedOrigin(originUri);
        }

        private static string CrossOriginRejectedJson(string origin)
        {
            string shown = string.IsNullOrEmpty(origin) ? "this page" : origin.Length > 200 ? origin.Substring(0, 200) : origin;
            var sb = new StringBuilder();
            sb.Append("{\"error\":");
            JsonUtil.AppendString(sb, "Cross-origin request rejected. If you open the Web UI through a reverse proxy, add "
                + shown + " to [Security] AllowedOrigins in BepInEx/config/EchoMonitor.cfg and restart the game.");
            sb.Append('}');
            return sb.ToString();
        }

        private static void WriteJson(HttpListenerResponse resp, int statusCode, string json)
        {
            byte[] data = Encoding.UTF8.GetBytes(json ?? "{}");
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.Headers["Cache-Control"] = "no-cache";
            resp.ContentLength64 = data.Length;
            resp.OutputStream.Write(data, 0, data.Length);
            resp.Close();
        }

        private static string QuoteError(string msg)
        {
            var sb = new StringBuilder();
            JsonUtil.AppendString(sb, msg ?? "Internal server error");
            return sb.ToString();
        }
    }
}
