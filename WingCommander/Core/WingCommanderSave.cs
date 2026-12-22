using System;
using System.Collections.Generic;
using LightJson;

namespace WingCommander.Core;

public sealed class WingCommanderLoadoutRanks
{
    public string Name;
    public int Index = -1;
    public Dictionary<string, int> Ranks = new Dictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>
/// Wing Commander state as stored under <c>"fleetSkillsWingCommander"</c> inside the commander's JSON.
/// Vanilla never reads this key, so a save written with the mod loads in vanilla with the tree's points refunded.
/// </summary>
public sealed class WingCommanderSaveData
{
    public int Version = WingCommanderCatalog.SaveVersion;
    public int MasteryLevel;
    public double MasteryXp;
    public bool Locked;
    public Dictionary<string, int> Ranks = new Dictionary<string, int>(StringComparer.Ordinal);
    public List<WingCommanderLoadoutRanks> Loadouts = new List<WingCommanderLoadoutRanks>();
}

/// <summary>Pure LightJson helpers that move the Wing Commander tree out of, and back into, vanilla shapes.</summary>
public static class WingCommanderSave
{
    public static JsonObject ToJson(WingCommanderSaveData data)
    {
        var loadouts = new JsonArray();
        foreach (var loadout in data.Loadouts)
        {
            loadouts.Add(new JsonObject
            {
                ["name"] = loadout.Name,
                ["index"] = loadout.Index,
                ["ranks"] = RanksToJson(loadout.Ranks),
            });
        }

        return new JsonObject
        {
            ["version"] = WingCommanderCatalog.SaveVersion,
            ["masteryLevel"] = data.MasteryLevel,
            ["masteryXp"] = data.MasteryXp,
            ["locked"] = data.Locked,
            ["ranks"] = RanksToJson(data.Ranks),
            ["loadouts"] = loadouts,
        };
    }

    /// <summary>
    /// What <c>CaptainData.ToJson</c> stores under the namespaced key. A raw key still stashed from load always wins:
    /// it is only there while the restore has not finished, and then the live tree (if any) is partial. Otherwise
    /// the stripped live tree is written while the feature is active. <see cref="JsonValue.Null"/> writes nothing.
    /// </summary>
    public static JsonValue ChooseSavedKey(WingCommanderSaveData stripped, bool active, JsonValue stashed)
    {
        if (!stashed.IsNull) return stashed;
        if (stripped != null && active) return ToJson(stripped);
        return JsonValue.Null;
    }

    /// <summary>
    /// True when the saved key was written by a newer Wing Commander (issue #44, M8). It is then kept unchanged and the
    /// tree stays off for that commander, instead of being rewritten as this build's format.
    /// </summary>
    public static bool IsNewerFormat(JsonValue json)
        => json.IsJsonObject && json["version"].IsNumber && json["version"].AsNumber > WingCommanderCatalog.SaveVersion;

    /// <summary>Reads the namespaced key. Returns null when it is missing or not an object.</summary>
    public static WingCommanderSaveData FromJson(JsonValue json)
    {
        if (!json.IsJsonObject) return null;
        var data = new WingCommanderSaveData
        {
            Version = json["version"].IsNumber ? json["version"].AsInteger : WingCommanderCatalog.SaveVersion,
            MasteryLevel = json["masteryLevel"].IsNumber ? Math.Max(0, Math.Min(100, json["masteryLevel"].AsInteger)) : 0,
            MasteryXp = json["masteryXp"].IsNumber ? Math.Max(0.0, json["masteryXp"].AsNumber) : 0.0,
            Locked = json["locked"].IsBoolean && json["locked"].AsBoolean,
            Ranks = RanksFromJson(json["ranks"]),
        };
        if (data.MasteryLevel >= 100) data.MasteryXp = 0.0;

        var loadouts = json["loadouts"].AsJsonArray;
        if (loadouts != null)
        {
            foreach (var item in loadouts)
            {
                if (!item.IsJsonObject || !item["name"].IsString) continue;
                data.Loadouts.Add(new WingCommanderLoadoutRanks
                {
                    Name = item["name"].AsString,
                    Index = item["index"].IsNumber ? item["index"].AsInteger : -1,
                    Ranks = RanksFromJson(item["ranks"]),
                });
            }
        }
        return data;
    }

