using System;
using System.Collections.Generic;
using System.Linq;
using LightJson;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>One charted Frontier system, as kept in <see cref="SubspaceFrontierState"/>.</summary>
public sealed class FrontierSystemRecord
{
    public string Guid { get; set; } = string.Empty;
    /// <summary>1-based order the system was charted in. System 1 is the hub.</summary>
    public int Index { get; set; }
    public FrontierSpecialty Specialty { get; set; }
    public FrontierLevelBase LevelBase { get; set; }
    public int LevelOffset { get; set; }
    public int Level { get; set; }
    public double ChartedAt { get; set; }

    public JsonObject ToJson() => new()
    {
        { "guid", Guid ?? string.Empty },
        { "index", Index },
        { "specialty", Specialty.ToString() },
        { "levelBase", LevelBase.ToString() },
        { "levelOffset", LevelOffset },
        { "level", Level },
        { "chartedAt", ChartedAt },
    };

    /// <summary>Returns null when <paramref name="value"/> is not a usable record.</summary>
    public static FrontierSystemRecord FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;
        if (!obj["guid"].IsString || string.IsNullOrEmpty(obj["guid"].AsString)) return null;
        if (!obj["index"].IsNumber || obj["index"].AsInteger < 1) return null;

        var record = new FrontierSystemRecord
        {
            Guid = obj["guid"].AsString,
            Index = obj["index"].AsInteger,
            Specialty = SubspaceFrontierRules.ParseEnum(obj["specialty"].AsString, FrontierSpecialty.QuietIndustrial),
            LevelBase = SubspaceFrontierRules.ParseEnum(obj["levelBase"].AsString, FrontierLevelBase.Host),
        };
        if (obj["levelOffset"].IsNumber) record.LevelOffset = obj["levelOffset"].AsInteger;
        if (obj["level"].IsNumber) record.Level = Math.Max(1, obj["level"].AsInteger);
        if (obj["chartedAt"].IsNumber) record.ChartedAt = obj["chartedAt"].AsNumber;
        return record;
    }
}

/// <summary>
/// One permanent link: <see cref="FromIndex"/> to <see cref="ToIndex"/> (0 is the host system). Each end keeps the guid and map
/// position of its gate so a reload puts the gates back where they were.
/// </summary>
public sealed class FrontierLinkRecord
{
    public int FromIndex { get; set; }
    public int ToIndex { get; set; }
    public string FromGateGuid { get; set; } = string.Empty;
    public string ToGateGuid { get; set; } = string.Empty;
    public float FromX { get; set; }
    public float FromY { get; set; }
    public float ToX { get; set; }
    public float ToY { get; set; }
    public bool HasPositions { get; set; }

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            { "from", FromIndex },
            { "to", ToIndex },
            { "fromGate", FromGateGuid ?? string.Empty },
            { "toGate", ToGateGuid ?? string.Empty },
        };
        if (HasPositions)
        {
            obj["fromX"] = FromX;
            obj["fromY"] = FromY;
            obj["toX"] = ToX;
            obj["toY"] = ToY;
        }
        return obj;
    }

    public static FrontierLinkRecord FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;
        if (!obj["from"].IsNumber || !obj["to"].IsNumber) return null;
        int from = obj["from"].AsInteger;
        int to = obj["to"].AsInteger;
        if (from < 0 || to < 1 || from == to) return null;

        var link = new FrontierLinkRecord { FromIndex = from, ToIndex = to };
        if (obj["fromGate"].IsString) link.FromGateGuid = obj["fromGate"].AsString ?? string.Empty;
        if (obj["toGate"].IsString) link.ToGateGuid = obj["toGate"].AsString ?? string.Empty;
        if (obj["fromX"].IsNumber && obj["fromY"].IsNumber && obj["toX"].IsNumber && obj["toY"].IsNumber)
        {
            link.FromX = (float)obj["fromX"].AsNumber;
            link.FromY = (float)obj["fromY"].AsNumber;
            link.ToX = (float)obj["toX"].AsNumber;
            link.ToY = (float)obj["toY"].AsNumber;
            link.HasPositions = IsFinite(link.FromX) && IsFinite(link.FromY) && IsFinite(link.ToX) && IsFinite(link.ToY);
        }
        return link;
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}

