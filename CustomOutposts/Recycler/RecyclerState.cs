using System;
using System.Collections.Generic;
using Behaviour.Item;
using LightJson;
using Source.Item;

namespace CustomOutposts.Recycler;

/// <summary>
/// One queued or running recycling job. Items are taken out of the Armory or the Recycler's storage when the
/// job is queued (and put back on cancel), so they cannot be equipped or sold while they wait.
/// Ships stay in the hangar until the job finishes and are re-checked against the safety rules then.
/// </summary>
public sealed class RecyclerJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public RecycleClass Class { get; set; }
    public RecycleSource Source { get; set; }
    public int Count { get; set; } = 1;
    public string Label { get; set; } = string.Empty;
    public bool FromAutoRule { get; set; }

    /// <summary>Base length in seconds; progress advances at the Recycler's tier speed.</summary>
    public float Duration { get; set; }
    public float Elapsed { get; set; }

    /// <summary>The held item (item jobs). Restored from <see cref="ItemData"/> after loading.</summary>
    public InventoryItemType Item { get; set; }
    /// <summary>Saved form of <see cref="Item"/>, kept until the item is rebuilt.</summary>
    public JsonValue ItemData { get; set; } = JsonValue.Null;

    /// <summary>Target ship guid (ship jobs).</summary>
    public string ShipGuid { get; set; }

    /// <summary>Set while a finished job waits for room in storage.</summary>
    public bool WaitingForSpace { get; set; }

    public bool IsShip => Class == RecycleClass.Ship;
    public bool IsDone => Elapsed >= Duration;
    public float Progress => Duration <= 0f ? 1f : Math.Min(1f, Elapsed / Duration);

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            { "id", Id ?? string.Empty },
            { "class", Class.ToString() },
            { "source", Source.ToString() },
            { "count", Count },
            { "label", Label ?? string.Empty },
            { "auto", FromAutoRule },
            { "duration", Duration },
            { "elapsed", Elapsed },
        };
        if (!string.IsNullOrEmpty(ShipGuid)) obj["shipGuid"] = ShipGuid;

        JsonValue itemJson = Item != null ? Item.ToJson() : ItemData;
        if (!itemJson.IsNull) obj["item"] = itemJson;
        return obj;
    }

    public static RecyclerJob FromJson(JsonObject obj)
    {
        if (obj == null) return null;
        var job = new RecyclerJob();
        if (obj["id"].IsString && !string.IsNullOrEmpty(obj["id"].AsString)) job.Id = obj["id"].AsString;
        if (obj["class"].IsString && Enum.TryParse(obj["class"].AsString, out RecycleClass cls)) job.Class = cls;
        if (obj["source"].IsString && Enum.TryParse(obj["source"].AsString, out RecycleSource src)) job.Source = src;
        if (obj["count"].IsNumber) job.Count = Math.Max(1, obj["count"].AsInteger);
        if (obj["label"].IsString) job.Label = obj["label"].AsString;
        if (obj["auto"].IsBoolean) job.FromAutoRule = obj["auto"].AsBoolean;
        if (obj["duration"].IsNumber) job.Duration = (float)obj["duration"].AsNumber;
        if (obj["elapsed"].IsNumber) job.Elapsed = (float)obj["elapsed"].AsNumber;
        if (obj["shipGuid"].IsString) job.ShipGuid = obj["shipGuid"].AsString;
        if (!obj["item"].IsNull) job.ItemData = obj["item"];

        if (job.Class == RecycleClass.None) return null;
        if (job.IsShip && string.IsNullOrEmpty(job.ShipGuid)) return null;
        if (!job.IsShip && job.ItemData.IsNull) return null;
        return job;
    }
}

/// <summary>
/// Hands held items back without ever dropping one whose return failed. Pure so it can be tested
/// outside the game: the caller supplies the actual return.
/// </summary>
public static class RecyclerDrain
{
    /// <summary>
    /// Returns every held item in <paramref name="jobs"/>. Ship jobs hold nothing (the ship stays in the
    /// hangar) and are simply dropped. A job whose return fails stays in <paramref name="jobs"/>, or moves
    /// to <paramref name="recovery"/> when one is given (the queue is going away), so its saved item is kept.
    /// </summary>
    public static (int returned, int kept) Drain(List<RecyclerJob> jobs, Func<RecyclerJob, bool> tryReturn, List<RecyclerJob> recovery = null)
    {
        if (jobs == null || tryReturn == null) return (0, 0);
        int returned = 0, kept = 0;
        foreach (var job in jobs.ToArray())
        {
            if (job == null)
            {
                jobs.Remove(job);
                continue;
            }
            bool ok;
            try
            {
                ok = job.IsShip || tryReturn(job);
            }
            catch
            {
                ok = false;
            }
            if (ok)
            {
                jobs.Remove(job);
                if (!job.IsShip) returned++;
                continue;
            }
            kept++;
            if (recovery != null)
            {
                jobs.Remove(job);
                recovery.Add(job);
            }
        }
        return (returned, kept);
    }

    public static JsonArray ToJson(IEnumerable<RecyclerJob> jobs)
    {
        var arr = new JsonArray();
        if (jobs == null) return arr;
        foreach (var job in jobs)
        {
            if (job != null && !job.IsShip) arr.Add(job.ToJson());
        }
        return arr;
    }

    public static List<RecyclerJob> FromJson(JsonValue value)
    {
        var list = new List<RecyclerJob>();
        if (!value.IsJsonArray) return list;
        foreach (var entry in value.AsJsonArray)
        {
            if (!entry.IsJsonObject) continue;
            var job = RecyclerJob.FromJson(entry.AsJsonObject);
            if (job != null && !job.IsShip) list.Add(job);
        }
        return list;
    }
}

