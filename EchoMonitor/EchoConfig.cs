using System;
using System.Security.Cryptography;
using BepInEx.Configuration;

namespace EchoMonitor
{
    public sealed class EchoConfig
    {
        private readonly ConfigFile _configFile;

        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<int> Port { get; }
        public ConfigEntry<bool> AllowRemote { get; }
        public ConfigEntry<string> BindAddress { get; }
        public ConfigEntry<bool> RequireAuth { get; }
        public ConfigEntry<string> AuthToken { get; }
        public ConfigEntry<string> AllowedOrigins { get; }
        public ConfigEntry<bool> AllowRemoteSettings { get; }
        public ConfigEntry<bool> OpenBrowserOnStart { get; }
        public ConfigEntry<int> SnapshotIntervalMinutes { get; }
        public ConfigEntry<bool> AutoLaunchBot { get; }
        public ConfigEntry<string> BotExePath { get; }
        public ConfigEntry<string> DiscordMinLootAlertRarity { get; }
        public ConfigEntry<bool> DiscordLootAlertOnLoot { get; }
        public ConfigEntry<bool> DiscordLootAlertOnUnequip { get; }
        public ConfigEntry<bool> DiscordLootAlertOnMissionReward { get; }
        public ConfigEntry<bool> DiscordAlertOnBlueprintReady { get; }
        public ConfigEntry<bool> DiscordAlertOnStuckEcho { get; }
        public ConfigEntry<bool> DiscordAlertOnRaidSiege { get; }
        public ConfigEntry<bool> DiscordAlertOnOutpostStorageFull { get; }
        public ConfigEntry<bool> DiscordAlertOnOfflineCrash { get; }
        public ConfigEntry<bool> DiscordAlertOnCleanShutdown { get; }
        public ConfigEntry<int> DiscordOfflineAlertSeconds { get; }
        public ConfigEntry<int> DiscordDigestIntervalMinutes { get; }
        public ConfigEntry<bool> DiscordSiegeMentionsEnabled { get; }
        public ConfigEntry<string> DiscordSiegeMentionUserIds { get; }
        public ConfigEntry<bool> DiscordExitOnCleanShutdown { get; }

