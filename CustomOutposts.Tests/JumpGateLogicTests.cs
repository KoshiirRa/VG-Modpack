using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.JumpGates;
using HarmonyLib;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Xunit;

namespace CustomOutposts.Tests;

public sealed class JumpGateLogicTests
{
    private static JumpGateConfig NewConfig()
    {
        string path = Path.Combine(Path.GetTempPath(), "jump-gate-tests-" + Guid.NewGuid().ToString("N") + ".cfg");
        var cfg = new JumpGateConfig(new ConfigFile(path, saveOnInit: false));
        if (File.Exists(path)) File.Delete(path);
        return cfg;
    }

    private static JumpLinkCheck ReadyCheck() => new JumpLinkCheck
    {
        Active = true,
        PartnerActive = true,
        Links = 0,
        MaxLinks = 1,
        PartnerLinks = 0,
        PartnerMaxLinks = 1,
        SectorHops = 0,
        RangeHops = 0,
        Credits = 1_000_000,
        Cost = 100_000,
    };

    // -----------------------------------------------------------------
    // Config: links, range and cost by tier
    // -----------------------------------------------------------------

    [Fact]
    public void Config_DefaultLinksAreOneToOneUntilT3ThenTwoAndThree()
    {
        var cfg = NewConfig();
        Assert.Equal(new[] { 1, 1, 1, 2, 3 }, Enumerable.Range(1, 5).Select(cfg.GetMaxLinks).ToArray());
    }

    [Fact]
    public void Config_DefaultRangeGrowsFromSameSectorToGalaxyWide()
    {
        var cfg = NewConfig();
        Assert.Equal(0, cfg.GetRangeHops(1));
        Assert.Equal(1, cfg.GetRangeHops(2));
        Assert.Equal(2, cfg.GetRangeHops(3));
        Assert.Equal(4, cfg.GetRangeHops(4));
        Assert.Equal(JumpGateRules.GalaxyWide, cfg.GetRangeHops(5));
        Assert.True(cfg.GetRangeHops(5) < 0);
    }

    [Fact]
    public void Config_DefaultLinkCostRisesWithTier()
    {
        var cfg = NewConfig();
        long[] costs = Enumerable.Range(1, 5).Select(cfg.GetLinkCredits).ToArray();
        Assert.Equal(new[] { 100000L, 150000L, 200000L, 300000L, 400000L }, costs);
    }

    [Fact]
    public void Config_ReadsCustomCsvAndFallsBackOnGarbage()
    {
        var cfg = NewConfig();
        cfg.MaxLinksByTier.Value = "2,2,x,4";
        cfg.RangeSectorHopsByTier.Value = "1,-5,3,3,9";
        cfg.LinkCreditsByTier.Value = "-10,0,5,5,5";

        Assert.Equal(2, cfg.GetMaxLinks(1));
        Assert.Equal(1, cfg.GetMaxLinks(3)); // unparsable: default
        Assert.Equal(4, cfg.GetMaxLinks(4));
        Assert.Equal(3, cfg.GetMaxLinks(5)); // missing: default

        Assert.Equal(1, cfg.GetRangeHops(1));
        Assert.Equal(JumpGateRules.GalaxyWide, cfg.GetRangeHops(2)); // any negative is galaxy-wide
        Assert.Equal(9, cfg.GetRangeHops(5));

        Assert.Equal(0L, cfg.GetLinkCredits(1)); // never negative
        Assert.Equal(5L, cfg.GetLinkCredits(3));
    }

    [Fact]
    public void Config_TiersOutsideOneToFiveClamp()
    {
        var cfg = NewConfig();
        Assert.Equal(cfg.GetMaxLinks(1), cfg.GetMaxLinks(0));
        Assert.Equal(cfg.GetMaxLinks(5), cfg.GetMaxLinks(9));
    }

    [Fact]
    public void Config_LinkRangeUsesLowerTierByDefaultAndHigherWhenAsked()
    {
        var cfg = NewConfig();
        Assert.Equal(RangeTierRule.Lower, cfg.RangeTier.Value);
        Assert.Equal(0, cfg.GetLinkRangeHops(1, 5));
        Assert.Equal(0, cfg.GetLinkRangeHops(5, 1));
        Assert.Equal(4, cfg.GetLinkRangeHops(4, 5));

        cfg.RangeTier.Value = RangeTierRule.Higher;
        Assert.Equal(JumpGateRules.GalaxyWide, cfg.GetLinkRangeHops(1, 5));
        Assert.Equal(2, cfg.GetLinkRangeHops(3, 2));
    }

