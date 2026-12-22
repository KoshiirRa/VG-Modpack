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
    /// Removes every reference into the Frontier from the player's navigation in the final save JSON (issue #44, M7),
    /// by GUID, after every other rewrite (the Jump Gate patch may have put a Frontier outpost in place of a gate). With
    /// the player inside, all waypoints go and the map position is kept for restore (the caller moves the player to the
    /// host system). Returns what was removed, to save in the mod payload, or <see cref="JsonValue.Null"/> if nothing was.
    /// </summary>
    public static JsonValue StripFrontierNavigation(JsonObject data, ISet<string> frontierGuids, bool playerInside)
    {
        if (data == null || frontierGuids == null) return JsonValue.Null;
        var nav = new JsonObject();

        if (data["waypoints"].IsJsonArray)
        {
            var original = data["waypoints"].AsJsonArray;
            var kept = new JsonArray();
            foreach (var entry in original)
            {
                bool frontier = entry.IsString && frontierGuids.Contains(entry.AsString);
                if (!playerInside && !frontier) kept.Add(entry);
            }
            if (kept.Count != original.Count)
            {
                nav["waypoints"] = Copy(original);
                data["waypoints"] = kept;
            }
        }

        foreach (var key in NavigationPoiKeys)
        {
            if (data[key].IsString && frontierGuids.Contains(data[key].AsString))
            {
                nav[key] = data[key].AsString;
                data[key] = JsonValue.Null;
            }
        }

        if (playerInside && !data["mapPosition"].IsNull) nav["mapPosition"] = data["mapPosition"];
        return nav.Count > 0 ? (JsonValue)nav : JsonValue.Null;
    }

    /// <summary>
    /// Puts navigation saved by <see cref="StripFrontierNavigation"/> back once the Frontier is in the galaxy again. Only
    /// places that still exist come back; the map position only when the player's location was restored too.
    /// </summary>
    public static void RestoreFrontierNavigation(JsonObject data, JsonValue nav, Func<string, bool> exists, bool locationRestored)
    {
        if (data == null || !nav.IsJsonObject || exists == null) return;
        var saved = nav.AsJsonObject;

        if (saved["waypoints"].IsJsonArray)
        {
            var restored = new JsonArray();
            foreach (var entry in saved["waypoints"].AsJsonArray)
            {
                if (entry.IsString && exists(entry.AsString)) restored.Add(entry.AsString);
            }
            data["waypoints"] = restored;
        }

        foreach (var key in NavigationPoiKeys)
        {
            if (saved[key].IsString && data[key].IsNull && exists(saved[key].AsString)) data[key] = saved[key].AsString;
        }

        if (locationRestored && !saved["mapPosition"].IsNull) data["mapPosition"] = saved["mapPosition"];
    }

    private static readonly string[] NavigationPoiKeys = { "lastMiningPOI", "lastStation" };

    private static JsonArray Copy(JsonArray source)
    {
        var copy = new JsonArray();
        foreach (var entry in source) copy.Add(entry);
        return copy;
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