        public EchoConfig(ConfigFile config)
        {
            _configFile = config;

            Enabled = config.Bind(
                "General",
                "Enabled",
                true,
                "Enable or disable the EchoMonitor embedded web server and telemetry tracker.");

            Port = config.Bind(
                "Server",
                "Port",
                8778,
                "HTTP port for the EchoMonitor dashboard and API.");

            AllowRemote = config.Bind(
                "Server",
                "AllowRemote",
                false,
                "Allow connections from other machines. Off (default): the listener is always loopback (127.0.0.1), whatever BindAddress says. " +
                "On: binds BindAddress (127.0.0.1, 0.0.0.0 or empty mean all interfaces) and always requires the [Security] AuthToken. " +
                "For access over the internet, put a TLS reverse proxy in front and keep EchoMonitor on loopback.");

            BindAddress = config.Bind(
                "Server",
                "BindAddress",
                "127.0.0.1",
                "IP address or host to bind the HTTP listener to when AllowRemote is true (e.g. a LAN address, 0.0.0.0, or +). Ignored unless it is a loopback address while AllowRemote is false.");

            RequireAuth = config.Bind(
                "Security",
                "RequireAuth",
                false,
                "Require the AuthToken on every request. Always on for a non-loopback listener (AllowRemote = true); turn it on for a loopback listener too " +
                "when other users or programs on this machine, or a reverse proxy, can reach it. Browsers sign in on the dashboard page with the token " +
                "(a session cookie, never a token in the URL); the Discord bot sends it as a Bearer header (ECHOMONITOR_TOKEN).");

            AuthToken = config.Bind(
                "Security",
                "AuthToken",
                string.Empty,
                "Authentication token used when RequireAuth is true. Auto-generated on startup if empty.");

            AllowedOrigins = config.Bind(
                "Security",
                "AllowedOrigins",
                string.Empty,
                "Comma-separated public URLs you open the Web UI from through a reverse proxy, e.g. https://echo.example.com. " +
                "Browser POSTs (buttons and settings) are always accepted from the address EchoMonitor itself listens on; " +
                "add your proxy URL here when it uses a different host or port. Scheme, host and port must match (paths are ignored); " +
                "an entry without a scheme, e.g. echo.example.com, matches that host on any scheme. Empty (default) = same-origin only.");

            AllowRemoteSettings = config.Bind(
                "Security",
                "AllowRemoteSettings",
                false,
                "Let a remote or reverse-proxied dashboard view and change the Discord alert and AI Search (LLM) settings, which hold " +
                "Discord user IDs, the bot launch options and your LLM endpoint. Off (default): only the game PC itself can open them. " +
                "Takes effect only when requests need the AuthToken (RequireAuth = true, or AllowRemote = true); otherwise it is ignored.");

            OpenBrowserOnStart = config.Bind(
                "General",
                "OpenBrowserOnStart",
                false,
                "Automatically open the EchoMonitor dashboard in the default browser on game start.");

            SnapshotIntervalMinutes = config.Bind(
                "Tracking",
                "SnapshotIntervalMinutes",
                5,
                "Interval in minutes between periodic session history snapshots written to history.jsonl.");

            AutoLaunchBot = config.Bind(
                "DiscordBot",
                "AutoLaunchBot",
                false,
                "Automatically launch EchoMonitorBot.exe in the background when the game starts (if not already running).");

            BotExePath = config.Bind(
                "DiscordBot",
                "BotExePath",
                string.Empty,
                "Optional path to EchoMonitorBot.exe. When empty, looks for EchoMonitorBot.exe in the same directory as EchoMonitor.dll.");

            DiscordMinLootAlertRarity = config.Bind(
                "DiscordAlerts",
                "MinLootAlertRarity",
                "Exotic",
                "Minimum rarity for Discord item-detection alerts (Off, Standard, Enhanced, HighGrade, Exotic, Legendary).");

            DiscordLootAlertOnLoot = config.Bind(
                "DiscordAlerts",
                "LootAlertOnLoot",
                true,
                "Send Discord item-detection alerts when items are looted or deposited.");

            DiscordLootAlertOnUnequip = config.Bind(
                "DiscordAlerts",
                "LootAlertOnUnequip",
                false,
                "Send Discord item-detection alerts when items are unequipped or swapped from a ship.");

            DiscordLootAlertOnMissionReward = config.Bind(
                "DiscordAlerts",
                "LootAlertOnMissionReward",
                true,
                "Send Discord item-detection alerts when items are received as mission rewards.");

            DiscordAlertOnBlueprintReady = config.Bind(
                "DiscordAlerts",
                "AlertOnBlueprintReady",
                true,
                "Send Discord alerts when a ship blueprint reaches 100% and can be unlocked.");

            DiscordAlertOnStuckEcho = config.Bind(
                "DiscordAlerts",
                "AlertOnStuckEcho",
                true,
                "Send Discord alerts when ECHO is detected as stuck.");

            DiscordAlertOnRaidSiege = config.Bind(
                "DiscordAlerts",
                "AlertOnRaidSiege",
                true,
                "Send Discord alerts when an empire raid or siege is detected.");

            DiscordAlertOnOutpostStorageFull = config.Bind(
                "DiscordAlerts",
                "AlertOnOutpostStorageFull",
                true,
                "Send Discord alerts when outpost storage reaches 95% capacity.");

            DiscordAlertOnOfflineCrash = config.Bind(
                "DiscordAlerts",
                "AlertOnOfflineCrash",
                true,
                "Send Discord alerts when EchoMonitor goes offline unexpectedly (possible crash).");

            DiscordAlertOnCleanShutdown = config.Bind(
                "DiscordAlerts",
                "AlertOnCleanShutdown",
                true,
                "Send a Discord notice when Vanguard Galaxy closes cleanly.");

            DiscordOfflineAlertSeconds = config.Bind(
                "DiscordAlerts",
                "OfflineAlertSeconds",
                30,
                "Seconds EchoMonitor must be unreachable before posting an offline/crash alert (minimum 5).");

            DiscordDigestIntervalMinutes = config.Bind(
                "DiscordAlerts",
                "DigestIntervalMinutes",
                60,
                "Interval in minutes between periodic Discord session digest summaries (0 = disabled).");

            DiscordSiegeMentionsEnabled = config.Bind(
                "DiscordAlerts",
                "SiegeMentionsEnabled",
                true,
                "Mention configured Discord user IDs on Empire Raid/Siege alerts.");

            DiscordSiegeMentionUserIds = config.Bind(
                "DiscordAlerts",
                "SiegeMentionUserIds",
                string.Empty,
                "Optional comma-separated Discord user IDs to @mention on Empire Raid/Siege alerts. When empty, falls back to SIEGE_MENTION_USER_IDS in echomonitor_bot.json / .env.");

            DiscordExitOnCleanShutdown = config.Bind(
                "DiscordBot",
                "ExitOnCleanShutdown",
                true,
                "Whether EchoMonitorBot should exit automatically when Vanguard Galaxy closes cleanly.");

            if (string.IsNullOrWhiteSpace(AuthToken.Value))
            {
                AuthToken.Value = GenerateToken();
                config.Save();
            }
        }

