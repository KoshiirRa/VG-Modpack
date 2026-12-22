using System;
using System.Collections.Generic;
using System.Linq;
using LightJson;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>
/// The JSON surgery done on the vanilla <c>map</c> object when a save is written: the Frontier sector is lifted out of it
/// (it travels in <c>frontierData</c> instead) so a game without this mod never sees it. Pure LightJson, no game state.
/// </summary>
public static class SubspaceFrontierSaveJson
{
    /// <summary>
    /// Removes the sector with <paramref name="sectorGuid"/> from <c>map.sectors</c> and returns it, or
    /// <see cref="JsonValue.Null"/> if it was not there. Every other sector is kept in order.
    /// </summary>
    public static JsonValue ExtractSector(JsonObject mapJson, string sectorGuid)
    {
        if (mapJson == null || !mapJson["sectors"].IsJsonArray) return JsonValue.Null;
        var kept = new JsonArray();
        JsonValue found = JsonValue.Null;
        foreach (var item in mapJson["sectors"].AsJsonArray)
        {
            if (found.IsNull && item.IsJsonObject && item["guid"].IsString && item["guid"].AsString == sectorGuid) found = item;
            else kept.Add(item);
        }
        mapJson["sectors"] = kept;
        return found;
    }

    public enum MoveOutcome
    {
        /// <summary>The sector left the vanilla map and is in the payload.</summary>
        Moved,
        /// <summary>The live map had no Frontier sector: the payload carries the last good copy, if any.</summary>
        SectorMissing,
        /// <summary>Something failed: every change was undone, so the vanilla map still holds the sector.</summary>
        RolledBack,
    }

    /// <summary>
    /// Moves the Frontier sector out of the vanilla <c>map</c> into <c>data[payloadKey]</c> as one all-or-nothing step.
    /// <paramref name="rewriteReferences"/> rewrites the player's location fields; <paramref name="buildPayload"/>
    /// builds the payload around the sector. If either throws, the top-level fields and the map's sectors and quadrants
    /// are restored so the save still holds the sector in the vanilla map (nothing is lost; the next load adopts it), and
    /// a payload without the sector is written if it can be built. When the live map has no Frontier sector,
    /// <paramref name="lastGoodSector"/> (the copy read at load) is saved instead so one bad save cannot erase it.
    /// </summary>
    public static MoveOutcome MoveSectorToPayload(JsonObject data, string payloadKey, string sectorGuid, int quadrantId,
        JsonValue lastGoodSector, Action rewriteReferences, Func<JsonValue, JsonObject> buildPayload, out Exception error)
    {
        error = null;
        var undo = Snapshot(data);
        bool hasFrontier = !string.IsNullOrEmpty(sectorGuid);
        try
        {
            JsonValue sector = JsonValue.Null;
            bool missing = false;
            if (hasFrontier)
            {
                var mapJson = data["map"].IsJsonObject ? data["map"].AsJsonObject : null;
                sector = ExtractSector(mapJson, sectorGuid);
                if (sector.IsNull)
                {
                    missing = true;
                    sector = lastGoodSector.IsJsonObject ? lastGoodSector : JsonValue.Null;
                }
                else
                {
                    StripQuadrantIfUnused(mapJson, quadrantId);
                }
            }

            rewriteReferences?.Invoke();
            var payload = buildPayload(sector);
            if (payload == null) throw new InvalidOperationException("The Frontier payload could not be built.");
            data[payloadKey] = payload;
            return missing ? MoveOutcome.SectorMissing : MoveOutcome.Moved;
        }
        catch (Exception ex)
        {
            error = ex;
            undo();
            try
            {
                var payload = buildPayload(JsonValue.Null);
                if (payload != null) data[payloadKey] = payload;
            }
            catch
            {
                // The sector is still in the vanilla map; losing the records is the lesser harm.
            }
            return MoveOutcome.RolledBack;
        }
    }

    /// <summary>Records every top-level value and the map's sector and quadrant arrays; the returned action puts them back.</summary>
    private static Action Snapshot(JsonObject data)
    {
        var top = new List<KeyValuePair<string, JsonValue>>();
        foreach (var pair in data) top.Add(new KeyValuePair<string, JsonValue>(pair.Key, pair.Value));
        JsonObject mapJson = data["map"].IsJsonObject ? data["map"].AsJsonObject : null;
        JsonValue sectors = mapJson != null ? mapJson["sectors"] : JsonValue.Null;
        JsonValue quadrants = mapJson != null ? mapJson["quadrants"] : JsonValue.Null;
        bool hadSectors = mapJson != null && mapJson.ContainsKey("sectors");
        bool hadQuadrants = mapJson != null && mapJson.ContainsKey("quadrants");
        return () =>
        {
            var keep = new HashSet<string>(top.Select(p => p.Key), StringComparer.Ordinal);
            var added = new List<string>();
            foreach (var pair in data)
            {
                if (!keep.Contains(pair.Key)) added.Add(pair.Key);
            }
            foreach (var key in added) data.Remove(key);
            foreach (var pair in top) data[pair.Key] = pair.Value;
            if (mapJson != null)
            {
                if (hadSectors) mapJson["sectors"] = sectors; else mapJson.Remove("sectors");
                if (hadQuadrants) mapJson["quadrants"] = quadrants; else mapJson.Remove("quadrants");
            }
        };
    }

    /// <summary>
    /// Drops quadrant <paramref name="quadrantId"/> from <c>map.quadrants</c> unless a saved sector still sits in it (an
    /// expedition in progress needs it). An empty quadrant would carry the Frontier's name into a save made without the mod.
    /// </summary>
    public static void StripQuadrantIfUnused(JsonObject mapJson, int quadrantId)
    {
        if (mapJson == null) return;
        if (mapJson["sectors"].IsJsonArray && mapJson["sectors"].AsJsonArray.Any(sector =>
                sector.IsJsonObject && sector["quadrant"].IsNumber && sector["quadrant"].AsInteger == quadrantId))
            return;
        if (!mapJson["quadrants"].IsJsonArray) return;

        var kept = new JsonArray();
        foreach (var item in mapJson["quadrants"].AsJsonArray)
        {
            if (item.IsJsonObject && item["id"].IsNumber && item["id"].AsInteger == quadrantId) continue;
            kept.Add(item);
        }
        mapJson["quadrants"] = kept;
    }
}
