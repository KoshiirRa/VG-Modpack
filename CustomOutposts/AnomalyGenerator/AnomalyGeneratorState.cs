using System;
using LightJson;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>
/// Per-station Anomaly Generator state, persisted under <see cref="JsonKey"/> in the station's save JSON.
/// What is open right now is not stored here: each generated Rift / Wormhole carries an <see cref="AnomalyTag"/>
/// in its own save data, so the cap is counted from what actually exists in the galaxy after a load.
/// This state remembers what was last seen open so the cooldown starts when it closes.
/// </summary>
public sealed class AnomalyGeneratorState
{
    public const string JsonKey = "anomalyGeneratorData";

    /// <summary>Guid of the Rift Site this generator last had open (empty once its closing has been noticed).</summary>
    public string TrackedRiftGuid { get; set; } = string.Empty;
    public string TrackedWormholeGuid { get; set; } = string.Empty;

    public double RiftCooldownUntil { get; set; }
    public double WormholeCooldownUntil { get; set; }

    /// <summary>UI preference: apply the tier's level boost to the next opening.</summary>
    public bool BoostSelected { get; set; }

    public int TotalRiftsOpened { get; set; }
    public int TotalWormholesOpened { get; set; }
    public long TotalCreditsSpent { get; set; }
    public string LastNote { get; set; } = string.Empty;

    /// <summary>Not saved: seconds until the next reconcile pass.</summary>
    public float ReconcileTimer { get; set; }

    public double GetCooldownUntil(AnomalyKind kind) => kind == AnomalyKind.Wormhole ? WormholeCooldownUntil : RiftCooldownUntil;

    public void SetCooldownUntil(AnomalyKind kind, double until)
    {
        if (kind == AnomalyKind.Wormhole) WormholeCooldownUntil = until;
        else RiftCooldownUntil = until;
    }

    public string GetTrackedGuid(AnomalyKind kind) => kind == AnomalyKind.Wormhole ? TrackedWormholeGuid : TrackedRiftGuid;

    public void SetTrackedGuid(AnomalyKind kind, string guid)
    {
        if (kind == AnomalyKind.Wormhole) TrackedWormholeGuid = guid ?? string.Empty;
        else TrackedRiftGuid = guid ?? string.Empty;
    }

    /// <summary>
    /// Updates the tracked guid from what currently exists. When something that was tracked has gone
    /// (collapsed, spent, or removed by the game), the cooldown starts at <paramref name="now"/>.
    /// Returns true if a closing was noticed.
    /// </summary>
    public bool Reconcile(AnomalyKind kind, string currentGuid, double now, float cooldownMinutes)
    {
        string tracked = GetTrackedGuid(kind);
        bool closed = !string.IsNullOrEmpty(tracked) && !string.Equals(tracked, currentGuid, StringComparison.Ordinal);
        if (closed)
        {
            double until = AnomalyGeneratorRules.CooldownEnd(now, cooldownMinutes);
            if (until > GetCooldownUntil(kind)) SetCooldownUntil(kind, until);
        }
        SetTrackedGuid(kind, currentGuid);
        return closed;
    }

    public JsonObject ToJson()
    {
        return new JsonObject
        {
            { "riftGuid", TrackedRiftGuid ?? string.Empty },
            { "wormholeGuid", TrackedWormholeGuid ?? string.Empty },
            { "riftCooldownUntil", RiftCooldownUntil },
            { "wormholeCooldownUntil", WormholeCooldownUntil },
            { "boostSelected", BoostSelected },
            { "totalRiftsOpened", TotalRiftsOpened },
            { "totalWormholesOpened", TotalWormholesOpened },
            { "totalCreditsSpent", TotalCreditsSpent },
        };
    }

    public static AnomalyGeneratorState FromJson(JsonObject obj)
    {
        var st = new AnomalyGeneratorState();
        if (obj == null) return st;

        if (obj["riftGuid"].IsString) st.TrackedRiftGuid = obj["riftGuid"].AsString ?? string.Empty;
        if (obj["wormholeGuid"].IsString) st.TrackedWormholeGuid = obj["wormholeGuid"].AsString ?? string.Empty;
        if (obj["riftCooldownUntil"].IsNumber) st.RiftCooldownUntil = obj["riftCooldownUntil"].AsNumber;
        if (obj["wormholeCooldownUntil"].IsNumber) st.WormholeCooldownUntil = obj["wormholeCooldownUntil"].AsNumber;
        if (obj["boostSelected"].IsBoolean) st.BoostSelected = obj["boostSelected"].AsBoolean;
        if (obj["totalRiftsOpened"].IsNumber) st.TotalRiftsOpened = Math.Max(0, obj["totalRiftsOpened"].AsInteger);
        if (obj["totalWormholesOpened"].IsNumber) st.TotalWormholesOpened = Math.Max(0, obj["totalWormholesOpened"].AsInteger);
        if (obj["totalCreditsSpent"].IsNumber) st.TotalCreditsSpent = Math.Max(0L, (long)obj["totalCreditsSpent"].AsNumber);
        return st;
    }
}

/// <summary>
/// Marks a Rift or Expedition Wormhole as opened by an Anomaly Generator. Saved inside the POI's own JSON
/// under <see cref="JsonKey"/> (ignored by vanilla if the mod is removed; the POI then behaves like a natural one).
/// </summary>
public sealed class AnomalyTag
{
    public const string JsonKey = "anomalyGenerator";

    public string StationGuid { get; set; } = string.Empty;
    public AnomalyKind Kind { get; set; }
    public double OpenedAt { get; set; }

    /// <summary>Rift Sites: game time it collapses. Wormholes use the game's own collapse time.</summary>
    public double CollapseAt { get; set; }

    /// <summary>Levels added above the host system level (0 if the boost was not applied).</summary>
    public int LevelBoost { get; set; }

    /// <summary>Rift restriction chosen at opening, re-applied whenever the game re-rolls it.</summary>
    public int RiftShips { get; set; }
    public int RiftMaxSize { get; set; }

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            { "stationGuid", StationGuid ?? string.Empty },
            { "kind", Kind.ToString() },
            { "openedAt", OpenedAt },
            { "collapseAt", CollapseAt },
            { "levelBoost", LevelBoost },
        };
        if (Kind == AnomalyKind.Rift)
        {
            obj["riftShips"] = RiftShips;
            obj["riftMaxSize"] = RiftMaxSize;
        }
        return obj;
    }

    /// <summary>Returns null when <paramref name="value"/> is not a valid tag.</summary>
    public static AnomalyTag FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;
        if (!obj["stationGuid"].IsString || string.IsNullOrEmpty(obj["stationGuid"].AsString)) return null;

        var tag = new AnomalyTag { StationGuid = obj["stationGuid"].AsString };
        if (obj["kind"].IsString && Enum.TryParse(obj["kind"].AsString, out AnomalyKind kind)) tag.Kind = kind;
        if (obj["openedAt"].IsNumber) tag.OpenedAt = obj["openedAt"].AsNumber;
        if (obj["collapseAt"].IsNumber) tag.CollapseAt = obj["collapseAt"].AsNumber;
        if (obj["levelBoost"].IsNumber) tag.LevelBoost = Math.Max(0, obj["levelBoost"].AsInteger);
        if (obj["riftShips"].IsNumber) tag.RiftShips = obj["riftShips"].AsInteger;
        if (obj["riftMaxSize"].IsNumber) tag.RiftMaxSize = obj["riftMaxSize"].AsInteger;
        return tag;
    }
}