    /// <summary>
    /// Removes every Wing Commander entry from a vanilla <c>CaptainData</c> JSON object: from the
    /// <c>skillTrees</c> array and from each <c>loadouts[].skillTrees[]</c> array. Returns what was removed,
    /// or null when the JSON held no Wing Commander tree.
    /// </summary>
    public static WingCommanderSaveData Strip(JsonObject captainJson)
    {
        if (captainJson == null) return null;
        WingCommanderSaveData data = null;

        var trees = captainJson["skillTrees"].AsJsonArray;
        if (trees != null)
        {
            for (int i = trees.Count - 1; i >= 0; i--)
            {
                var tree = trees[i];
                if (!IsWingCommanderEntry(tree, "skilltree")) continue;
                trees.Remove(i);
                if (data != null) continue; // a duplicate entry: keep the first one vanilla would have read
                data = new WingCommanderSaveData
                {
                    MasteryLevel = tree["masteryLevel"].IsNumber ? Math.Max(0, Math.Min(100, tree["masteryLevel"].AsInteger)) : 0,
                    MasteryXp = tree["masteryXp"].IsNumber ? Math.Max(0.0, tree["masteryXp"].AsNumber) : 0.0,
                    Locked = tree["locked"].IsBoolean && tree["locked"].AsBoolean,
                    Ranks = RanksFromNodeArray(tree["skillNodes"]),
                };
            }
        }

        var loadouts = captainJson["loadouts"].AsJsonArray;
        var loadoutRanks = new List<WingCommanderLoadoutRanks>();
        if (loadouts != null)
        {
            for (int li = 0; li < loadouts.Count; li++)
            {
                var loadout = loadouts[li];
                if (!loadout.IsJsonObject) continue;
                var loadoutTrees = loadout["skillTrees"].AsJsonArray;
                if (loadoutTrees == null) continue;
                for (int i = loadoutTrees.Count - 1; i >= 0; i--)
                {
                    var entry = loadoutTrees[i];
                    if (!IsWingCommanderEntry(entry, "skillTree")) continue;
                    loadoutTrees.Remove(i);
                    loadoutRanks.Add(new WingCommanderLoadoutRanks
                    {
                        Name = loadout["name"].AsString,
                        Index = li,
                        Ranks = RanksFromNodeArray(entry["skillData"]),
                    });
                }
            }
        }

        if (data == null && loadoutRanks.Count == 0) return null;
        data ??= new WingCommanderSaveData { Locked = true };
        loadoutRanks.Sort((a, b) => a.Index.CompareTo(b.Index));
        data.Loadouts = loadoutRanks;
        return data;
    }

    /// <summary>Vanilla <c>SkillTreeData</c> JSON for the tree, for <c>SkillTreeData.FromJson</c>.</summary>
    public static JsonObject ToVanillaTreeJson(WingCommanderSaveData data, IReadOnlyDictionary<string, int> ranks)
    {
        return new JsonObject
        {
            { "skilltree", WingCommanderCatalog.TreeId },
            { "skillNodes", ToVanillaNodeArray(ranks) },
            { "masteryXp", data.MasteryLevel >= 100 ? 0.0 : data.MasteryXp },
            { "masteryLevel", data.MasteryLevel },
            { "locked", data.Locked },
        };
    }

    /// <summary>Vanilla <c>SkillNodeData</c> JSON array (<c>{ skill, currentPoints }</c>), catalog order.</summary>
    public static JsonArray ToVanillaNodeArray(IReadOnlyDictionary<string, int> ranks)
    {
        var array = new JsonArray();
        if (ranks == null) return array;
        foreach (var node in WingCommanderCatalog.Nodes)
        {
            if (ranks.TryGetValue(node.Id, out int r) && r > 0)
                array.Add(new JsonObject { { "skill", node.Identifier }, { "currentPoints", r } });
        }
        return array;
    }

    private static bool IsWingCommanderEntry(JsonValue entry, string key)
    {
        return entry.IsJsonObject && entry[key].IsString && entry[key].AsString == WingCommanderCatalog.TreeId;
    }

    private static JsonObject RanksToJson(Dictionary<string, int> ranks)
    {
        var obj = new JsonObject();
        if (ranks == null) return obj;
        foreach (var node in WingCommanderCatalog.Nodes)
        {
            if (ranks.TryGetValue(node.Id, out int r) && r > 0)
                obj[node.Id] = r;
        }
        return obj;
    }

    private static Dictionary<string, int> RanksFromJson(JsonValue json)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        var obj = json.AsJsonObject;
        if (obj == null) return ranks;
        foreach (var kv in obj)
        {
            string id = WingCommanderCatalog.ToNodeId(kv.Key);
            if (id == null || !kv.Value.IsNumber) continue;
            int r = kv.Value.AsInteger;
            if (r > 0) ranks[id] = r;
        }
        return ranks;
    }

    private static Dictionary<string, int> RanksFromNodeArray(JsonValue json)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        var array = json.AsJsonArray;
        if (array == null) return ranks;
        foreach (var item in array)
        {
            if (!item.IsJsonObject || !item["skill"].IsString || !item["currentPoints"].IsNumber) continue;
            string id = WingCommanderCatalog.ToNodeId(item["skill"].AsString);
            int r = item["currentPoints"].AsInteger;
            if (id == null || r <= 0) continue;
            ranks.TryGetValue(id, out int existing);
            ranks[id] = existing + r;
        }
        return ranks;
    }
}
