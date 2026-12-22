using System.Text.Json;

namespace EchoMonitorBot;

public sealed class BotConfig
{
    public string DiscordBotToken { get; init; } = string.Empty;
    public string DiscordChannelId { get; init; } = string.Empty;
    public HashSet<string> AllowedUserIds { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<string> SiegeMentionUserIds { get; init; } = Array.Empty<string>();
    public string EchoMonitorUrl { get; init; } = "http://127.0.0.1:8778";
    public string EchoMonitorToken { get; init; } = string.Empty;
    public int OfflineAlertSeconds { get; init; } = 30;
    public int DigestIntervalMinutes { get; init; } = 60;
    public string MinLootAlertRarity { get; init; } = "Exotic";
    public bool LootAlertOnLoot { get; init; } = true;
    public bool LootAlertOnUnequip { get; init; } = false;
    public bool LootAlertOnMissionReward { get; init; } = true;
    public bool ExitOnCleanShutdown { get; init; } = true;

    private static readonly Dictionary<string, int> RarityOrder = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Standard"] = 1,
        ["Enhanced"] = 2,
        ["HighGrade"] = 3,
        ["Exotic"] = 4,
        ["Legendary"] = 5
    };

    public bool IsAllowed(string? userId)
    {
        return !string.IsNullOrEmpty(userId) && AllowedUserIds.Contains(userId);
    }

    public string? FormatSiegeMentions()
    {
        if (SiegeMentionUserIds.Count == 0)
            return null;
        return string.Join(' ', SiegeMentionUserIds.Select(id => $"<@{id}>"));
    }

