using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CustomOutposts.CommsBeacon;
using CustomOutposts.JumpGates;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Xunit;

namespace CustomOutposts.Tests;

public sealed class CommsBeaconLogicTests
{
    private static CommsBeaconConfig NewConfig()
    {
        string path = Path.Combine(Path.GetTempPath(), "comms-beacon-tests-" + Guid.NewGuid().ToString("N") + ".cfg");
        var cfg = new CommsBeaconConfig(new ConfigFile(path, saveOnInit: false));
        if (File.Exists(path)) File.Delete(path);
        return cfg;
    }

    // A line of sectors A - B - C - D - E, plus an island X with no gates.
    private static readonly Dictionary<string, string[]> Line = new()
    {
        ["A"] = new[] { "B" },
        ["B"] = new[] { "A", "C" },
        ["C"] = new[] { "B", "D" },
        ["D"] = new[] { "C", "E" },
        ["E"] = new[] { "D" },
        ["X"] = Array.Empty<string>(),
    };

    private static IEnumerable<string> Within(string origin, int hops)
    {
        var seen = new HashSet<string> { origin };
        var frontier = new List<string> { origin };
        for (int i = 0; i < hops; i++)
        {
            var next = new List<string>();
            foreach (var s in frontier)
            {
                if (!Line.TryGetValue(s, out var n)) continue;
                foreach (var t in n)
                {
                    if (seen.Add(t)) next.Add(t);
                }
            }
            frontier = next;
        }
        return seen;
    }

    private static BeaconSource Beacon(string guid, string sector, int tier, params BeaconChannel[] channels)
    {
        var cfg = NewConfig();
        return new BeaconSource
        {
            StationGuid = guid,
            SectorGuid = sector,
            Tier = tier,
            RangeHops = cfg.GetRangeHops(tier),
            MaxChannels = cfg.GetMaxChannels(tier),
            Active = true,
            Channels = channels,
        };
    }

    private static HashSet<string> Covered(BeaconCoverage coverage, BeaconChannel channel)
        => coverage.Sectors(channel).Keys.ToHashSet();

    // -----------------------------------------------------------------
    // Config: channels, range and effects by tier
    // -----------------------------------------------------------------

    [Fact]
    public void Config_OneChannelAtT1ToT3AndTwoAtT4T5()
    {
        var cfg = NewConfig();
        Assert.Equal(new[] { 1, 1, 1, 2, 2 }, Enumerable.Range(1, 5).Select(cfg.GetMaxChannels).ToArray());
    }

    [Fact]
    public void Config_RangeIsHomeSectorUntilT3ThenOneAndTwoHops()
    {
        var cfg = NewConfig();
        Assert.Equal(new[] { 0, 0, 0, 1, 2 }, Enumerable.Range(1, 5).Select(cfg.GetRangeHops).ToArray());
    }

    [Fact]
    public void Config_EveryEffectGrowsWithTier()
    {
        var cfg = NewConfig();
        var series = new Func<int, float>[]
        {
            cfg.GetTradeRevenuePct,
            cfg.GetPropagandaAttackerPct,
            t => cfg.GetPropagandaReputation(t),
            cfg.GetTelemetryFleetPct,
            cfg.GetEarlyWarningFirepowerPct,
            cfg.GetEarlyWarningDrainSlowPct,
        };
        foreach (var get in series)
        {
            var values = Enumerable.Range(1, 5).Select(get).ToArray();
            Assert.True(values[0] > 0f);
            for (int i = 1; i < values.Length; i++) Assert.True(values[i] > values[i - 1], string.Join(",", values));
        }
    }

    [Fact]
    public void Config_EarlyWarningDefaultsSpanTheRoadmapRange()
    {
        var cfg = NewConfig();
        Assert.Equal(15f, cfg.GetEarlyWarningFirepowerPct(1));
        Assert.Equal(60f, cfg.GetEarlyWarningFirepowerPct(5));
        Assert.Equal(20f, cfg.GetEarlyWarningDrainSlowPct(1));
        Assert.Equal(75f, cfg.GetEarlyWarningDrainSlowPct(5));
        Assert.True(cfg.EarlyWarningAlerts.Value);
        Assert.Equal(600.0, cfg.GetAlertCooldownSeconds());
        Assert.Equal(BeaconChannel.EarlyWarning, cfg.DefaultChannel.Value);
        Assert.Equal(ReputationLevel.Respected, cfg.PropagandaReputationCap.Value);
    }