    [Fact]
    public void Config_TrafficDefaultsAllowAlliesFromFriendly()
    {
        var cfg = NewConfig();
        Assert.True(cfg.AllowAlliedTraffic.Value);
        Assert.Equal(ReputationLevel.Friendly, cfg.AlliedMinReputation.Value);
    }

    [Fact]
    public void Definition_UsesTheNextFreeTypeIdAndVanillaSafeFallback()
    {
        var def = new JumpGateDefinition(NewConfig());
        Assert.Equal("jump_gate", def.Id);
        Assert.Equal(105, (int)def.StationType);
        Assert.Equal(PlayerStationType.ConstructionYard, def.VanillaSaveFallback);
        Assert.Equal(1, def.MaxPerSystem);
        Assert.True(def.HasDedicatedOperationsSection);
        Assert.False(string.IsNullOrWhiteSpace(def.SignaturePart));
        Assert.Equal(10000f, def.GetMaterialCapacityAtTier(1));
        Assert.NotEqual(AnomalyGeneratorService.StationType, def.StationType);
        Assert.Contains(def.GetLocalizationEntries(), kv => kv.Key == "AutopilotStatCreditsSpent" + JumpGateService.CreditCategory);
    }

    // -----------------------------------------------------------------
    // Range
    // -----------------------------------------------------------------

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, true)]
    [InlineData(3, 2, false)]
    [InlineData(4, 4, true)]
    [InlineData(-1, 4, false)] // not connected by the game's sector gates
    [InlineData(-1, -1, true)] // galaxy-wide reaches even unconnected sectors
    [InlineData(30, -1, true)]
    public void IsInRange_HonoursHopsAndGalaxyWide(int hops, int range, bool expected)
    {
        Assert.Equal(expected, JumpGateRules.IsInRange(hops, range));
    }

    [Fact]
    public void RangeTier_PicksLowerOrHigher()
    {
        Assert.Equal(2, JumpGateRules.RangeTier(2, 5, RangeTierRule.Lower));
        Assert.Equal(5, JumpGateRules.RangeTier(2, 5, RangeTierRule.Higher));
        Assert.Equal(3, JumpGateRules.RangeTier(3, 3, RangeTierRule.Lower));
    }

    [Fact]
    public void DescribeRange_ReadsNaturally()
    {
        Assert.Equal("Same sector", JumpGateRules.DescribeRange(0));
        Assert.Equal("+1 sector hop", JumpGateRules.DescribeRange(1));
        Assert.Equal("+4 sector hops", JumpGateRules.DescribeRange(4));
        Assert.Equal("Galaxy-wide", JumpGateRules.DescribeRange(-1));
    }

    [Fact]
    public void SectorHops_FindsShortestChainAndReportsUnconnected()
    {
        // a - b - c - d,  a - e - d  (so a->d is 2 hops), f is isolated
        var graph = new Dictionary<string, string[]>
        {
            ["a"] = new[] { "b", "e" },
            ["b"] = new[] { "a", "c" },
            ["c"] = new[] { "b", "d" },
            ["d"] = new[] { "c", "e" },
            ["e"] = new[] { "a", "d" },
            ["f"] = Array.Empty<string>(),
        };
        IEnumerable<string> N(string s) => graph.TryGetValue(s, out var n) ? n : null;

        Assert.Equal(0, JumpGateRules.SectorHops("a", "a", N, -1));
        Assert.Equal(1, JumpGateRules.SectorHops("a", "b", N, -1));
        Assert.Equal(2, JumpGateRules.SectorHops("a", "c", N, -1));
        Assert.Equal(2, JumpGateRules.SectorHops("a", "d", N, -1));
        Assert.Equal(-1, JumpGateRules.SectorHops("a", "f", N, -1));
        Assert.Equal(-1, JumpGateRules.SectorHops("a", "c", N, 1)); // beyond the hop limit
        Assert.Equal(-1, JumpGateRules.SectorHops<string>(null, "a", N, -1));
    }

    // -----------------------------------------------------------------
    // Link checks
    // -----------------------------------------------------------------

    [Fact]
    public void CheckLink_ReadyLinkPasses()
    {
        Assert.Equal(JumpLinkRefusal.None, JumpGateRules.CheckLink(ReadyCheck()));
    }

    [Fact]
    public void CheckLink_RefusesEachRuleInOrder()
    {
        var c = ReadyCheck();
        c.SameStation = true;
        Assert.Equal(JumpLinkRefusal.SameStation, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.Active = false;
        c.PartnerActive = false;
        Assert.Equal(JumpLinkRefusal.Inactive, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.PartnerActive = false;
        Assert.Equal(JumpLinkRefusal.PartnerInactive, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.AlreadyLinked = true;
        Assert.Equal(JumpLinkRefusal.AlreadyLinked, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.Links = 1;
        Assert.Equal(JumpLinkRefusal.NoFreeLink, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.PartnerLinks = 1;
        Assert.Equal(JumpLinkRefusal.PartnerNoFreeLink, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.SectorHops = 1;
        Assert.Equal(JumpLinkRefusal.OutOfRange, JumpGateRules.CheckLink(c));

        c = ReadyCheck();
        c.Credits = 99_999;
        Assert.Equal(JumpLinkRefusal.NotEnoughCredits, JumpGateRules.CheckLink(c));
    }

    [Fact]
    public void CheckLink_T1ToT3HoldOneLinkT4TwoT5Three()
    {
        var cfg = NewConfig();
        for (int tier = 1; tier <= 5; tier++)
        {
            int max = cfg.GetMaxLinks(tier);
            for (int links = 0; links <= 3; links++)
            {
                var c = ReadyCheck();
                c.MaxLinks = max;
                c.PartnerMaxLinks = 3;
                c.Links = links;
                var expected = links < max ? JumpLinkRefusal.None : JumpLinkRefusal.NoFreeLink;
                Assert.Equal(expected, JumpGateRules.CheckLink(c));
            }
        }
    }

    [Fact]
    public void CheckLink_HubCanLinkAnotherGateButAFullSpokeCannot()
    {
        // A T5 hub with 2 links takes a third; a T1 spoke that already has its one link refuses a second.
        var c = ReadyCheck();
        c.MaxLinks = 3;
        c.Links = 2;
        c.PartnerMaxLinks = 1;
        c.PartnerLinks = 0;
        Assert.Equal(JumpLinkRefusal.None, JumpGateRules.CheckLink(c));

        c.PartnerLinks = 1;
        Assert.Equal(JumpLinkRefusal.PartnerNoFreeLink, JumpGateRules.CheckLink(c));
    }

    [Fact]
    public void CheckLink_ZeroOrNegativeMaxLinksMeansNone()
    {
        var c = ReadyCheck();
        c.MaxLinks = 0;
        Assert.Equal(JumpLinkRefusal.NoFreeLink, JumpGateRules.CheckLink(c));
        c.MaxLinks = -2;
        Assert.Equal(JumpLinkRefusal.NoFreeLink, JumpGateRules.CheckLink(c));
    }

    [Fact]
    public void Describe_CoversEveryRefusal()
    {
        foreach (JumpLinkRefusal r in Enum.GetValues(typeof(JumpLinkRefusal)))
        {
            string text = JumpGateRules.Describe(r);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(r.ToString(), text);
        }
    }

    // -----------------------------------------------------------------
    // Traffic
    // -----------------------------------------------------------------

    [Theory]
    [InlineData(false, false, false, false, TravellerStanding.Unknown)]
    [InlineData(true, true, false, false, TravellerStanding.Player)]
    [InlineData(true, false, true, true, TravellerStanding.Hostile)] // at war beats standing
    [InlineData(true, false, false, true, TravellerStanding.Allied)]
    [InlineData(true, false, false, false, TravellerStanding.Neutral)]
    public void Classify_SortsTravellers(bool known, bool isPlayer, bool isEnemy, bool allied, TravellerStanding expected)
    {
        Assert.Equal(expected, JumpGateRules.Classify(known, isPlayer, isEnemy, allied));
    }

    [Theory]
    [InlineData(TravellerStanding.Player, true, true)]
    [InlineData(TravellerStanding.Player, false, true)]
    [InlineData(TravellerStanding.Allied, true, true)]
    [InlineData(TravellerStanding.Allied, false, false)]
    [InlineData(TravellerStanding.Neutral, true, false)]
    [InlineData(TravellerStanding.Hostile, true, false)]
    [InlineData(TravellerStanding.Unknown, true, false)]
    public void NpcTraffic_OnlyPlayerAndAlliesPass(TravellerStanding standing, bool allowAllied, bool expected)
    {
        Assert.Equal(expected, JumpGateRules.IsNpcTrafficAllowed(standing, allowAllied));
    }

    [Fact]
    public void TrafficContext_NestsAndUnwinds()
    {
        Assert.Null(JumpGateTraffic.Current);
        JumpGateTraffic.Push(null);
        JumpGateTraffic.Pop();
        JumpGateTraffic.Pop(); // extra pops are harmless
        Assert.Null(JumpGateTraffic.Current);
        Assert.Equal(TravellerStanding.Unknown, JumpGateTraffic.Classify(null));
    }

    // -----------------------------------------------------------------
    // Persistence
    // -----------------------------------------------------------------

    [Fact]
    public void State_RoundTripsThroughJson()
    {
        var st = new JumpGateState { TotalLinksMade = 4, TotalCreditsSpent = 650000 };
        st.AddLink(new JumpLinkRecord { PartnerStationGuid = "p1", GateGuid = "g1", X = 3.5f, Y = -1.25f, HasPosition = true, CreatedAt = 12.5 });
        st.AddLink(new JumpLinkRecord { PartnerStationGuid = "p2", GateGuid = "g2" });

        var json = st.ToJson();
        Assert.True(json["links"].IsJsonArray);
        var back = JumpGateState.FromJson(JsonValue.Parse(json.ToString()).AsJsonObject);

        Assert.Equal(4, back.TotalLinksMade);
        Assert.Equal(650000L, back.TotalCreditsSpent);
        Assert.Equal(2, back.LinkCount);
        var l1 = back.FindLink("p1");
        Assert.Equal("g1", l1.GateGuid);
        Assert.True(l1.HasPosition);
        Assert.Equal(3.5f, l1.X);
        Assert.Equal(-1.25f, l1.Y);
        Assert.Equal(12.5, l1.CreatedAt);
        var l2 = back.FindLink("p2");
        Assert.False(l2.HasPosition);
    }

    [Fact]
    public void State_FromJsonSkipsGarbageAndDuplicates()
    {
        var links = new JsonArray
        {
            new JsonObject { { "partner", "p1" }, { "gate", "g1" } },
            new JsonObject { { "partner", "p1" }, { "gate", "other" } },
            new JsonObject { { "gate", "no-partner" } },
            new JsonObject { { "partner", "" } },
            "not an object",
        };
        var obj = new JsonObject { { "links", links }, { "totalLinksMade", -3 } };

        var st = JumpGateState.FromJson(obj);
        Assert.Equal(1, st.LinkCount);
        Assert.Equal("g1", st.FindLink("p1").GateGuid);
        Assert.Equal(0, st.TotalLinksMade);
        Assert.Equal(0, JumpGateState.FromJson(null).LinkCount);
    }

    [Fact]
    public void State_AddAndRemoveLinks()
    {
        var st = new JumpGateState();
        Assert.True(st.AddLink(new JumpLinkRecord { PartnerStationGuid = "a" }));
        Assert.False(st.AddLink(new JumpLinkRecord { PartnerStationGuid = "a" }));
        Assert.False(st.AddLink(null));
        Assert.True(st.HasLink("a"));
        Assert.NotNull(st.RemoveLink("a"));
        Assert.Null(st.RemoveLink("a"));
        Assert.Equal(0, st.LinkCount);
    }

    [Fact]
    public void StateJsonKey_IsJumpGateData()
    {
        Assert.Equal("jumpGateData", JumpGateState.JsonKey);
    }

    // -----------------------------------------------------------------
    // Rebuild on load
    // -----------------------------------------------------------------

    private static IReadOnlyList<JumpLinkRecord> Links(params (string partner, string gate)[] links)
        => links.Select(l => new JumpLinkRecord { PartnerStationGuid = l.partner, GateGuid = l.gate }).ToList();

    [Fact]
    public void PlanRebuild_BuildsEachReciprocalLinkOnce()
    {
        var byStation = new Dictionary<string, IReadOnlyList<JumpLinkRecord>>
        {
            ["A"] = Links(("B", "gA"), ("C", "gA2")),
            ["B"] = Links(("A", "gB")),
            ["C"] = Links(("A", "gC")),
        };

        var pairs = JumpGateRules.PlanRebuild(byStation, out var orphans);

        Assert.Empty(orphans);
        Assert.Equal(2, pairs.Count);
        var ab = pairs.Single(p => (p.StationA == "A" && p.StationB == "B") || (p.StationA == "B" && p.StationB == "A"));
        string gateAtA = ab.StationA == "A" ? ab.LinkA.GateGuid : ab.LinkB.GateGuid;
        string gateAtB = ab.StationA == "B" ? ab.LinkA.GateGuid : ab.LinkB.GateGuid;
        Assert.Equal("gA", gateAtA);
        Assert.Equal("gB", gateAtB);
    }

    [Fact]
    public void PlanRebuild_DropsOneSidedAndMissingPartnerLinks()
    {
        // B does not list A back; D lists a station that is gone; E lists itself.
        var byStation = new Dictionary<string, IReadOnlyList<JumpLinkRecord>>
        {
            ["A"] = Links(("B", "g1")),
            ["B"] = Links(),
            ["D"] = Links(("gone", "g2")),
            ["E"] = Links(("E", "g3")),
        };

        var pairs = JumpGateRules.PlanRebuild(byStation, out var orphans);

        Assert.Empty(pairs);
        Assert.Contains(("A", "B"), orphans);
        Assert.Contains(("D", "gone"), orphans);
        Assert.Contains(("E", "E"), orphans);
        Assert.Equal(3, orphans.Count);
    }

    [Fact]
    public void PlanRebuild_HandlesEmptyInput()
    {
        Assert.Empty(JumpGateRules.PlanRebuild(null, out var o1));
        Assert.Empty(o1);
        Assert.Empty(JumpGateRules.PlanRebuild(new Dictionary<string, IReadOnlyList<JumpLinkRecord>>(), out var o2));
        Assert.Empty(o2);
    }

    // -----------------------------------------------------------------
    // Uninstall safety and engine hooks (checked against the real Assembly-CSharp)
    // -----------------------------------------------------------------

    [Fact]
    public void PlayerJumpGate_IsNeverSavedAndIsNotAnEmbassyGate()
    {
        // The vanilla save writes only POIs whose 'persistent' is true; the override must exist on PlayerJumpGate itself.
        var persistent = typeof(PlayerJumpGate).GetProperty("persistent", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(persistent);
        Assert.Equal(typeof(PlayerJumpGate), persistent.GetGetMethod().DeclaringType);
        Assert.True(typeof(JumpGate).IsAssignableFrom(typeof(PlayerJumpGate)));
        Assert.False(typeof(EmbassyJumpgate).IsAssignableFrom(typeof(PlayerJumpGate)));

        // And the save's POI filter really is that property.
        var saveFilter = typeof(MapPointOfInterest).GetProperty("persistent", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(saveFilter);
        Assert.True(saveFilter.GetGetMethod().IsVirtual);
    }

    [Fact]
    public void HarmonyPatches_TargetRealMethodsWithMatchingParameters()
    {
        var asm = typeof(JumpGateService).Assembly;
        var patchType = asm.GetType("CustomOutposts.Patches.JumpGatePatches", throwOnError: true);
        var problems = new List<string>();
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

            var targetParams = target.GetParameters().Select(p => p.Name).ToHashSet();
            foreach (var p in method.GetParameters())
            {
                if (p.Name.StartsWith("__", StringComparison.Ordinal)) continue;
                if (!targetParams.Contains(p.Name))
                    problems.Add($"{method.Name}: {target.DeclaringType?.Name}.{target.Name} has no parameter '{p.Name}'");
            }
        }

        Assert.Empty(problems);
        Assert.True(checkedCount >= 10, $"only {checkedCount} patch targets checked");
    }

    [Theory]
    [InlineData("JumpGateTrafficEconomyPatches", 7)]
    [InlineData("JumpGateTrafficFleetPatches", 5)]
    [InlineData("JumpGateTrafficConstructionPatches", 1)]
    [InlineData("JumpGateTrafficMarketPatches", 1)]
    [InlineData("JumpGateTrafficCargoRoutePatches", 1)]
    public void TrafficContextPatches_ResolveEveryTargetAndBindByName(string patchClass, int expectedTargets)
    {
        var asm = typeof(JumpGateService).Assembly;
        var patchType = asm.GetType("CustomOutposts.Patches." + patchClass, throwOnError: true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;

        List<MethodBase> targets;
        var targetMethods = patchType.GetMethod("TargetMethods", flags);
        if (targetMethods != null)
        {
            targets = ((IEnumerable<MethodBase>)targetMethods.Invoke(null, null)).ToList();
        }
        else
        {
            var info = HarmonyMethod.Merge(patchType.GetCustomAttributes<HarmonyPatch>().Select(a => a.info).ToList());
            targets = new List<MethodBase> { AccessTools.Method(info.declaringType, info.methodName, info.argumentTypes) }
                .Where(m => m != null).ToList();
        }
        Assert.Equal(expectedTargets, targets.Count);

        // HarmonyX 2.7 (the version BepInEx 5 ships) binds prefix arguments by name and has no __args.
        var prefix = patchType.GetMethod("Prefix", flags);
        Assert.NotNull(prefix);
        Assert.NotNull(patchType.GetMethod("Finalizer", flags));
        foreach (var target in targets)
        {
            var names = target.GetParameters().ToDictionary(p => p.Name, p => p.ParameterType);
            foreach (var p in prefix.GetParameters())
            {
                if (p.Name == "__instance")
                {
                    Assert.False(target.IsStatic, $"{target.DeclaringType?.Name}.{target.Name} is static");
                    Assert.True(p.ParameterType.IsAssignableFrom(target.DeclaringType), $"{target.DeclaringType?.Name}.{target.Name} __instance type");
                    continue;
                }
                if (p.Name.StartsWith("__", StringComparison.Ordinal)) continue;
                Assert.True(names.TryGetValue(p.Name, out var type), $"{target.DeclaringType?.Name}.{target.Name} has no parameter '{p.Name}'");
                Assert.True(p.ParameterType.IsAssignableFrom(type), $"{target.DeclaringType?.Name}.{target.Name} '{p.Name}' is {type.Name}");
            }
        }
    }

    [Fact]
    public void Patches_DoNotUseArgumentsHarmonyX27LacksSupportFor()
    {
        var asm = typeof(JumpGateService).Assembly;
        var offenders = asm.GetTypes()
            .Where(t => t.Namespace == "CustomOutposts.Patches" && t.Name.StartsWith("JumpGate", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetParameters().Select(p => (m, p)))
            .Where(x => x.p.Name == "__args" || x.p.Name == "__runOriginal")
            .Select(x => $"{x.m.DeclaringType?.Name}.{x.m.Name}({x.p.Name})")
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void GateLockReason_ClosedForNowCanBeBuilt()
    {
        var asm = typeof(JumpGateService).Assembly;
        var patchType = asm.GetType("CustomOutposts.Patches.JumpGatePatches", throwOnError: true);
        var ctorField = patchType.GetField("GateLockReasonCtor", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(ctorField);
        Assert.NotNull(ctorField.GetValue(null));
        Assert.True(Enum.IsDefined(typeof(GateLockKind), GateLockKind.ClosedForNow));
    }

    // =====================================================================
    // EchoMonitor telemetry bridge
    // =====================================================================

    private static List<Dictionary<string, object>> LinkRows(Dictionary<string, object> t)
        => Assert.IsType<List<Dictionary<string, object>>>(t["links"]);

    [Fact]
    public void Telemetry_SummarisesLinksRangeAndTotals()
    {
        var state = new JumpGateState { TotalLinksMade = 4, TotalCreditsSpent = 700000 };
        var links = new[]
        {
            new JumpLinkTelemetryInfo
            {
                PartnerGuid = "b", PartnerFound = true, PartnerSystem = "Kepler", PartnerSector = "Outer Rim",
                PartnerTier = 4, GatesPresent = true, Open = true, SectorHops = 2, CreatedAt = 100.0,
            },
            new JumpLinkTelemetryInfo
            {
                PartnerGuid = "c", PartnerFound = true, PartnerSystem = "Vega", PartnerSector = "Core",
                PartnerTier = 5, GatesPresent = true, Open = false, SectorHops = 0, CreatedAt = 0.0,
            },
        };

        var t = JumpGateTelemetryBridge.BuildTelemetry(state, active: true, tier: 5, maxLinks: 3, rangeHops: -1, links, now: 400.0);

        Assert.Equal(true, t["active"]);
        Assert.Equal(5, t["tier"]);
        Assert.Equal(3, t["maxLinks"]);
        Assert.Equal(2, t["linkCount"]);
        Assert.Equal(1, t["openLinks"]);
        Assert.Equal(JumpGateRules.GalaxyWide, t["rangeHops"]);
        Assert.Equal(JumpGateRules.DescribeRange(-1), t["rangeText"]);
        Assert.Equal(66.7, (double)t["slotsUsedPct"], 1);
        Assert.Equal(4, t["totalLinksMade"]);
        Assert.Equal(700000.0, (double)t["totalCreditsSpent"]);

        var rows = LinkRows(t);
        Assert.Equal(2, rows.Count);
        Assert.Equal(JumpGateTelemetryBridge.StatusOpen, rows[0]["status"]);
        Assert.Equal("Kepler", rows[0]["partnerSystem"]);
        Assert.Equal("Outer Rim", rows[0]["partnerSector"]);
        Assert.Equal(4, rows[0]["partnerTier"]);
        Assert.Equal(2, rows[0]["sectorHops"]);
        Assert.Equal("2 sector hops", rows[0]["hopsText"]);
        Assert.Equal(300.0, (double)rows[0]["linkedSeconds"], 3);
        Assert.Equal(JumpGateTelemetryBridge.StatusLocked, rows[1]["status"]);
        Assert.Equal("same sector", rows[1]["hopsText"]);
        Assert.Equal(-1.0, (double)rows[1]["linkedSeconds"]);
    }

    [Fact]
    public void Telemetry_FlagsRebuildingAndMissingPartners()
    {
        var links = new[]
        {
            new JumpLinkTelemetryInfo { PartnerGuid = "b", PartnerFound = true, PartnerSystem = "Kepler", GatesPresent = false, Open = false, SectorHops = 1 },
            new JumpLinkTelemetryInfo { PartnerGuid = "gone", PartnerFound = false, SectorHops = -1 },
        };

        var t = JumpGateTelemetryBridge.BuildTelemetry(null, active: false, tier: 4, maxLinks: 2, rangeHops: 4, links, now: 10.0);

        Assert.Equal(false, t["active"]);
        Assert.Equal(0, t["openLinks"]);
        Assert.Equal(100.0, (double)t["slotsUsedPct"]);
        Assert.Equal(4, t["rangeHops"]);
        Assert.Equal(0, t["totalLinksMade"]);

        var rows = LinkRows(t);
        Assert.Equal(JumpGateTelemetryBridge.StatusRebuilding, rows[0]["status"]);
        Assert.Equal("1 sector hop", rows[0]["hopsText"]);
        Assert.Equal(JumpGateTelemetryBridge.StatusMissing, rows[1]["status"]);
        Assert.Equal(string.Empty, rows[1]["partnerSystem"]);
        Assert.Equal("no sector route", rows[1]["hopsText"]);
    }

    [Fact]
    public void Telemetry_EmptyGateHasNoLinksAndSafePercentages()
    {
        var t = JumpGateTelemetryBridge.BuildTelemetry(new JumpGateState(), active: true, tier: 1, maxLinks: 0, rangeHops: 0, null, now: 0.0);

        Assert.Equal(0, t["linkCount"]);
        Assert.Equal(0, t["maxLinks"]);
        Assert.Equal(0.0, (double)t["slotsUsedPct"]);
        Assert.Empty(LinkRows(t));
    }

    [Fact]
    public void Telemetry_BridgeEntryPointMatchesEchoMonitorLookup()
    {
        var asm = typeof(JumpGateService).Assembly;
        Assert.Equal("CustomOutposts", asm.GetName().Name);
        var bridge = asm.GetType("CustomOutposts.JumpGates.JumpGateTelemetryBridge", throwOnError: false);
        Assert.NotNull(bridge);
        var method = bridge.GetMethod("GetJumpGateTelemetry", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        Assert.Equal(typeof(Dictionary<string, object>), method.ReturnType);
        var ps = method.GetParameters();
        Assert.Single(ps);
        Assert.Equal(typeof(PlayerStation), ps[0].ParameterType);
        Assert.Null(method.Invoke(null, new object[] { null }));
    }
}