    public bool RarityMeetsThreshold(string? rarity, string? minRarityOverride = null)
    {
        string minRarity = string.IsNullOrWhiteSpace(minRarityOverride) ? MinLootAlertRarity : minRarityOverride;
        if (string.Equals(minRarity, "Off", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.IsNullOrEmpty(rarity))
            return false;
        int minRank = RarityOrder.TryGetValue(minRarity, out int m) ? m : 4;
        int rank = RarityOrder.TryGetValue(rarity, out int r) ? r : 0;
        return rank >= minRank;
    }

    public bool TriggerSourceAllowed(string? triggerSource)
    {
        if (string.Equals(triggerSource, "unequip", StringComparison.OrdinalIgnoreCase))
            return LootAlertOnUnequip;
        if (string.Equals(triggerSource, "mission_reward", StringComparison.OrdinalIgnoreCase))
            return LootAlertOnMissionReward;
        return LootAlertOnLoot;
    }

    public static BotConfig Load()
        => LoadFrom(ConfigDirectories(AppContext.BaseDirectory, Directory.GetCurrentDirectory(),
            OperatingSystem.IsWindows() ? null : XdgConfigDirectory(Environment.GetEnvironmentVariable)), Environment.GetEnvironmentVariable);

    /// <summary>
    /// Where settings files are looked for, lowest priority first: the XDG config folder (Linux/macOS), then next to
    /// the binary, then the working directory. Each folder may hold <c>echomonitor_bot.json</c> and <c>.env</c>.
    /// </summary>
    public static IReadOnlyList<string> ConfigDirectories(string exeDir, string cwd, string? xdgDir)
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string norm = dir.TrimEnd('\\', '/');
            if (!dirs.Any(d => string.Equals(d.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase))) dirs.Add(dir);
        }
        Add(xdgDir);
        Add(exeDir);
        Add(cwd);
        return dirs;
    }

    /// <summary><c>$XDG_CONFIG_HOME/echomonitor-bot</c>, or <c>~/.config/echomonitor-bot</c> when it is unset.</summary>
    public static string? XdgConfigDirectory(Func<string, string?> getEnv)
    {
        string? root = getEnv("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(root))
        {
            string? home = getEnv("HOME");
            if (string.IsNullOrWhiteSpace(home)) return null;
            root = Path.Combine(home, ".config");
        }
        return Path.Combine(root, "echomonitor-bot");
    }

    /// <summary>Loads settings from <paramref name="directories"/> (later ones win), then the environment on top.</summary>
    public static BotConfig LoadFrom(IEnumerable<string> directories, Func<string, string?> getEnv)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1. Each folder in order: echomonitor_bot.json, then .env (later folders override earlier ones)
        foreach (string dir in directories)
        {
            LoadJsonFile(Path.Combine(dir, "echomonitor_bot.json"), values);
            LoadDotEnv(Path.Combine(dir, ".env"), values);
        }

        // 2. Environment variables override file values
        string[] keys =
        {
            "DISCORD_BOT_TOKEN",
            "DISCORD_CHANNEL_ID",
            "DISCORD_ALLOWED_USER_IDS",
            "SIEGE_MENTION_USER_IDS",
            "ECHOMONITOR_URL",
            "ECHOMONITOR_TOKEN",
            "OFFLINE_ALERT_SECONDS",
            "DIGEST_INTERVAL_MINUTES",
            "MIN_LOOT_ALERT_RARITY",
            "EXIT_ON_CLEAN_SHUTDOWN"
        };

        foreach (string key in keys)
        {
            string? envVal = getEnv(key);
            if (!string.IsNullOrWhiteSpace(envVal))
                values[key] = envVal.Trim();
        }

        string Get(string key, string fallback = "") =>
            values.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : fallback;

        string token = Get("DISCORD_BOT_TOKEN");
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("DISCORD_BOT_TOKEN is required (set in echomonitor_bot.json, .env, or environment).");

        string channelId = Get("DISCORD_CHANNEL_ID");
        if (string.IsNullOrEmpty(channelId))
            throw new InvalidOperationException("DISCORD_CHANNEL_ID is required (set in echomonitor_bot.json, .env, or environment).");

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string part in Get("DISCORD_ALLOWED_USER_IDS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrEmpty(part))
                allowed.Add(part);
        }

        var siegeMentions = new List<string>();
        var siegeMentionsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawPart in Get("SIEGE_MENTION_USER_IDS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string part = rawPart.Trim();
            if (part.StartsWith("<@", StringComparison.Ordinal) && part.EndsWith(">", StringComparison.Ordinal))
                part = part[2..^1].TrimStart('!');
            if (!string.IsNullOrEmpty(part) && siegeMentionsSeen.Add(part))
                siegeMentions.Add(part);
        }

        int offlineSecs = int.TryParse(Get("OFFLINE_ALERT_SECONDS", "30"), out int o) ? Math.Max(5, o) : 30;
        int digestMins = int.TryParse(Get("DIGEST_INTERVAL_MINUTES", "60"), out int d) ? Math.Max(0, d) : 60;
        bool defaultExitOnCleanShutdown = OperatingSystem.IsWindows();
        string exitRaw = Get("EXIT_ON_CLEAN_SHUTDOWN", defaultExitOnCleanShutdown ? "true" : "false");
        bool exitOnCleanShutdown = string.Equals(exitRaw, "true", StringComparison.OrdinalIgnoreCase);

        return new BotConfig
        {
            DiscordBotToken = token,
            DiscordChannelId = channelId,
            AllowedUserIds = allowed,
            SiegeMentionUserIds = siegeMentions,
            EchoMonitorUrl = Get("ECHOMONITOR_URL", "http://127.0.0.1:8778").TrimEnd('/'),
            EchoMonitorToken = Get("ECHOMONITOR_TOKEN"),
            OfflineAlertSeconds = offlineSecs,
            DigestIntervalMinutes = digestMins,
            MinLootAlertRarity = Get("MIN_LOOT_ALERT_RARITY", "Exotic"),
            LootAlertOnLoot = string.Equals(Get("LOOT_ALERT_ON_LOOT", "true"), "true", StringComparison.OrdinalIgnoreCase),
            LootAlertOnUnequip = string.Equals(Get("LOOT_ALERT_ON_UNEQUIP", "false"), "true", StringComparison.OrdinalIgnoreCase),
            LootAlertOnMissionReward = string.Equals(Get("LOOT_ALERT_ON_MISSION_REWARD", "true"), "true", StringComparison.OrdinalIgnoreCase),
            ExitOnCleanShutdown = exitOnCleanShutdown
        };
    }

    private static void LoadJsonFile(string path, Dictionary<string, string> target)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string val = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => string.Empty
                };
                if (!string.IsNullOrWhiteSpace(val))
                    target[prop.Name] = val.Trim();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Config] Warning: failed to parse {path}: {ex.Message}");
        }
    }

    private static void LoadDotEnv(string path, Dictionary<string, string> target)
    {
        if (!File.Exists(path)) return;
        try
        {
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim();
                if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
                    val = val[1..^1];
                if (!string.IsNullOrEmpty(val))
                    target[key] = val;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Config] Warning: failed to parse {path}: {ex.Message}");
        }
    }
}