    [Fact]
    public void Config_ReadsCustomCsvAndFallsBackOnGarbage()
    {
        var cfg = NewConfig();
        cfg.MaxChannelsByTier.Value = "2,x,9,-1";
        cfg.RangeSectorHopsByTier.Value = "1,-3,2";
        cfg.TradeRevenueBonusPctByTier.Value = "-5,NaN,20";
        cfg.PropagandaAttackerWeakenPctByTier.Value = "200";
        cfg.EarlyWarningAlertCooldownMinutes.Value = -4f;

        Assert.Equal(2, cfg.GetMaxChannels(1));
        Assert.Equal(1, cfg.GetMaxChannels(2));  // garbage -> default
        Assert.Equal(4, cfg.GetMaxChannels(3));  // clamped to the four channels there are
        Assert.Equal(0, cfg.GetMaxChannels(4));  // negative -> none
        Assert.Equal(2, cfg.GetMaxChannels(5));  // missing -> default
        Assert.Equal(1, cfg.GetRangeHops(1));
        Assert.Equal(0, cfg.GetRangeHops(2));    // negative -> home sector
        Assert.Equal(0f, cfg.GetTradeRevenuePct(1));
        Assert.Equal(0f, cfg.GetTradeRevenuePct(2));
        Assert.Equal(20f, cfg.GetTradeRevenuePct(3));
        Assert.Equal(90f, cfg.GetPropagandaAttackerPct(1));
        Assert.Equal(600.0, cfg.GetAlertCooldownSeconds());
    }

    [Fact]
    public void Config_TiersOutsideOneToFiveClamp()
    {
        var cfg = NewConfig();
        Assert.Equal(cfg.GetMaxChannels(1), cfg.GetMaxChannels(0));
        Assert.Equal(cfg.GetRangeHops(5), cfg.GetRangeHops(9));
        Assert.Equal(cfg.GetEarlyWarningFirepowerPct(5), cfg.GetEarlyWarningFirepowerPct(42));
    }

    [Fact]
    public void Config_DescribesEveryChannel()
    {
        var cfg = NewConfig();
        foreach (var channel in CommsBeaconRules.AllChannels)
        {
            string text = cfg.DescribeEffect(channel, 3);
            Assert.False(string.IsNullOrWhiteSpace(text));
        }
        Assert.Contains("+35%", cfg.DescribeEffect(BeaconChannel.EarlyWarning, 3));
        Assert.Contains("-11%", cfg.DescribeEffect(BeaconChannel.Propaganda, 3));
    }

    [Fact]
    public void Definition_UsesTheNextFreeTypeIdAndVanillaSafeFallback()
    {
        var def = new CommsBeaconDefinition(NewConfig());
        Assert.Equal("comms_beacon", def.Id);
        Assert.Equal(106, (int)def.StationType);
        Assert.NotEqual(JumpGateService.StationType, def.StationType);
        Assert.Equal(PlayerStationType.ConstructionYard, def.VanillaSaveFallback);
        Assert.Equal(1, def.MaxPerSystem);
        Assert.True(def.HasDedicatedOperationsSection);
        Assert.Equal("Signal Array", def.SignaturePart);
        Assert.Equal(5000f, def.GetMaterialCapacityAtTier(1));
        Assert.Equal(25000f, def.GetMaterialCapacityAtTier(5));

        var loc = def.GetLocalizationEntries().ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Contains(CommsBeaconService.AlertAttackKey, loc.Keys);
        Assert.Contains(CommsBeaconService.AlertRaidKey, loc.Keys);
        Assert.Contains("{3}", loc[CommsBeaconService.AlertAttackKey]);
        Assert.Contains("{4}", loc[CommsBeaconService.AlertRaidKey]);
        Assert.DoesNotContain("{5}", loc[CommsBeaconService.AlertRaidKey]);
    }

    [Fact]
    public void Definition_TierRowsCoverChannelsRangeAndEveryEffect()
    {
        var def = new CommsBeaconDefinition(NewConfig());
        var rows = new List<Behaviour.UI.Spacestation.Location.StationWindow.StationTierChangeRow>();
        def.AddTierChangeRows(rows, 3, 4);
        var byLabel = rows.ToDictionary(r => r.label);
        Assert.Equal("1", byLabel["Channels"].now);
        Assert.Equal("2", byLabel["Channels"].next);
        Assert.Equal("Home sector", byLabel["Broadcast Range"].now);
        Assert.Equal("Home sector +1 sector hop", byLabel["Broadcast Range"].next);
        Assert.Equal(7, rows.Count);
    }

