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
