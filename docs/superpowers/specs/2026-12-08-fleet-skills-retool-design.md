# FleetSkills Retool — Dual Fleet Progression Trees Design Spec

**Date**: 2026-12-08
**Target Game Version**: Vanguard Galaxy Beta `0.8.3.13` (Unity `6000.4.7f1` Mono, `netstandard2.1`, BepInEx 5 + HarmonyX)
**Mod Directory**: `mods/FleetSkills/` (Phase 1). Phase 2 ships as the separate `WingCommander/` plugin (see §5).
**Delivery Sequence**: Two-phase implementation — **Phase 1: Empire Doctrine** (`EmpireWindow` tab), followed by **Phase 2: Wing Commander** (`CaptainSkillTree` tree)

---

## 1. Intent & Why

The original `FleetSkills` mod (sharing the Commander's Mining skill tree with non-flagship fleet ships) was largely superseded by Vanguard Galaxy's **Ship Captains** system (0.8.3.12+) and broke on 0.8.3.13 when `MiningSkills.IsCommandedMiningHit` was removed.

Meanwhile, two genuine progression gaps remain in the base game:
1. **No Commander skill tree for Personal Fleet operations** — the vanilla **Leadership** tree is strictly about ship crew, officers, prisoners/brig, and boarding; nothing rewards flying and coordinating alongside your Personal Fleet.
2. **Empire Level (1–20) feels thin, and young empires struggle against high-level sieges** — `EmpireLevel` currently grants only `systemCapacity` (10 → 800) and two small `FleetMixBonus` thresholds (Lv 5 / Lv 10). At high player levels, newly expanding empires without pre-built armadas get hammered by incoming sieges.

This retool replaces `FleetSkills` with **two complementary, non-competing fleet progression trees**:
- **Empire Doctrine** (Phase 1): Powered by **Empire Level (1–20)** inside `EmpireWindow`, giving young empires immediate siege defense and fleet-scaling tools without draining Commander skill points.
- **Wing Commander** (Phase 2): A native **Commander Skill Tree** inside `CaptainSkillTree`, spending normal Commander skill points to reward flying, fighting, mining, and salvaging alongside your Personal Fleet while complementing (not replacing) Ship Captains.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals
- Give **Empire Level (1–20)** a meaningful, high-impact progression system (**2 Doctrine Points per level = 40 points max**, starting with 2 points at Empire Lv 1) with credit-based respec.
- Help young empires survive high-level incoming sieges and ramp up their empire fleets faster without making sieges trivial or automatic.
- Give **Personal Fleet** play a dedicated Commander skill tree (**Wing Commander**) that unlocks at Level 10, earns its own Mastery XP, and complements Ship Captains with fleet-wide coordination, command auras, and a high-tier fallback keystone for un-captained industrial wingmen.
- Guarantee **100% save-file uninstall safety**: removing `FleetSkills.dll` must never corrupt or fail to load a `.save` file.
- Provide clean BepInEx configuration for feature toggles, a global power scale multiplier (default `1.0`), and respec cost tuning.

### Non-Goals
- Reworking or modifying the vanilla **Leadership** tree or **Ship Captains** skill trees.
- Adding new ship prefabs, new outpost types (that belongs in `CustomOutposts`), or new mission storylines.
- Exposing per-node micro-config entries in BepInEx `.cfg` (keep config focused on toggles, global scale multiplier, and respec cost).

### Anti-Goals
- **Overpowered / trivialized sieges**: Maxed Empire Doctrine should give vanilla-like, earned advantages (~+25–30% strength, +50% station hull, +2 fleet slots), not invulnerable stations or zero-loss auto-wins.
- **Point economy collision**: Empire Doctrine must never touch Commander skill points, Commander skill loadouts, or `ResetSkilltrees`.
- **Save corruption**: Never write custom `SkillTreeData` entries into vanilla `CaptainData.skillTrees` JSON where vanilla deserialization would choke if the mod is removed.

---

## 3. Approaches Considered

| Approach | Summary | Trade-offs | Decision |
| :--- | :--- | :--- | :--- |
| **Approach 1: Split Native Homes** | **Wing Commander** injected into `Skilltree.allTrees` (`CaptainSkillTree`); **Empire Doctrine** added as a dedicated tab in `EmpireWindow` (`EmpireTabBar` + `UiCards`). | Requires custom native-styled UI for the `EmpireWindow` tab, but each tree lives where the player naturally expects it, the two point pools never collide, and Phases 1 & 2 are cleanly decoupled. | **Selected** |
| **Approach 2: Both Trees in `CaptainSkillTree`** | Inject both trees into `Skilltree.allTrees` (11 badges total) and intercept spending on Empire Doctrine to draw from `EmpireLevel`. | Reuses vanilla skill-tree grid UI, but crowds the Captain badge bar, places Empire progression away from the Empire Window, and complicates skill loadouts and `ResetSkilltrees`. | Rejected |

---

## 4. Phase 1 — Empire Doctrine (`EmpireWindow` Tab)

### 4.1 Economy, Gating & Respec
- **Point Pool**: `TotalPoints = EmpireLevel.level * 2` (**2 points at Lv 1 → 40 points at Lv 20**).
- **Respec**: Credit-based respec button in the Doctrine tab header.
  - Formula (builder call, configurable multiplier): `baseCost + spentPoints * perPointCost * max(1, empireLevel)` (e.g., `25,000 + spentPoints * 10,000 * empireLevel`, capped or scaled via `RespecCostMultiplier` in config).
  - Resets all invested Empire Doctrine ranks to 0 and refunds all points immediately.
- **Tier Gating (Points-in-Branch)**:
  - **Tier 1**: `0` points in branch (immediately available at Empire Lv 1)
  - **Tier 2**: `5` points invested in branch
  - **Tier 3**: `10` points invested in branch
  - **Keystone (Tier 4)**: `15` points invested in branch
- **Total Investable Points**: **63 points** across 3 branches (21 points per branch). With **40 points** at Empire Lv 20, a player can fully max nearly 2 branches (e.g., 1 full branch + 1 keystone branch + early Tier 1 dips) or build a balanced hybrid, preserving real build decisions.

### 4.2 Node Table (Balanced / Vanilla-Like Ceiling)

All numeric effects are multiplied by `Config.GlobalScaleMultiplier` (default `1.0`), except discrete integer slot/cap bonuses which floor/round sensibly.

#### Branch 1: Bastion (Siege & Home Defense — 21 pts max)
| Tier | Node ID | Display Name | Max Ranks | Effect (at Max Rank, `1.0x`) | Verified Hook Point |
| :--- | :--- | :--- | :---: | :--- | :--- |
| T1 | `bastion_home_turf` | **Home Turf Advantage** | 5 | +6% / rank (**+30%**) Empire Fleet battle strength when defending friendly systems | `FleetMixBonus.GetBattleStrength` (checking active defensive `BattleInstance` or friendly system) |
| T1 | `bastion_station_hulls` | **Reinforced Station Hulls** | 5 | +10% / rank (**+50%**) station hull durability in sieges | `BattleInstance.StartStationStructure` |
| T2 | `bastion_deterrence` | **Deterrence Protocol** | 5 | +10% / rank (**+50%**) longer enemy cooldown between raids/sieges on player stations | `PlayerAttackCooldown` |
| T3 | `bastion_garrison_repairs` | **Garrison Readiness** | 5 | -6% / rank (**-30%**) siege damage taken by defending player Empire Fleets `[Builder Call]` | `BattleInstance` siege combat tick (`damageOnDefender`) |
| T4 | `bastion_keystone_rapid_response` | **Keystone: Rapid Response** | 1 | Empire Fleets intercepting a siege/raid in friendly space gain **+50% travel speed** and **+15 intercept hop range** | `EmpireFleets` order/travel speed & `MaxOrderHops` |

#### Branch 2: Armada (Fleet Scaling & Readiness — 21 pts max)
| Tier | Node ID | Display Name | Max Ranks | Effect (at Max Rank, `1.0x`) | Verified Hook Point |
| :--- | :--- | :--- | :---: | :--- | :--- |
| T1 | `armada_fleet_budget` | **Expanded Fleet Budget** | 5 | +5% / rank (**+25%**) Empire Fleet point & ship cap | `FleetLevelSteps.EmpirePoints` & `FleetLevelSteps.EmpireShips` |
| T1 | `armada_shipyards` | **Wartime Shipyards** | 5 | -5% / rank (**-25%**) ship construction credit cost at all player Construction Yards (manual & `FleetReplacements`) `[Builder Call]` | `ShipBlueprintCostCalculator.GetBuildCost` |
| T2 | `armada_accelerated_slots` | **Accelerated Expansion** | 2 | +1 / rank (**+2**) Empire Fleet slots (grants extra slots without waiting for 5/10/20 systems) | `EmpireFleets.FleetSlotSystems` / max fleet slot helper |
| T2 | `armada_yard_speed` | **Rapid Drydocks** | 3 | +10% / rank (**+30%**) Construction Yard build speed | `ConstructionYardJob` / `ShipConstruction` |
| T3 | `armada_replenish_cadence` | **Standing Reserves** | 5 | -10% / rank (**-50%**) `FleetReplacements` retry interval `[Builder Call]` | `FleetReplacements.Tick` / `RetrySeconds` |
| T4 | `armada_keystone_combined_arms` | **Keystone: Combined Arms** | 1 | Doubles `FleetMixBonus` per distinct ship size class in an Empire Fleet | `FleetMixBonus.Get` |

#### Branch 3: Admiralty (Projection, Logistics & Officers — 21 pts max)
| Tier | Node ID | Display Name | Max Ranks | Effect (at Max Rank, `1.0x`) | Verified Hook Point |
| :--- | :--- | :--- | :---: | :--- | :--- |
| T1 | `admiralty_officer_academy` | **Officer Academy** | 5 | -8% / rank (**-40%**) Ship Captain promotion credit cost and +1 / rank (**+5**) max Ship Captains | `ShipCaptains.PromoteCost` & `ShipCaptains.MaxCaptains` |
| T1 | `admiralty_logistics` | **Forward Logistics** | 5 | +5 / rank (**+25**) `MaxOrderHops` and -5% / rank (**-25%**) empire upkeep | `EmpireFleets.MaxOrderHops` & `EmpireUpkeep` |
| T2 | `admiralty_spearhead` | **Spearhead Doctrine** | 5 | +5% / rank (**+25%**) Empire Fleet battle strength when attacking enemy systems | `FleetMixBonus.GetBattleStrength` (offensive battle context) |
| T3 | `admiralty_war_chest` | **Imperial Spoils** | 5 | +5% / rank (**+25%**) RaidHaul/victory spoils & Empire XP gained from conquest/defense | `RaidHaul` & `EmpireExperience.AddExperience` |
| T4 | `admiralty_keystone_grand_admiral` | **Keystone: Grand Admiral** | 1 | All Empire Fleets with a full mix of 3+ ship sizes gain an additional **+15% battle strength** in both offense and defense, and Ship Captains assigned to Empire Fleets gain **+25% XP** | `FleetMixBonus.GetBattleStrength` & captain XP hook |

### 4.3 `EmpireWindow` UI Integration
- Register a new **Doctrine** tab in `EmpireTabBar` / `EmpireWindow` (next to Fleets/Depots/Routes, using an existing icon key from `PoiIconKeys` + attention badge when unspent Doctrine Points > 0).
- Render a clean 3-column card layout (**Bastion** | **Armada** | **Admiralty**) using the game's native `UiCards` / `ColorHelper` / `TextMeshProUGUI` components:
  - Header bar: Empire Level, Available / Spent Doctrine Points (`X / 40`), Respec button with credit cost tooltip.
  - Each branch column: Branch header with points-invested counter, stacked tier rows (T1 → T2 → T3 → Keystone) showing rank `curr/max`, `+` invest button, lock requirement indicator when tier is locked, and rich tooltip on hover.

---

## 5. Phase 2 — Wing Commander (`CaptainSkillTree` Tree)

> **Agreed spec for #12 (2026-12-19).** Phase 2 ships as a **separate BepInEx plugin**, `WingCommander` (`WingCommander/`, GUID `WingCommander`, config `BepInEx/config/WingCommander.cfg`), with no dependency on the Phase 1 `FleetSkills.dll` and no shared code or config. The tree has **11 nodes and 46 ranks** (*Expanded Escort Wing* 4 ranks, *Boarding Support* 5 ranks), gated by points spent in the tree: **0** (T1–T2), **5** (T3–T4), **10** (T5–T6), **20** (keystones). Mastery XP is **additive** (the same amount as vanilla awards). Respec is vanilla's free respec only. Where this section and the issue's agreed spec differ, the issue wins; the implemented behaviour is documented in `WingCommander/README.md`.

### 5.1 Unlock, Economy & Mastery XP
- **Unlock**: Auto-unlocks at **Player Level 10** (`PersonalFleet.IsUnlocked(player)`), immediately unlocked on existing Lv 10+ saves.
- **Point Pool**: Normal Commander skill points; integrates with `ResetSkilltrees` and Commander skill loadouts.
- **Eligible Escort Ships**: Wing Commander's wingman combat/defense/speed/logistics perks, Mastery XP, and `Commander's Oversight` apply to **both** active Personal Fleet wingmen (`shipData.IsInPersonalFleet`) **and** carrier-deployed Hangar Bay fighters (`shipData.isCarrierFighter == true` / `IsCarrierAssigned`), which are full `SpaceShip` instances that receive no benefits from the vanilla Drones tree.
- **Mastery XP (Lv 0–100)**:
  - Earned whenever active Personal Fleet wingmen or carrier-deployed Hangar Bay fighters deal combat damage, score kills, mine ore, or salvage wrecks. Implemented as a postfix on `SpaceShipData.AddCrewExperience`: escort XP is added to Wing Commander mastery on top of the vanilla tree's share. Flagship activity earns none.
  - **Mastery Passive**: `+0.25%` per Mastery level (**+25% at Mastery 100**) to Personal Fleet point budget (applied to `PersonalFleet.MaxPoints` together with *Wingman Command Budget*, never to `FleetLevelSteps.PersonalPoints`) and wingman/fighter hull & shield defense.

### 5.2 Node Design (11 Focused Nodes + Legacy Mining/Salvaging Keystone)
Kept focused at **11 high-impact nodes** (**46 total ranks** after the agreed rank changes below) across Tiers 1–6 plus Tier 7–8 keystones — no filler padding `[Builder Call]`:
- **Core Coordination & Budget (Tiers 1–4)**:
  - *Wingman Command Budget* (5 ranks): +5% / rank (**+25%**) Personal Fleet points (applied to `PersonalFleet.MaxPoints`, which wraps `FleetLevelSteps.PersonalPoints`. The raw step table also drives enemy threat (`MapPointOfInterest.ThreatPointsAt`), the Ship Captain cap and rift restrictions, so it is never patched, and nothing in this tree raises enemy threat. Agreed with the owner on PR #28, replacing the acceptance wording `FleetLevelSteps.*`.)
  - *Expanded Escort Wing* (**4 ranks**): +1 / rank (**+4**) Personal Fleet ships (applied to `PersonalFleet.MaxShips`, which wraps `FleetLevelSteps.PersonalShips`; the raw table is not patched)
  - *Formation Drives* (5 ranks): +6% / rank (**+30%**) wingman & hangar fighter thrust/warp speed
  - *Fleet Shield Harmonics* (5 ranks): +5% / rank (**+25%**) wingman & hangar fighter shield & armor HP
  - *Coordinated Fire* (5 ranks): +4% / rank (**+20%**) wingman & hangar fighter weapon damage, plus an additional +2% / rank (**+10%**) when firing on the flagship's current target `[Builder Call]`
  - *Field Logistics* (5 ranks): +5% / rank (**+25%**) wingman & hangar fighter passive hull/shield repair rate & cargo capacity
- **Synergy, Captains & Boarding (Tiers 5–6)**:
  - *Flagship Presence* (5 ranks): Flagship gains a flat +2% / rank (**+10%**) damage & defenses while at least one non-flagship Personal Fleet wingman or carrier fighter is deployed and alive. It does not scale with the number of escorts (owner decision on PR #28).
  - *Officer Mentorship* (5 ranks): +8% / rank (**+40%**) XP earned by Ship Captains flying in your Personal Fleet
  - *Boarding Support* (**5 ranks**): +9 percentage points / rank (**+45**, capped at 95%) on vanilla's Personal Fleet boarding reinforcement chance (`DungeonOperation.GetFleetReinforcementChance`, 20%, or 30% with enemy reinforcements), and +6% / rank (**+30%**, at least 1 more, limited to the marines aboard) on the marines that ship sends (`DispatchFleetReinforcer`, vanilla `clamp(size tier, 3, 8)`) `[Builder Call]`
- **High-Tier Keystones (Tiers 7–8)**:
  - *Keystone: Task Force Doctrine* (1 rank): Personal Fleet wingmen and hangar fighters operating in the **same active POI** as the flagship gain **+15% weapon, mining, and salvage speed** `[Builder Call]`.
  - *Keystone: Commander's Oversight* (1 rank): **Legacy FleetSkills successor** — non-flagship Personal Fleet wingmen **and carrier-deployed Hangar Bay fighters** that do **not** have a Mining or Salvaging Ship Captain assigned inherit **50%** (`CommandersOversightSharePct`, rounded up, min 1 rank) of your Commander's activated **Mining** and **Salvaging** skill tree **stat boosts AND special procs/behaviors** (e.g., `MiningSkills` / `AbstractMiningTurret` and equivalent Salvaging hooks). Ships with a dedicated Mining or Salvaging Ship Captain use their own full tree instead.

### 5.3 `CaptainSkillTree` Integration
- Tier gates: points spent in the tree, 0 / 5 / 10 / 20 (`requiredPointsInTree`), no `requiredNode` chains. Vanilla story gates on Tier 4+ and Tier 7+ columns still apply.
- Clone a vanilla `Skilltree` prefab at runtime after `Skilltree.LoadAll()` and register `"WingCommander"` into `Skilltree.allTrees`.
- Populate localized strings via `Translation.Get` Harmony postfix (`@SkillTreeWingCommander`, node names/descriptions) so no game assets are modified.
- Ensure `CaptainSkillTree.badgesContainer` cleanly accommodates 10 badges (adjust spacing/layout if needed so nothing clips).

---

## 6. Save Persistence, Uninstall Safety & Configuration

### 6.1 Save-Safe Inline JSON
- **Empire Doctrine**:
  - Patch `EmpireLevel.ToJson()` (postfix) to attach `"fleetSkillsDoctrine": { "version": 1, "ranks": { "<nodeId>": <int>, ... } }`.
  - Patch `EmpireLevel.FromJson(JsonValue)` (postfix) to hydrate the in-memory doctrine state for the loaded save; reset to empty on new game / missing key.
  - If `FleetSkills.dll` is uninstalled, vanilla `EmpireLevel.FromJson` ignores `"fleetSkillsDoctrine"` with zero errors.
- **Wing Commander** (agreed spec, decision 1a: the tree is stripped from **both** `skillTrees` and every `loadouts[].skillTrees[]` entry, because vanilla also dereferences unknown tree names in loadouts; per-loadout ranks are stored under the same key):
  - Patch `CaptainData.ToJson()` (or `SkillTreeData` serialization) so `"WingCommander"` is **excluded** from vanilla `skillTrees` array and saved under `"fleetSkillsWingCommander": { "version": 1, "masteryLevel": ..., "masteryXp": ..., "nodes": { ... } }` instead (refunding its spent points cleanly in the vanilla point math if the mod is ever removed!).
  - On load, rehydrate `"WingCommander"` into `CaptainData.skillTrees` from `"fleetSkillsWingCommander"`. If `EnableWingCommander = false`, leave the saved JSON untouched on disk and treat its points as unspent; if re-enabled later and available points are short, clamp/refund cleanly on load so skill points never go negative `[Builder Call]`.
- **Over-Cap Grandfathering `[Builder Call]`**:
  - Respeccing Empire Doctrine, switching Commander skill loadouts, or lowering `GlobalScaleMultiplier` while over base caps (Empire Fleets, Ship Captains, Personal Fleet ships/points) **grandfathers** existing fleets/captains/ships (soft cap — nothing is ever force-disbanded; only *new* creation, promotion, or assignment is blocked until back under cap).

### 6.2 BepInEx Configuration

> **Agreed split (2026-12-19).** Each phase has its own plugin and config file. Phase 1 (`FleetSkills.cfg`): `EnableEmpireDoctrine`, `GlobalScaleMultiplier`, `DoctrineRespecCostMultiplier`, `DebugLogging`. Phase 2 (`WingCommander.cfg`): `EnableWingCommander` (`bool`, `true`), its own `GlobalScaleMultiplier` (`float`, `1.0`, `0.25–3.0`, also scaling the mastery passive and the Oversight share), `CommandersOversightSharePct` (`float`, `0.5`) and `DebugLogging` (`bool`, `false`). There is no Wing Commander respec cost. The original single-file list follows for reference.

Original list (`BepInEx/config/com.vanguardgalaxy.fleetskills.cfg`):
- `EnableEmpireDoctrine` (`bool`, default `true`)
- `EnableWingCommander` (`bool`, default `true`)
- `GlobalScaleMultiplier` (`float`, default `1.0`, range `0.25–3.0`)
- `DoctrineRespecCostMultiplier` (`float`, default `1.0`, `0` = free respec)
- `CommandersOversightSharePct` (`float`, default `0.5`, fraction of Commander Mining/Salvaging tree shared by the keystone)
- `DebugLogging` (`bool`, default `false`)

---

## 7. Left to the Builder / Implementation Phase

- Exact Harmony patch signatures for `EmpireWindow` / `EmpireTabBar` tab injection (inspect `CommandTab` enum vs dynamic tab registration during Phase 1 planning).
- Exact `BattleInstance` siege hull/loss tick method and `PlayerAttackCooldown` method signatures (verify in `decompiled/` during Phase 1 planning).
- Exact `CaptainSkillTree` badge layout dimensions when adding a 10th badge (verify during Phase 2 planning).
- Clean removal of the broken legacy `MiningSkills.IsCommandedMiningHit` patch from `mods/FleetSkills/Patches/MiningFleetSkillsPatch.cs` as we transition the project to the new architecture.
