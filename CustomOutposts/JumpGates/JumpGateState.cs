using System;
using System.Collections.Generic;
using LightJson;

namespace CustomOutposts.JumpGates;

/// <summary>
/// One end of a link as stored by a Jump Gate Outpost: the partner outpost, and the guid and map position of the
/// gate this outpost keeps in its own system for that link.
/// </summary>
public sealed class JumpLinkRecord
{
    public string PartnerStationGuid { get; set; } = string.Empty;
    public string GateGuid { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public bool HasPosition { get; set; }
    public double CreatedAt { get; set; }

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            { "partner", PartnerStationGuid ?? string.Empty },
            { "gate", GateGuid ?? string.Empty },
            { "createdAt", CreatedAt },
        };
        if (HasPosition)
        {
            obj["x"] = X;
            obj["y"] = Y;
        }
        return obj;
    }

    /// <summary>Returns null when <paramref name="value"/> is not a usable link.</summary>
    public static JumpLinkRecord FromJson(JsonValue value)
    {
        if (!value.IsJsonObject) return null;
        var obj = value.AsJsonObject;
        if (!obj["partner"].IsString || string.IsNullOrEmpty(obj["partner"].AsString)) return null;

        var link = new JumpLinkRecord { PartnerStationGuid = obj["partner"].AsString };
        if (obj["gate"].IsString) link.GateGuid = obj["gate"].AsString ?? string.Empty;
        if (obj["createdAt"].IsNumber) link.CreatedAt = obj["createdAt"].AsNumber;
        if (obj["x"].IsNumber && obj["y"].IsNumber)
        {
            link.X = (float)obj["x"].AsNumber;
            link.Y = (float)obj["y"].AsNumber;
            link.HasPosition = !float.IsNaN(link.X) && !float.IsNaN(link.Y) && !float.IsInfinity(link.X) && !float.IsInfinity(link.Y);
        }
        return link;
    }
}

/// <summary>
/// Per-station Jump Gate Outpost state, saved under <see cref="JsonKey"/> in the station's own save JSON
/// (next to <c>"customOutpostType": "jump_gate"</c>). The gate POIs themselves are never saved: they are rebuilt
/// from these links when a save loads.
/// </summary>
public sealed class JumpGateState
{
    public const string JsonKey = "jumpGateData";

    public List<JumpLinkRecord> Links { get; } = new();

    public int TotalLinksMade { get; set; }
    public long TotalCreditsSpent { get; set; }

    /// <summary>Not saved: seconds until the next reconcile pass.</summary>
    public float ReconcileTimer { get; set; }

    public int LinkCount => Links.Count;

    public JumpLinkRecord FindLink(string partnerStationGuid)
    {
        if (string.IsNullOrEmpty(partnerStationGuid)) return null;
        foreach (var link in Links)
        {
            if (string.Equals(link.PartnerStationGuid, partnerStationGuid, StringComparison.Ordinal)) return link;
        }
        return null;
    }

    public bool HasLink(string partnerStationGuid) => FindLink(partnerStationGuid) != null;

    /// <summary>Adds <paramref name="link"/> unless a link to the same partner already exists. Returns true if added.</summary>
    public bool AddLink(JumpLinkRecord link)
    {
        if (link == null || string.IsNullOrEmpty(link.PartnerStationGuid) || HasLink(link.PartnerStationGuid)) return false;
        Links.Add(link);
        return true;
    }

    public JumpLinkRecord RemoveLink(string partnerStationGuid)
    {
        var link = FindLink(partnerStationGuid);
        if (link != null) Links.Remove(link);
        return link;
    }

    public JsonObject ToJson()
    {
        var links = new JsonArray();
        foreach (var link in Links) links.Add(link.ToJson());
        return new JsonObject
        {
            { "links", links },
            { "totalLinksMade", TotalLinksMade },
            { "totalCreditsSpent", TotalCreditsSpent },
        };
    }

    public static JumpGateState FromJson(JsonObject obj)
    {
        var st = new JumpGateState();
        if (obj == null) return st;

        if (obj["links"].IsJsonArray)
        {
            foreach (var value in obj["links"].AsJsonArray)
            {
                // AddLink drops duplicates of the same partner.
                st.AddLink(JumpLinkRecord.FromJson(value));
            }
        }
        if (obj["totalLinksMade"].IsNumber) st.TotalLinksMade = Math.Max(0, obj["totalLinksMade"].AsInteger);
        if (obj["totalCreditsSpent"].IsNumber) st.TotalCreditsSpent = Math.Max(0L, (long)obj["totalCreditsSpent"].AsNumber);
        return st;
    }
}