    // -----------------------------------------------------------------
    // Channels
    // -----------------------------------------------------------------

    [Fact]
    public void EffectiveChannels_DropRepeatsUnknownsAndExtrasBeyondTheSlots()
    {
        var chosen = new[] { BeaconChannel.Trade, BeaconChannel.Trade, (BeaconChannel)99, BeaconChannel.Telemetry, BeaconChannel.Propaganda };
        Assert.Equal(new[] { BeaconChannel.Trade }, CommsBeaconRules.EffectiveChannels(chosen, 1));
        Assert.Equal(new[] { BeaconChannel.Trade, BeaconChannel.Telemetry }, CommsBeaconRules.EffectiveChannels(chosen, 2));
        Assert.Empty(CommsBeaconRules.EffectiveChannels(chosen, 0));
        Assert.Empty(CommsBeaconRules.EffectiveChannels(null, 2));
    }

    [Fact]
    public void Toggle_WithOneSlotSwitchesChannels()
    {
        var channels = new List<BeaconChannel> { BeaconChannel.EarlyWarning };
        Assert.Equal(ChannelToggleResult.Replaced, CommsBeaconRules.Toggle(channels, BeaconChannel.Trade, 1));
        Assert.Equal(new[] { BeaconChannel.Trade }, channels);
        Assert.Equal(ChannelToggleResult.Disabled, CommsBeaconRules.Toggle(channels, BeaconChannel.Trade, 1));
        Assert.Empty(channels);
        Assert.Equal(ChannelToggleResult.Enabled, CommsBeaconRules.Toggle(channels, BeaconChannel.Propaganda, 1));
        Assert.Equal(new[] { BeaconChannel.Propaganda }, channels);
    }

    [Fact]
    public void Toggle_WithTwoSlotsAddsThenRefusesAThird()
    {
        var channels = new List<BeaconChannel> { BeaconChannel.EarlyWarning };
        Assert.Equal(ChannelToggleResult.Enabled, CommsBeaconRules.Toggle(channels, BeaconChannel.Telemetry, 2));
        Assert.Equal(new[] { BeaconChannel.EarlyWarning, BeaconChannel.Telemetry }, channels);
        Assert.Equal(ChannelToggleResult.Full, CommsBeaconRules.Toggle(channels, BeaconChannel.Trade, 2));
        Assert.Equal(new[] { BeaconChannel.EarlyWarning, BeaconChannel.Telemetry }, channels);
        Assert.Equal(ChannelToggleResult.Disabled, CommsBeaconRules.Toggle(channels, BeaconChannel.EarlyWarning, 2));
        Assert.Equal(new[] { BeaconChannel.Telemetry }, channels);
    }

    [Fact]
    public void Toggle_TrimsChannelsLeftOverFromAHigherSlotCount()
    {
        // Saved with two channels, but the config now allows one: the first one stays, the extra is dropped.
        var channels = new List<BeaconChannel> { BeaconChannel.Trade, BeaconChannel.Telemetry };
        Assert.Equal(ChannelToggleResult.Disabled, CommsBeaconRules.Toggle(channels, BeaconChannel.Trade, 1));
        Assert.Empty(channels);
    }

    [Fact]
    public void Toggle_NoSlotsAndUnknownChannelsAreRefused()
    {
        var channels = new List<BeaconChannel>();
        Assert.Equal(ChannelToggleResult.NoSlots, CommsBeaconRules.Toggle(channels, BeaconChannel.Trade, 0));
        Assert.Equal(ChannelToggleResult.NoSlots, CommsBeaconRules.Toggle(channels, (BeaconChannel)7, 2));
        Assert.Equal(ChannelToggleResult.NoSlots, CommsBeaconRules.Toggle(null, BeaconChannel.Trade, 2));
        Assert.Empty(channels);
    }

