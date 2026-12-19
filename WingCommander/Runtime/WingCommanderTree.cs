using System;
using System.Collections.Generic;
using System.Linq;
using Behaviour.Crew;
using HarmonyLib;
using Source.Personnel;
using UnityEngine;
using WingCommander.Core;
using Object = UnityEngine.Object;

namespace WingCommander.Runtime;

/// <summary>
/// Builds the Wing Commander <see cref="Skilltree"/> at runtime from a clone of a vanilla tree prefab and
/// registers it in <c>Skilltree.allTrees</c>. No game asset is modified.
/// </summary>
internal static class WingCommanderTree
{
    private const string TemplateTree = "Leadership";

    private static readonly System.Reflection.FieldInfo AllTreesField = AccessTools.Field(typeof(Skilltree), "allTrees");

    private static Dictionary<string, Skilltree> AllTrees() => AllTreesField?.GetValue(null) as Dictionary<string, Skilltree>;

    private static GameObject _holder;
    private static Dictionary<string, SkilltreeNode> _nodes = new Dictionary<string, SkilltreeNode>(StringComparer.Ordinal);

    public static Skilltree Tree { get; private set; }
    public static Skilltree MiningTree { get; private set; }
    public static Skilltree SalvagingTree { get; private set; }

    public static bool IsRegistered => Tree != null && Skilltree.Get(WingCommanderCatalog.TreeId) == Tree;

    public static bool IsOurs(Skilltree tree) => tree != null && Tree != null && tree == Tree;

    public static SkilltreeNode Node(string id)
    {
        _nodes.TryGetValue(id, out var node);
        return node;
    }

    /// <summary>Builds the tree once and (re)registers it. Safe to call after every <c>Skilltree.LoadAll</c>.</summary>
    public static void EnsureRegistered()
    {
        var trees = AllTrees();
        if (trees == null || trees.Count == 0) return; // vanilla trees not loaded yet

        MiningTree = Skilltree.Get(SkillTreeData.GetSpecializationTreeName(CommanderSpecialization.Mining));
        SalvagingTree = Skilltree.Get(SkillTreeData.GetSpecializationTreeName(CommanderSpecialization.Salvaging));

        if (Tree == null)
            Tree = Build();
        if (Tree == null) return;

        trees[WingCommanderCatalog.TreeId] = Tree;
        RefreshTooltipValues();
        Plugin.Debug($"Registered the {WingCommanderCatalog.TreeId} tree ({_nodes.Count} nodes, {Tree.maxPoints} ranks).");
    }

    private static Skilltree Build()
    {
        Skilltree template = Skilltree.Get(TemplateTree) ?? Skilltree.all.FirstOrDefault(t => t != null && t.name != WingCommanderCatalog.TreeId);
        if (template == null)
        {
            Plugin.Log.LogError("No vanilla skill tree to clone; Wing Commander is inactive.");
            return null;
        }

        // Clone under an inactive holder so no component on the copy wakes up before its children are replaced.
        _holder = new GameObject("WingCommanderTreeHolder");
        _holder.SetActive(false);
        Object.DontDestroyOnLoad(_holder);

        GameObject clone = Object.Instantiate(template.gameObject, _holder.transform, false);
        clone.name = WingCommanderCatalog.TreeId;
        for (int i = clone.transform.childCount - 1; i >= 0; i--)
            Object.DestroyImmediate(clone.transform.GetChild(i).gameObject);

        var tree = clone.GetComponent<Skilltree>();
        SetArrayProperty(tree, nameof(Skilltree.passiveMasteryBonusses));
        SetArrayProperty(tree, nameof(Skilltree.milestonesMastery));

        _nodes = new Dictionary<string, SkilltreeNode>(StringComparer.Ordinal);
        Sprite fallbackIcon = template.allNodes.FirstOrDefault(n => n != null && n.icon != null)?.icon;
        foreach (var def in WingCommanderCatalog.Nodes)
        {
            var go = new GameObject(def.Id);
            go.transform.SetParent(clone.transform, false);
            var node = go.AddComponent<SkilltreeNode>();
            node.icon = FindIcon(def) ?? fallbackIcon;
            node.availableForCrew = Profession.None; // officers never roll these nodes
            node.tier = def.Tier;
            node.row = def.Row;
            node.maxSkillPoints = def.MaxRanks;
            node.requiredPointsInTree = def.RequiredPoints;
            node.requiredPointsTotal = 0;
            node.requiredNode = null;
            node.exclusiveNodes = new List<SkilltreeNode>();
            node.abilities = new List<Behaviour.Ability.AbstractAbility>();
            node.customBase = 0f;
            node.isCustomPercentage = def.IsPercent;
            node.customIncrease = def.PerRank;
            _nodes[def.Id] = node;
        }

        _holder.SetActive(true);
        tree.Initialize();
        return tree;
    }

    /// <summary>Re-applies scaled per-rank values so tooltips match the current config.</summary>
    public static void RefreshTooltipValues()
    {
        if (Plugin.Settings == null) return;
        foreach (var def in WingCommanderCatalog.Nodes)
        {
            var node = Node(def.Id);
            if (node != null)
                node.customIncrease = WingCommanderStrings.TooltipPerRank(def, Plugin.Settings.Scale, Plugin.Settings.OversightShare);
        }
    }

    private static Sprite FindIcon(WingCommanderNodeDef def)
    {
        foreach (string source in def.IconSources)
        {
            foreach (var tree in Skilltree.all)
            {
                if (tree == null || tree == Tree) continue;
                var node = tree.GetNode(source);
                if (node != null && node.icon != null) return node.icon;
            }
        }
        return null;
    }

    private static void SetArrayProperty(Skilltree tree, string property)
    {
        var setter = AccessTools.PropertySetter(typeof(Skilltree), property);
        setter?.Invoke(tree, new object[] { Array.Empty<GameObject>() });
    }
}
