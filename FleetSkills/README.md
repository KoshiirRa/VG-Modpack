# Empire Doctrine

Mod Manager lists this plugin as **Empire Doctrine**. It is distributed as `EmpireDoctrine.dll`.

Fleet progression for Vanguard Galaxy, delivered in two phases (Milestone 20 in [ROADMAP.md](../ROADMAP.md)):

- **Phase 1: Empire Doctrine** (this release). A tab in the Empire window, powered by Empire Level.
- **Phase 2: Wing Commander** ([separate plugin](../WingCommander/README.md)). A Commander skill tree for Personal Fleet play.

This build replaces the retired FleetSkills v1 (Commander Mining tree sharing). Vanilla Ship Captains superseded v1, and game version 0.8.3.13 broke it.

- **Target game**: Vanguard Galaxy (Unity 6000.4.7f1 Mono, `netstandard2.1`)
- **Framework**: BepInEx 5 (x64) + HarmonyX
- **Plugin GUID / config file**: `FleetSkills` / `BepInEx/config/EmpireDoctrine.cfg`

## Empire Doctrine

Open the Empire window and select the **Empire Doctrine** tab (the command icon after Ships).

- **Points**: Empire Level grants 2 Doctrine Points per level, from 2 at level 1 up to 40 at level 20. An attention badge on the tab shows while you have unspent points.
- **Tiers**: Each branch has Tier 1, Tier 2, Tier 3 and a Keystone. A tier unlocks once you have spent 0, 5, 10 or 15 points in that branch. Locked tiers show a lock and the number of points still missing.
- **Ranks**: Each node shows `current / max` ranks and a `+` button. Hover a node for its current, next-rank and max-rank effect, or for the reason it can't be bought.
- **Respec**: Use the button in the tab header. It resets every rank to 0 and refunds all points.
  - Respec is free while 10 or fewer points are spent.
  - Above that, it costs `3,000,000 × spent points × CostMultiplier(player level) / CostMultiplier(60) × DoctrineRespecCostMultiplier` credits, plus 50 Vanguard Marks per spent point. For 40 points, that is about 120M credits and 2,000 Marks at player level 60, about 45M at level 40, and about 870M at level 100.
  - It works only while docked at a station you own, including leased outposts, or at any station in a system your empire holds. The button is disabled elsewhere, and its tooltip explains why, including when you are short of credits or Marks.
  - A confirmation popup shows the price.

### Nodes

Every number below is shown at `GlobalScaleMultiplier = 1.0` and scales with it.

| Branch | Tier | Node | Ranks | Effect at max rank |
| :--- | :--- | :--- | :---: | :--- |
| Bastion | 1 | Home Turf Advantage | 5 | +30% Empire Fleet battle strength when defending friendly systems |
| Bastion | 1 | Reinforced Station Hulls | 5 | +50% station hull in sieges and raids on your stations |
| Bastion | 2 | Deterrence Protocol | 5 | +50% enemy cooldown between attacks on you |
| Bastion | 3 | Garrison Readiness | 5 | -30% damage taken by your defending Empire Fleets |
| Bastion | Keystone | Rapid Response | 1 | +50% travel speed and +15 hops for Empire Fleets heading to a siege or raid in friendly space |
| Armada | 1 | Expanded Fleet Budget | 5 | +25% Empire Fleet point and ship caps |
| Armada | 1 | Wartime Shipyards | 5 | -25% ship build credit cost at your Construction Yards |
| Armada | 2 | Accelerated Expansion | 2 | +2 Empire Fleet slots once your first slot is unlocked |
| Armada | 2 | Rapid Drydocks | 3 | +30% Construction Yard build speed |
| Armada | 3 | Rapid Deployment *(provisional)* | 5 | -50% travel time for ships heading to your Empire Fleets |
| Armada | Keystone | Combined Arms | 1 | Doubles the Fleet Mix bonus of your Empire Fleets |
| Admiralty | 1 | Officer Corps | 5 | -40% Ship Captain promotion cost and +5 max Ship Captains |
| Admiralty | 1 | Forward Logistics | 5 | +25 Empire Fleet order hops and -25% empire upkeep |
| Admiralty | 2 | Spearhead Doctrine | 5 | +25% Empire Fleet battle strength when attacking enemy systems |
| Admiralty | 3 | Imperial Spoils | 5 | +25% raid payout and Empire XP from battles and conquest |
| Admiralty | Keystone | Grand Admiral | 1 | +15% battle strength for Empire Fleets with 3 or more ship size classes |

