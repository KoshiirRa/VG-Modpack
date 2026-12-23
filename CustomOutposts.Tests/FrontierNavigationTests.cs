using System.Collections.Generic;
using System.Linq;
using CustomOutposts.SubspaceFrontier;
using LightJson;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, M7: the Jump Gate save rewrite can put a Frontier outpost's GUID in place of a gate waypoint, and the
/// Frontier rewrite only dropped the player's original waypoint GUIDs, so that outpost stayed in the vanilla save.
/// Saving inside the Frontier also cleared every waypoint and the map position for good. The Frontier now strips
/// every Frontier GUID from the final JSON, keeps what it removed in its payload, and puts it back on load.
/// </summary>
public sealed class FrontierNavigationTests
{
    private static readonly HashSet<string> Frontier = new() { "fr-system", "fr-outpost", "fr-belt", "fr-gate" };

    private static JsonObject Save(params string[] waypoints) => new()
    {
        ["currentSystem"] = "home-system",
        ["waypoints"] = new JsonArray(waypoints.Select(w => (JsonValue)w).ToArray()),
        ["lastMiningPOI"] = "fr-belt",
        ["lastStation"] = "home-station",
        ["mapPosition"] = new JsonObject { ["x"] = 12.5, ["y"] = -3 },
    };

    private static string[] Waypoints(JsonObject data) => data["waypoints"].AsJsonArray.Select(w => w.AsString).ToArray();

    private static bool Exists(string guid) => true;

    [Fact]
    public void Outside_MixedRoute_StripsOnlyFrontierStops_IncludingAGateStandIn_AndRoundTrips()
    {
        // "fr-outpost" is what the Jump Gate patch wrote in place of a gate inside the Frontier.
        var data = Save("home-station", "fr-outpost", "trade-hub");

        var nav = SubspaceFrontierSaveJson.StripFrontierNavigation(data, Frontier, playerInside: false);

        Assert.Equal(new[] { "home-station", "trade-hub" }, Waypoints(data));
        Assert.True(data["lastMiningPOI"].IsNull);
        Assert.Equal("home-station", data["lastStation"].AsString);
        Assert.Equal(12.5, data["mapPosition"]["x"].AsNumber);
        Assert.DoesNotContain(Frontier, g => data.ToString().Contains("\"" + g + "\""));

        var reloaded = JsonValue.Parse(data.ToString()).AsJsonObject;
        var savedNav = JsonValue.Parse(nav.ToString());
        SubspaceFrontierSaveJson.RestoreFrontierNavigation(reloaded, savedNav, Exists, locationRestored: false);

        Assert.Equal(new[] { "home-station", "fr-outpost", "trade-hub" }, Waypoints(reloaded));
        Assert.Equal("fr-belt", reloaded["lastMiningPOI"].AsString);
    }

    [Fact]
    public void Inside_MixedRoute_KeepsTheWholeRouteAndPosition_ForRestore()
    {
        var data = Save("fr-gate", "fr-outpost", "home-station");

        var nav = SubspaceFrontierSaveJson.StripFrontierNavigation(data, Frontier, playerInside: true);
        data["mapPosition"] = new JsonObject { ["x"] = 0, ["y"] = 0 }; // what the host stand-in rewrite writes

        Assert.Empty(Waypoints(data));
        Assert.DoesNotContain(Frontier, g => data.ToString().Contains("\"" + g + "\""));

        SubspaceFrontierSaveJson.RestoreFrontierNavigation(data, nav, Exists, locationRestored: true);

        Assert.Equal(new[] { "fr-gate", "fr-outpost", "home-station" }, Waypoints(data));
        Assert.Equal(12.5, data["mapPosition"]["x"].AsNumber);
    }

    [Fact]
    public void Restore_DropsPlacesThatNoLongerExist_AndKeepsPositionUnlessLocationCameBack()
    {
        var data = Save("fr-outpost", "home-station");
        var nav = SubspaceFrontierSaveJson.StripFrontierNavigation(data, Frontier, playerInside: true);
        data["mapPosition"] = new JsonObject { ["x"] = 0, ["y"] = 0 };

        SubspaceFrontierSaveJson.RestoreFrontierNavigation(data, nav, g => g != "fr-outpost", locationRestored: false);

        Assert.Equal(new[] { "home-station" }, Waypoints(data));
        Assert.Equal(0, data["mapPosition"]["x"].AsNumber);
    }

    [Fact]
    public void NothingInTheFrontier_ChangesNothing()
    {
        var data = Save("home-station");
        data["lastMiningPOI"] = "home-belt";
        string before = data.ToString();

        Assert.True(SubspaceFrontierSaveJson.StripFrontierNavigation(data, Frontier, playerInside: false).IsNull);
        Assert.Equal(before, data.ToString());
    }

    [Fact]
    public void SavedNavigation_RoundTripsThroughThePayload()
    {
        var state = new SubspaceFrontierState { SectorGuid = "sector", SavedNavigation = new JsonObject { ["waypoints"] = new JsonArray("a") } };
        var back = SubspaceFrontierState.FromJson(state.ToJson(JsonValue.Null));
        Assert.Equal("a", back.SavedNavigation["waypoints"][0].AsString);
    }
}
