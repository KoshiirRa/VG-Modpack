using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Behaviour.Crew;
using LightJson;
using Source.Personnel;
using Source.Player;
using WingCommander.Core;

namespace WingCommander.Runtime;

/// <summary>
/// Commander-side state: the Wing Commander <see cref="SkillTreeData"/> lives in <c>CaptainData.skillTrees</c>
/// like any vanilla tree (so respec, loadouts and the point pool work natively), but it is moved out of the
/// vanilla JSON on save and rebuilt from <c>"fleetSkillsWingCommander"</c> on load.
/// </summary>
internal static class WingCommanderState
{
    private sealed class Box
    {
        public JsonValue Value;
    }

    // Raw saved key per commander, re-emitted unchanged when the tree is disabled or could not be rebuilt.
    private static readonly ConditionalWeakTable<CaptainData, Box> Stash = new ConditionalWeakTable<CaptainData, Box>();

    public static bool Active => Plugin.Active && WingCommanderTree.IsRegistered;

    public static SkillTreeData DataOf(CaptainData captain)
    {
        if (!Active || captain == null) return null;
        return captain.GetSkillTreeData(WingCommanderTree.Tree);
    }

    public static SkillTreeData CommanderData => DataOf(GamePlayer.current?.commander);

    public static int Rank(SkillTreeData data, string nodeId)
    {
        if (data == null || data.locked) return 0;
        var node = WingCommanderTree.Node(nodeId);
        return node == null ? 0 : data.GetCurrentPoints(node);
    }

    public static int Rank(string nodeId) => Rank(CommanderData, nodeId);

    public static int MasteryLevel(SkillTreeData data) => data == null || data.locked ? 0 : data.masteryLevel;

    /// <summary>
    /// Adds the (locked until Level 10) tree to a commander that has none, such as a new game. Skipped while a
    /// saved key is still stashed (its load failed), so the next save writes that key back instead of an empty tree.
    /// </summary>
    public static void EnsureTree(CaptainData commander, bool locked)
    {
        if (!Active || commander == null) return;
        if (commander.GetSkillTreeData(WingCommanderTree.Tree) != null) return;
        if (Stash.TryGetValue(commander, out _)) return;
        commander.skillTrees.Add(new SkillTreeData(WingCommanderTree.Tree, locked));
    }

    /// <summary>Unlocks the tree once Personal Fleet is unlocked (Level 10), including on existing saves.</summary>
    public static bool TryUnlock(GamePlayer player)
    {
        var data = DataOf(player?.commander);
        if (data == null || !data.locked || !PersonalFleet.IsUnlocked(player)) return false;
        data.Unlock();
        Plugin.Debug("Wing Commander unlocked (Personal Fleet available).");
        return true;
    }