/// <summary>The system being charted right now (one at a time). It survives save and load.</summary>
public sealed class FrontierChartJob
{
    public int Index { get; set; }
    public FrontierSpecialty Specialty { get; set; }
    public FrontierLevelBase LevelBase { get; set; }
    public int LevelOffset { get; set; }
    /// <summary>The level the system will get, fixed when the chart starts.</summary>
    public int Level { get; set; }
    public double StartedAt { get; set; }
    /// <summary>Game time (elapsed seconds) at which the chart finishes. Moves later while the chart is paused.</summary>
    public double EndsAt { get; set; }
    /// <summary>Not saved: game time of the last tick, to measure paused time.</summary>
    public double LastTickAt { get; set; } = -1;

    public JsonObject ToJson() => new()
    {
        { "index", Index },
        { "specialty", Specialty.ToString() },
        { "levelBase", LevelBase.ToString() },
        { "levelOffset", LevelOffset },
        { "level", Level },
        { "startedAt", StartedAt },
        { "endsAt", EndsAt },
    };

    public static FrontierChartJob FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;
        if (!obj["index"].IsNumber || obj["index"].AsInteger < 1 || !obj["endsAt"].IsNumber) return null;

        var job = new FrontierChartJob
        {
            Index = obj["index"].AsInteger,
            Specialty = SubspaceFrontierRules.ParseEnum(obj["specialty"].AsString, FrontierSpecialty.QuietIndustrial),
            LevelBase = SubspaceFrontierRules.ParseEnum(obj["levelBase"].AsString, FrontierLevelBase.Host),
            EndsAt = obj["endsAt"].AsNumber,
        };
        if (obj["levelOffset"].IsNumber) job.LevelOffset = obj["levelOffset"].AsInteger;
        if (obj["level"].IsNumber) job.Level = Math.Max(1, obj["level"].AsInteger);
        if (obj["startedAt"].IsNumber) job.StartedAt = obj["startedAt"].AsNumber;
        return job;
    }
}

/// <summary>
/// The empire's one Subspace Frontier. Saved at the top level of the player's save under <see cref="JsonKey"/>:
/// the charted systems, links, the chart in progress, and the Frontier sector itself as the game's own sector JSON
/// (kept out of the vanilla map, so a save made without this mod simply has no Frontier).
/// </summary>
public sealed class SubspaceFrontierState
{
    public const string JsonKey = "frontierData";
    public const int Version = 1;

    /// <summary>Bumped when the Frontier sector's map spot is worked out differently; an older save is moved once on load.</summary>
    public const int CurrentLayoutVersion = 2;

    /// <summary>Guid of the Anomaly Generator that anchors the Frontier (it may no longer exist).</summary>
    public string AnchorStationGuid { get; set; } = string.Empty;
    public string HostSystemGuid { get; set; } = string.Empty;
    public string SectorGuid { get; set; } = string.Empty;

    /// <summary>The layout rule the sector's map position came from (0 for a save made before this was recorded).</summary>
    public int LayoutVersion { get; set; }
    public List<FrontierSystemRecord> Systems { get; } = new();
    public List<FrontierLinkRecord> Links { get; } = new();
    public FrontierChartJob Job { get; set; }

    public int TotalSystemsCharted { get; set; }
    public long TotalCreditsSpent { get; set; }
    public string LastNote { get; set; } = string.Empty;

    /// <summary>Where the player stood when the game was saved, if inside the Frontier (the vanilla save points at the host system instead).</summary>
    public string SavedLocationSystemGuid { get; set; } = string.Empty;
    public string SavedLocationPoiGuid { get; set; } = string.Empty;

    /// <summary>The home station when it is an outpost in the Frontier (the vanilla save drops it so a save loads without this mod).</summary>
    public string SavedHomeStationGuid { get; set; } = string.Empty;

    /// <summary>Waypoints, last mining site, last station and map position removed from the vanilla save because they point into the Frontier.</summary>
    public JsonValue SavedNavigation { get; set; } = JsonValue.Null;

    /// <summary>Only set while loading: the saved Frontier sector JSON, consumed by the rebuild.</summary>
    public JsonValue SectorJson { get; set; } = JsonValue.Null;