    [Theory]
    [InlineData("EarlyWarning", true, BeaconChannel.EarlyWarning)]
    [InlineData(" trade ", true, BeaconChannel.Trade)]
    [InlineData("Telemetry", true, BeaconChannel.Telemetry)]
    [InlineData("3", false, BeaconChannel.Trade)]
    [InlineData("Broadcast", false, BeaconChannel.Trade)]
    [InlineData("", false, BeaconChannel.Trade)]
    public void TryParse_AcceptsNamesOnly(string text, bool ok, BeaconChannel expected)
    {
        Assert.Equal(ok, CommsBeaconRules.TryParse(text, out var channel));
        if (ok) Assert.Equal(expected, channel);
    }

    // -----------------------------------------------------------------
    // Range and highest-tier-wins
    // -----------------------------------------------------------------

    [Theory]
    [InlineData(1, "C")]
    [InlineData(2, "C")]
    [InlineData(3, "C")]
    [InlineData(4, "B,C,D")]
    [InlineData(5, "A,B,C,D,E")]
    public void Coverage_RangeByTier(int tier, string expected)
    {
        var coverage = CommsBeaconRules.BuildCoverage(new[] { Beacon("b1", "C", tier, BeaconChannel.EarlyWarning) }, Within);
        Assert.Equal(expected.Split(',').ToHashSet(), Covered(coverage, BeaconChannel.EarlyWarning));
        Assert.Empty(Covered(coverage, BeaconChannel.Trade));
        Assert.Equal(tier, coverage.Get(BeaconChannel.EarlyWarning, "C").Tier);
        Assert.False(coverage.Get(BeaconChannel.EarlyWarning, "X").Covered);
    }

    [Fact]
    public void Coverage_HighestTierWinsPerSectorAndDoesNotStack()
    {
        var coverage = CommsBeaconRules.BuildCoverage(new[]
        {
            Beacon("low", "C", 2, BeaconChannel.EarlyWarning),
            Beacon("high", "B", 4, BeaconChannel.EarlyWarning),
        }, Within);

        var c = coverage.Get(BeaconChannel.EarlyWarning, "C");
        Assert.Equal(4, c.Tier);
        Assert.Equal("high", c.StationGuid);
        Assert.Equal("high", coverage.Get(BeaconChannel.EarlyWarning, "A").StationGuid);
        Assert.False(coverage.Get(BeaconChannel.EarlyWarning, "D").Covered);
    }

    [Fact]
    public void Coverage_IsResolvedPerChannel()
    {
        var coverage = CommsBeaconRules.BuildCoverage(new[]
        {
            Beacon("t5", "C", 5, BeaconChannel.Trade, BeaconChannel.Telemetry),
            Beacon("t2", "C", 2, BeaconChannel.EarlyWarning),
        }, Within);

        Assert.Equal(5, coverage.Get(BeaconChannel.Trade, "C").Tier);
        Assert.Equal(5, coverage.Get(BeaconChannel.Telemetry, "E").Tier);
        Assert.Equal(2, coverage.Get(BeaconChannel.EarlyWarning, "C").Tier);
        Assert.False(coverage.Get(BeaconChannel.EarlyWarning, "B").Covered);
        Assert.False(coverage.Get(BeaconChannel.Propaganda, "C").Covered);
    }

    [Fact]
    public void Coverage_TiesGoToTheLowerStationGuidWhateverTheOrder()
    {
        var a = Beacon("aaa", "C", 3, BeaconChannel.Trade);
        var b = Beacon("bbb", "C", 3, BeaconChannel.Trade);
        Assert.Equal("aaa", CommsBeaconRules.BuildCoverage(new[] { a, b }, Within).Get(BeaconChannel.Trade, "C").StationGuid);
        Assert.Equal("aaa", CommsBeaconRules.BuildCoverage(new[] { b, a }, Within).Get(BeaconChannel.Trade, "C").StationGuid);
    }

    [Fact]
    public void Coverage_InactiveBeaconsAndExtraChannelsCoverNothing()
    {
        var raided = Beacon("raided", "C", 5, BeaconChannel.EarlyWarning);
        raided.Active = false;
        // A T3 beacon holding two saved channels only broadcasts the first.
        var t3 = Beacon("t3", "A", 3, BeaconChannel.Trade, BeaconChannel.Propaganda);
        var coverage = CommsBeaconRules.BuildCoverage(new[] { raided, t3 }, Within);

        Assert.Empty(Covered(coverage, BeaconChannel.EarlyWarning));
        Assert.True(coverage.Get(BeaconChannel.Trade, "A").Covered);
        Assert.Empty(Covered(coverage, BeaconChannel.Propaganda));
    }

