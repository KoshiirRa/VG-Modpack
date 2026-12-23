using System;
using System.Net;
using System.Text;

namespace EchoMonitor
{
    /// <summary>
    /// Listener binding and authentication rules for the dashboard, kept free of HttpListener so they can be tested.
    /// Remote access stays opt-in: with AllowRemote off the listener is always loopback, and any non-loopback bind
    /// always requires the token.
    /// </summary>
    public static class HttpSecurity
    {
        public sealed class Binding
        {
            public string Host { get; set; }
            public string Prefix { get; set; }
            /// <summary>True when the listener accepts connections from other machines.</summary>
            public bool Remote { get; set; }
            /// <summary>True when every request except the login page must be authenticated.</summary>
            public bool AuthRequired { get; set; }
            /// <summary>Set when the configured values were overridden for safety; log it.</summary>
            public string Warning { get; set; }
        }

        public static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().Trim('[', ']');
            if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            return IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip);
        }

        public static Binding ResolveBinding(string bindAddress, bool allowRemote, int port, bool requireAuth)
        {
            string host = (bindAddress ?? string.Empty).Trim();
            string warning = null;

            if (!allowRemote)
            {
                if (!IsLoopbackHost(host))
                {
                    if (host.Length > 0 && host != "127.0.0.1")
                        warning = $"BindAddress '{host}' is not a loopback address and AllowRemote is false; listening on 127.0.0.1 only.";
                    host = "127.0.0.1";
                }
            }
            else if (host.Length == 0 || IsLoopbackHost(host) || host == "0.0.0.0" || host == "*")
            {
                host = "+";
            }

            bool remote = !IsLoopbackHost(host);
            bool authRequired = requireAuth || remote;
            if (remote && !requireAuth)
            {
                string note = "Remote access always requires the [Security] AuthToken; RequireAuth is enforced for this listener.";
                warning = warning == null ? note : warning + " " + note;
            }

            if (host.Contains(":") && !host.StartsWith("[", StringComparison.Ordinal)) host = "[" + host + "]";
            return new Binding
            {
                Host = host,
                Prefix = $"http://{host}:{port}/",
                Remote = remote,
                AuthRequired = authRequired,
                Warning = warning,
            };
        }

        /// <summary>Constant-time comparison that fails closed when no token is configured.</summary>
        public static bool TokenMatches(string expected, string provided)
        {
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided)) return false;
            byte[] a = Encoding.UTF8.GetBytes(expected);
            byte[] b = Encoding.UTF8.GetBytes(provided);
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                byte x = i < a.Length ? a[i] : (byte)0;
                byte y = i < b.Length ? b[i] : (byte)0;
                diff |= x ^ y;
            }
            return diff == 0;
        }

        public static string BearerToken(string authorizationHeader)
        {
            if (string.IsNullOrEmpty(authorizationHeader)) return null;
            if (!authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
            string token = authorizationHeader.Substring(7).Trim();
            return token.Length == 0 ? null : token;
        }
    
        /// <summary>
        /// Settings that carry host details (Discord mention IDs, bot launch options, the LLM endpoint and key) are only
        /// served to the game PC itself (issue #44, M11), unless the owner turns on AllowRemoteSettings; see
        /// <see cref="SettingsAccessAllowed"/>.
        /// </summary>
        public static readonly string[] LocalOnlyPaths =
        {
            "/api/alerts/config",
            "/api/enhanced/nl/config",
        };

        public static bool IsLocalOnlyPath(string path)
        {
            foreach (var p in LocalOnlyPaths)
                if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Whether a request may use a <see cref="LocalOnlyPaths"/> route. The game PC always may; a remote client only when
        /// the owner opted in with AllowRemoteSettings and the listener requires the token, so the remote client has signed in.
        /// </summary>
        public static bool SettingsAccessAllowed(bool localClient, bool allowRemoteSettings, bool authRequired)
            => localClient || (allowRemoteSettings && authRequired);

        /// <summary>
        /// True when the request comes straight from this machine: a loopback address and no proxy headers (a reverse
        /// proxy on the same PC connects from loopback but forwards someone else's request).
        /// </summary>
        public static bool IsLocalClient(System.Net.IPAddress remote, string forwardedFor, string forwarded)
            => remote != null && System.Net.IPAddress.IsLoopback(remote)
               && string.IsNullOrWhiteSpace(forwardedFor) && string.IsNullOrWhiteSpace(forwarded);
}
}