        /// <summary>True when <paramref name="origin"/> is listed in [Security] AllowedOrigins.</summary>
        public bool IsAllowedOrigin(Uri origin)
        {
            if (origin == null) return false;
            string list = AllowedOrigins?.Value;
            if (string.IsNullOrWhiteSpace(list)) return false;
            foreach (string raw in list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string entry = raw.Trim();
                if (entry.Length == 0 || entry == "*") continue; // a wildcard would undo the protection; ignore it
                bool hasScheme = entry.IndexOf("://", StringComparison.Ordinal) > 0;
                if (!Uri.TryCreate(hasScheme ? entry : "http://" + entry, UriKind.Absolute, out Uri allowed)) continue;
                if (!string.Equals(allowed.Host, origin.Host, StringComparison.OrdinalIgnoreCase)) continue;
                if (!hasScheme)
                {
                    bool portGiven = entry.IndexOf(':') > 0;
                    if (!portGiven || allowed.Port == origin.Port) return true;
                    continue;
                }
                if (string.Equals(allowed.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase) && allowed.Port == origin.Port)
                    return true;
            }
            return false;
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
        }

        public string GetDiscordAlertsJson()
        {
            string rarity = EscapeJson((DiscordMinLootAlertRarity.Value ?? "Exotic").Trim());
            string loot = DiscordLootAlertOnLoot.Value ? "true" : "false";
            string unequip = DiscordLootAlertOnUnequip.Value ? "true" : "false";
            string mission = DiscordLootAlertOnMissionReward.Value ? "true" : "false";
            string bpReady = DiscordAlertOnBlueprintReady.Value ? "true" : "false";
            string stuckEcho = DiscordAlertOnStuckEcho.Value ? "true" : "false";
            string raidSiege = DiscordAlertOnRaidSiege.Value ? "true" : "false";
            string outpostFull = DiscordAlertOnOutpostStorageFull.Value ? "true" : "false";
            string offlineCrash = DiscordAlertOnOfflineCrash.Value ? "true" : "false";
            string cleanShutdown = DiscordAlertOnCleanShutdown.Value ? "true" : "false";
            int offlineSecs = Math.Max(5, DiscordOfflineAlertSeconds.Value);
            int digestMins = Math.Max(0, DiscordDigestIntervalMinutes.Value);
            string siegeMentionsEnabled = DiscordSiegeMentionsEnabled.Value ? "true" : "false";
            string siegeMentionIds = EscapeJson((DiscordSiegeMentionUserIds.Value ?? string.Empty).Trim());
            string autoLaunch = AutoLaunchBot.Value ? "true" : "false";
            string exitOnClean = DiscordExitOnCleanShutdown.Value ? "true" : "false";

            return "{"
                + $"\"minLootAlertRarity\":\"{rarity}\","
                + $"\"lootAlertOnLoot\":{loot},"
                + $"\"lootAlertOnUnequip\":{unequip},"
                + $"\"lootAlertOnMissionReward\":{mission},"
                + $"\"alertOnBlueprintReady\":{bpReady},"
                + $"\"alertOnStuckEcho\":{stuckEcho},"
                + $"\"alertOnRaidSiege\":{raidSiege},"
                + $"\"alertOnOutpostStorageFull\":{outpostFull},"
                + $"\"alertOnOfflineCrash\":{offlineCrash},"
                + $"\"alertOnCleanShutdown\":{cleanShutdown},"
                + $"\"offlineAlertSeconds\":{offlineSecs},"
                + $"\"digestIntervalMinutes\":{digestMins},"
                + $"\"siegeMentionsEnabled\":{siegeMentionsEnabled},"
                + $"\"siegeMentionUserIds\":\"{siegeMentionIds}\","
                + $"\"autoLaunchBot\":{autoLaunch},"
                + $"\"exitOnCleanShutdown\":{exitOnClean}"
                + "}";
        }