    [Fact]
    public void Coverage_AlwaysIncludesTheHomeSectorAndSkipsBadInput()
    {
        var island = Beacon("isle", "X", 5, BeaconChannel.Telemetry);
        var noSector = Beacon("nowhere", "", 5, BeaconChannel.Telemetry);
        var coverage = CommsBeaconRules.BuildCoverage(new[] { island, noSector, null }, (s, h) => Array.Empty<string>());
        Assert.Equal(new HashSet<string> { "X" }, Covered(coverage, BeaconChannel.Telemetry));
        Assert.Empty(Covered(CommsBeaconRules.BuildCoverage(null, Within), BeaconChannel.Telemetry));
        Assert.False(BeaconCoverage.Empty.Get(BeaconChannel.Trade, "C").Covered);
        Assert.False(coverage.Get((BeaconChannel)12, "X").Covered);
    }

    [Fact]
    public void FactionWinners_StrongestBeaconWinsEachFactionOnce()
    {
        var winners = CommsBeaconRules.ResolveFactionWinners(new[]
        {
            ("navy", new BeaconHit(2, "b2")),
            ("navy", new BeaconHit(4, "b4")),
            ("navy", new BeaconHit(4, "b4")),
            ("traders", new BeaconHit(2, "b2")),
            ("", new BeaconHit(5, "b5")),
            ("ghosts", BeaconHit.None),
        });
        Assert.Equal(2, winners.Count);
        Assert.Equal("b4", winners["navy"].StationGuid);
        Assert.Equal("b2", winners["traders"].StationGuid);
    }

    // -----------------------------------------------------------------
    // Effect numbers
    // -----------------------------------------------------------------

    [Theory]
    [InlineData(0, 40, 15000, 40)]
    [InlineData(14990, 40, 15000, 10)]
    [InlineData(15000, 40, 15000, 0)]
    [InlineData(20000, 40, 15000, 0)]
    [InlineData(-3000, 0, 15000, 0)]
    [InlineData(int.MinValue, 80, int.MaxValue, 80)]
    public void ReputationGain_StopsAtTheCap(int current, int rate, int cap, int expected)
    {
        Assert.Equal(expected, CommsBeaconRules.ReputationGain(current, rate, cap));
    }

    [Fact]
    public void Drain_SlowerByTheConfiguredShare()
    {
        Assert.Equal(1f, CommsBeaconRules.DrainMultiplier(0f));
        Assert.Equal(1f, CommsBeaconRules.DrainMultiplier(-10f));
        Assert.Equal(1f, CommsBeaconRules.DrainMultiplier(float.NaN));
        Assert.Equal(1f / 1.2f, CommsBeaconRules.DrainMultiplier(20f), 5);
        Assert.Equal(1f / 1.75f, CommsBeaconRules.DrainMultiplier(75f), 5);

        // 1000 hull, a round knocks off 300; at +50% the station keeps 1000 - 300/1.5 = 800.
        Assert.Equal(800f, CommsBeaconRules.SlowDrain(1000f, 700f, CommsBeaconRules.DrainMultiplier(50f)), 3);
        // Never heals, never goes negative, no change at multiplier 1 or when nothing was lost.
        Assert.Equal(1000f, CommsBeaconRules.SlowDrain(1000f, 1000f, 0.5f));
        Assert.Equal(1200f, CommsBeaconRules.SlowDrain(1000f, 1200f, 0.5f));
        Assert.Equal(0f, CommsBeaconRules.SlowDrain(10f, 0f, 1f));
        Assert.Equal(0f, CommsBeaconRules.SlowDrain(100f, -500f, 0.5f));
        Assert.Equal(100f, CommsBeaconRules.SlowDrain(100f, 0f, 0f));
    }

    [Fact]
    public void Drain_ExtendsHowLongAStationHoldsOut()
    {
        // Rounds until a 1000-hull station breaks under a steady 100 per round.
        int Rounds(float slowPct)
        {
            float hull = 1000f;
            float m = CommsBeaconRules.DrainMultiplier(slowPct);
            int rounds = 0;
            while (hull > 0f && rounds < 1000)
            {
                hull = CommsBeaconRules.SlowDrain(hull, hull - 100f, m);
                rounds++;
            }
            return rounds;
        }
        // 1000 / (100 / 1.2) = 12 rounds and 1000 / (100 / 1.75) = 17.5 rounds, give or take float rounding.
        Assert.Equal(10, Rounds(0f));
        Assert.InRange(Rounds(20f), 12, 13);
        Assert.Equal(18, Rounds(75f));
    }

