using System;
using System.Collections.Generic;
using LightJson;

namespace CustomOutposts.CommsBeacon;

/// <summary>
/// Per-station Comms Beacon state, saved under <see cref="JsonKey"/> in the station's own save JSON (next to
/// <c>"customOutpostType": "comms_beacon"</c>). Channels are saved by name.
/// </summary>
public sealed class CommsBeaconState
{
    public const string JsonKey = "commsBeaconData";

    /// <summary>Channels chosen in the order they were turned on. Only the first slots-worth broadcast.</summary>
    public List<BeaconChannel> Channels { get; } = new();

    /// <summary>True once the beacon has been given its starting channel (so turning everything off stays off).</summary>
    public bool Initialized { get; set; }

    /// <summary>Seconds of game time since the last Propaganda reputation tick.</summary>
    public float ReputationTimer { get; set; }

    public int TotalAlertsPosted { get; set; }
    public long TotalTradeBonusCredits { get; set; }
    public long TotalReputationGranted { get; set; }

    public bool Has(BeaconChannel channel) => Channels.Contains(channel);

    public JsonObject ToJson()
    {
        var channels = new JsonArray();
        foreach (var channel in Channels) channels.Add(channel.ToString());
        return new JsonObject
        {
            { "channels", channels },
            { "initialized", Initialized },
            { "reputationTimer", ReputationTimer },
            { "totalAlerts", TotalAlertsPosted },
            { "totalTradeBonus", TotalTradeBonusCredits },
            { "totalReputation", TotalReputationGranted },
        };
    }

    public static CommsBeaconState FromJson(JsonObject obj)
    {
        var st = new CommsBeaconState();
        if (obj == null) return st;

        if (obj["channels"].IsJsonArray)
        {
            foreach (var value in obj["channels"].AsJsonArray)
            {
                if (value.IsString && CommsBeaconRules.TryParse(value.AsString, out var channel) && !st.Channels.Contains(channel))
                    st.Channels.Add(channel);
            }
        }
        // A beacon saved with channels was set up; one saved without the flag but with channels was too.
        st.Initialized = obj["initialized"].IsBoolean ? obj["initialized"].AsBoolean : st.Channels.Count > 0;
        if (obj["reputationTimer"].IsNumber)
        {
            double timer = obj["reputationTimer"].AsNumber;
            st.ReputationTimer = double.IsNaN(timer) || double.IsInfinity(timer) ? 0f : (float)Math.Max(0.0, timer);
        }
        if (obj["totalAlerts"].IsNumber) st.TotalAlertsPosted = Math.Max(0, obj["totalAlerts"].AsInteger);
        if (obj["totalTradeBonus"].IsNumber) st.TotalTradeBonusCredits = Math.Max(0L, (long)obj["totalTradeBonus"].AsNumber);
        if (obj["totalReputation"].IsNumber) st.TotalReputationGranted = Math.Max(0L, (long)obj["totalReputation"].AsNumber);
        return st;
    }
}