    /// <summary>Postfix of <c>GamePlayer.LoadCrewSection</c>: rebuilds the tree and its loadout entries.</summary>
    public static void OnCommanderLoaded(GamePlayer player, JsonValue crewJson)
    {
        CaptainData commander = player?.commander;
        if (commander == null) return;

        JsonValue raw = JsonValue.Null;
        if (crewJson.IsJsonObject && crewJson["commander"].IsJsonObject)
            raw = crewJson["commander"][WingCommanderCatalog.SaveKey];
        if (!raw.IsNull)
            Stash.AddOrUpdate(commander, new Box { Value = raw });

        if (!Active)
        {
            if (!raw.IsNull) Plugin.Debug("Wing Commander is disabled; its saved data is kept untouched.");
            return;
        }

        if (WingCommanderSave.IsNewerFormat(raw))
        {
            // Kept stashed: the next save writes it back exactly, and EnsureTree adds no empty tree meanwhile.
            Plugin.Log.LogWarning("Wing Commander: this commander's ranks were saved by a newer Wing Commander. They are kept unchanged and the tree is off until you update.");
            return;
        }

        // Build the whole restore first and change the commander only once nothing more can fail. Until then the raw
        // key stays stashed, and the next save writes it back unchanged (issue #44, H8).
        WingCommanderSaveData saved = WingCommanderSave.FromJson(raw) ?? new WingCommanderSaveData();
        bool unlocked = PersonalFleet.IsUnlocked(player);
        saved.Locked = !unlocked;

        // Count the other trees only: the Wing Commander tree is left out of what they leave free.
        int available = commander.GetSkillPoints() - InvestedOutsideTree(commander);
        var ranks = WingCommanderCatalog.ClampToBudget(saved.Ranks, unlocked ? available : 0, out int refunded);

        SkillTreeData tree = SkillTreeData.FromJson(WingCommanderSave.ToVanillaTreeJson(saved, ranks));
        if (tree == null) throw new InvalidOperationException("the saved Wing Commander tree could not be rebuilt");

        var staged = new List<KeyValuePair<LoadoutData, List<SkillNodeData>>>();
        foreach (var entry in saved.Loadouts)
        {
            LoadoutData loadout = FindLoadout(commander, entry);
            if (loadout == null) continue;
            int others = 0;
            foreach (var kv in loadout.skills)
            {
                if (kv.Key == WingCommanderCatalog.TreeId || kv.Value == null) continue;
                foreach (var node in kv.Value)
                    if (node != null) others += node.currentPoints;
            }
            var loadoutRanks = WingCommanderCatalog.ClampToBudget(entry.Ranks, unlocked ? commander.GetSkillPoints() - others : 0, out _);
            var nodes = new List<SkillNodeData>();
            foreach (JsonValue item in WingCommanderSave.ToVanillaNodeArray(loadoutRanks))
            {
                var node = SkillNodeData.FromJson(tree, item);
                if (node != null) nodes.Add(node);
            }
            staged.Add(new KeyValuePair<LoadoutData, List<SkillNodeData>>(loadout, nodes));
        }

        commander.skillTrees.RemoveAll(t => t?.skilltree == WingCommanderTree.Tree);
        commander.skillTrees.Add(tree);
        foreach (var kv in staged)
            kv.Key.skills[WingCommanderCatalog.TreeId] = kv.Value;

        Stash.Remove(commander);
        if (refunded > 0)
            Plugin.Log.LogInfo($"Wing Commander: {refunded} saved point(s) did not fit the available Commander skill points and were refunded.");
        Plugin.Debug($"Loaded Wing Commander: {WingCommanderCatalog.TotalPoints(ranks)} point(s), mastery {tree.masteryLevel}, {staged.Count} loadout(s), locked={tree.locked}.");
    }

    private static int InvestedOutsideTree(CaptainData commander)
    {
        int invested = commander.GetInvestedSkillPoints();
        var existing = commander.GetSkillTreeData(WingCommanderTree.Tree);
        return existing == null ? invested : invested - existing.GetInvestedSkillPoints();
    }

    /// <summary>Postfix of <c>CaptainData.ToJson</c>: keeps vanilla JSON free of the tree and stores it under our key.</summary>
    public static void OnCaptainSaved(CaptainData captain, JsonValue result)
    {
        JsonObject json = result.AsJsonObject;
        if (json == null) return;

        // Always strip by name, so a vanilla game can never meet an unknown tree in skillTrees or loadouts.
        WingCommanderSaveData stripped = WingCommanderSave.Strip(json);
        JsonValue stashed = captain != null && Stash.TryGetValue(captain, out var box) ? box.Value : JsonValue.Null;
        JsonValue key = WingCommanderSave.ChooseSavedKey(stripped, Active, stashed);
        if (!key.IsNull) json[WingCommanderCatalog.SaveKey] = key;
    }

    private static LoadoutData FindLoadout(CaptainData commander, WingCommanderLoadoutRanks entry)
    {
        var loadouts = commander.loadouts;
        if (entry.Index >= 0 && entry.Index < loadouts.Count && loadouts[entry.Index]?.name == entry.Name)
            return loadouts[entry.Index];
        if (entry.Name != null)
        {
            foreach (var loadout in loadouts)
                if (loadout?.name == entry.Name) return loadout;
        }
        return null;
    }
}