    [Fact]
    public void BoostWeakenAndTradeBonus()
    {
        Assert.Equal(115f, CommsBeaconRules.Boost(100f, 15f), 3);
        Assert.Equal(100f, CommsBeaconRules.Boost(100f, -15f));
        Assert.Equal(82f, CommsBeaconRules.Weaken(100f, 18f), 3);
        Assert.Equal(10f, CommsBeaconRules.Weaken(100f, 300f), 3);
        Assert.Equal(100f, CommsBeaconRules.Weaken(100f, 0f));

        Assert.Equal(1500L, CommsBeaconRules.TradeBonus(10000L, 15f));
        Assert.Equal(0L, CommsBeaconRules.TradeBonus(19L, 5f));
        Assert.Equal(0L, CommsBeaconRules.TradeBonus(-100L, 5f));
        Assert.Equal(0L, CommsBeaconRules.TradeBonus(100000L, 0f));
        Assert.Equal(999_999_999L, CommsBeaconRules.TradeBonus(9_999_999_999L, 10f));
    }

    // -----------------------------------------------------------------
    // Early Warning alerts
    // -----------------------------------------------------------------

    [Fact]
    public void Alerts_OncePerFleetAndTargetInsideTheCooldown()
    {
        var memo = new Dictionary<string, double>();
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "fleet1|sysA", 100.0, 600.0));
        Assert.False(CommsBeaconRules.ShouldAlert(memo, "fleet1|sysA", 400.0, 600.0));
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "fleet1|sysB", 400.0, 600.0));
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "fleet2|sysA", 400.0, 600.0));
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "fleet1|sysA", 700.0, 600.0));
        Assert.False(CommsBeaconRules.ShouldAlert(memo, "", 700.0, 600.0));
        Assert.False(CommsBeaconRules.ShouldAlert(null, "x", 700.0, 600.0));
    }

    [Fact]
    public void Alerts_ClockGoingBackwardsDoesNotSilenceThem()
    {
        // A new session restarts the game clock; an alert remembered from later must not block one now.
        var memo = new Dictionary<string, double> { ["fleet|sys"] = 5000.0 };
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "fleet|sys", 10.0, 600.0));
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "other", 10.0, 0.0));
        Assert.True(CommsBeaconRules.ShouldAlert(memo, "other", 10.0, 0.0));
    }

    [Fact]
    public void Alerts_PruneDropsOldAndFutureEntries()
    {
        var memo = new Dictionary<string, double> { ["old"] = 0.0, ["fresh"] = 900.0, ["future"] = 5000.0 };
        CommsBeaconRules.PruneAlerts(memo, 1000.0, 600.0);
        Assert.Equal(new[] { "fresh" }, memo.Keys.ToArray());
    }

    [Theory]
    [InlineData(0.0, "moments")]
    [InlineData(30.0, "1 minute")]
    [InlineData(61.0, "2 minutes")]
    [InlineData(double.NaN, "moments")]
    public void FormatMinutes_ReadsNaturally(double seconds, string expected)
    {
        Assert.Equal(expected, CommsBeaconRules.FormatMinutes(seconds));
    }

    [Fact]
    public void DescribeRange_ReadsNaturally()
    {
        Assert.Equal("Home sector", CommsBeaconRules.DescribeRange(0));
        Assert.Equal("Home sector +1 sector hop", CommsBeaconRules.DescribeRange(1));
        Assert.Equal("Home sector +2 sector hops", CommsBeaconRules.DescribeRange(2));
    }

    // -----------------------------------------------------------------
    // Save state
    // -----------------------------------------------------------------

    [Fact]
    public void State_RoundTripsThroughJson()
    {
        var st = new CommsBeaconState
        {
            Initialized = true,
            ReputationTimer = 1234.5f,
            TotalAlertsPosted = 3,
            TotalTradeBonusCredits = 987654321L,
            TotalReputationGranted = 420,
        };
        st.Channels.Add(BeaconChannel.Telemetry);
        st.Channels.Add(BeaconChannel.EarlyWarning);

        var json = st.ToJson();
        Assert.Equal("Telemetry", json["channels"].AsJsonArray[0].AsString);
        var back = CommsBeaconState.FromJson(JsonValue.Parse(json.ToString()).AsJsonObject);

        Assert.Equal(new[] { BeaconChannel.Telemetry, BeaconChannel.EarlyWarning }, back.Channels);
        Assert.True(back.Initialized);
        Assert.Equal(1234.5f, back.ReputationTimer, 2);
        Assert.Equal(3, back.TotalAlertsPosted);
        Assert.Equal(987654321L, back.TotalTradeBonusCredits);
        Assert.Equal(420L, back.TotalReputationGranted);
    }

    [Fact]
    public void State_FromJsonSkipsGarbageAndDuplicates()
    {
        var obj = new JsonObject
        {
            { "channels", new JsonArray { "Trade", "Trade", "Broadcast", 2, "propaganda" } },
            { "reputationTimer", -50 },
            { "totalAlerts", -1 },
            { "totalTradeBonus", "lots" },
        };
        var st = CommsBeaconState.FromJson(obj);
        Assert.Equal(new[] { BeaconChannel.Trade, BeaconChannel.Propaganda }, st.Channels);
        Assert.True(st.Initialized); // channels were saved, so it was set up
        Assert.Equal(0f, st.ReputationTimer);
        Assert.Equal(0, st.TotalAlertsPosted);
        Assert.Equal(0L, st.TotalTradeBonusCredits);
    }

    [Fact]
    public void State_AllChannelsSwitchedOffStaysOff()
    {
        var off = CommsBeaconState.FromJson(new JsonObject { { "channels", new JsonArray() }, { "initialized", true } });
        Assert.Empty(off.Channels);
        Assert.True(off.Initialized);

        var fresh = CommsBeaconState.FromJson(new JsonObject());
        Assert.False(fresh.Initialized);
        Assert.Empty(CommsBeaconState.FromJson(null).Channels);
    }

    [Fact]
    public void StateJsonKey_IsCommsBeaconData()
    {
        Assert.Equal("commsBeaconData", CommsBeaconState.JsonKey);
    }

    // -----------------------------------------------------------------
    // Harmony targets
    // -----------------------------------------------------------------

    [Fact]
    public void HarmonyPatches_TargetRealMethodsWithMatchingParameters()
    {
        var asm = typeof(CommsBeaconService).Assembly;
        var patchType = asm.GetType("CustomOutposts.Patches.CommsBeaconPatches", throwOnError: true);
        var problems = new List<string>();
        var stateTypes = new Dictionary<MethodBase, HashSet<Type>>();
        int checkedCount = 0;

        foreach (var method in patchType.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var attrs = method.GetCustomAttributes<HarmonyPatch>().ToList();
            if (attrs.Count == 0) continue;
            var info = HarmonyMethod.Merge(attrs.Select(a => a.info).ToList());
            var target = AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes);
            if (target == null)
            {
                problems.Add($"{method.Name}: {info.declaringType?.Name}.{info.methodName} not found");
                continue;
            }
            checkedCount++;

            var targetParams = target.GetParameters().ToDictionary(p => p.Name, p => p.ParameterType);
            foreach (var p in method.GetParameters())
            {
                if (p.Name == "__state")
                {
                    if (!stateTypes.TryGetValue(target, out var set)) stateTypes[target] = set = new HashSet<Type>();
                    set.Add(p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType);
                    continue;
                }
                if (p.Name == "__result")
                {
                    var resultType = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                    if (target is MethodInfo mi && mi.ReturnType != resultType)
                        problems.Add($"{method.Name}: __result is {resultType.Name}, {target.Name} returns {mi.ReturnType.Name}");
                    continue;
                }
                if (p.Name.StartsWith("__", StringComparison.Ordinal)) continue;
                if (!targetParams.TryGetValue(p.Name, out var type))
                {
                    problems.Add($"{method.Name}: {target.DeclaringType?.Name}.{target.Name} has no parameter '{p.Name}'");
                    continue;
                }
                var mine = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                var theirs = type.IsByRef ? type.GetElementType() : type;
                if (!mine.IsAssignableFrom(theirs))
                    problems.Add($"{method.Name}: '{p.Name}' is {theirs.Name} on {target.Name}, {mine.Name} here");
                if (p.ParameterType.IsByRef && !type.IsByRef && method.GetCustomAttribute<HarmonyPrefix>() == null)
                    problems.Add($"{method.Name}: ref '{p.Name}' only works in a prefix");
            }
        }

        // A prefix and postfix of one target share __state, so they must agree on its type.
        foreach (var kv in stateTypes)
        {
            if (kv.Value.Count != 1) problems.Add($"{kv.Key.Name}: __state types disagree ({string.Join(", ", kv.Value.Select(t => t.Name))})");
        }

        Assert.Empty(problems);
        Assert.Equal(14, checkedCount);
    }

    [Fact]
    public void Patches_DoNotUseArgumentsHarmonyX27LacksSupportFor()
    {
        var patchType = typeof(CommsBeaconService).Assembly.GetType("CustomOutposts.Patches.CommsBeaconPatches", throwOnError: true);
        var offenders = patchType.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetParameters().Select(p => (m, p)))
            .Where(x => x.p.Name == "__args" || x.p.Name == "__runOriginal")
            .Select(x => $"{x.m.Name}({x.p.Name})")
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void AlertLogKinds_HaveACategory()
    {
        // EmpireLogEntry.category throws for kinds the game has no category for.
        Assert.True(EmpireLogKinds.Has(EmpireLogKind.UnderSiege));
        Assert.True(EmpireLogKinds.Has(EmpireLogKind.UnderRaid));
    }

    // -----------------------------------------------------------------
    // EchoMonitor telemetry
    // -----------------------------------------------------------------

    [Fact]
    public void Telemetry_SummarisesChannelsRangeAndTotals()
    {
        var st = new CommsBeaconState { TotalAlertsPosted = 4, TotalTradeBonusCredits = 12345, TotalReputationGranted = 600 };
        var channels = new[]
        {
            new BeaconChannelTelemetryInfo { Channel = BeaconChannel.EarlyWarning, Effect = "fx", WinningSectors = 3, TotalSectors = 3 },
            new BeaconChannelTelemetryInfo { Channel = BeaconChannel.Trade, Effect = "fy", WinningSectors = 1, TotalSectors = 3 },
        };
        var dict = CommsBeaconTelemetryBridge.BuildTelemetry(st, true, 4, 2, 1, new[] { "Home", "Next" }, channels);

        Assert.True((bool)dict["active"]);
        Assert.Equal(4, dict["tier"]);
        Assert.Equal(2, dict["maxChannels"]);
        Assert.Equal(2, dict["channelCount"]);
        Assert.Equal("Home sector +1 sector hop", dict["rangeText"]);
        Assert.Equal(100.0, dict["slotsUsedPct"]);
        Assert.Equal(4, dict["totalAlerts"]);
        Assert.Equal(12345.0, dict["totalTradeBonus"]);
        Assert.Equal(600.0, dict["totalReputation"]);
        Assert.Equal(new List<string> { "Home", "Next" }, dict["sectorsInRange"]);

        var rows = (List<Dictionary<string, object>>)dict["channels"];
        Assert.Equal("Early Warning", rows[0]["name"]);
        Assert.False((bool)rows[0]["overridden"]);
        Assert.Equal("Trade", rows[1]["channel"]);
        Assert.True((bool)rows[1]["overridden"]);
    }

    [Fact]
    public void Telemetry_EmptyBeaconHasSafeValues()
    {
        var dict = CommsBeaconTelemetryBridge.BuildTelemetry(null, false, 1, 0, -2, null, null);
        Assert.False((bool)dict["active"]);
        Assert.Equal(0, dict["channelCount"]);
        Assert.Equal(0.0, dict["slotsUsedPct"]);
        Assert.Equal(0, dict["rangeHops"]);
        Assert.Empty((List<Dictionary<string, object>>)dict["channels"]);
    }

    [Fact]
    public void Telemetry_BridgeEntryPointMatchesEchoMonitorLookup()
    {
        var asm = typeof(CommsBeaconService).Assembly;
        Assert.Equal("CustomOutposts", asm.GetName().Name);
        var bridge = asm.GetType("CustomOutposts.CommsBeacon.CommsBeaconTelemetryBridge", throwOnError: false);
        Assert.NotNull(bridge);
        var method = bridge.GetMethod("GetCommsBeaconTelemetry", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        Assert.Equal(typeof(Dictionary<string, object>), method.ReturnType);
        var ps = method.GetParameters();
        Assert.Single(ps);
        Assert.Equal(typeof(PlayerStation), ps[0].ParameterType);
        Assert.Null(method.Invoke(null, new object[] { null }));
    }
}
