using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EchoMonitorBot;

public static class Program
{
    private static readonly HashSet<string> StuckAlertTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "DestroyedOrHostileStation",
        "EmergencyWarpLoop"
    };

    private static readonly HashSet<string> RaidAlertTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "EmpireRaidOrSiege"
    };

    private static readonly Dictionary<string, int> RarityColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Standard"] = 0x94A3B8,
        ["Enhanced"] = 0x22C55E,
        ["HighGrade"] = 0x3B82F6,
        ["Exotic"] = 0xA855F7,
        ["Legendary"] = 0xF59E0B
    };

    private static BotConfig _config = null!;
    private static EchoMonitorClient _api = null!;
    private static DiscordGateway _discord = null!;

    private static readonly object StateLock = new();
    private static JsonElement? _latestState;

    private static bool _hasBeenOnline;
    private static bool _isOnline;
    private static bool _cleanShutdownReceived;
    private static DateTimeOffset? _offlineSince;
    private static bool _offlineAlertSent;

    private static readonly HashSet<(string Id, string TriggeredAt)> SeenAlerts = new();
    private static bool _seededLoot;
    private static string _lastSaveId = string.Empty;
    private static readonly Dictionary<(string Name, string Rarity, int ItemLevel, string StatsSig), int> SeenModuleCounts = new();
    private static readonly HashSet<string> SeenReadyBps = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<int> Main(string[] args)
    {
        try
        {
            _config = BotConfig.Load();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Fatal] {ex.Message}");
            return 1;
        }

        int parentPid = ParseParentPid(args);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // Hard-exit watchdog: once cancellation is requested from ANY source
        // (SSE shutdown, Ctrl+C, or parent-PID exit), give tasks at most 3s to
        // wind down, then force-exit so a hung WebSocket/HTTP call can never
        // leave EchoMonitorBot orphaned.
        using var cancelExitReg = cts.Token.Register(() =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                Environment.Exit(0);
            });
        });

        if (parentPid > 0)
        {
            _ = WatchParentProcessAsync(parentPid, cts);
        }

        using var api = new EchoMonitorClient(_config);
        using var discord = new DiscordGateway(_config);
        _api = api;
        _discord = discord;
        _discord.OnInteraction += HandleInteractionAsync;

        Console.WriteLine($"[EchoMonitorBot] Starting (EchoMonitor={_config.EchoMonitorUrl}, Channel={_config.DiscordChannelId}{(parentPid > 0 ? $", ParentPid={parentPid}" : string.Empty)})");

        var tasks = new List<Task>
        {
            _discord.RunAsync(cts.Token),
            RunSseLoopAsync(cts),
            RunDigestLoopAsync(cts.Token)
        };

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static int ParseParentPid(string[] args)
    {
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--parent-pid", StringComparison.OrdinalIgnoreCase) &&
                    i + 1 < args.Length &&
                    int.TryParse(args[i + 1], out int parsed) &&
                    parsed > 0)
                {
                    return parsed;
                }
            }
        }

        string? envPid = Environment.GetEnvironmentVariable("ECHOMONITOR_PARENT_PID");
        if (!string.IsNullOrWhiteSpace(envPid) && int.TryParse(envPid, out int fromEnv) && fromEnv > 0)
        {
            return fromEnv;
        }

        return 0;
    }

    private static async Task WatchParentProcessAsync(int parentPid, CancellationTokenSource cts)
    {
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            await parent.WaitForExitAsync();
        }
        catch (ArgumentException)
        {
            // Parent process already exited.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[EchoMonitorBot] Parent watchdog warning: {ex.Message}");
            return;
        }

        Console.WriteLine($"[EchoMonitorBot] Parent process {parentPid} exited; shutting down.");
        if (!cts.IsCancellationRequested)
        {
            try { await Task.Delay(1500, cts.Token); } catch (OperationCanceledException) { }
            try { cts.Cancel(); } catch { }
        }

        // Unconditional force-exit fallback even if cts was already cancelled earlier.
        await Task.Delay(3000);
        Environment.Exit(0);
    }

    private static async Task RunSseLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        double backoff = 2.0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (cleanShutdown, reason) = await _api.StreamEventsAsync(
                    onConnected: async () =>
                    {
                        backoff = 2.0;
                        bool wasOfflineAlerted = _offlineAlertSent;
                        bool wasCleanShutdown = _cleanShutdownReceived;
                        _hasBeenOnline = true;
                        _isOnline = true;
                        _cleanShutdownReceived = false;
                        _offlineSince = null;
                        _offlineAlertSent = false;

                        if (wasOfflineAlerted || wasCleanShutdown)
                        {
                            var embed = MakeEmbed(
                                "EchoMonitor Back Online",
                                $"Reconnected to `{_config.EchoMonitorUrl}`.",
                                0x22C55E);
                            await _discord.PostChannelMessageAsync(embed, ct: ct);
                        }
                    },
                    onState: async doc =>
                    {
                        using (doc)
                        {
                            var root = doc.RootElement.Clone();
                            lock (StateLock) { _latestState = root; }
                            await ProcessStateAsync(root, ct);
                        }
                    },
                    onCleanShutdown: async shutdownReason =>
                    {
                        _isOnline = false;
                        _cleanShutdownReceived = true;
                        _offlineSince = null;
                        _offlineAlertSent = false;
                        Console.WriteLine($"[SSE] Clean shutdown received: {shutdownReason}");

                        bool exitOnClean = GetLiveBool("exitOnCleanShutdown", _config.ExitOnCleanShutdown);
                        if (GetLiveBool("alertOnCleanShutdown", true))
                        {
                            string desc = exitOnClean
                                ? $"EchoMonitor reported a clean game exit (`{shutdownReason}`). EchoMonitorBot is shutting down."
                                : $"EchoMonitor reported a clean game exit (`{shutdownReason}`).";
                            var embed = MakeEmbed(
                                "Vanguard Galaxy Closed Cleanly",
                                desc,
                                0x64748B);
                            await _discord.PostChannelMessageAsync(embed, ct: ct);
                        }

                        if (exitOnClean)
                        {
                            Console.WriteLine("[EchoMonitorBot] Clean game shutdown received; exiting gracefully.");
                            cts.Cancel();
                        }
                    },
                    ct: ct,
                    onCustomEvent: async (eventName, doc) =>
                    {
                        using (doc)
                        {
                            await HandleCustomEventAsync(eventName, doc.RootElement, ct);
                        }
                    });

                if (cleanShutdown && GetLiveBool("exitOnCleanShutdown", _config.ExitOnCleanShutdown))
                    break;

                if (!cleanShutdown)
                    await HandleUnexpectedDisconnectAsync(reason, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                await HandleUnexpectedDisconnectAsync(ex.Message, ct);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(backoff), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            backoff = Math.Min(30.0, backoff * 1.5);
        }
    }

    private static async Task HandleUnexpectedDisconnectAsync(string reason, CancellationToken ct)
    {
        _isOnline = false;
        if (_cleanShutdownReceived)
            return; // Game exited cleanly; do not fire a crash alert while closed.

        var now = DateTimeOffset.UtcNow;
        _offlineSince ??= now;

        int offlineSecs = Math.Max(5, GetLiveInt("offlineAlertSeconds", _config.OfflineAlertSeconds));
        if (_hasBeenOnline && !_offlineAlertSent && (now - _offlineSince.Value).TotalSeconds >= offlineSecs)
        {
            _offlineAlertSent = true;
            if (GetLiveBool("alertOnOfflineCrash", true))
            {
                var embed = MakeEmbed(
                    "Vanguard Galaxy / EchoMonitor Offline (Possible Crash)",
                    $"EchoMonitor has been unreachable for **{offlineSecs}s+**\nURL: `{_config.EchoMonitorUrl}`\nLast error: `{Truncate(reason, 200)}`",
                    0xEF4444);
                await _discord.PostChannelMessageAsync(embed, ct: ct);
            }
        }
    }

    private static async Task ProcessStateAsync(JsonElement state, CancellationToken ct)
    {
        if (!GetBool(state, "inGame"))
            return;

        await CheckAlertsAsync(state, ct);
        await CheckLootAndBpsAsync(state, ct);
    }

    private static async Task HandleCustomEventAsync(string eventName, JsonElement root, CancellationToken ct)
    {
        if (!string.Equals(eventName, "enhanced_alert", StringComparison.OrdinalIgnoreCase))
            return;

        string kind = GetStr(root, "kind");
        string stationName = GetStr(root, "stationName");
        string stationSuffix = string.IsNullOrEmpty(stationName) ? string.Empty : $" at {stationName}";

        if (string.Equals(kind, "autobuy", StringComparison.OrdinalIgnoreCase))
        {
            int count = GetInt(root, "count");
            long totalCost = GetLong(root, "totalCost");
            var lines = new List<string>
            {
                $"Spent **${FmtNum(totalCost)}** on **{count} {(count == 1 ? "item" : "items")}**{stationSuffix}:"
            };

            if (TryGetArr(root, "items", out var items))
            {
                int totalEntries = items.GetArrayLength();
                int shown = 0;
                foreach (var it in items.EnumerateArray())
                {
                    if (shown++ >= 10) break;
                    string name = GetStr(it, "displayName", "Unknown Item");
                    string rarity = GetStr(it, "rarity");
                    int ilvl = GetInt(it, "itemLevel");
                    string rule = GetStr(it, "ruleName");
                    long cost = GetLong(it, "cost");
                    string ilvlTag = ilvl > 0 ? $" (iLvl {ilvl})" : string.Empty;
                    string rarityTag = !string.IsNullOrEmpty(rarity) && !string.Equals(rarity, "None", StringComparison.OrdinalIgnoreCase)
                        ? $"[{rarity}] "
                        : string.Empty;
                    string ruleTag = !string.IsNullOrEmpty(rule) ? $" *({rule})*" : string.Empty;
                    lines.Add($"- **{rarityTag}{name}**{ilvlTag} — ${FmtNum(cost)}{ruleTag}");
                }
                if (totalEntries > 10)
                    lines.Add($"*...and {totalEntries - 10} more*");
            }

            var embed = MakeEmbed(
                $"Auto-Buy — {count} {(count == 1 ? "Item" : "Items")} Purchased",
                Truncate(string.Join("\n", lines), 4000),
                0x06B6D4);
            await _discord.PostChannelMessageAsync(embed, ct: ct);
        }
        else if (string.Equals(kind, "autosell", StringComparison.OrdinalIgnoreCase))
        {
            int count = GetInt(root, "count");
            long totalCredits = GetLong(root, "totalCredits");
            var lines = new List<string>
            {
                $"Earned **+${FmtNum(totalCredits)}** from **{count} {(count == 1 ? "item" : "items")}**{stationSuffix}:"
            };

            if (TryGetArr(root, "items", out var items))
            {
                int totalEntries = items.GetArrayLength();
                int shown = 0;
                foreach (var it in items.EnumerateArray())
                {
                    if (shown++ >= 10) break;
                    string name = GetStr(it, "displayName", "Unknown Item");
                    string rarity = GetStr(it, "rarity");
                    int ilvl = GetInt(it, "itemLevel");
                    int qty = Math.Max(1, GetInt(it, "count"));
                    string rule = GetStr(it, "ruleName");
                    long credits = GetLong(it, "credits");
                    string qtyTag = qty > 1 ? $"{qty}x " : string.Empty;
                    string ilvlTag = ilvl > 0 ? $" (iLvl {ilvl})" : string.Empty;
                    string rarityTag = !string.IsNullOrEmpty(rarity) && !string.Equals(rarity, "None", StringComparison.OrdinalIgnoreCase)
                        ? $"[{rarity}] "
                        : string.Empty;
                    string ruleTag = !string.IsNullOrEmpty(rule) ? $" *({rule})*" : string.Empty;
                    lines.Add($"- **{qtyTag}{rarityTag}{name}**{ilvlTag} — +${FmtNum(credits)}{ruleTag}");
                }
                if (totalEntries > 10)
                    lines.Add($"*...and {totalEntries - 10} more*");
            }

            var embed = MakeEmbed(
                $"Auto-Sell — {count} {(count == 1 ? "Item" : "Items")} Sold",
                Truncate(string.Join("\n", lines), 4000),
                0x10B981);
            await _discord.PostChannelMessageAsync(embed, ct: ct);
        }
        else if (string.Equals(kind, "shoppingtour", StringComparison.OrdinalIgnoreCase))
        {
            string status = GetStr(root, "status", "Finished");
            string message = GetStr(root, "message");
            long spent = GetLong(root, "spent");
            long cap = GetLong(root, "creditCap");
            var lines = new List<string>
            {
                $"**{status}** — spent **${FmtNum(spent)}** of a ${FmtNum(cap)} cap. {message}"
            };
            if (TryGetArr(root, "results", out var results))
            {
                int shown = 0;
                foreach (var r in results.EnumerateArray())
                {
                    if (shown++ >= 15) break;
                    string note = GetStr(r, "note");
                    lines.Add($"- **{GetStr(r, "stationName")}**: {GetInt(r, "bought")}/{GetInt(r, "planned")} {GetStr(r, "displayName")} — ${FmtNum(GetLong(r, "spent"))}{(string.IsNullOrEmpty(note) ? "" : $" *({note})*")}");
                }
            }
            bool completed = string.Equals(status, "Completed", StringComparison.OrdinalIgnoreCase);
            var embed = MakeEmbed(
                $"Shopping Tour {status}",
                Truncate(string.Join("\n", lines), 4000),
                completed ? 0x22C55E : 0xF59E0B);
            await _discord.PostChannelMessageAsync(embed, ct: ct);
        }
        else if (string.Equals(kind, "craftorder", StringComparison.OrdinalIgnoreCase))
        {
            JsonElement? queue = TryGetObj(root, "queue", out var q) ? q : null;
            await _discord.PostChannelMessageAsync(BuildCraftOrderEmbed(root, queue), CraftOrderButtons(root, queue), ct: ct);
        }
        else if (string.Equals(kind, "craftqueue", StringComparison.OrdinalIgnoreCase))
        {
            await _discord.PostChannelMessageAsync(BuildCraftQueueEmbed(root), CraftOrderButtons(null, root), ct: ct);
        }
        else if (string.Equals(kind, "globaldepot", StringComparison.OrdinalIgnoreCase))
        {
            string ruleName = GetStr(root, "ruleName", "Global Depot");
            int routeCount = GetInt(root, "routeCount");
            int totalItems = GetInt(root, "totalItems");
            long totalFee = GetLong(root, "totalFee");
            string destLabel = string.IsNullOrEmpty(stationName) ? "Destination" : stationName;

            var lines = new List<string>
            {
                $"Dispatched **{routeCount} {(routeCount == 1 ? "route" : "routes")}** ({FmtNum(totalItems)} items, **${FmtNum(totalFee)}** fees) → **{destLabel}** (*{ruleName}*):"
            };

            if (TryGetArr(root, "routes", out var routes))
            {
                int totalEntries = routes.GetArrayLength();
                int shown = 0;
                foreach (var r in routes.EnumerateArray())
                {
                    if (shown++ >= 10) break;
                    string src = GetStr(r, "sourceStation", "Unknown Station");
                    int jumps = GetInt(r, "jumps");
                    long fee = GetLong(r, "fee");
                    string summary = GetStr(r, "itemsSummary");
                    lines.Add($"- **{src}** ({jumps}j): {summary} — ${FmtNum(fee)}");
                }
                if (totalEntries > 10)
                    lines.Add($"*...and {totalEntries - 10} more*");
            }

            var embed = MakeEmbed(
                $"Global Depots — {routeCount} {(routeCount == 1 ? "Route" : "Routes")} Dispatched",
                Truncate(string.Join("\n", lines), 4000),
                0x3B82F6);
            await _discord.PostChannelMessageAsync(embed, ct: ct);
        }
    }

    private static async Task CheckAlertsAsync(JsonElement state, CancellationToken ct)
    {
        if (!TryGetObj(state, "alerts", out var alerts) || !TryGetArr(alerts, "items", out var items))
            return;

        foreach (var item in items.EnumerateArray())
        {
            string id = GetStr(item, "id");
            string triggeredAt = GetStr(item, "triggeredAt");
            if (string.IsNullOrEmpty(id) || !SeenAlerts.Add((id, triggeredAt)))
                continue;

            string type = GetStr(item, "type");
            string title = GetStr(item, "title", type);
            string detail = GetStr(item, "detail");

            if (StuckAlertTypes.Contains(type))
            {
                if (!GetLiveBool("alertOnStuckEcho", true)) continue;
                var embed = MakeEmbed($"Stuck ECHO Alert — {title}", detail, 0xEF4444);
                var components = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Warp Safe Station", "em:warp_safe", 4),
                        DiscordGateway.MakeButton("Abandon Mission", "em:abandon_mission", 2),
                        DiscordGateway.MakeButton("Reset ECHO", "em:reset_echo", 1),
                        DiscordGateway.MakeButton("Dismiss", "em:dismiss", 2))
                };
                await _discord.PostChannelMessageAsync(embed, components, ct);
            }
            else if (RaidAlertTypes.Contains(type))
            {
                if (!GetLiveBool("alertOnRaidSiege", true)) continue;
                var embed = MakeEmbed($"Empire Raid / Siege — {title}", detail, 0xDC143C);
                var components = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Warp to Defend", "em:warp_defend", 4),
                        DiscordGateway.MakeButton("Dismiss", "em:dismiss", 2))
                };
                var (mentionText, mentionIds) = GetLiveSiegeMentions();
                await _discord.PostChannelMessageAsync(
                    embed,
                    components,
                    ct,
                    contentText: mentionText,
                    allowedUserMentionIds: mentionIds);
            }
            else if (string.Equals(type, "OutpostStorageFull", StringComparison.OrdinalIgnoreCase))
            {
                if (!GetLiveBool("alertOnOutpostStorageFull", true)) continue;
                string guid = id.StartsWith("outpost_storage_full:", StringComparison.OrdinalIgnoreCase)
                    ? id["outpost_storage_full:".Length..]
                    : string.Empty;
                var embed = MakeEmbed($"Outpost Storage Alert — {title}", detail, 0xF59E0B);
                var components = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Move Half Largest Stack → Depot", $"em:relieve_outpost:{guid}", 1),
                        DiscordGateway.MakeButton("Dismiss", "em:dismiss", 2))
                };
                await _discord.PostChannelMessageAsync(embed, components, ct);
            }
            else
            {
                var embed = MakeEmbed($"EchoMonitor Alert — {title}", detail, 0xF59E0B);
                await _discord.PostChannelMessageAsync(embed, ct: ct);
            }
        }
    }

    private static async Task CheckLootAndBpsAsync(JsonElement state, CancellationToken ct)
    {
        if (!TryGetObj(state, "deltas", out var deltas))
            return;

        string saveId = GetStr(state, "saveId");
        bool hasMods = TryGetArr(deltas, "newModules", out var newMods);
        bool hasBps = TryGetArr(deltas, "newShipBlueprints", out var shipBps);

        bool saveChanged = !string.IsNullOrEmpty(saveId) && !string.Equals(saveId, _lastSaveId, StringComparison.Ordinal);
        if (!_seededLoot || saveChanged)
        {
            SeenModuleCounts.Clear();
            SeenReadyBps.Clear();
            if (hasMods)
            {
                foreach (var mod in newMods.EnumerateArray())
                {
                    var key = BuildModuleKey(mod);
                    SeenModuleCounts[key] = GetInt(mod, "gained");
                }
            }
            if (hasBps)
            {
                foreach (var bp in shipBps.EnumerateArray())
                {
                    if (GetBool(bp, "canComplete") && !GetBool(bp, "alreadyUnlocked"))
                    {
                        string sid = GetStr(bp, "shipId");
                        if (!string.IsNullOrEmpty(sid)) SeenReadyBps.Add(sid);
                    }
                }
            }
            _lastSaveId = saveId;
            _seededLoot = true;
            return;
        }

        string? liveMinRarity = null;
        bool liveAlertLoot = _config.LootAlertOnLoot;
        bool liveAlertUnequip = _config.LootAlertOnUnequip;
        bool liveAlertMission = _config.LootAlertOnMissionReward;
        if (TryGetObj(state, "discordAlerts", out var da))
        {
            string rStr = GetStr(da, "minLootAlertRarity");
            if (!string.IsNullOrEmpty(rStr)) liveMinRarity = rStr;
            if (da.TryGetProperty("lootAlertOnLoot", out var pL) && (pL.ValueKind == JsonValueKind.True || pL.ValueKind == JsonValueKind.False))
                liveAlertLoot = pL.GetBoolean();
            if (da.TryGetProperty("lootAlertOnUnequip", out var pU) && (pU.ValueKind == JsonValueKind.True || pU.ValueKind == JsonValueKind.False))
                liveAlertUnequip = pU.GetBoolean();
            if (da.TryGetProperty("lootAlertOnMissionReward", out var pM) && (pM.ValueKind == JsonValueKind.True || pM.ValueKind == JsonValueKind.False))
                liveAlertMission = pM.GetBoolean();
        }

        if (hasMods)
        {
            var newDrops = new List<(string Name, string Size, string Rarity, int ItemLevel, int Diff, List<string> Lines)>();
            foreach (var mod in newMods.EnumerateArray())
            {
                string name = GetStr(mod, "name", "Unknown Module");
                string rarity = GetStr(mod, "rarity", "Standard");
                int ilvl = GetInt(mod, "itemLevel");
                int gained = GetInt(mod, "gained");
                var key = BuildModuleKey(mod);

                int prev = SeenModuleCounts.GetValueOrDefault(key, 0);
                if (gained > prev)
                {
                    SeenModuleCounts[key] = gained;
                    string triggerSource = GetStr(mod, "triggerSource", "loot");
                    bool sourceAllowed = string.Equals(triggerSource, "unequip", StringComparison.OrdinalIgnoreCase)
                        ? liveAlertUnequip
                        : string.Equals(triggerSource, "mission_reward", StringComparison.OrdinalIgnoreCase)
                            ? liveAlertMission
                            : liveAlertLoot;
                    if (_config.RarityMeetsThreshold(rarity, liveMinRarity) && sourceAllowed)
                    {
                        int diff = gained - prev;
                        string size = GetStr(mod, "size");
                        string sizeTag = !string.IsNullOrEmpty(size) ? $" [{size}]" : string.Empty;
                        var lines = new List<string> { $"**{name}**{sizeTag} (iLvl {ilvl}) x{diff}" };
                        if (TryGetArr(mod, "substats", out var subs))
                        {
                            int count = 0;
                            foreach (var s in subs.EnumerateArray())
                            {
                                if (count++ >= 6) break;
                                if (s.ValueKind == JsonValueKind.String)
                                {
                                    string cleanSub = StripRichText(s.GetString() ?? string.Empty);
                                    if (!string.IsNullOrEmpty(cleanSub))
                                        lines.Add($"- {cleanSub}");
                                }
                            }
                        }
                        if (TryGetArr(mod, "aspects", out var aspects))
                        {
                            int count = 0;
                            foreach (var a in aspects.EnumerateArray())
                            {
                                if (count++ >= 4) break;
                                string aName = StripRichText(GetStr(a, "name"));
                                string aDesc = StripRichText(GetStr(a, "description"));
                                if (!string.IsNullOrEmpty(aName) && !string.IsNullOrEmpty(aDesc))
                                    lines.Add($"• **{aName}** — {aDesc}");
                                else if (!string.IsNullOrEmpty(aName))
                                    lines.Add($"• **{aName}**");
                            }
                        }
                        newDrops.Add((name, size, rarity, ilvl, diff, lines));
                    }
                }
            }

            if (newDrops.Count > 5)
            {
                var summaryLines = new List<string>
                {
                    $"**{newDrops.Count} qualifying modules** appeared in a single update (collapsed to prevent spam):"
                };
                foreach (var d in newDrops.Take(10))
                {
                    string sz = !string.IsNullOrEmpty(d.Size) ? $" [{d.Size}]" : string.Empty;
                    summaryLines.Add($"- **[{d.Rarity}] {d.Name}**{sz} (iLvl {d.ItemLevel}) x{d.Diff}");
                }
                if (newDrops.Count > 10)
                    summaryLines.Add($"*...and {newDrops.Count - 10} more*");
                var embed = MakeEmbed("Rare Loot Batch", Truncate(string.Join("\n", summaryLines), 4000), 0xA855F7);
                await _discord.PostChannelMessageAsync(embed, ct: ct);
            }
            else
            {
                foreach (var d in newDrops)
                {
                    int color = RarityColors.GetValueOrDefault(d.Rarity, 0xA855F7);
                    var embed = MakeEmbed($"Rare Loot Drop — {d.Rarity}", Truncate(string.Join("\n", d.Lines), 4000), color);
                    await _discord.PostChannelMessageAsync(embed, ct: ct);
                }
            }
        }

        if (hasBps && GetLiveBool("alertOnBlueprintReady", true))
        {
            foreach (var bp in shipBps.EnumerateArray())
            {
                string shipId = GetStr(bp, "shipId");
                if (string.IsNullOrEmpty(shipId)) continue;
                if (GetBool(bp, "canComplete") && !GetBool(bp, "alreadyUnlocked") && SeenReadyBps.Add(shipId))
                {
                    string display = GetStr(bp, "displayName", shipId);
                    string size = GetStr(bp, "size");
                    int total = GetInt(bp, "total");
                    int req = GetInt(bp, "required");
                    var embed = MakeEmbed(
                        "Ship Blueprint Ready to Complete!",
                        $"**{display}** ({size}) — `{total}/{req}` pieces collected.",
                        0x10B981);
                    await _discord.PostChannelMessageAsync(embed, ct: ct);
                }
            }
        }
    }

    private static bool GetLiveBool(string propName, bool fallback)
    {
        JsonElement? snap;
        lock (StateLock) { snap = _latestState; }
        if (snap.HasValue && TryGetObj(snap.Value, "discordAlerts", out var da) &&
            da.TryGetProperty(propName, out var p) &&
            (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False))
        {
            return p.GetBoolean();
        }
        return fallback;
    }

    private static int GetLiveInt(string propName, int fallback)
    {
        JsonElement? snap;
        lock (StateLock) { snap = _latestState; }
        if (snap.HasValue && TryGetObj(snap.Value, "discordAlerts", out var da) &&
            da.TryGetProperty(propName, out var p) &&
            p.ValueKind == JsonValueKind.Number &&
            p.TryGetInt32(out int v))
        {
            return v;
        }
        return fallback;
    }

    private static string GetLiveString(string propName, string fallback)
    {
        JsonElement? snap;
        lock (StateLock) { snap = _latestState; }
        if (snap.HasValue && TryGetObj(snap.Value, "discordAlerts", out var da))
        {
            string s = GetStr(da, propName);
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        return fallback;
    }

    private static (string? MentionText, IReadOnlyList<string> MentionIds) GetLiveSiegeMentions()
    {
        if (!GetLiveBool("siegeMentionsEnabled", true))
            return (null, Array.Empty<string>());

        string liveRaw = GetLiveString("siegeMentionUserIds", string.Empty);
        if (!string.IsNullOrWhiteSpace(liveRaw))
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawPart in liveRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string part = rawPart.Trim();
                if (part.StartsWith("<@", StringComparison.Ordinal) && part.EndsWith(">", StringComparison.Ordinal))
                    part = part[2..^1].TrimStart('!');
                if (!string.IsNullOrEmpty(part) && seen.Add(part))
                    ids.Add(part);
            }
            if (ids.Count > 0)
                return (string.Join(' ', ids.Select(id => $"<@{id}>")), ids);
        }

        return (_config.FormatSiegeMentions(), _config.SiegeMentionUserIds);
    }

    private static async Task RunDigestLoopAsync(CancellationToken ct)
    {
        string? lastSessionKey = null;
        int? prevRawTotal = null;
        int? prevRefTotal = null;
        DateTimeOffset lastDigestUtc = DateTimeOffset.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            int digestMins = Math.Max(0, GetLiveInt("digestIntervalMinutes", _config.DigestIntervalMinutes));
            if (digestMins <= 0)
            {
                lastDigestUtc = DateTimeOffset.UtcNow;
                continue;
            }

            if ((DateTimeOffset.UtcNow - lastDigestUtc).TotalMinutes < digestMins)
                continue;

            lastDigestUtc = DateTimeOffset.UtcNow;
            string windowLabel = digestMins % 60 == 0
                ? $"last {digestMins / 60}h"
                : $"last {digestMins}m";

            JsonElement? snap;
            lock (StateLock) { snap = _latestState; }
            if (_isOnline && snap.HasValue && GetBool(snap.Value, "inGame"))
            {
                var state = snap.Value;
                string sessionKey = $"{GetStr(state, "saveId")}|{GetStr(state, "sessionStartedAt")}";
                if (!string.Equals(sessionKey, lastSessionKey, StringComparison.Ordinal))
                {
                    lastSessionKey = sessionKey;
                    prevRawTotal = null;
                    prevRefTotal = null;
                }

                (int RawTotal, int RefTotal, string WindowLabel)? prevEmpire =
                    prevRawTotal.HasValue && prevRefTotal.HasValue
                        ? (prevRawTotal.Value, prevRefTotal.Value, windowLabel)
                        : null;

                await _discord.PostChannelMessageAsync(BuildDigestEmbed(state, prevEmpire), ct: ct);

                if (TryGetObj(state, "empire", out var empire))
                {
                    prevRawTotal = GetInt(empire, "rawBacklogTotal");
                    prevRefTotal = GetInt(empire, "refinedStockTotal");
                }
            }
        }
    }

    private static async Task HandleInteractionAsync(DiscordInteraction interaction)
    {
        if (interaction.Type == 2) // APPLICATION_COMMAND
        {
            await HandleSlashCommandAsync(interaction);
        }
        else if (interaction.Type == 3) // MESSAGE_COMPONENT (Button)
        {
            if (InteractionGuard.IsMalformedButton(interaction.Type, interaction.CustomId))
            {
                // Answer it so Discord does not show "interaction failed", but never dispatch it.
                await _discord.ReplyInteractionAsync(interaction, text: InteractionGuard.MalformedButtonReply, ephemeral: true);
                return;
            }
            await HandleButtonAsync(interaction);
        }
        else if (interaction.Type == 4) // APPLICATION_COMMAND_AUTOCOMPLETE
        {
            await HandleAutocompleteAsync(interaction);
        }
    }

    // --- /craftplan autocomplete (forges and recipes from the craft planner catalogue) ---

    private static readonly SemaphoreSlim _craftCatalogLock = new(1, 1);
    private static JsonElement? _craftCatalog;
    private static DateTime _craftCatalogUtc = DateTime.MinValue;

    private static async Task<JsonElement?> GetCraftCatalogAsync()
    {
        if (_craftCatalog.HasValue && DateTime.UtcNow - _craftCatalogUtc < TimeSpan.FromSeconds(60))
            return _craftCatalog;
        if (!await _craftCatalogLock.WaitAsync(TimeSpan.FromSeconds(2)))
            return _craftCatalog;
        try
        {
            if (_craftCatalog.HasValue && DateTime.UtcNow - _craftCatalogUtc < TimeSpan.FromSeconds(60))
                return _craftCatalog;
            using var doc = await _api.GetJsonAsync("/api/enhanced/craftplanner/catalog", TimeSpan.FromSeconds(2.2));
            if (doc != null && GetBool(doc.RootElement, "ok"))
            {
                _craftCatalog = doc.RootElement.Clone();
                _craftCatalogUtc = DateTime.UtcNow;
            }
            return _craftCatalog; // stale (or null) if EchoMonitor did not answer in time
        }
        finally
        {
            _craftCatalogLock.Release();
        }
    }

    private static async Task HandleAutocompleteAsync(DiscordInteraction interaction)
    {
        var choices = new List<(string Name, string Value)>();
        try
        {
            if (interaction.CommandName == "craftplan" && !string.IsNullOrEmpty(interaction.FocusedOption))
            {
                interaction.Options.TryGetValue(interaction.FocusedOption, out var typedRaw);
                string typed = (typedRaw ?? string.Empty).Trim();
                var catalog = await GetCraftCatalogAsync();
                if (catalog.HasValue)
                {
                    if (string.Equals(interaction.FocusedOption, "forge", StringComparison.OrdinalIgnoreCase))
                        choices.AddRange(CraftForgeChoices(catalog.Value, typed));
                    else if (string.Equals(interaction.FocusedOption, "recipe", StringComparison.OrdinalIgnoreCase))
                        choices.AddRange(CraftRecipeChoices(catalog.Value, typed));
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Discord] Autocomplete failed: {ex.Message}");
        }
        await _discord.RespondAutocompleteAsync(interaction, choices);
    }

    private static IEnumerable<(string Name, string Value)> CraftForgeChoices(JsonElement catalog, string typed)
    {
        if (!catalog.TryGetProperty("forges", out var forges) || forges.ValueKind != JsonValueKind.Array) yield break;
        foreach (var f in forges.EnumerateArray())
        {
            string name = GetStr(f, "name"), system = GetStr(f, "systemName"), sector = GetStr(f, "sectorName"), guid = GetStr(f, "guid");
            if (typed.Length > 0 && !(Has(name, typed) || Has(system, typed) || Has(sector, typed))) continue;
            string tags = (GetBool(f, "docked") ? " · docked" : "") + (GetBool(f, "operational") ? "" : " · not operational");
            yield return ($"{name} ({system}, T{GetInt(f, "tier")}){tags}", guid);
        }
    }

    private static IEnumerable<(string Name, string Value)> CraftRecipeChoices(JsonElement catalog, string typed)
    {
        if (!catalog.TryGetProperty("recipes", out var recipes) || recipes.ValueKind != JsonValueKind.Array) return [];
        var hits = new List<(int Rank, string Name, string Value)>();
        foreach (var g in recipes.EnumerateArray())
        {
            string name = GetStr(g, "name"), parentId = GetStr(g, "parentId"), category = GetStr(g, "category");
            int rank = typed.Length == 0 ? 1
                : name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0
                : Has(name, typed) || Has(parentId, typed) || Has(category, typed) ? 1 : -1;
            if (rank < 0) continue;
            var unlocked = new List<string>();
            if (g.TryGetProperty("variants", out var vars) && vars.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in vars.EnumerateArray())
                {
                    if (!GetBool(v, "unlocked")) continue;
                    string r = GetStr(v, "rarity");
                    unlocked.Add(r switch { "Standard" => "Std", "Enhanced" => "Enh", "HighGrade" => "HG", "Exotic" => "Exo", "Legendary" => "Leg", _ => r });
                }
            }
            string have = unlocked.Count > 0 ? "unlocked: " + string.Join("/", unlocked) : "locked";
            hits.Add((rank, $"{name} · {category} ({have})", parentId));
        }
        return hits.OrderBy(h => h.Rank).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).Select(h => (h.Name, h.Value));
    }

    /// <summary>
    /// Discord normally sends a picked choice's value (Forge GUID / recipe id), but some clients send the label that was
    /// shown. Map an exact label back to its value; anything else is passed through for the planner to resolve.
    /// </summary>
    private static async Task<string> CraftChoiceValueAsync(string option, string text)
    {
        var catalog = _craftCatalog ?? await GetCraftCatalogAsync();
        if (!catalog.HasValue) return text;
        var choices = option == "forge" ? CraftForgeChoices(catalog.Value, "") : CraftRecipeChoices(catalog.Value, "");
        foreach (var (name, value) in choices)
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return text;
    }

    private static bool Has(string hay, string needle)
        => !string.IsNullOrEmpty(hay) && hay.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static async Task HandleSlashCommandAsync(DiscordInteraction interaction)
    {
        switch (interaction.CommandName)
        {
            case "status":
            {
                var state = await GetFreshStateAsync();
                if (!state.HasValue)
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                else
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildStatusEmbed(state.Value));
                break;
            }
            case "fleet":
            {
                var state = await GetFreshStateAsync();
                if (!state.HasValue)
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                else
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildFleetEmbed(state.Value));
                break;
            }
            case "loot":
            {
                var state = await GetFreshStateAsync();
                if (!state.HasValue)
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                else
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildLootEmbed(state.Value));
                break;
            }
            case "missions":
            {
                var state = await GetFreshStateAsync();
                if (!state.HasValue)
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                else
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildMissionsEmbed(state.Value));
                break;
            }
            case "empire":
            {
                var state = await GetFreshStateAsync();
                if (!state.HasValue)
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                else
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildEmpireEmbed(state.Value));
                break;
            }
            case "depot":
            {
                using var doc = await _api.GetDepotsAsync();
                if (doc == null)
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "EchoMonitor is currently unreachable.", ephemeral: true);
                }
                else
                {
                    interaction.Options.TryGetValue("location", out var location);
                    interaction.Options.TryGetValue("filter", out var filter);
                    interaction.Options.TryGetValue("search", out var search);
                    interaction.Options.TryGetValue("sort", out var sort);
                    await _discord.ReplyInteractionAsync(interaction, embed: BuildDepotEmbed(
                        doc.RootElement,
                        string.IsNullOrWhiteSpace(location) ? null : location.Trim(),
                        string.IsNullOrWhiteSpace(filter) ? "all" : filter.Trim().ToLowerInvariant(),
                        string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                        string.IsNullOrWhiteSpace(sort) ? "count" : sort.Trim().ToLowerInvariant()));
                }
                break;
            }
            case "rule":
            {
                if (!_config.IsAllowed(interaction.UserId))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "You are not authorized to create ECHO Enhanced rules.", ephemeral: true);
                    break;
                }
                interaction.Options.TryGetValue("instruction", out var instruction);
                interaction.Options.TryGetValue("target", out var target);
                if (string.IsNullOrWhiteSpace(instruction))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "Please provide a rule instruction.", ephemeral: true);
                    break;
                }
                await _discord.DeferInteractionAsync(interaction, ephemeral: true);
                var reqPayload = new JsonObject
                {
                    ["instruction"] = instruction.Trim(),
                    ["target"] = string.IsNullOrWhiteSpace(target) ? "auto" : target.Trim().ToLowerInvariant()
                };
                var parseRes = await _api.PostJsonAsync("/api/enhanced/nl/rule/parse", reqPayload.ToJsonString(), TimeSpan.FromSeconds(50));
                if (!parseRes.Ok || !parseRes.RawData.HasValue)
                {
                    await _discord.EditDeferredReplyAsync(interaction, $"**[FAILED] Rule Parse**: {parseRes.Message}");
                    break;
                }
                var rd = parseRes.RawData.Value;
                string draftId = GetStr(rd, "draftId", "");
                string resolvedTarget = GetStr(rd, "target", "autofav");
                string summary = GetStr(rd, "summary", "Generated rule");
                string rulePretty = rd.TryGetProperty("rule", out var ruleEl)
                    ? JsonSerializer.Serialize(ruleEl, new JsonSerializerOptions { WriteIndented = true })
                    : "{}";
                if (rulePretty.Length > 950) rulePretty = rulePretty[..950] + "\n...";
                string targetLabel = resolvedTarget == "autobuy" ? "Auto-Buy" : (resolvedTarget == "autosell" ? "Auto-Sell" : "Auto-Favorite");
                var embed = MakeEmbed($"Rule Draft — {targetLabel}", summary, 0x38BDF8, new JsonArray
                {
                    MakeField("Generated Rule JSON", $"```json\n{rulePretty}\n```", false)
                });
                var comps = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Confirm & Save", $"em:nl_confirm:{draftId}", 3),
                        DiscordGateway.MakeButton("Discard", $"em:nl_cancel:{draftId}", 2))
                };
                await _discord.EditDeferredReplyAsync(interaction, "", embed: embed, components: comps);
                break;
            }
            case "shop":
            {
                if (!_config.IsAllowed(interaction.UserId))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "You are not authorized to plan ECHO shopping tours.", ephemeral: true);
                    break;
                }
                interaction.Options.TryGetValue("instruction", out var shopInstruction);
                if (string.IsNullOrWhiteSpace(shopInstruction))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "Please describe what to buy.", ephemeral: true);
                    break;
                }
                await _discord.DeferInteractionAsync(interaction, ephemeral: true);
                var tourReq = new JsonObject
                {
                    ["instruction"] = shopInstruction.Trim(),
                    ["source"] = "Discord"
                };
                if (interaction.Options.TryGetValue("cap", out var capStr) && long.TryParse(capStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long capVal) && capVal > 0)
                    tourReq["creditCap"] = capVal;
                if (interaction.Options.TryGetValue("max_jumps", out var jumpsStr) && int.TryParse(jumpsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int jumpsVal) && jumpsVal >= 0)
                    tourReq["maxJumps"] = jumpsVal;

                var tourRes = await _api.PostJsonAsync("/api/enhanced/nl/tour/parse", tourReq.ToJsonString(), TimeSpan.FromSeconds(60));
                if (!tourRes.Ok || !tourRes.RawData.HasValue)
                {
                    await _discord.EditDeferredReplyAsync(interaction, $"**[REJECTED] Shopping Tour**: {tourRes.Message}\nNothing was planned or started.");
                    break;
                }
                var td = tourRes.RawData.Value;
                string tourDraftId = GetStr(td, "draftId", "");
                var tourEmbed = BuildTourPreviewEmbed(td);
                var tourComps = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Confirm & Start Tour", $"em:tour_confirm:{tourDraftId}", 3),
                        DiscordGateway.MakeButton("Discard", $"em:tour_cancel:{tourDraftId}", 2))
                };
                await _discord.EditDeferredReplyAsync(interaction, "", embed: tourEmbed, components: tourComps);
                break;
            }
            case "craftplan":
            {
                interaction.Options.TryGetValue("recipe", out var cpRecipe);
                if (string.IsNullOrWhiteSpace(cpRecipe))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "Please name a recipe.", ephemeral: true);
                    break;
                }
                await _discord.DeferInteractionAsync(interaction, ephemeral: true);
                var cpReq = new JsonObject
                {
                    ["recipe"] = await CraftChoiceValueAsync("recipe", cpRecipe.Trim()),
                    ["source"] = "Discord"
                };
                if (interaction.Options.TryGetValue("rarity", out var cpRarity) && !string.IsNullOrWhiteSpace(cpRarity))
                    cpReq["rarity"] = cpRarity.Trim();
                if (interaction.Options.TryGetValue("forge", out var cpForge) && !string.IsNullOrWhiteSpace(cpForge))
                    cpReq["forge"] = await CraftChoiceValueAsync("forge", cpForge.Trim());
                cpReq["quantity"] = interaction.Options.TryGetValue("quantity", out var cpQtyStr) && int.TryParse(cpQtyStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cpQty) && cpQty > 0 ? cpQty : 1;

                var cpRes = await _api.PostJsonAsync("/api/enhanced/craftplanner/plan", cpReq.ToJsonString(), TimeSpan.FromSeconds(30));
                if (!cpRes.Ok || !cpRes.RawData.HasValue)
                {
                    await _discord.EditDeferredReplyAsync(interaction, $"**Craft plan failed**: {cpRes.Message}");
                    break;
                }
                var cpData = cpRes.RawData.Value;
                string cpDraft = GetStr(cpData, "draftId");
                JsonArray? cpComps = null;
                if (GetBool(cpData, "canStart") && !string.IsNullOrEmpty(cpDraft))
                {
                    long fees = TryGetObj(cpData, "totals", out var cpTotals) ? GetLong(cpTotals, "totalFees") : 0;
                    string verb = GetStr(cpData, "startMode") == "queue" ? "Queue order" : "Start order";
                    cpComps = new JsonArray
                    {
                        DiscordGateway.MakeActionRow(DiscordGateway.MakeButton($"{verb} ({FmtNum(fees)} cr fees)", $"em:craft_start:{cpDraft}", 3))
                    };
                }
                await _discord.EditDeferredReplyAsync(interaction, "", embed: BuildCraftPlanEmbed(cpData), components: cpComps);
                break;
            }
            case "craftorder":
            {
                await _discord.DeferInteractionAsync(interaction, ephemeral: true);
                using var coDoc = await _api.GetJsonAsync("/api/enhanced/craftorders", TimeSpan.FromSeconds(10));
                if (coDoc == null)
                {
                    await _discord.EditDeferredReplyAsync(interaction, "EchoMonitor is currently unreachable.");
                    break;
                }
                var coRoot = coDoc.RootElement;
                JsonElement? coQueue = TryGetObj(coRoot, "queue", out var coQ) ? coQ : null;
                bool queueShown = coQueue.HasValue && (GetInt(coQueue.Value, "count") > 0 || GetBool(coQueue.Value, "paused"));
                if (!TryGetObj(coRoot, "active", out var coActive))
                {
                    string last = TryGetArr(coRoot, "history", out var coHist) && coHist.GetArrayLength() > 0 ? GetStr(coHist[0], "summary") : "";
                    string text = "No craft order is running." + (string.IsNullOrEmpty(last) ? "" : $"\nLast order: {last}");
                    if (queueShown)
                        await _discord.EditDeferredReplyAsync(interaction, text, embed: BuildCraftQueueEmbed(coQueue!.Value), components: CraftOrderButtons(null, coQueue));
                    else
                        await _discord.EditDeferredReplyAsync(interaction, text);
                    break;
                }
                await _discord.EditDeferredReplyAsync(interaction, "", embed: BuildCraftOrderEmbed(coActive, coQueue), components: CraftOrderButtons(coActive, coQueue));
                break;
            }
            case "recover":
            {
                if (!_config.IsAllowed(interaction.UserId))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "You are not authorized to use EchoMonitor recovery controls.", ephemeral: true);
                    return;
                }
                var components = new JsonArray
                {
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Warp Safe Station", "em:warp_safe", 4),
                        DiscordGateway.MakeButton("Abandon Mission", "em:abandon_mission", 2),
                        DiscordGateway.MakeButton("Reset ECHO", "em:reset_echo", 1)),
                    DiscordGateway.MakeActionRow(
                        DiscordGateway.MakeButton("Toggle ECHO", "em:toggle_echo", 2),
                        DiscordGateway.MakeButton("Warp to Defend", "em:warp_defend", 4))
                };
                await _discord.ReplyInteractionAsync(
                    interaction,
                    text: "**EchoMonitor Recovery Controls**\nSelect an action below:",
                    components: components,
                    ephemeral: true);
                break;
            }
            case "reset_session":
            {
                if (!_config.IsAllowed(interaction.UserId))
                {
                    await _discord.ReplyInteractionAsync(interaction, text: "You are not authorized to reset the EchoMonitor session.", ephemeral: true);
                    return;
                }
                await _discord.DeferInteractionAsync(interaction, ephemeral: true);
                var res = await _api.PostActionAsync("/api/session/reset");
                if (res.Ok)
                {
                    _seededLoot = false;
                    SeenModuleCounts.Clear();
                    SeenReadyBps.Clear();
                    string saveId = res.RawData.HasValue ? GetStr(res.RawData.Value, "saveId", "unknown") : "unknown";
                    await _discord.EditDeferredReplyAsync(interaction, $"Session baseline reset for save `{saveId}`.");
                }
                else
                {
                    await _discord.EditDeferredReplyAsync(interaction, $"Reset failed: {res.Message}");
                }
                break;
            }
        }
    }

    private static async Task HandleButtonAsync(DiscordInteraction interaction)
    {
        string customId = interaction.CustomId ?? string.Empty;
        if (!_config.IsAllowed(interaction.UserId))
        {
            await _discord.ReplyInteractionAsync(interaction, text: "You are not authorized to run EchoMonitor recovery actions.", ephemeral: true);
            return;
        }

        if (customId.StartsWith("em:nl_confirm:", StringComparison.OrdinalIgnoreCase))
        {
            string draftId = customId["em:nl_confirm:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var cRes = await _api.PostJsonAsync("/api/enhanced/nl/rule/confirm", new JsonObject { ["draftId"] = draftId }.ToJsonString(), TimeSpan.FromSeconds(15));
            string cTag = cRes.Ok ? "OK" : "FAILED";
            await _discord.EditDeferredReplyAsync(interaction, $"**[{cTag}] Rule Confirm**: {cRes.Message}");
            return;
        }

        if (customId.StartsWith("em:nl_cancel:", StringComparison.OrdinalIgnoreCase))
        {
            string draftId = customId["em:nl_cancel:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var xRes = await _api.PostJsonAsync("/api/enhanced/nl/rule/cancel", new JsonObject { ["draftId"] = draftId }.ToJsonString(), TimeSpan.FromSeconds(15));
            await _discord.EditDeferredReplyAsync(interaction, $"**[Discarded]**: {xRes.Message}");
            return;
        }

        if (customId.StartsWith("em:craft_start:", StringComparison.OrdinalIgnoreCase))
        {
            string draftId = customId["em:craft_start:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var csRes = await _api.PostJsonAsync("/api/enhanced/craftorders/start", new JsonObject { ["draftId"] = draftId, ["source"] = "Discord" }.ToJsonString(), TimeSpan.FromSeconds(30));
            JsonElement? csQueue = csRes.RawData.HasValue && TryGetObj(csRes.RawData.Value, "queue", out var csQ) ? csQ : null;
            if (csRes.Ok && csRes.RawData.HasValue && TryGetObj(csRes.RawData.Value, "order", out var csOrder))
                await _discord.EditDeferredReplyAsync(interaction, $"**[OK] Craft order**: {csRes.Message}", embed: BuildCraftOrderEmbed(csOrder, csQueue), components: CraftOrderButtons(csOrder, csQueue));
            else if (csRes.Ok && csQueue.HasValue)
                await _discord.EditDeferredReplyAsync(interaction, $"**[OK] Craft order**: {csRes.Message}", embed: BuildCraftQueueEmbed(csQueue.Value), components: CraftOrderButtons(null, csQueue));
            else
                await _discord.EditDeferredReplyAsync(interaction, $"**[{(csRes.Ok ? "OK" : "FAILED")}] Craft order**: {csRes.Message}");
            return;
        }

        if (customId.Equals("em:craft_stop", StringComparison.OrdinalIgnoreCase) || customId.Equals("em:craft_resume", StringComparison.OrdinalIgnoreCase))
        {
            bool stop = customId.EndsWith("stop", StringComparison.OrdinalIgnoreCase);
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var coRes = await _api.PostJsonAsync(stop ? "/api/enhanced/craftorders/stop" : "/api/enhanced/craftorders/resume", "{}", TimeSpan.FromSeconds(25));
            await _discord.EditDeferredReplyAsync(interaction, $"**[{(coRes.Ok ? "OK" : "FAILED")}] Craft order**: {coRes.Message}");
            return;
        }

        if (customId.Equals("em:craft_qpause", StringComparison.OrdinalIgnoreCase))
        {
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var qpRes = await _api.PostJsonAsync("/api/enhanced/craftorders/queue/pause", "{}", TimeSpan.FromSeconds(15));
            await _discord.EditDeferredReplyAsync(interaction, $"**[{(qpRes.Ok ? "OK" : "FAILED")}] Craft queue**: {qpRes.Message}");
            return;
        }

        if (customId.StartsWith("em:craft_qremove:", StringComparison.OrdinalIgnoreCase))
        {
            string queuedId = customId["em:craft_qremove:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var qrRes = await _api.PostJsonAsync("/api/enhanced/craftorders/queue/remove", new JsonObject { ["id"] = queuedId }.ToJsonString(), TimeSpan.FromSeconds(15));
            await _discord.EditDeferredReplyAsync(interaction, $"**[{(qrRes.Ok ? "OK" : "FAILED")}] Craft queue**: {qrRes.Message}");
            return;
        }

        if (customId.StartsWith("em:tour_confirm:", StringComparison.OrdinalIgnoreCase))
        {
            string draftId = customId["em:tour_confirm:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var tcRes = await _api.PostJsonAsync("/api/enhanced/nl/tour/confirm", new JsonObject { ["draftId"] = draftId }.ToJsonString(), TimeSpan.FromSeconds(20));
            if (tcRes.Ok)
            {
                var abortRow = new JsonArray
                {
                    DiscordGateway.MakeActionRow(DiscordGateway.MakeButton("Abort Tour", "em:tour_abort", 4))
                };
                await _discord.EditDeferredReplyAsync(interaction, $"**[OK] Shopping Tour**: {tcRes.Message}", components: abortRow);
            }
            else
            {
                await _discord.EditDeferredReplyAsync(interaction, $"**[FAILED] Shopping Tour**: {tcRes.Message}");
            }
            return;
        }

        if (customId.StartsWith("em:tour_cancel:", StringComparison.OrdinalIgnoreCase))
        {
            string draftId = customId["em:tour_cancel:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var tdRes = await _api.PostJsonAsync("/api/enhanced/nl/tour/cancel", new JsonObject { ["draftId"] = draftId }.ToJsonString(), TimeSpan.FromSeconds(15));
            await _discord.EditDeferredReplyAsync(interaction, $"**[Discarded]**: {tdRes.Message}");
            return;
        }

        if (string.Equals(customId, "em:tour_abort", StringComparison.OrdinalIgnoreCase))
        {
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            var taRes = await _api.PostJsonAsync("/api/enhanced/nl/tour/abort", "{}", TimeSpan.FromSeconds(15));
            string taTag = taRes.Ok ? "OK" : "FAILED";
            await _discord.EditDeferredReplyAsync(interaction, $"**[{taTag}] Abort Tour**: {taRes.Message}");
            return;
        }

        if (customId.StartsWith("em:relieve_outpost:", StringComparison.OrdinalIgnoreCase))
        {
            string guid = customId["em:relieve_outpost:".Length..];
            await _discord.DeferInteractionAsync(interaction, ephemeral: true);
            string path = string.IsNullOrEmpty(guid)
                ? "/api/action/relieve-outpost"
                : $"/api/action/relieve-outpost?stationGuid={Uri.EscapeDataString(guid)}";
            var relieveRes = await _api.PostActionAsync(path);
            string rTag = relieveRes.Ok ? "OK" : "FAILED";
            await _discord.EditDeferredReplyAsync(interaction, $"**[{rTag}] Relieve Outpost Storage**: {relieveRes.Message}");
            return;
        }

        (string Endpoint, string Label)? action = customId switch
        {
            "em:warp_safe" => ("/api/recovery/warp-safe-station", "Warp Safe Station"),
            "em:abandon_mission" => ("/api/recovery/abandon-mission", "Abandon Mission"),
            "em:reset_echo" => ("/api/recovery/reset-echo", "Reset ECHO"),
            "em:toggle_echo" => ("/api/recovery/toggle-echo", "Toggle ECHO"),
            "em:warp_defend" => ("/api/recovery/warp-defend", "Warp to Defend"),
            "em:dismiss" => ("/api/alerts/dismiss", "Dismiss Alerts"),
            _ => null
        };

        if (action == null)
        {
            await _discord.ReplyInteractionAsync(interaction, text: "Unknown button action.", ephemeral: true);
            return;
        }

        await _discord.DeferInteractionAsync(interaction, ephemeral: true);
        var res = await _api.PostActionAsync(action.Value.Endpoint);
        string tag = res.Ok ? "OK" : "FAILED";
        await _discord.EditDeferredReplyAsync(interaction, $"**[{tag}] {action.Value.Label}**: {res.Message}");
    }

    private static async Task<JsonElement?> GetFreshStateAsync()
    {
        using var doc = await _api.GetStateAsync();
        if (doc != null)
        {
            var root = doc.RootElement.Clone();
            lock (StateLock) { _latestState = root; }
            return root;
        }
        lock (StateLock) { return _latestState; }
    }

    // --- Embed Builders ---

    private static JsonObject BuildStatusEmbed(JsonElement state)
    {
        if (!GetBool(state, "inGame"))
            return MakeEmbed("Vanguard Galaxy — Not In Game", "EchoMonitor is online, but no active save is loaded.", 0x64748B);

        TryGetObj(state, "echo", out var echo);
        TryGetObj(state, "current", out var current);
        TryGetObj(state, "deltas", out var deltas);
        TryGetObj(state, "alerts", out var alerts);

        bool isStuck = GetBool(alerts, "stuck");
        bool echoEnabled = GetBool(echo, "enabled");
        int color = isStuck ? 0xEF4444 : (echoEnabled ? 0x22C55E : 0xF59E0B);

        string echoLabel = echoEnabled ? "ACTIVE" : "PAUSED";
        string echoState = GetStr(echo, "state", "Unknown");
        string sysName = GetStr(echo, "systemName", "Unknown");
        string poiName = GetStr(echo, "poiName", "Open Space");
        string dockedTag = GetBool(echo, "docked") ? " (Docked)" : "";
        string mission = GetStr(echo, "activeMission", "None");

        var fields = new JsonArray
        {
            MakeField("Flagship Vitals",
                $"Shield: **{FmtPct(GetDbl(echo, "shield"), GetDbl(echo, "maxShield"))}** | Armor: **{FmtPct(GetDbl(echo, "armor"), GetDbl(echo, "maxArmor"))}** | Hull: **{FmtPct(GetDbl(echo, "hull"), GetDbl(echo, "maxHull"))}**",
                false),
            MakeField("Credits",
                $"{FmtNum(GetLong(current, "credits"))}\n`{FmtSigned(GetLong(deltas, "credits"))}` ({FmtNum(GetLong(deltas, "creditsPerHour"))}/hr)\nWorkshop: {FmtNum(GetLong(current, "workshopCredits"))} (`{FmtSigned(GetLong(deltas, "workshopCredits"))}`)",
                true),
            MakeField("Marks & Dog Tags",
                $"VM: {FmtNum(GetLong(current, "vanguardMarks"))} (`{FmtSigned(GetLong(deltas, "vanguardMarks"))}`)\nTags: {FmtNum(GetInt(current, "dogTags"))} (`{FmtSigned(GetInt(deltas, "dogTags"))}`, {FmtSigned(GetInt(deltas, "dogTagsVm"))} VM)",
                true),
            MakeField("Progression",
                $"Commander: **Lv {GetInt(current, "commanderLevel")}** ({GetDbl(current, "commanderProgressPct"):0.0}%)\nEmpire: **Lv {GetInt(current, "empireLevel")}** ({GetDbl(current, "empireProgressPct"):0.0}%)",
                true)
        };

        if (TryGetObj(state, "empire", out var empire))
        {
            fields.Add(BuildEmpireSummaryField(empire));
        }

        var embed = MakeEmbed(
            $"EchoMonitor Status — ECHO {echoLabel}",
            $"**State:** `{echoState}`\n**Location:** {sysName} — {poiName}{dockedTag}\n**Mission:** {mission}",
            color,
            fields);
        embed["footer"] = new JsonObject { ["text"] = $"Session: {FmtHours(GetDbl(state, "sessionDurationHours"))} | Save: {GetStr(state, "saveId", "unknown")}" };
        return embed;
    }

    private static JsonObject BuildFleetEmbed(JsonElement state)
    {
        if (!TryGetArr(state, "fleet", out var fleet) || fleet.GetArrayLength() == 0)
            return MakeEmbed("Active Fleet (0 ships)", "No active fleet ships reported.", 0x38BDF8);

        var fields = new JsonArray();
        int count = 0;
        foreach (var ship in fleet.EnumerateArray())
        {
            if (count++ >= 12) break;
            string name = GetStr(ship, "name", GetStr(ship, "shipClass", "Unknown"));
            string role = GetBool(ship, "isFlagship") ? "Flagship" : "Wingman";
            string rarity = GetStr(ship, "rarity");
            string title = $"{name} [{role}]" + (!string.IsNullOrEmpty(rarity) && rarity != "None" ? $" ({rarity})" : "");

            string sh = FmtPct(GetDbl(ship, "shield"), GetDbl(ship, "maxShield"));
            string ar = FmtPct(GetDbl(ship, "armor"), GetDbl(ship, "maxArmor"));
            string hu = FmtPct(GetDbl(ship, "hull"), GetDbl(ship, "maxHull"));

            string stance = GetStr(ship, "stance", "Default");
            string activity = GetBool(ship, "awayForRepairs")
                ? $"Away for Repairs ({GetDbl(ship, "repairTimer"):0}s)"
                : GetStr(ship, "activity", "Idle");

            var lines = new List<string>
            {
                $"S/A/H: **{sh}** / **{ar}** / **{hu}**",
                $"Stance: `{stance}` | Activity: `{activity}`"
            };

            if (TryGetObj(ship, "droneBay", out var db) && GetBool(db, "equipped"))
            {
                lines.Add($"Drones: {GetInt(db, "deployedDrones")} deployed ({GetInt(db, "builtDrones")}/{GetInt(db, "maxDrones")} built) — {GetStr(db, "status", "Idle")}");
            }

            fields.Add(MakeField(title, string.Join("\n", lines), false));
        }

        return MakeEmbed($"Active Fleet ({fleet.GetArrayLength()} ships)", null, 0x38BDF8, fields);
    }

    private static JsonObject BuildLootEmbed(JsonElement state)
    {
        TryGetObj(state, "deltas", out var deltas);
        var fields = new JsonArray();

        // Modules by rarity
        var byRarity = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var highlights = new List<string>();
        if (TryGetArr(deltas, "newModules", out var mods))
        {
            foreach (var m in mods.EnumerateArray())
            {
                string r = GetStr(m, "rarity", "Standard");
                int g = Math.Max(1, GetInt(m, "gained"));
                byRarity[r] = byRarity.GetValueOrDefault(r, 0) + g;
                if (r.Equals("Exotic", StringComparison.OrdinalIgnoreCase) || r.Equals("Legendary", StringComparison.OrdinalIgnoreCase))
                {
                    string sz = GetStr(m, "size");
                    string szTag = !string.IsNullOrEmpty(sz) ? $" [{sz}]" : string.Empty;
                    highlights.Add($"- **[{r}]** {GetStr(m, "name", "Unknown")}{szTag} (iLvl {GetInt(m, "itemLevel")}) x{g}");
                }
            }
        }

        string modText;
        if (byRarity.Count > 0)
        {
            var ordered = new[] { "Legendary", "Exotic", "HighGrade", "Enhanced", "Standard" }
                .Where(r => byRarity.ContainsKey(r))
                .Select(r => $"**{r}**: {byRarity[r]}");
            modText = string.Join(" | ", ordered);
            if (highlights.Count > 0)
                modText += "\n" + string.Join("\n", highlights.Take(8));
        }
        else
        {
            modText = "No new modules yet this session.";
        }
        fields.Add(MakeField("New Modules", modText, false));

        // Locked crates
        int cratesTotal = GetInt(deltas, "lockedCratesTotal");
        if (cratesTotal > 0 && TryGetArr(deltas, "newLockedCrates", out var crates))
        {
            var lines = new List<string>();
            int cCount = 0;
            foreach (var c in crates.EnumerateArray())
            {
                if (cCount++ >= 8) break;
                lines.Add($"- **[{GetStr(c, "rarity", "Standard")}]** {GetStr(c, "name", "Crate")} (iLvl {GetInt(c, "itemLevel")}) +{GetInt(c, "gained")}");
            }
            fields.Add(MakeField($"Locked Crates (+{cratesTotal})", string.Join("\n", lines), false));
        }
        else
        {
            fields.Add(MakeField("Locked Crates", "None obtained this session.", false));
        }

        // Ready ship blueprints
        var readyLines = new List<string>();
        if (TryGetArr(deltas, "newShipBlueprints", out var bps))
        {
            foreach (var bp in bps.EnumerateArray())
            {
                if (GetBool(bp, "canComplete") && !GetBool(bp, "alreadyUnlocked"))
                {
                    readyLines.Add($"- **{GetStr(bp, "displayName", GetStr(bp, "shipId"))}** ({GetStr(bp, "size")}) — {GetInt(bp, "total")}/{GetInt(bp, "required")} pcs");
                    if (readyLines.Count >= 10) break;
                }
            }
        }
        fields.Add(MakeField("Ready Ship Blueprints", readyLines.Count > 0 ? string.Join("\n", readyLines) : "None ready to complete.", false));

        return MakeEmbed("Session Loot Summary", null, 0xA855F7, fields);
    }

    private static JsonObject BuildMissionsEmbed(JsonElement state)
    {
        if (!TryGetArr(state, "missionLog", out var log) || log.GetArrayLength() == 0)
            return MakeEmbed("Recent Mission Log (Last 10)", "No mission events recorded yet.", 0x0EA5E9);

        var items = log.EnumerateArray().ToList();
        var recent = items.Skip(Math.Max(0, items.Count - 10)).Reverse();
        var lines = new List<string>();
        foreach (var entry in recent)
        {
            string ts = GetStr(entry, "timestamp");
            string timePart = ts.Length >= 19 ? ts.Substring(11, 8) : ts;
            string ev = GetStr(entry, "event", "Event");
            string name = GetStr(entry, "missionName", "Unknown Mission");
            string gtype = GetStr(entry, "gameplayType");
            string reason = GetStr(entry, "reason");
            string extra = !string.IsNullOrEmpty(gtype) ? $" ({gtype})" : "";
            if (!string.IsNullOrEmpty(reason)) extra += $" — {reason}";
            lines.Add($"`{timePart}` **{ev}**: {name}{extra}");
        }

        return MakeEmbed("Recent Mission Log (Last 10)", Truncate(string.Join("\n", lines), 4000), 0x0EA5E9);
    }

    private static JsonObject BuildDigestEmbed(JsonElement state, (int RawTotal, int RefTotal, string WindowLabel)? prevEmpire = null)
    {
        TryGetObj(state, "echo", out var echo);
        TryGetObj(state, "current", out var current);
        TryGetObj(state, "deltas", out var deltas);

        string dur = FmtHours(GetDbl(state, "sessionDurationHours"));
        int newModsCount = 0;
        if (TryGetArr(deltas, "newModules", out var mods))
            foreach (var m in mods.EnumerateArray()) newModsCount += Math.Max(1, GetInt(m, "gained"));

        int readyBps = 0;
        if (TryGetArr(deltas, "newShipBlueprints", out var bps))
            foreach (var bp in bps.EnumerateArray())
                if (GetBool(bp, "canComplete") && !GetBool(bp, "alreadyUnlocked")) readyBps++;

        var fields = new JsonArray
        {
            MakeField("Credits", $"`{FmtSigned(GetLong(deltas, "credits"))}` ({FmtNum(GetLong(deltas, "creditsPerHour"))}/hr)\nWorkshop: {FmtNum(GetLong(current, "workshopCredits"))} (`{FmtSigned(GetLong(deltas, "workshopCredits"))}`)", true),
            MakeField("Marks / Tags", $"VM `{FmtSigned(GetLong(deltas, "vanguardMarks"))}` | Tags `{FmtSigned(GetInt(deltas, "dogTags"))}`", true),
            MakeField("Levels", $"Cmd Lv {GetInt(current, "commanderLevel")} ({GetDbl(current, "commanderProgressPct"):0.0}%)\nEmp Lv {GetInt(current, "empireLevel")} ({GetDbl(current, "empireProgressPct"):0.0}%)", true),
            MakeField("Loot", $"Modules: **+{newModsCount}** | Crates: **+{GetInt(deltas, "lockedCratesTotal")}** | Ready BPs: **{readyBps}**", false)
        };

        if (TryGetObj(state, "empire", out var empire))
        {
            fields.Add(BuildEmpireSummaryField(empire, prevEmpire));
        }

        return MakeEmbed(
            $"EchoMonitor Session Digest ({dur})",
            $"**ECHO:** {(GetBool(echo, "enabled") ? "ACTIVE" : "PAUSED")} (`{GetStr(echo, "state", "Unknown")}`) in **{GetStr(echo, "systemName", "Unknown")}**",
            0x3B82F6,
            fields);
    }

    private static JsonObject BuildEmpireSummaryField(JsonElement empire, (int RawTotal, int RefTotal, string WindowLabel)? prevEmpire = null)
    {
        TryGetObj(empire, "activity", out var act);
        long refined = GetLong(act, "refinedTotal");
        long tradeProfit = GetLong(act, "tradeProfit");
        long produced = GetLong(act, "outpostProducedTotal");

        int rawTotal = GetInt(empire, "rawBacklogTotal");
        int rawDelta = prevEmpire.HasValue
            ? rawTotal - prevEmpire.Value.RawTotal
            : GetInt(empire, "rawBacklogDelta");
        string rawTrend = rawDelta > 0 ? "GROWING" : (rawDelta < 0 ? "DRAINING" : "STEADY");

        int refTotal = GetInt(empire, "refinedStockTotal");
        int refDelta = prevEmpire.HasValue
            ? refTotal - prevEmpire.Value.RefTotal
            : GetInt(empire, "refinedStockDelta");

        string scopeSuffix = prevEmpire.HasValue ? $" {prevEmpire.Value.WindowLabel}" : "";

        int fullOutposts = 0;
        int totalOutposts = 0;
        if (TryGetArr(empire, "outposts", out var outposts))
        {
            foreach (var op in outposts.EnumerateArray())
            {
                totalOutposts++;
                if (GetDbl(op, "fillPct") >= 95.0) fullOutposts++;
            }
        }

        string opWarn = fullOutposts > 0 ? $" | ⚠️ **{fullOutposts}/{totalOutposts} outposts ≥95%**" : "";
        return MakeField(
            "Empire & Refining",
            $"Refined: **{FmtNum(refined)}** | Trade Profit: `{FmtSigned(tradeProfit)}` | Produced: **{FmtNum(produced)}**{opWarn}\n" +
            $"Raw Backlog: **{FmtNum(rawTotal)}** (`{FmtSigned(rawDelta)}`{scopeSuffix}, {rawTrend}) | Refined Stock: **{FmtNum(refTotal)}** (`{FmtSigned(refDelta)}`{scopeSuffix})",
            false);
    }

    private static JsonObject BuildEmpireEmbed(JsonElement state)
    {
        if (!TryGetObj(state, "empire", out var empire))
            return MakeEmbed("Empire & Refining", "No empire telemetry available.", 0x38BDF8);

        TryGetObj(empire, "activity", out var act);
        var fields = new JsonArray
        {
            MakeField(
                "Session Activity",
                $"Refined: **{FmtNum(GetLong(act, "refinedTotal"))}** ore units\n" +
                $"Trade Profit: `{FmtSigned(GetLong(act, "tradeProfit"))}` ({GetInt(act, "tradeRuns")} runs) | Sales: **{FmtNum(GetLong(act, "stationSalesCredits"))}** cr\n" +
                $"Outpost Produced: **{FmtNum(GetLong(act, "outpostProducedTotal"))}** | Crafted: **{FmtNum(GetLong(act, "craftedTotal"))}**",
                false)
        };

        if (TryGetArr(empire, "outposts", out var outposts) && outposts.GetArrayLength() > 0)
        {
            var lines = new List<string>();
            int n = 0;
            foreach (var op in outposts.EnumerateArray())
            {
                if (n++ >= 8) break;
                double pct = GetDbl(op, "fillPct");
                string icon = pct >= 95.0 ? "🔴" : (pct >= 80.0 ? "🟠" : "🟢");
                string stack = GetInt(op, "largestStackCount") > 0
                    ? $" — top: {FmtNum(GetInt(op, "largestStackCount"))}x {GetStr(op, "largestStackItemName")}"
                    : "";
                lines.Add($"{icon} **{GetStr(op, "name")}** ({GetStr(op, "systemName")}): **{pct:0.0}%**{stack}");
            }
            fields.Add(MakeField($"Outpost Storage ({outposts.GetArrayLength()})", string.Join("\n", lines), false));
        }

        int winMins = GetInt(empire, "backlogWindowMinutes");
        string winLabel = winMins >= 60 ? "last 1h" : $"last {winMins}m";

        int rawTotal = GetInt(empire, "rawBacklogTotal");
        int rawDelta = GetInt(empire, "rawBacklogDelta");
        double rawRate = GetDbl(empire, "rawBacklogRatePerHour");
        int rawWinDelta = GetInt(empire, "rawBacklogWindowDelta");
        double rawWinRate = GetDbl(empire, "rawBacklogWindowRatePerHour");
        int rawTrendDelta = winMins > 0 ? rawWinDelta : rawDelta;
        string rawTrend = rawTrendDelta > 0 ? "GROWING" : (rawTrendDelta < 0 ? "DRAINING" : "STEADY");
        string rawHeader = winMins > 0
            ? $"Total: **{FmtNum(rawTotal)}** (`{FmtSigned(rawWinDelta)}` {winLabel}, {rawWinRate:+0.0;-0.0;0.0}/hr — **{rawTrend}** | session `{FmtSigned(rawDelta)}`)"
            : $"Total: **{FmtNum(rawTotal)}** (`{FmtSigned(rawDelta)}`, {rawRate:+0.0;-0.0;0.0}/hr — **{rawTrend}**)";
        var rawLines = new List<string> { rawHeader };
        if (TryGetArr(empire, "rawBacklogItems", out var rawItems))
        {
            int n = 0;
            foreach (var it in rawItems.EnumerateArray())
            {
                if (n++ >= 5) break;
                rawLines.Add($"• {GetStr(it, "name")}: **{FmtNum(GetInt(it, "current"))}** (`{FmtSigned(GetInt(it, "delta"))}`)");
            }
        }
        fields.Add(MakeField("Depot Raw / Salvage Backlog", string.Join("\n", rawLines), true));

        int refTotal = GetInt(empire, "refinedStockTotal");
        int refDelta = GetInt(empire, "refinedStockDelta");
        double refRate = GetDbl(empire, "refinedStockRatePerHour");
        int refWinDelta = GetInt(empire, "refinedStockWindowDelta");
        double refWinRate = GetDbl(empire, "refinedStockWindowRatePerHour");
        string refHeader = winMins > 0
            ? $"Total: **{FmtNum(refTotal)}** (`{FmtSigned(refWinDelta)}` {winLabel}, {refWinRate:+0.0;-0.0;0.0}/hr | session `{FmtSigned(refDelta)}`)"
            : $"Total: **{FmtNum(refTotal)}** (`{FmtSigned(refDelta)}`, {refRate:+0.0;-0.0;0.0}/hr)";
        var refLines = new List<string> { refHeader };
        if (TryGetArr(empire, "refinedStockItems", out var refItems))
        {
            int n = 0;
            foreach (var it in refItems.EnumerateArray())
            {
                if (n++ >= 5) break;
                refLines.Add($"• {GetStr(it, "name")}: **{FmtNum(GetInt(it, "current"))}** (`{FmtSigned(GetInt(it, "delta"))}`)");
            }
        }
        fields.Add(MakeField("Depot Refined Products", string.Join("\n", refLines), true));

        string depotDesc = GetInt(empire, "depotCount") > 0
            ? $"Active Depots: **{GetInt(empire, "depotCount")}** — **{GetDbl(empire, "depotFillPct"):0.0}%** full ({FmtNum((long)GetDbl(empire, "depotSpaceUsed"))} / {FmtNum((long)GetDbl(empire, "depotCapacity"))} m³)"
            : "No active supply depot configured.";

        return MakeEmbed("Empire & Refining Overview", depotDesc, 0x38BDF8, fields);
    }

    private static JsonObject BuildDepotEmbed(JsonElement root, string? location, string filter, string? search, string sort)
    {
        if (!GetBool(root, "inGame"))
            return MakeEmbed("Station & Depot Inventory", "Not currently in game.", 0x64748B);

        if (!TryGetArr(root, "stations", out var stationsEl) || stationsEl.GetArrayLength() == 0)
            return MakeEmbed("Station & Depot Inventory", "No stations with stored materials found.", 0x38BDF8);

        var allStations = new List<JsonElement>();
        foreach (var st in stationsEl.EnumerateArray())
            allStations.Add(st);

        // Filter by location (station name, system name, or sector name)
        var matched = allStations;
        if (!string.IsNullOrEmpty(location))
        {
            matched = allStations.Where(st =>
                (GetStr(st, "name") ?? "").Contains(location, StringComparison.OrdinalIgnoreCase) ||
                (GetStr(st, "systemName") ?? "").Contains(location, StringComparison.OrdinalIgnoreCase) ||
                (GetStr(st, "sectorName") ?? "").Contains(location, StringComparison.OrdinalIgnoreCase)
            ).ToList();

            if (matched.Count == 0)
            {
                var names = string.Join(", ", allStations.Take(10).Select(st => $"`{GetStr(st, "name")}`"));
                return MakeEmbed(
                    "Station & Depot Inventory",
                    $"No station, system, or sector matched **`{location}`**.\nAvailable stations: {names}",
                    0xF59E0B);
            }
        }

        string filterLabel = filter switch
        {
            "raw" => "Raw (Ores/Crystals/Salvage)",
            "refined" => "Refined",
            "other" => "Other",
            _ => "All"
        };

        List<JsonElement> FilterAndSortItems(JsonElement st)
        {
            var list = new List<JsonElement>();
            if (!TryGetArr(st, "items", out var itemsEl)) return list;
            foreach (var it in itemsEl.EnumerateArray())
            {
                string grp = GetStr(it, "group") ?? "other";
                if (filter != "all" && !grp.Equals(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(search))
                {
                    string name = GetStr(it, "name") ?? "";
                    if (!name.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                list.Add(it);
            }

            if (sort == "volume")
                list.Sort((a, b) => GetDbl(b, "spaceM3").CompareTo(GetDbl(a, "spaceM3")));
            else if (sort == "name")
                list.Sort((a, b) => string.Compare(GetStr(a, "name"), GetStr(b, "name"), StringComparison.OrdinalIgnoreCase));
            else
                list.Sort((a, b) => GetInt(b, "count").CompareTo(GetInt(a, "count")));

            return list;
        }

        static string StationTags(JsonElement st)
        {
            var tags = new List<string>();
            if (GetBool(st, "isHomeStation")) tags.Add("Home");
            if (GetBool(st, "isActiveDepot")) tags.Add("Depot");
            if (GetBool(st, "isPlayerOutpost")) tags.Add("Outpost");
            return tags.Count > 0 ? $" [{string.Join("/", tags)}]" : "";
        }

        // Case 1: Overview mode (no location and no search, and > 1 station)
        if (string.IsNullOrEmpty(location) && string.IsNullOrEmpty(search) && matched.Count > 1)
        {
            var lines = new List<string>();
            int shown = 0;
            foreach (var st in matched)
            {
                int countForFilter = filter switch
                {
                    "raw" => GetInt(st, "rawCount"),
                    "refined" => GetInt(st, "refinedCount"),
                    "other" => GetInt(st, "otherCount"),
                    _ => GetInt(st, "totalItemCount")
                };
                if (filter != "all" && countForFilter == 0) continue;

                string name = GetStr(st, "name") ?? "Station";
                string sys = GetStr(st, "systemName") ?? "";
                string sec = GetStr(st, "sectorName") ?? "";
                string loc = !string.IsNullOrEmpty(sys) && !string.IsNullOrEmpty(sec) ? $"{sys} ({sec})" : (!string.IsNullOrEmpty(sec) ? sec : sys);
                double fillPct = GetDbl(st, "fillPct");
                long used = (long)GetDbl(st, "spaceUsed");
                long cap = (long)GetDbl(st, "capacity");

                string breakdown = filter == "all"
                    ? $"Raw: {FmtNum(GetInt(st, "rawCount"))} • Ref: {FmtNum(GetInt(st, "refinedCount"))} • Other: {FmtNum(GetInt(st, "otherCount"))}"
                    : $"{filterLabel}: **{FmtNum(countForFilter)}**";

                lines.Add($"• **{name}**{StationTags(st)} — {loc}\n  {fillPct:0.0}% ({FmtNum(used)}/{FmtNum(cap)} m³) • {breakdown}");
                shown++;
                if (shown >= 15) break;
            }

            if (lines.Count == 0)
                return MakeEmbed($"Station & Depot Inventory ({filterLabel})", $"No stations have items matching filter **{filterLabel}**.", 0x38BDF8);

            if (matched.Count > shown)
                lines.Add($"*…and {matched.Count - shown} more stations. Use `/depot location:<name>` to inspect.*");

            lines.Add("\n*Tip: `/depot location:<name> filter:raw|refined|other` or `/depot search:<item>`*");
            return MakeEmbed($"Stations & Depots ({shown} shown • {filterLabel})", string.Join("\n", lines), 0x38BDF8);
        }

        // Case 2: Detailed station view (single station or filtered/searched stations)
        var fields = new JsonArray();
        int stationsWithHits = 0;
        long grandTotal = 0;
        int maxStations = matched.Count == 1 ? 1 : 6;
        int maxItemsPerStation = matched.Count == 1 ? 22 : 8;

        foreach (var st in matched)
        {
            var items = FilterAndSortItems(st);
            if (!string.IsNullOrEmpty(search) && items.Count == 0)
                continue;

            stationsWithHits++;
            if (fields.Count >= maxStations) continue;

            string name = GetStr(st, "name") ?? "Station";
            string sys = GetStr(st, "systemName") ?? "";
            string sec = GetStr(st, "sectorName") ?? "";
            string loc = !string.IsNullOrEmpty(sys) && !string.IsNullOrEmpty(sec) ? $"{sys} / {sec}" : (!string.IsNullOrEmpty(sec) ? sec : sys);
            double fillPct = GetDbl(st, "fillPct");
            long used = (long)GetDbl(st, "spaceUsed");
            long cap = (long)GetDbl(st, "capacity");

            string fieldTitle = $"{name}{StationTags(st)} — {fillPct:0.0}% ({FmtNum(used)}/{FmtNum(cap)} m³)";
            if (!string.IsNullOrEmpty(loc))
                fieldTitle = $"{name}{StationTags(st)} ({loc}) — {fillPct:0.0}%";

            if (items.Count == 0)
            {
                fields.Add(MakeField(fieldTitle, $"No items matching **{filterLabel}**.", false));
                continue;
            }

            var itemLines = new List<string>();
            int totalUnits = 0;
            foreach (var it in items) totalUnits += GetInt(it, "count");
            grandTotal += totalUnits;

            foreach (var it in items.Take(maxItemsPerStation))
            {
                string itName = GetStr(it, "name") ?? "Unknown";
                int cnt = GetInt(it, "count");
                double m3 = GetDbl(it, "spaceM3");
                string grpTag = filter == "all" ? $" `[{GetStr(it, "group")}]`" : "";
                string line = sort == "volume"
                    ? $"• **{itName}**: {FmtNum(cnt)} ({m3:0.#} m³){grpTag}"
                    : $"• **{itName}**: {FmtNum(cnt)}{grpTag}";
                if (itemLines.Sum(l => l.Length + 1) + line.Length > 960)
                    break;
                itemLines.Add(line);
            }

            if (items.Count > itemLines.Count)
                itemLines.Add($"*…+{items.Count - itemLines.Count} more ({FmtNum(totalUnits)} total units)*");

            fields.Add(MakeField(fieldTitle, string.Join("\n", itemLines), false));
        }

        if (fields.Count == 0)
        {
            return MakeEmbed(
                "Station & Depot Inventory",
                $"No items found matching{(search != null ? $" **`{search}`**" : "")} ({filterLabel}).",
                0xF59E0B);
        }

        string title = !string.IsNullOrEmpty(search)
            ? $"Depot Search: \"{search}\" ({filterLabel})"
            : (matched.Count == 1
                ? $"{GetStr(matched[0], "name")}{StationTags(matched[0])} ({filterLabel})"
                : $"Stations matching \"{location}\" ({filterLabel})");

        string desc = !string.IsNullOrEmpty(search)
            ? $"Found across **{stationsWithHits}** station(s) — **{FmtNum(grandTotal)}** total units."
            : (matched.Count == 1
                ? $"Storage: **{GetDbl(matched[0], "fillPct"):0.0}%** ({FmtNum((long)GetDbl(matched[0], "spaceUsed"))} / {FmtNum((long)GetDbl(matched[0], "capacity"))} m³) • Sort: `{sort}`"
                : $"Showing {fields.Count} of {stationsWithHits} matching station(s) • Sort: `{sort}`");

        return MakeEmbed(title, desc, 0x38BDF8, fields);
    }

    private static JsonObject BuildTourPreviewEmbed(JsonElement draft)
    {
        var lines = new List<string>();
        long totalCost = 0, cap = 0;
        int totalJumps = 0, totalUnits = 0;
        if (TryGetObj(draft, "plan", out var plan))
        {
            totalCost = GetLong(plan, "totalCost");
            cap = GetLong(plan, "creditCap");
            totalJumps = GetInt(plan, "totalJumps");
            totalUnits = GetInt(plan, "totalUnits");
            if (TryGetArr(plan, "stops", out var stops))
            {
                int i = 0;
                foreach (var stop in stops.EnumerateArray())
                {
                    i++;
                    int leg = GetInt(stop, "legJumps");
                    string legTag = leg == 0 ? "same system" : $"{leg} jump{(leg == 1 ? "" : "s")}";
                    string restock = GetBool(stop, "stockMayRefresh") ? " · may restock" : string.Empty;
                    bool scout = GetBool(stop, "scout");
                    bool enRoute = scout && GetBool(stop, "enRoute");
                    lines.Add($"**{i}. {GetStr(stop, "stationName")}** ({GetStr(stop, "systemName")}, {legTag}{restock}{(enRoute ? " · on the way" : scout ? " · scout" : string.Empty)})");
                    if (enRoute)
                        lines.Add($"  - On the way: stock unknown; buys only at or below the planned price, then skips stops it no longer needs{(GetBool(stop, "seenBefore") ? " (seen here before)" : string.Empty)}");
                    else if (scout)
                        lines.Add($"  - Scouting: stock unknown; buys matching items under the cap{(GetBool(stop, "seenBefore") ? " (seen here before)" : string.Empty)}");
                    if (TryGetArr(stop, "purchases", out var buys))
                    {
                        foreach (var b in buys.EnumerateArray())
                            lines.Add($"  - {GetInt(b, "quantity")}× {GetStr(b, "displayName")} @ ${FmtNum(GetLong(b, "unitCost"))} = ${FmtNum(GetLong(b, "total"))}");
                    }
                }
            }
            if (TryGetArr(plan, "warnings", out var warns))
            {
                foreach (var w in warns.EnumerateArray())
                    if (w.ValueKind == JsonValueKind.String) lines.Add($"⚠ {w.GetString()}");
            }
        }
        int scoutStops = plan.ValueKind == JsonValueKind.Object ? GetInt(plan, "scoutStops") : 0;
        int enRouteStops = plan.ValueKind == JsonValueKind.Object ? GetInt(plan, "enRouteStops") : 0;
        int shortfallScouts = scoutStops - enRouteStops;
        lines.Insert(0, $"**{totalUnits} item(s) planned**{(shortfallScouts > 0 ? $" + **{shortfallScouts} scouting stop(s)**" : string.Empty)}{(enRouteStops > 0 ? $" + **{enRouteStops} check(s) on the way**" : string.Empty)} · **{totalJumps} jump(s)** · **${FmtNum(totalCost)}** of a **${FmtNum(cap)}** cap · you have ${FmtNum(GetLong(draft, "credits"))}");
        lines.Add("*Nothing travels or buys until you press Confirm. The draft expires in 10 minutes.*");
        return MakeEmbed($"Shopping Tour Preview — {Truncate(GetStr(draft, "summary", "Shopping tour"), 200)}", Truncate(string.Join("\n", lines), 4000), 0x38BDF8);
    }

    private static JsonObject BuildCraftOrderEmbed(JsonElement order, JsonElement? queue = null)
    {
        string state = GetStr(order, "state", "Running");
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(GetStr(order, "summary"));
        if (TryGetArr(order, "tasks", out var tasks))
        {
            sb.AppendLine();
            int shown = 0;
            foreach (var t in tasks.EnumerateArray())
            {
                if (shown++ >= 12) { sb.AppendLine($"+{tasks.GetArrayLength() - 12} more task(s)"); break; }
                string detail = GetStr(t, "progress");
                if (string.IsNullOrEmpty(detail)) detail = GetStr(t, "waiting");
                sb.AppendLine($"- **{GetStr(t, "state")}** {GetStr(t, "name")}{(string.IsNullOrEmpty(detail) ? "" : $" *({detail})*")}");
            }
        }
        if (queue.HasValue) AppendCraftQueue(sb, queue.Value);
        int color = state switch { "Completed" => 0x22C55E, "Paused" => 0xF59E0B, "Stopped" => 0x94A3B8, _ => 0x3B82F6 };
        string title = GetStr(order, "event") == "queueStarted" ? "Craft Order Started from the Queue" : $"Craft Order {state}";
        return MakeEmbed($"{title} — {GetInt(order, "quantity")}× {GetStr(order, "label")}", Truncate(sb.ToString(), 4000), color);
    }

    private static JsonObject BuildCraftQueueEmbed(JsonElement queue)
    {
        var sb = new System.Text.StringBuilder();
        AppendCraftQueue(sb, queue);
        bool paused = GetBool(queue, "paused");
        return MakeEmbed(paused ? "Craft Queue Paused" : "Craft Queue", Truncate(sb.ToString().Trim(), 4000), paused ? 0xF59E0B : 0x94A3B8);
    }

    private static void AppendCraftQueue(System.Text.StringBuilder sb, JsonElement queue)
    {
        int count = GetInt(queue, "count");
        string reason = GetStr(queue, "holdReason");
        if (count == 0 && string.IsNullOrEmpty(reason)) return;
        sb.AppendLine();
        sb.AppendLine($"**Queue ({count}/{GetInt(queue, "max")}){(GetBool(queue, "paused") ? ", paused" : "")}**");
        if (!string.IsNullOrEmpty(reason)) sb.AppendLine($"*{reason}*");
        if (TryGetArr(queue, "items", out var items))
        {
            foreach (var q in items.EnumerateArray())
                sb.AppendLine($"{GetInt(q, "position")}. {GetStr(q, "text")} · quoted {FmtNum(GetLong(q, "previewFees"))} cr · from {GetStr(q, "source")}");
        }
    }

    private static JsonArray? CraftOrderButtons(JsonElement? order, JsonElement? queue = null)
    {
        string state = order.HasValue ? GetStr(order.Value, "state") : "";
        var rows = new JsonArray();
        var buttons = new List<JsonObject>();
        if (state == "Paused") buttons.Add(DiscordGateway.MakeButton("Resume", "em:craft_resume", 3));
        if (state == "Running" || state == "Paused") buttons.Add(DiscordGateway.MakeButton("Stop order", "em:craft_stop", 4));
        if (queue.HasValue)
        {
            var q = queue.Value;
            int count = GetInt(q, "count");
            if (GetBool(q, "paused") && state != "Paused")
                buttons.Add(DiscordGateway.MakeButton(GetBool(q, "canAcceptFees") ? $"Resume queue (accept {FmtNum(GetLong(q, "heldFees"))} cr)" : "Resume queue", "em:craft_resume", 3));
            else if (!GetBool(q, "paused") && count > 0)
                buttons.Add(DiscordGateway.MakeButton("Pause queue", "em:craft_qpause", 2));
        }
        if (buttons.Count > 0) rows.Add(DiscordGateway.MakeActionRow(buttons.ToArray()));
        if (queue.HasValue && TryGetArr(queue.Value, "items", out var items) && items.GetArrayLength() > 0)
        {
            var remove = new List<JsonObject>();
            foreach (var item in items.EnumerateArray())
            {
                if (remove.Count >= 5) break;
                remove.Add(DiscordGateway.MakeButton($"Remove #{GetInt(item, "position")}", $"em:craft_qremove:{GetStr(item, "id")}", 2));
            }
            rows.Add(DiscordGateway.MakeActionRow(remove.ToArray()));
        }
        return rows.Count == 0 ? null : rows;
    }

    /// <summary>Summary only (shortages and totals); the full table lives in the Web UI and the in-game overlay.</summary>
    private static JsonObject BuildCraftPlanEmbed(JsonElement plan)
    {
        string label = TryGetObj(plan, "target", out var target) ? GetStr(target, "label", "Craft plan") : "Craft plan";
        bool feasible = GetBool(plan, "feasible");
        var sb = new System.Text.StringBuilder();
        if (TryGetObj(plan, "summary", out var summary) && summary.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in lines.EnumerateArray())
            {
                string text = line.ValueKind == JsonValueKind.String ? line.GetString() ?? "" : "";
                if (text.Length == 0) continue;
                if (sb.Length + text.Length > 3800) { sb.AppendLine("…"); break; }
                sb.AppendLine(text);
            }
        }
        sb.AppendLine();
        sb.Append(GetBool(plan, "canStart")
            ? "_Planning changed nothing. **Start order** lets ECHO run the jobs and shipments. Full table: Craft Planner tab in EchoMonitor._"
            : "_Planning changed nothing in the game. Full table: Craft Planner tab in EchoMonitor._");
        return MakeEmbed($"Craft Plan — {label}", sb.ToString(), feasible ? 0x22C55E : 0xF59E0B);
    }

    private static JsonObject MakeEmbed(string title, string? description, int color, JsonArray? fields = null)
    {
        var embed = new JsonObject
        {
            ["title"] = title,
            ["color"] = color,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrEmpty(description))
            embed["description"] = description;
        if (fields != null && fields.Count > 0)
            embed["fields"] = fields;
        return embed;
    }

    private static JsonObject MakeField(string name, string value, bool inline) => new()
    {
        ["name"] = name,
        ["value"] = string.IsNullOrEmpty(value) ? "-" : value,
        ["inline"] = inline
    };

    // --- JSON & Formatting Helpers ---

    private static bool TryGetObj(JsonElement el, string prop, out JsonElement obj)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out obj) && obj.ValueKind == JsonValueKind.Object)
            return true;
        obj = default;
        return false;
    }

    private static bool TryGetArr(JsonElement el, string prop, out JsonElement arr)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out arr) && arr.ValueKind == JsonValueKind.Array)
            return true;
        arr = default;
        return false;
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "")
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString() ?? fallback;
        return fallback;
    }

    private static bool GetBool(JsonElement el, string prop)
    {
        return el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;
    }

    private static int GetInt(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            return n;
        return 0;
    }

    private static long GetLong(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n))
            return n;
        return 0;
    }

    private static double GetDbl(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d))
            return d;
        return 0.0;
    }

    private static string FmtNum(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    private static string FmtSigned(long n) => n >= 0 ? $"+{n:N0}" : $"{n:N0}";

    private static string FmtPct(double cur, double max)
    {
        if (max <= 0) return "N/A";
        double pct = Math.Clamp((cur / max) * 100.0, 0.0, 100.0);
        return $"{pct:0}%";
    }

    private static string FmtHours(double hours)
    {
        int totalMins = (int)(Math.Max(0, hours) * 60.0);
        int h = totalMins / 60;
        int m = totalMins % 60;
        return h > 0 ? $"{h}h {m}m" : $"{m}m";
    }

    private static string Truncate(string s, int maxLen) =>
        string.IsNullOrEmpty(s) || s.Length <= maxLen ? s : s[..maxLen];

    private static string StripRichText(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return Regex.Replace(s, "<[^>]+>", string.Empty).Trim();
    }

    private static (string Name, string Rarity, int ItemLevel, string StatsSig) BuildModuleKey(JsonElement mod)
    {
        string name = GetStr(mod, "name");
        string rarity = GetStr(mod, "rarity");
        int ilvl = GetInt(mod, "itemLevel");

        var parts = new List<string>();
        if (TryGetArr(mod, "substats", out var subs))
        {
            foreach (var s in subs.EnumerateArray())
            {
                if (s.ValueKind == JsonValueKind.String)
                    parts.Add("S:" + (s.GetString() ?? string.Empty));
            }
        }
        if (TryGetArr(mod, "aspects", out var aspects))
        {
            foreach (var a in aspects.EnumerateArray())
            {
                parts.Add("A:" + GetStr(a, "name") + ":" + GetStr(a, "description"));
            }
        }

        return (name, rarity, ilvl, string.Join("|", parts));
    }
}
