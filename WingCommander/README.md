# WingCommander

**Wing Commander** is a Commander skill tree for Personal Fleet play in Vanguard Galaxy. It is Phase 2 of Milestone 20 (FleetSkills) in [ROADMAP.md](../ROADMAP.md), issue [#12](../../../issues/12).

It is a **separate plugin** from the Phase 1 FleetSkills plugin (Empire Doctrine). The two share the milestone but no code, config or DLL. Either works with or without the other.

- **Target game**: Vanguard Galaxy (Unity 6000.4.7f1 Mono, `netstandard2.1`)
- **Framework**: BepInEx 5 (x64) + HarmonyX
- **Plugin GUID / config file**: `WingCommander` / `BepInEx/config/WingCommander.cfg`

## The tree

Open the Captain side tab. A **Wing Commander** badge appears after the vanilla trees, which makes 10 badges.

- **Unlock**: The tree unlocks at Player Level 10, together with Personal Fleet (`PersonalFleet.IsUnlocked`). Existing Level 10+ saves have it unlocked as soon as they load. Below Level 10 the badge is greyed out, and its tooltip says when it unlocks.
- **Points**: Ranks cost normal Commander skill points. Vanilla **Reset** (free respec) and Commander skill **loadouts** cover this tree like any other.
- **Gates**: A node needs points spent in this tree first: Tiers 1–2 need 0, Tiers 3–4 need 5, Tiers 5–6 need 10, and each keystone (Tiers 7–8) needs 20. No node requires another node. Vanilla's story gates for Tier 4+ and Tier 7+ columns apply to this tree as well, as they do to every vanilla tree.
- **Escorts**: Most nodes affect *escorts*. An escort is a Personal Fleet wingman other than the flagship, or a carrier-deployed Hangar Bay fighter whose carrier is the flagship or a wingman. The vanilla Drones tree does not reach these fighters (they are full `SpaceShip` instances), but this tree does.
- **Mastery XP (0–100)**: Every time an escort earns crew XP (combat, kills, mining, salvaging), the same amount also goes to Wing Commander mastery. Vanilla Offense, Mining, Salvaging and Drones mastery still get their XP unchanged. Flagship activity earns no Wing Commander mastery.
- **Mastery passive**: +0.25% per mastery level (+25% at 100) to the Personal Fleet point budget and to escort hull and shield capacity. The mastery tooltip lists both.

### Nodes

Every number below is shown at `GlobalScaleMultiplier = 1.0` and scales with it. The node tooltips show the scaled values.

| Tier | Node | Ranks | Effect at max rank |
| :---: | :--- | :---: | :--- |
| 1 | Wingman Command Budget | 5 | +25% Personal Fleet point budget |
| 1 | Expanded Escort Wing | 4 | +4 Personal Fleet ships |
| 2 | Formation Drives | 5 | +30% escort engine thrust and warp speed |
| 2 | Fleet Shield Harmonics | 5 | +25% escort shield and armor capacity |
| 3 | Coordinated Fire | 5 | +20% escort combat power, plus +10% damage against the flagship's current target |
| 4 | Field Logistics | 5 | +25% escort hull and shield regeneration and cargo capacity |
| 5 | Flagship Presence | 5 | Flagship gains a flat +10% combat power and hull, armor and shield capacity while at least one escort is deployed and alive |
| 5 | Officer Mentorship | 5 | +40% XP for Ship Captains flying in your Personal Fleet |
| 6 | Boarding Support | 5 | +45 percentage points on vanilla's Personal Fleet boarding reinforcement chance (20% → 65%), and +30% more marines |
| 7 | Keystone: Task Force Doctrine | 1 | +15% attack speed, mining power and salvage power for escorts in space with the flagship |
| 8 | Keystone: Commander's Oversight | 1 | Escorts without a matching Ship Captain inherit 50% of your Mining and Salvaging trees |

That is 11 nodes and 46 ranks. No node was dropped under decision 4 of the agreed spec.

### How each effect is applied

- **Budget and ships** apply to `PersonalFleet.MaxPoints` and `PersonalFleet.MaxShips`, the player's Personal Fleet caps. The mastery passive's budget bonus goes through the same `MaxPoints` postfix. Those methods wrap `FleetLevelSteps.PersonalPoints` / `PersonalShips`, and the game reads them only for the Personal Fleet cap checks and UI. The raw `FleetLevelSteps` table is never patched. The game also uses it for enemy threat (`MapPointOfInterest.ThreatPointsAt`, the threat share of a POI), the Ship Captain cap (`ShipCaptains.MaxCaptains`) and rift restrictions (`RiftRestrictionRoll.ShipCap`), which all read the table directly. Nothing Wing Commander does raises enemy threat or the Ship Captain cap. `VanillaHookTests` checks this against the game assembly, including the IL of those three methods. The ship bonus rounds half away from zero, with at least +1 ship per invested node.
  - The issue's acceptance criteria say the budget and ship nodes change `FleetLevelSteps.PersonalPoints` / `PersonalShips` results. The real behaviour, agreed with the owner on PR #28, is that they change `PersonalFleet.MaxPoints` / `MaxShips`.
- **Over the cap**: When a respec, a loadout switch or a lower scale drops your caps, ships and points already in the fleet stay there. Vanilla only checks the cap when you add a ship.
- **Formation Drives**: Thrust is a stat boost on each escort. Your fleet warps at the average warp speed of its ships, so escorts count in that average at their boosted speed. The flagship's own speed is not raised. The whole fleet therefore gains less than the full percentage.
- **Fleet Shield Harmonics, Field Logistics, mastery passive**: These are vanilla stat boosts on each escort: `ShieldHP`/`ArmorHP`, regeneration (`HullRegen`, `HullRegenPercentage`, `ShieldRegen`, `ShieldRechargeRate`) and `CargoCapacity`, then `HullHP`/`ShieldHP`. They show in the ship's stat breakdown under the node's name.
- **Coordinated Fire**: The base bonus is a `CombatPower` boost. The target bonus multiplies damage an escort deals to whatever the flagship's combat module is targeting (`priorityTarget`).
- **Flagship Presence**: A flat bonus on the flagship (`CombatPower`, `HullHP`, `ArmorHP`, `ShieldHP`) that does not grow with the number of escorts. It applies while at least one non-flagship Personal Fleet wingman or carrier fighter is deployed and alive, meaning its ship is spawned and not destroyed. With no escort out, the aura is off. Vanilla despawns a fighter when it docks in its hangar bay, so a docked fighter does not count. Boosts update within about half a second when that changes.
- **Officer Mentorship**: This multiplies the XP that a seated Ship Captain on a Personal Fleet ship receives (`GiveShipCaptainExperience`).
- **Boarding Support** modifies the game's own Personal Fleet boarding reinforcements in `DungeonOperation`. When you start a boarding, vanilla looks for a Personal Fleet ship within 200 units that is not leaving or away for repairs and carries at least `clamp(size tier, 3, 8)` marines. If it finds one, it rolls `GetFleetReinforcementChance`: 20%, or 30% when enemy reinforcements are coming. On a success the event "Fleet ship nearby" fires. At 30% of the estimated duration, the nearest eligible ship flies over and sends that many marines through `DispatchFleetReinforcer`, and they join at a side airlock.
  - **Chance**: Boarding Support adds +9 percentage points per rank to that roll (+45 at max rank, times scale), capped at 95%. That is 20% → 65%, or 30% → 75%, at max rank and default scale. The node only matters when vanilla finds an eligible ship.
  - **Strength**: The dispatched marine count rises by +6% per rank (+30% at max rank, times scale). It rounds half away from zero, adds at least 1 marine, and is limited to the marines the ship carries. `GetFleetReinforcementMarines` itself is not patched, because it also sets the eligibility threshold, and raising it would make fewer ships eligible.
  - `BoardingHomeShips` only finds the home ship that a returning pod goes back to. It has no chance or strength value to modify.
- **Task Force Doctrine**: An escort's units only exist in the flagship's current POI, so "same active POI" means the escort and the flagship are both spawned and alive. Attack speed is `+0.15 AttackSpeed`. Mining and salvage speed are `MiningPower` and `SalvagePower` multipliers.
- **Commander's Oversight** (decision 5a) is judged per tree. A Mining captain blocks only the Mining share, and a Salvaging captain blocks only the Salvaging share. Without a matching captain, an escort inherits `ceil(rank × CommandersOversightSharePct × scale)` ranks of each activated Commander Mining and Salvaging node. That is at least 1 rank and never more than your own rank. The share covers the node's stat boosts, its special procs and behaviors (everything that reads `SkilltreeNode.PointsFor(unit)`, such as Core Bleed, Yield Stacks, Scrap Gang or First Pick) and the Mining and Salvaging mastery passives. Fighters carried by the flagship already use your full trees, so Oversight skips them.

### Decision 4: dropped or reduced effects

No node or rank was dropped. These `[Builder Call]` effects shipped in a reduced or interpreted form:

- **Formation Drives warp speed** works through the fleet's average warp speed (see above). It is not a per-ship warp boost, because vanilla moves the whole fleet at one speed.
- **Task Force Doctrine** treats "same active POI" as both ships being spawned in the current scene. It does not check POI identity, because escorts only spawn where the flagship is.
- **Boarding Support** is rebuilt on vanilla's Personal Fleet boarding reinforcements (see above). Its chance adds percentage points, capped at 95%. Its extra marines are limited to the marines the reinforcing ship carries.
- **Coordinated Fire** reads "weapon damage" as `CombatPower`, so it boosts combat turrets but not mining or salvage lasers.

## Configuration (`BepInEx/config/WingCommander.cfg`)

| Key | Default | Description |
| :--- | :--- | :--- |
| `WingCommander.EnableWingCommander` | `true` | Adds the tree and applies its effects. When `false`, no tree or effect appears, its points count as unspent, and the saved ranks stay untouched in the save. Takes effect after a restart. |
| `WingCommander.CommandersOversightSharePct` | `0.5` | Fraction (0.05–1.0) of each Mining and Salvaging node that Commander's Oversight shares. |
| `General.GlobalScaleMultiplier` | `1.0` | Scales every numeric effect, from `0.25` to `3.0`, including the mastery passive and the Oversight share (capped at the full rank). The ship bonus rounds to whole ships, at least 1 per invested node. The tree only adds bonuses, so nothing reaches zero or goes negative at any scale. |
| `General.DebugLogging` | `false` | Logs save and load, point clamping, unlocks and boost rebuilds. |

There is no respec cost. Wing Commander uses vanilla's free respec only (decision 6a).

## Save safety

Vanilla throws when it loads an unknown tree name in `skillTrees` or in a loadout. On every save, `CaptainData.ToJson` therefore removes `WingCommander` from the commander's `skillTrees` array and from every `loadouts[].skillTrees[]` entry. The tree is stored inside the commander object instead:

```json
"fleetSkillsWingCommander": {
  "version": 1,
  "masteryLevel": 12, "masteryXp": 3400.5, "locked": false,
  "ranks": { "WingmanCommandBudget": 5, "CoordinatedFire": 2 },
  "loadouts": [ { "name": "Escort", "index": 0, "ranks": { "FormationDrives": 5 } } ]
}
```

- **Uninstall**: Vanilla ignores the key, so the save loads with no errors, including saves with Wing Commander loadouts. Its points return to the pool, because vanilla never sees them as spent. A vanilla re-save drops the key. Keeping ranks across an uninstall, a vanilla re-save and a reinstall is out of scope.
- **Load**: The tree and each loadout's entry are rebuilt from the key. A loadout is matched by its index and name, then by name alone. If your other trees leave fewer points free than the saved ranks need, ranks come off the highest-tier nodes until they fit, and nodes whose gate is no longer met are cleared. Skill points never go negative, and the log reports the refund.
- **Disabled** (`EnableWingCommander = false`): The saved key is written back exactly as it was loaded. Its points count as unspent while the tree is off.
- **New game or a save without the key**: The tree starts empty and locked, and it unlocks at Level 10.
- **Isolation**: Each patch class installs on its own. One broken hook after a game update cannot take the save patches down. The save patches install even when the tree is disabled.

## Not verified in game

This build has been compiled and unit tested, but not run in the game. The badge bar fit in particular needs a check in game. With 10 badges it shrinks spacing first, then scales the badges down (to no less than half size). The layout group of the badge container was not inspectable from the decompiled code.

## Build

```bash
dotnet build WingCommander/WingCommander.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test WingCommander.Tests/WingCommander.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
```

## Install

Copy `WingCommander/bin/Release/netstandard2.1/WingCommander.dll` to:

```text
<Vanguard Galaxy>/BepInEx/plugins/WingCommander/WingCommander.dll
```