        public string UpdateDiscordAlertsJson(string rawJson)
        {
            try
            {
                var val = LightJson.JsonValue.Parse(rawJson);
                if (!val.IsJsonObject)
                {
                    return "{\"ok\":false,\"error\":\"Expected JSON object.\"}";
                }
                var obj = val.AsJsonObject;
                if (obj["minLootAlertRarity"].IsString)
                {
                    string r = (obj["minLootAlertRarity"].AsString ?? "Exotic").Trim();
                    if (!string.IsNullOrEmpty(r)) DiscordMinLootAlertRarity.Value = r;
                }
                if (obj["lootAlertOnLoot"].IsBoolean) DiscordLootAlertOnLoot.Value = obj["lootAlertOnLoot"].AsBoolean;
                if (obj["lootAlertOnUnequip"].IsBoolean) DiscordLootAlertOnUnequip.Value = obj["lootAlertOnUnequip"].AsBoolean;
                if (obj["lootAlertOnMissionReward"].IsBoolean) DiscordLootAlertOnMissionReward.Value = obj["lootAlertOnMissionReward"].AsBoolean;
                if (obj["alertOnBlueprintReady"].IsBoolean) DiscordAlertOnBlueprintReady.Value = obj["alertOnBlueprintReady"].AsBoolean;
                if (obj["alertOnStuckEcho"].IsBoolean) DiscordAlertOnStuckEcho.Value = obj["alertOnStuckEcho"].AsBoolean;
                if (obj["alertOnRaidSiege"].IsBoolean) DiscordAlertOnRaidSiege.Value = obj["alertOnRaidSiege"].AsBoolean;
                if (obj["alertOnOutpostStorageFull"].IsBoolean) DiscordAlertOnOutpostStorageFull.Value = obj["alertOnOutpostStorageFull"].AsBoolean;
                if (obj["alertOnOfflineCrash"].IsBoolean) DiscordAlertOnOfflineCrash.Value = obj["alertOnOfflineCrash"].AsBoolean;
                if (obj["alertOnCleanShutdown"].IsBoolean) DiscordAlertOnCleanShutdown.Value = obj["alertOnCleanShutdown"].AsBoolean;
                if (obj["offlineAlertSeconds"].IsNumber) DiscordOfflineAlertSeconds.Value = Math.Max(5, obj["offlineAlertSeconds"].AsInteger);
                if (obj["digestIntervalMinutes"].IsNumber) DiscordDigestIntervalMinutes.Value = Math.Max(0, obj["digestIntervalMinutes"].AsInteger);
                if (obj["siegeMentionsEnabled"].IsBoolean) DiscordSiegeMentionsEnabled.Value = obj["siegeMentionsEnabled"].AsBoolean;
                if (obj["siegeMentionUserIds"].IsString) DiscordSiegeMentionUserIds.Value = (obj["siegeMentionUserIds"].AsString ?? string.Empty).Trim();
                if (obj["autoLaunchBot"].IsBoolean) AutoLaunchBot.Value = obj["autoLaunchBot"].AsBoolean;
                if (obj["exitOnCleanShutdown"].IsBoolean) DiscordExitOnCleanShutdown.Value = obj["exitOnCleanShutdown"].AsBoolean;

                _configFile.Save();
                return "{\"ok\":true,\"config\":" + GetDiscordAlertsJson() + "}";
            }
            catch (Exception ex)
            {
                string msg = EscapeJson(ex.Message ?? "Invalid JSON");
                return $"{{\"ok\":false,\"error\":\"{msg}\"}}";
            }
        }

        /// <summary>Where the listener binds and whether it needs the token; see <see cref="HttpSecurity.ResolveBinding"/>.</summary>
        public HttpSecurity.Binding ResolveBinding()
            => HttpSecurity.ResolveBinding(BindAddress.Value, AllowRemote.Value, Port.Value, RequireAuth.Value);

        private static string GenerateToken()
        {
            var bytes = new byte[16];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
        }
    }
}
