# Creating Custom Outposts for Vanguard Galaxy

`CustomOutposts` provides a declarative, vanilla-safe extensibility framework so any BepInEx 5 mod can add brand-new player outpost types to **Vanguard Galaxy** without duplicating Harmony patches for build menus, costs, icons, tooltips, tier upgrades, or save serialization.

This guide documents every integration point across **CustomOutposts**, **OutpostLeasing**, and **EchoMonitor**.

---

## Table of Contents

1. [Prerequisites & Enum ID Allocation](#1-prerequisites--enum-id-allocation)
2. [Minimal Custom Outpost Example](#2-minimal-custom-outpost-example)
3. [CustomOutpostDefinition Reference](#3-customoutpostdefinition-reference)
4. [Valid `SignaturePart` Item IDs](#4-valid-signaturepart-item-ids)
5. [Vanilla-Safe Save Persistence](#5-vanilla-safe-save-persistence)
6. [Adding a Dedicated Station Management UI](#6-adding-a-dedicated-station-management-ui)
7. [Simulation Ticks & ECHO Credit-Spend Stats](#7-simulation-ticks--echo-credit-spend-stats)
8. [Integrating with `OutpostLeasing` (`OutpostLeasingApi`)](#8-integrating-with-outpostleasing-outpostleasingapi)
9. [Integrating with `EchoMonitor` (HTTP Routes & Telemetry)](#9-integrating-with-echomonitor-http-routes--telemetry)
10. [Reference Implementations in This Repo](#10-reference-implementations-in-this-repo)

---

## 1. Prerequisites & Enum ID Allocation

- **Target Framework**: `netstandard2.1` (Unity `6000.4.7f1` Mono, BepInEx 5 x64 + HarmonyX).
- **Project Reference**: Reference `CustomOutposts.dll` with `<Private>false</Private>` and declare a BepInEx dependency on your plugin class:

```csharp
[BepInPlugin("com.yourname.myoutpost", "My Custom Outpost", "1.0.0")]
[BepInDependency("com.vgmodpack.customoutposts", BepInDependency.DependencyFlags.HardDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    private void Awake()
    {
        CustomOutpostRegistry.Register(new MyOutpostDefinition());
    }
}
```

### Reserved `PlayerStationType` Enum IDs

Custom outpost types use integer values `>= 100` cast to `PlayerStationType`. To avoid collisions between mods:

| Enum ID | Outpost Type | Owner |
| :--- | :--- | :--- |
| `0–99` | Vanilla Vanguard Galaxy stations | Bat Roost Games |
| `100` | **Depot Outpost** (`depot`) | `CustomOutposts` |
| `101` | **Officer Academy** (`academy`) | `CustomOutposts` |
| `102` | **Crew Barracks** (`crew_barracks`) | `CustomOutposts` |
| `103` | **Recycler Outpost** (`recycler`) | `CustomOutposts` |
| `104` | **Anomaly Generator** (`anomaly_generator`) | `CustomOutposts` |
| `105` | **Jump Gate Outpost** (`jump_gate`) | `CustomOutposts` |
| `106` | **Comms Beacon Outpost** (`comms_beacon`) | `CustomOutposts` |
| `107–199` | Reserved for future `VG-Modpack` outposts | `VG-Modpack` |
| `200+` | Open for community / third-party mods | Community |

---

## 2. Minimal Custom Outpost Example

Subclass `CustomOutposts.Core.CustomOutpostDefinition` and register it in `Awake()`. `CustomOutposts` automatically wires your outpost into:
- The **Build a Station** popup (`PlayerStationBuildPopup`)
- Build & upgrade costs (`StationCostCalculator`)
- Storage capacity (`PlayerStation.GetMaterialCapacityAtTier`)
- Station icons & accent colors (`StationIconSet`, `PoiIconLibrary`, `ColorHelper`)
- Localization (`Translation.Get`, auto-refreshed whenever new definitions register)
- Upgrade preview rows (`StationTierChanges`)
- Galaxy map & Empire tooltips (`PlayerStation.DescribeTooltip`)
- Vanilla-safe save serialization (`PlayerStation.DataToJson` / `LoadFromJson` and `PendingStationConstruction`)

```csharp
using System.Collections.Generic;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Core;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.UI.Tooltip;
using UnityEngine;

public sealed class ResearchOutpostDefinition : CustomOutpostDefinition
{
    public const PlayerStationType TypeId = (PlayerStationType)200;

    public override string Id => "research_lab";
    public override PlayerStationType StationType => TypeId;
    public override PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;
    public override PlayerStationType IconFallbackType => PlayerStationType.Recruitment;

    public override string DisplayName => "Research Lab";
    public override string BuildTitle => "Research Lab";
    public override string BuildDescription =>
        "Analyzes salvage data and boosts blueprint discovery across the sector.";

    public override Color AccentColor => new Color(0.45f, 0.72f, 1.0f, 1f);
    public override string SignaturePart => "Computing Unit";
    public override int MaxPerSystem => 1;

    public override float? GetMaterialCapacityAtTier(int tier)
        => 25000f * Mathf.Clamp(tier, 1, MaxTier);

    public override void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
        rows.Add(new StationTierChangeRow(
            "Analysis Speed",
            $"+{currentTier * 15}%",
            $"+{nextTier * 15}%"));
    }

    public override void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
        card.AddRow("Analysis Bonus", $"+{station.tier * 15}%", ColorHelper.greenish);
    }

    public override IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()
    {
        yield return new KeyValuePair<string, string>(
            "AutopilotStatCreditsSpentResearchLab", "Spent on Research Lab");
    }
}
```

---

## 3. `CustomOutpostDefinition` Reference

| Member | Required | Default | Purpose |
| :--- | :---: | :--- | :--- |
| `string Id` | Yes | — | Stable string ID saved under `"customOutpostType"` in save JSON. |
| `PlayerStationType StationType` | Yes | — | High non-colliding enum value (`>= 100`; use `200+` for third-party mods). |
| `PlayerStationType VanillaSaveFallback` | No | `ConstructionYard` | Vanilla station type written to `"stationType"` in save JSON so uninstalling the mod never breaks save loading. |
| `PlayerStationType IconFallbackType` | No | `Trading` | Vanilla station icon reused when `CustomIconKey` is `null`. |
| `string CustomIconKey` | No | `null` | Optional `PoiIconLibrary` key (e.g. `"SystemHexagon"`). |
| `string DisplayName` | Yes | — | Short name shown in Empire lists, search, and headers. |
| `string BuildTitle` | No | `DisplayName + " Outpost"` | Title in the Build a Station popup. |
| `string BuildDescription` | Yes | — | Description shown in the Build a Station popup. |
| `Color AccentColor` | Yes | — | Accent color for cards, borders, icons, and badges. |
| `string SignaturePart` | Yes | — | Valid `StationCostCalculator` item ID (10% of build/upgrade material value). |
| `int MaxPerSystem` | No | `1` | Per-system cap (counts both completed and under-construction stations; `<= 0` disables). |
| `int MaxTier` | No | `PlayerStation.MaxTier` (`5`) | Maximum upgrade tier. |
| `bool HasDedicatedOperationsSection` | No | `false` | Set to `true` if you mount your own `StationOperationsSection` in `StationOptionsWindow`, so `CustomOutpostOperationsSection` yields to yours. |
| `float? GetMaterialCapacityAtTier(int tier)` | Yes | — | Material storage capacity in m³ for `tier`. |
| `string GetPlacementRefusal(SystemMapData system)` | No | `null` | Return a human-readable refusal string to block building in `system` (e.g. per-sector or empire-wide caps). Return `null` to allow. |
| `void AddTierChangeRows(rows, currentTier, nextTier)` | No | no-op | Populates upgrade preview rows in Station Management. |
| `void AddTooltipRows(station, card)` | No | no-op | Adds rows to galaxy map & Empire tooltips. |
| `PlayerStationState? EvaluateStatus(station)` | No | `null` | Overrides station status (`Working`, `Idle`, `Raided`, `Upgrading`, etc.). |
| `void OnStationRemoved(station)` | No | no-op | Cleanup hook when dismantled or destroyed. |
| `IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()` | No | empty | Injects custom keys into `Translation.Get` (only fills keys absent from vanilla). |
| `void WriteCustomData(station, JsonObject data)` | No | no-op | Serializes custom per-station state into the station's save JSON. |
| `void ReadCustomData(station, JsonObject data)` | No | no-op | Restores custom per-station state on save load. |

---

## 4. Valid `SignaturePart` Item IDs

`StationCostCalculator` resolves `SignaturePart` via `InventoryItemType.Get(itemId)`. Passing an unknown string will throw `KeyNotFoundException` when opening the Build a Station popup. Always use one of the valid vanilla station construction parts:

- `"Hull Beam"`
- `"Structural Component"`
- `"Bulkhead"`
- `"Titanium Plate"`
- `"Tungsten Carbide"`
- `"Conduit Cell"`
- `"Substable Wiring"`
- `"Circuit Board"`
- `"Computing Unit"`
- `"Durable Alloy"`
- `"Signal Array"`
- `"Universal Catalyst"`

---

## 5. Vanilla-Safe Save Persistence

`CustomOutpostSavePatches` guarantees that removing your mod will **never** brick a player's save:

1. On save (`PlayerStation.DataToJson` and `PendingStationConstruction.ToJson`), `CustomOutposts` overwrites `"stationType"` with `def.VanillaSaveFallback.ToString()` (e.g. `"ConstructionYard"`) and writes `"customOutpostType": def.Id` alongside your `WriteCustomData(...)` payload.
2. If your mod is uninstalled, vanilla's `Enum.Parse<PlayerStationType>` reads `"ConstructionYard"` cleanly, ignores unknown JSON keys, and preserves all stored materials.
3. On reload with your mod installed, `CustomOutpostSavePatches` reads `"customOutpostType"`, restores `station.stationType = def.StationType`, and invokes `def.ReadCustomData(station, data)`.

> **Tip**: Store all of your outpost's custom state under a single unique top-level key on `data` (e.g. `data["myOutpostState"] = state.ToJson();`) and clear your in-memory dictionaries on `GamePlayer.CreateNewGamePlayer` / `CreateTestArenaPlayer` / save-load so state never leaks between saves.

---

## 6. Adding a Dedicated Station Management UI

If your outpost only needs basic status text inside Station Management, leave `HasDedicatedOperationsSection => false` and the default `CustomOutpostOperationsSection` will handle it automatically.

If you want custom interactive controls (tabs, buttons, queues, target sliders) inside **Station Management**:

1. Set `public override bool HasDedicatedOperationsSection => true;` on your `CustomOutpostDefinition`.
   - `StationOptionsWindow.ShowOperationsSection()` enforces that **exactly 1** `StationOperationsSection` returns `true` from `AppliesTo(station)`. Setting `HasDedicatedOperationsSection => true` tells `CustomOutpostOperationsSection` to yield to your section.
2. Subclass `Behaviour.UI.Spacestation.Location.StationWindow.StationOperationsSection` and return `true` from `AppliesTo(PlayerStation candidate)` only for your `StationType`.
3. Attach your section component under `StationOptionsWindow.operationsAnchor` via a Harmony postfix on `StationOptionsWindow.Awake` (or `SetStation` before `ShowOperationsSection` runs).

See `CustomOutposts/UI/CrewBarracksOperationsSection.cs` and `CustomOutposts/UI/OfficerAcademyOperationsSection.cs` for complete native-styled examples using `UiCards` and `CardPopupFrame`.

---

## 7. Simulation Ticks & ECHO Credit-Spend Stats

### Running Periodic Logic on Your Outpost
Patch `PlayerStation.UpdateJobs(float delta)` with a Harmony postfix, filter to your `StationType`, and skip when raided (`station.raidState != null`) or suspended by an unpaid lease (see Section 8).

### Clean Credit-Spend Formatting in the ECHO Stats Tab
- When spending credits via `GamePlayer.current.RemoveCredits(amount, "MyCategory")`, Vanguard Galaxy looks up the localization key `AutopilotStatCreditsSpentMyCategory` in the **ECHO stats** tab.
- Register that key in `GetLocalizationEntries()` so the UI displays `"Spent on ..."` instead of raw `@AutopilotStatCreditsSpentMyCategory`.
- When hiring non-officer crew, always call `GamePlayer.current.RemoveCreditsForCrew(amount, crewType.identifier)` instead of `RemoveCredits(amount, "Crew")` — vanilla's `AutopilotStatCreditsSpentCrew` format string is `"Spent on Crew: {0}"`.

---

## 8. Integrating with `OutpostLeasing` (`OutpostLeasingApi`)

`OutpostLeasing` allows players to lease outpost slots or turnkey NPC stations in allied faction systems. By default, vanilla `Defense` stations are disallowed in allied space (the host faction defends leased stations automatically).

Any custom outpost mod can control whether its outpost type is allowed in allied leased space via `OutpostLeasing.OutpostLeasingApi` — either with a soft/hard reference to `OutpostLeasing.dll` **or** with zero assembly dependency via reflection.

### Available `OutpostLeasingApi` Methods

| Method | Purpose |
| :--- | :--- |
| `RegisterDisallowedType(PlayerStationType type, string reason = null)` | Unconditionally disallows `type` from being built in allied leased systems with a custom refusal reason. |
| `RegisterBuildValidator(Func<SystemMapData, PlayerStationType, string> validator)` | Registers a dynamic validator for allied systems. Return `null`/empty to allow, or a refusal message to block. |
| `GetAlliedTypeRefusal(SystemMapData system, PlayerStationType type)` | Queries whether `type` is blocked in `system` (returns `null` for sovereign player systems or allowed types). |
| `IsAlliedLeasableSystem(SystemMapData system)` | True if `system` is controlled by an allied NPC faction meeting lease requirements. |
| `IsLeasedStation(PlayerStation station)` | True if `station` is a player-leased outpost in allied space. |
| `IsTurnkeyLeased(PlayerStation station)` | True if `station` was leased turnkey from an existing NPC outpost. |
| `IsLeaseSuspended(PlayerStation station, out string reason)` | True if the lease is currently suspended (e.g. dropped reputation or missed upkeep). |
| `GetLeaseInfoDict(PlayerStation station)` | Zero-dependency reflection helper returning lease metadata (`leased`, `turnkey`, `hostFaction`, `upkeepPerHour`, `suspended`, `suspendReason`) or `null`. |

### Zero-Dependency Reflection Example (Disallow Your Outpost in Allied Space)

Call this once in your `Awake()` (or `Start()` so `OutpostLeasing` is guaranteed to be loaded) — works whether or not the player has `OutpostLeasing.dll` installed:

```csharp
private static void RegisterOutpostLeasingRules()
{
    var apiType = AccessTools.TypeByName("OutpostLeasing.OutpostLeasingApi");
    if (apiType == null) return; // OutpostLeasing not installed

    // Option A: Unconditionally disallow your custom outpost in allied leased systems
    var disallow = AccessTools.Method(apiType, "RegisterDisallowedType");
    disallow?.Invoke(null, new object[]
    {
        ResearchOutpostDefinition.TypeId,
        "Research Labs can only be built in sovereign player-owned systems."
    });

    // Option B: Conditional validator (e.g. only allow in Exalted systems)
    var addValidator = AccessTools.Method(apiType, "RegisterBuildValidator");
    Func<SystemMapData, PlayerStationType, string> validator = (system, type) =>
    {
        if (type != ResearchOutpostDefinition.TypeId) return null;
        if (system.faction != null && system.faction.reputationLevel < ReputationLevel.Exalted)
            return "Research Labs in allied space require Exalted reputation.";
        return null;
    };
    addValidator?.Invoke(null, new object[] { validator });
}
```

### Respecting Lease Suspension in Your Outpost's Tick Hook

If your outpost **is** allowed in allied leased space, pause its passive bonuses/production whenever its lease is suspended:

```csharp
private static readonly MethodInfo IsLeaseSuspendedMethod =
    AccessTools.TypeByName("OutpostLeasing.OutpostLeasingApi")
        ?.GetMethod("IsLeaseSuspended");

private static bool IsSuspendedByLease(PlayerStation station)
{
    if (IsLeaseSuspendedMethod == null || station == null) return false;
    var args = new object[] { station, null };
    return (bool)IsLeaseSuspendedMethod.Invoke(null, args);
}
```

---

## 9. Integrating with `EchoMonitor` (HTTP Routes & Telemetry)

If `EchoMonitor.dll` is installed, you can expose live JSON API endpoints for your custom outpost on `EchoMonitor`'s built-in HTTP server (`http://127.0.0.1:8778`):

- **`EchoMonitor.Plugin.RegisterExtensionRoute(string method, string path, Func<string, string> handler)`**
  - Registers a `GET` or `POST` route (e.g. `/api/myoutpost/status`).
- **`EchoMonitor.Plugin.RunOnMainThread(Func<string> work, int timeoutMs = 5000)`**
  - Marshals Unity/game-state reads safely onto Unity's main thread from the HTTP worker thread.

For zero-dependency telemetry bridges that `EchoMonitor` can query without a hard reference, see `CustomOutposts/Barracks/CrewBarracksTelemetryBridge.cs` and `OutpostLeasing/OutpostLeasingApi.cs` (`GetLeaseInfoDict`).

---

## 10. Reference Implementations in This Repo

- **Minimal passive + network outpost**: `CustomOutposts/Depot/` (`DepotOutpostDefinition`, `DepotOutpostService`)
- **Full interactive 2-tab outpost (with custom save state & training jobs)**: `CustomOutposts/Academy/` + `CustomOutposts/UI/OfficerAcademyOperationsSection.cs`
- **Full interactive 2-tab outpost (with `CrewTargets` docked auto-replenish & EchoMonitor telemetry bridge)**: `CustomOutposts/Barracks/` + `CustomOutposts/UI/CrewBarracksOperationsSection.cs`
- **Allied-space leasing & extensibility API**: `OutpostLeasing/OutpostLeasingApi.cs` + `OutpostLeasing/LeaseManager.cs`