    public bool HasFrontier => !string.IsNullOrEmpty(SectorGuid);

    public int ChartedCount => Systems.Count;

    public FrontierSystemRecord FindSystem(string guid)
        => string.IsNullOrEmpty(guid) ? null : Systems.FirstOrDefault(s => string.Equals(s.Guid, guid, StringComparison.Ordinal));

    public FrontierSystemRecord FindSystem(int index) => Systems.FirstOrDefault(s => s.Index == index);

    public bool IsFrontierSystem(string guid) => FindSystem(guid) != null;

    public JsonObject ToJson(JsonValue sectorJson)
    {
        var obj = new JsonObject
        {
            { "version", Version },
            { "anchor", AnchorStationGuid ?? string.Empty },
            { "host", HostSystemGuid ?? string.Empty },
            { "sectorGuid", SectorGuid ?? string.Empty },
            { "layout", LayoutVersion },
            { "systems", new JsonArray(Systems.Select(s => (JsonValue)s.ToJson()).ToArray()) },
            { "links", new JsonArray(Links.Select(l => (JsonValue)l.ToJson()).ToArray()) },
            { "totalCharted", TotalSystemsCharted },
            { "totalCredits", TotalCreditsSpent },
            { "note", LastNote ?? string.Empty },
        };
        if (Job != null) obj["job"] = Job.ToJson();
        if (!sectorJson.IsNull) obj["sector"] = sectorJson;
        if (!string.IsNullOrEmpty(SavedLocationSystemGuid))
        {
            obj["locSystem"] = SavedLocationSystemGuid;
            obj["locPoi"] = SavedLocationPoiGuid ?? string.Empty;
        }
        if (!string.IsNullOrEmpty(SavedHomeStationGuid)) obj["home"] = SavedHomeStationGuid;
        if (SavedNavigation.IsJsonObject) obj["nav"] = SavedNavigation;
        return obj;
    }

    /// <summary>Returns null when <paramref name="value"/> holds no usable Frontier.</summary>
    public static SubspaceFrontierState FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;

        var state = new SubspaceFrontierState();
        if (obj["anchor"].IsString) state.AnchorStationGuid = obj["anchor"].AsString ?? string.Empty;
        if (obj["host"].IsString) state.HostSystemGuid = obj["host"].AsString ?? string.Empty;
        if (obj["sectorGuid"].IsString) state.SectorGuid = obj["sectorGuid"].AsString ?? string.Empty;
        if (obj["layout"].IsNumber) state.LayoutVersion = Math.Max(0, obj["layout"].AsInteger);
        if (obj["totalCharted"].IsNumber) state.TotalSystemsCharted = Math.Max(0, obj["totalCharted"].AsInteger);
        if (obj["totalCredits"].IsNumber) state.TotalCreditsSpent = Math.Max(0L, obj["totalCredits"].AsLong);
        if (obj["note"].IsString) state.LastNote = obj["note"].AsString ?? string.Empty;
        if (obj["locSystem"].IsString)
        {
            state.SavedLocationSystemGuid = obj["locSystem"].AsString ?? string.Empty;
            if (obj["locPoi"].IsString) state.SavedLocationPoiGuid = obj["locPoi"].AsString ?? string.Empty;
        }

        if (obj["home"].IsString) state.SavedHomeStationGuid = obj["home"].AsString ?? string.Empty;
        if (obj["nav"].IsJsonObject) state.SavedNavigation = obj["nav"];

        if (obj["systems"].IsJsonArray)
        {
            foreach (var item in obj["systems"].AsJsonArray)
            {
                var record = FrontierSystemRecord.FromJson(item);
                if (record != null && state.FindSystem(record.Index) == null) state.Systems.Add(record);
            }
        }
        if (obj["links"].IsJsonArray)
        {
            foreach (var item in obj["links"].AsJsonArray)
            {
                var link = FrontierLinkRecord.FromJson(item);
                if (link != null) state.Links.Add(link);
            }
        }
        state.Job = FrontierChartJob.FromJson(obj["job"]);
        if (obj["sector"].IsJsonObject) state.SectorJson = obj["sector"];
        return state;
    }
}
