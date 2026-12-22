using System;
using System.Collections.Generic;
using System.Linq;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Spacestation;

namespace CustomOutposts.Core;

/// <summary>
/// Central registry for all custom outpost types.
/// Keeps enum-ID and string-ID lookups O(1) and handles placement-cap checks and localization keys.
/// </summary>
public static class CustomOutpostRegistry
{
    public const string SaveJsonKey = "customOutpostType";
    public const int FirstCustomEnumId = 100;

    private static readonly Dictionary<PlayerStationType, CustomOutpostDefinition> ByType = new();
    private static readonly Dictionary<string, CustomOutpostDefinition> ById = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<CustomOutpostDefinition> Ordered = new();

    public static IReadOnlyList<CustomOutpostDefinition> All => Ordered;

    public static void Register(CustomOutpostDefinition definition)
    {
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (string.IsNullOrWhiteSpace(definition.Id))
            throw new ArgumentException("CustomOutpostDefinition.Id cannot be empty.", nameof(definition));
        if ((int)definition.StationType < FirstCustomEnumId)
            throw new ArgumentException($"CustomOutpostDefinition.StationType must be >= {FirstCustomEnumId}.", nameof(definition));

        // The save stores the string id and the game uses the enum, so one id must always map to one enum and back
        // (issue #44, L3). Re-registering the same pair replaces it; any other overlap is refused and changes nothing.
        if (ByType.TryGetValue(definition.StationType, out var sameType)
            && !string.Equals(sameType.Id, definition.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Outpost type {(int)definition.StationType} is already registered as '{sameType.Id}'; '{definition.Id}' needs its own type number.",
                nameof(definition));
        }
        if (ById.TryGetValue(definition.Id, out var sameId) && sameId.StationType != definition.StationType)
        {
            throw new ArgumentException(
                $"Outpost id '{definition.Id}' is already registered for type {(int)sameId.StationType}; type {(int)definition.StationType} needs its own id.",
                nameof(definition));
        }

        if (sameType != null)
        {
            Plugin.Log?.LogWarning($"CustomOutpostRegistry: replacing existing definition for type {(int)definition.StationType} ({definition.Id}).");
            Ordered.RemoveAll(d => d.StationType == definition.StationType);
        }

        ByType[definition.StationType] = definition;
        ById[definition.Id] = definition;
        Ordered.Add(definition);
        Plugin.Log?.LogInfo($"Registered custom outpost type '{definition.Id}' (enum={(int)definition.StationType}, name='{definition.BuildTitle}').");
    }

    public static bool IsCustom(PlayerStationType type) => ByType.ContainsKey(type);

    public static bool TryGet(PlayerStationType type, out CustomOutpostDefinition definition)
        => ByType.TryGetValue(type, out definition);

    public static bool TryGetById(string id, out CustomOutpostDefinition definition)
    {
        if (string.IsNullOrEmpty(id))
        {
            definition = null;
            return false;
        }
        return ById.TryGetValue(id, out definition);
    }

    /// <summary>
    /// Counts completed + under-construction outposts of <paramref name="type"/> in <paramref name="system"/>.
    /// </summary>
    public static int CountInSystem(SystemMapData system, PlayerStationType type)
    {
        if (system == null) return 0;

        int existing = 0;
        foreach (var st in PlayerStation.GetAllOwned())
        {
            if (st != null && st.system == system && st.stationType == type)
                existing++;
        }

        int pending = 0;
        var pendingList = GamePlayer.current?.pendingStationConstructions;
        if (pendingList != null)
        {
            foreach (var p in pendingList)
            {
                if (p != null && p.systemGuid == system.guid && p.stationType == type)
                    pending++;
            }
        }

        return existing + pending;
    }

    /// <summary>
    /// Returns a human-readable refusal string if <paramref name="type"/> cannot be built in <paramref name="system"/>,
    /// or null if allowed.
    /// </summary>
    public static string GetPlacementRefusal(SystemMapData system, PlayerStationType type)
    {
        if (!TryGet(type, out var def)) return null;

        if (def.MaxPerSystem > 0 && CountInSystem(system, type) >= def.MaxPerSystem)
        {
            return $"Limit reached: at most {def.MaxPerSystem} {def.BuildTitle} per system.";
        }

        return def.GetPlacementRefusal(system);
    }

    /// <summary>
    /// Builds all localization key-value pairs for registered custom outpost types.
    /// </summary>
    public static Dictionary<string, string> BuildLocalizationMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AutopilotStatCreditsSpentStations"] = "Spent on Stations",
            ["AutopilotStatCreditsSpentOfficerAcademyTuition"] = "Spent on Academy Tuition",
            ["AutopilotStatCreditsSpentOfficerAcademyRetrain"] = "Spent on Academy Retraining",
            ["AutopilotStatCreditsSpentOfficerAcademyCaptainRetrain"] = "Spent on Captain Retraining",
            ["AutopilotStatCreditsSpentOfficerAcademyScout"] = "Spent on Officer Scouting",
            ["AutopilotStatCreditsSpentOfficerAcademyHire"] = "Spent on Academy Hiring"
        };
        foreach (var def in Ordered)
        {
            string typeKey = def.StationType.ToString();
            map["PlayerStationType" + typeKey] = def.DisplayName;
            map["PlayerStationBuild" + typeKey] = def.BuildTitle;
            map["PlayerStationBuildDescription" + typeKey] = def.BuildDescription;

            foreach (var kv in def.GetLocalizationEntries())
            {
                map[kv.Key] = kv.Value;
            }
        }
        return map;
    }
}
