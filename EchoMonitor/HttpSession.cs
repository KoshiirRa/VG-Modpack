using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace EchoMonitor
{
    /// <summary>
    /// Browser login for the dashboard: logging in with the AuthToken sets an HttpOnly, SameSite=Strict session
    /// cookie that fetch and EventSource send automatically, so the token never has to appear in a URL.
    /// </summary>
    public static class HttpSession
    {
        public const string SessionCookieName = "echomonitor_session";

        /// <summary>
        /// Header a cookie-authenticated browser request must carry to change anything. Pages on other sites cannot
        /// add a custom header without a CORS preflight, which EchoMonitor never approves.
        /// </summary>
        public const string RequestHeader = "X-EchoMonitor-Request";

        public static string ReadCookie(string cookieHeader, string name)
        {
            if (string.IsNullOrEmpty(cookieHeader) || string.IsNullOrEmpty(name)) return null;
            foreach (string part in cookieHeader.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(part.Substring(0, eq).Trim(), name, StringComparison.Ordinal)) continue;
                string value = part.Substring(eq + 1).Trim();
                return value.Length == 0 ? null : value;
            }
            return null;
        }

        public static string SessionCookie(string sessionId, bool secure, TimeSpan lifetime)
        {
            var sb = new StringBuilder();
            sb.Append(SessionCookieName).Append('=').Append(sessionId ?? string.Empty);
            sb.Append("; Path=/; HttpOnly; SameSite=Strict");
            sb.Append("; Max-Age=").Append((long)Math.Max(0, lifetime.TotalSeconds));
            if (secure) sb.Append("; Secure");
            return sb.ToString();
        }

        public static string ExpiredSessionCookie(bool secure) => SessionCookie(string.Empty, secure, TimeSpan.Zero);

        /// <summary>True for requests that may change state and so need the request header when authenticated by cookie.</summary>
        public static bool IsStateChanging(string method)
            => !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>In-memory browser sessions created by logging in with the AuthToken. Cleared when the game restarts.</summary>
    public sealed class SessionStore
    {
        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(7);
        private const int MaxSessions = 64;

        private readonly ConcurrentDictionary<string, DateTime> _sessions = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly TimeSpan _lifetime;
        private readonly Func<DateTime> _now;

        public SessionStore(TimeSpan? lifetime = null, Func<DateTime> now = null)
        {
            _lifetime = lifetime ?? DefaultLifetime;
            _now = now ?? (() => DateTime.UtcNow);
        }

        public TimeSpan Lifetime => _lifetime;

        public int Count => _sessions.Count;

        public string Create()
        {
            Prune();
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            string id = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            _sessions[id] = _now() + _lifetime;
            return id;
        }

        public bool IsValid(string id)
        {
            if (string.IsNullOrEmpty(id) || !_sessions.TryGetValue(id, out var expires)) return false;
            if (expires <= _now())
            {
                _sessions.TryRemove(id, out _);
                return false;
            }
            return true;
        }

        public void Revoke(string id)
        {
            if (!string.IsNullOrEmpty(id)) _sessions.TryRemove(id, out _);
        }

        public void Clear() => _sessions.Clear();

        private void Prune()
        {
            DateTime now = _now();
            foreach (var kv in _sessions)
            {
                if (kv.Value <= now) _sessions.TryRemove(kv.Key, out _);
            }
            if (_sessions.Count < MaxSessions) return;
            // Too many live sessions: drop the oldest so a flood of logins cannot grow memory without bound.
            string oldest = null;
            DateTime oldestExpiry = DateTime.MaxValue;
            foreach (var kv in _sessions)
            {
                if (kv.Value < oldestExpiry)
                {
                    oldest = kv.Key;
                    oldestExpiry = kv.Value;
                }
            }
            if (oldest != null) _sessions.TryRemove(oldest, out _);
        }
    }
}