Notes:

- **Grand Admiral** grants battle strength only. Empire Fleet ships can't seat Ship Captains, and simulated battles grant no captain XP, so there is no captain XP bonus.
- **Engagement snapshots**: Hull, damage, battle-strength and intercept bonuses are fixed when an engagement or intercept starts. Buying a rank or respeccing mid-siege only affects engagements that start afterwards.
- **Garrison Readiness** reduces the incoming damage roll in proportion to the share of the defending side that your Empire Fleet ships make up.
- **Rapid Deployment** shortens the trip of a newly built or assigned ship to its Empire Fleet. Each delivery leg takes `30s + 30s × hops` in vanilla. The cut applies when a leg starts, so ships already in transit keep their current time. Garrison and AI deliveries aren't affected. This node replaced the planned *Standing Reserves* effect (faster replacement retries), because vanilla replenishment and Empire Fleet loadouts are both switched off in the current game build. It is **provisional** and will be revisited once vanilla reinforcements settle. The saved node ID `armada_replenish_cadence` is unchanged.
- **Respec below your caps**: Existing fleets, ships and captains stay in service, and nothing is disbanded. The lower caps apply to every new build, queued replacement, automatic replacement, fleet formation, assignment and promotion.
- **With CustomOutposts**: Officer Academy outposts and Officer Corps stack. Captain slots add and promotion discounts multiply. At maximum, that is +11 slots and 70% off at 1× scale. Each mod works without the other.

## Configuration (`BepInEx/config/EmpireDoctrine.cfg`)

On first launch, the plugin copies an existing `FleetSkills.cfg` if `EmpireDoctrine.cfg` is missing. If both files exist, it uses `EmpireDoctrine.cfg`.

| Key | Default | Description |
| :--- | :--- | :--- |
| `EmpireDoctrine.EnableEmpireDoctrine` | `true` | Shows the tab and applies the effects. When `false`, no tab or effects appear, but saved ranks are kept in the save. |
| `EmpireDoctrine.DoctrineRespecCostMultiplier` | `1.0` | Scales the credit cost of a respec. `0` makes respec free, including Vanguard Marks. |
| `General.GlobalScaleMultiplier` | `1.0` | Scales every numeric effect, from `0.25` to `3.0`. Slot, hop and captain bonuses round to whole numbers, with at least 1 per invested node. Reductions are clamped: costs stay at least 1 credit, cost factors at least 5%, and damage taken and delivery travel time at least 10%. |
| `General.DebugLogging` | `false` | Logs purchases, respecs, save and load, and effect hooks. |

## Save safety

Ranks are stored inside the vanilla `empireLevel` object:

```json
"fleetSkillsDoctrine": { "version": 1, "ranks": { "bastion_home_turf": 3 } }
```

Vanilla `EmpireLevel.FromJson` ignores this key. If you remove `EmpireDoctrine.dll`, the save still loads with no errors. A vanilla re-save may drop the key and its ranks. A new game, or a save without the key, starts with empty ranks.

## Build

```bash
dotnet build FleetSkills/FleetSkills.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test FleetSkills.Tests/FleetSkills.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
```

## Install

When upgrading, remove or move the old `FleetSkills.dll` out of `BepInEx/plugins` before installing the renamed DLL. Both files use the same plugin ID.

Copy `FleetSkills/bin/Release/netstandard2.1/EmpireDoctrine.dll` to:

```text
<Vanguard Galaxy>/BepInEx/plugins/EmpireDoctrine/EmpireDoctrine.dll
```