/// <summary>Per-station Recycler state, persisted under <see cref="JsonKey"/> in the station's save JSON.</summary>
public sealed class RecyclerState
{
    public const string JsonKey = "recyclerData";

    public List<RecyclerJob> Jobs { get; } = new();

    /// <summary>Fractional Refined Material owed per material, paid out once it reaches whole canisters.</summary>
    public float[] Carry { get; } = new float[RecyclerRules.MaterialCount];

    // Auto-recycle rules: all off by default.
    public bool AutoGearEnabled { get; set; }
    public Rarity AutoGearMaxRarity { get; set; } = Rarity.Standard;
    public int AutoGearMaxLevel { get; set; }
    public bool AutoSalvageEnabled { get; set; }
    public bool AutoPartsEnabled { get; set; }
    public int AutoPartsFloor { get; set; } = 100;

    public float AutoRuleTimer { get; set; }
    public bool PausedStorageFull { get; set; }

    public int TotalItemsRecycled { get; set; }
    public int TotalShipsBroken { get; set; }
    public int TotalCanistersProduced { get; set; }
    public int TotalAspectsRecovered { get; set; }
    public int TotalModulesReturned { get; set; }
    public string LastNote { get; set; } = string.Empty;

    public bool AnyAutoRuleEnabled => AutoGearEnabled || AutoSalvageEnabled || AutoPartsEnabled;

    public static RecyclerState CreateDefault(Rarity gearMaxRarity, int gearMaxLevel, int partsFloor)
    {
        return new RecyclerState
        {
            AutoGearMaxRarity = gearMaxRarity,
            AutoGearMaxLevel = Math.Max(0, gearMaxLevel),
            AutoPartsFloor = Math.Max(0, partsFloor),
        };
    }

    public bool IsShipQueued(string shipGuid)
    {
        if (string.IsNullOrEmpty(shipGuid)) return false;
        foreach (var job in Jobs)
        {
            if (job.IsShip && job.ShipGuid == shipGuid) return true;
        }
        return false;
    }

    public JsonObject ToJson()
    {
        var jobs = new JsonArray();
        foreach (var job in Jobs)
        {
            if (job != null) jobs.Add(job.ToJson());
        }

        var carry = new JsonArray();
        foreach (float c in Carry) carry.Add(c);

        return new JsonObject
        {
            { "jobs", jobs },
            { "carry", carry },
            { "autoGearEnabled", AutoGearEnabled },
            { "autoGearMaxRarity", AutoGearMaxRarity.ToString() },
            { "autoGearMaxLevel", AutoGearMaxLevel },
            { "autoSalvageEnabled", AutoSalvageEnabled },
            { "autoPartsEnabled", AutoPartsEnabled },
            { "autoPartsFloor", AutoPartsFloor },
            { "autoRuleTimer", AutoRuleTimer },
            { "totalItemsRecycled", TotalItemsRecycled },
            { "totalShipsBroken", TotalShipsBroken },
            { "totalCanistersProduced", TotalCanistersProduced },
            { "totalAspectsRecovered", TotalAspectsRecovered },
            { "totalModulesReturned", TotalModulesReturned },
        };
    }

    public static RecyclerState FromJson(JsonObject obj)
    {
        var st = new RecyclerState();
        if (obj == null) return st;

        if (obj["jobs"].IsJsonArray)
        {
            foreach (var entry in obj["jobs"].AsJsonArray)
            {
                if (!entry.IsJsonObject) continue;
                var job = RecyclerJob.FromJson(entry.AsJsonObject);
                if (job != null) st.Jobs.Add(job);
            }
        }

        if (obj["carry"].IsJsonArray)
        {
            var arr = obj["carry"].AsJsonArray;
            for (int i = 0; i < st.Carry.Length && i < arr.Count; i++)
            {
                if (arr[i].IsNumber) st.Carry[i] = Math.Max(0f, (float)arr[i].AsNumber);
            }
        }

        if (obj["autoGearEnabled"].IsBoolean) st.AutoGearEnabled = obj["autoGearEnabled"].AsBoolean;
        if (obj["autoGearMaxRarity"].IsString && Enum.TryParse(obj["autoGearMaxRarity"].AsString, out Rarity r)) st.AutoGearMaxRarity = r;
        if (obj["autoGearMaxLevel"].IsNumber) st.AutoGearMaxLevel = Math.Max(0, obj["autoGearMaxLevel"].AsInteger);
        if (obj["autoSalvageEnabled"].IsBoolean) st.AutoSalvageEnabled = obj["autoSalvageEnabled"].AsBoolean;
        if (obj["autoPartsEnabled"].IsBoolean) st.AutoPartsEnabled = obj["autoPartsEnabled"].AsBoolean;
        if (obj["autoPartsFloor"].IsNumber) st.AutoPartsFloor = Math.Max(0, obj["autoPartsFloor"].AsInteger);
        if (obj["autoRuleTimer"].IsNumber) st.AutoRuleTimer = (float)obj["autoRuleTimer"].AsNumber;
        if (obj["totalItemsRecycled"].IsNumber) st.TotalItemsRecycled = obj["totalItemsRecycled"].AsInteger;
        if (obj["totalShipsBroken"].IsNumber) st.TotalShipsBroken = obj["totalShipsBroken"].AsInteger;
        if (obj["totalCanistersProduced"].IsNumber) st.TotalCanistersProduced = obj["totalCanistersProduced"].AsInteger;
        if (obj["totalAspectsRecovered"].IsNumber) st.TotalAspectsRecovered = obj["totalAspectsRecovered"].AsInteger;
        if (obj["totalModulesReturned"].IsNumber) st.TotalModulesReturned = obj["totalModulesReturned"].AsInteger;
        return st;
    }
}
