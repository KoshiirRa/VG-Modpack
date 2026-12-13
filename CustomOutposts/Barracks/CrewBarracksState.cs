using System;
using System.Collections.Generic;
using LightJson;

namespace CustomOutposts.Barracks;

public sealed class CrewBarracksState
{
    public const string JsonKey = "crewBarracksData";

    public bool PassiveEnabled { get; set; } = true;
    public bool AutoReplenishEnabled { get; set; } = true;
    public Dictionary<string, int> RoleTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public float RecruitTimer { get; set; }
    public float ReplenishTimer { get; set; }
    public bool PausedLowCredits { get; set; }
    public bool PausedReserveFull { get; set; }
    public int TotalRecruited { get; set; }
    public int TotalReplenished { get; set; }
    public string LastNote { get; set; } = string.Empty;

    public int GetTarget(string crewId)
    {
        return !string.IsNullOrEmpty(crewId) && RoleTargets.TryGetValue(crewId, out int val) ? val : 0;
    }

    public void SetTarget(string crewId, int target)
    {
        if (string.IsNullOrEmpty(crewId)) return;
        RoleTargets[crewId] = Math.Max(0, Math.Min(9999, target));
    }

    public JsonObject ToJson()
    {
        var targetsObj = new JsonObject();
        foreach (var kv in RoleTargets)
        {
            if (kv.Value > 0)
            {
                targetsObj[kv.Key] = kv.Value;
            }
        }

        return new JsonObject
        {
            { "passiveEnabled", PassiveEnabled },
            { "autoReplenishEnabled", AutoReplenishEnabled },
            { "roleTargets", targetsObj },
            { "recruitTimer", RecruitTimer },
            { "totalRecruited", TotalRecruited },
            { "totalReplenished", TotalReplenished },
        };
    }

    public static CrewBarracksState FromJson(JsonObject obj)
    {
        var st = new CrewBarracksState();
        if (obj == null) return st;

        if (obj["passiveEnabled"].IsBoolean) st.PassiveEnabled = obj["passiveEnabled"].AsBoolean;
        if (obj["autoReplenishEnabled"].IsBoolean) st.AutoReplenishEnabled = obj["autoReplenishEnabled"].AsBoolean;
        if (obj["recruitTimer"].IsNumber) st.RecruitTimer = (float)obj["recruitTimer"].AsNumber;
        if (obj["totalRecruited"].IsNumber) st.TotalRecruited = obj["totalRecruited"].AsInteger;
        if (obj["totalReplenished"].IsNumber) st.TotalReplenished = obj["totalReplenished"].AsInteger;

        if (obj["roleTargets"].IsJsonObject)
        {
            foreach (var kv in obj["roleTargets"].AsJsonObject)
            {
                if (kv.Value.IsNumber && kv.Value.AsInteger > 0)
                {
                    st.RoleTargets[kv.Key] = kv.Value.AsInteger;
                }
            }
        }

        return st;
    }
}
