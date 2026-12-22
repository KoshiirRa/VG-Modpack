# VG-Modpack Roadmap

Planned features and milestone history for **VG-Modpack** — spanning the in-game **EchoMonitor** BepInEx mod (`EchoMonitor/`), the **EchoEnhanced** automation companion (`EchoEnhanced/`), the **EchoMonitorBot** Discord companion (`EchoMonitorBot/`), the **FleetSkills** retool (Milestone 20), and upcoming standalone mods (**CustomOutposts**, **Large Microcell Swarm Launcher**).

---

## Completed Milestones

- **Milestone 1 (Complete)** ✅ Core BepInEx 5 mod + embedded HTTP/SSE server + responsive Vanguard Galaxy HUD (Shield/Armor/Hull, Crew/Officers with level deltas, Active Fleet + per-ship Drone/Hangar Bays, Loot with exact rarity colors + substats/aspects + Locked Crates, Ship/Module Blueprints, Faction Rep, Session Timeline with monotonic level-up XP & % to next level).
- **Milestone 2 (Complete)** ✅ Stuck ECHO Detection (Destroyed/Hostile Station dock loop + same-mission/POI Emergency Warp loop) + Web UI Recovery Controls (Warp to Safe Station, Abandon Active Mission, Reset/Toggle ECHO) + Running Mission Log.
- **Milestone 3 (Complete)** ✅ Empire Raid & Siege Detection + Warp to Defend + Standalone .NET 8 Discord Companion Bot (`EchoMonitorBot.exe`) with interactive alert buttons, slash commands, crash vs. clean-exit detection, and `AutoLaunchBot`.
- **Milestone 4 (Complete)** ✅ Empire Activity, Outpost Storage & Refining Monitoring — ≥ 95% outpost storage alerts (with 90% hysteresis), one-click `Move Half Largest Stack → Depot` relief (`POST /api/action/relieve-outpost` + Web UI & Discord buttons), Harmony-hooked session refining/trade/production counters, depot raw/salvage backlog & refined product stockpile tracking, per-station `/depot` viewer, **Empire & Refining** Web UI tab, and `/empire` Discord command.
- **Milestone 6 (Complete — v0.5)** ✅ Fleet Drone Loadouts & Auto-Swapping (`EchoEnhanced`) — Save and apply fleet-wide drone presets via in-game overlay (`Alt+D`), quick-apply hotkeys (`Alt+1` Combat, `Alt+2` Salvage, `Alt+3` Mining), automatic ECHO mission-type drone swapping, and the **Drone Loadouts** Web UI sub-tab.
- **Milestone 7 (Complete — v0.5)** ✅ Auto-Favorite Modules (`EchoEnhanced`) — Hot-reloading JSON rules (`auto_favorite_rules.json`) with rarity, item level, category, name, aspect, and Workshop reroll-aware "N of M" substat matching, Dry Run mode, `Ctrl+F9` rescan, and Web UI rule editor.
- **Milestone 8 (Complete — v0.5)** ✅ Outpost Job Status — Real-time outpost operational state (`Working`, `Idle`, `Upgrading`, `MissingMaterials`, `StorageFull`, `Unset`, `Raided`) and active job tracking (Production, Forge, Refinery, Construction, Upgrade) with progress bars, remaining counts, ETAs, and stalled/paused/awaiting-supplies indicators in the **Empire & Refining** Web UI tab and `/empire` Discord command.
- **Milestone 9 (Complete — v0.5)** ✅ Auto-Sell & Auto-Buy Engines (`EchoEnhanced`) — Rule-based automatic selling of non-favourited equipment (protecting favourites, mission items, and Auto-Favorite matches; includes **Data Fragments** preset and `Ctrl+F10` scan) and automatic store purchasing of unknown blueprints, **Officer Upgrade Items (Usable)**, and qualifying gear (enforcing credit reserve, rep, and level; `Ctrl+F11` scan), with Web UI sub-tabs, visual Rule Editor, and batched Discord SSE alerts.
- **Milestone 10 (Complete — v0.6)** ✅ Auto-Extract Aspects (`EchoEnhanced`) — Web UI **Aspects** tab lists every aspect ECHO has seen drop with current vs. desired quantities; while the autopilot runs, ECHO periodically flies to the nearest Salvage Workshop and extracts aspects from non-favourited Armory gear (lowest item level first) to reach the targets, then resumes normal behaviour. Configurable interval, credit threshold, max item level, max rarity, only-below-player-level, per-visit cap, and max jumps; ships disabled with Dry Run on.
- **Milestone 12 (Complete)** ✅ Mission Log Completion Rewards (`EchoMonitor`) — Captures non-hidden `MissionReward` payloads (Credits, Experience, localized Faction Reputation, rarity-colored Items, Workshop Credits, Skillpoints, Officers, Ships) on mission completion, persists them in the session mission log JSON, and renders color-coded reward pills inline in the Running Mission Log Web UI (suggested by Clash_Gamez).
- **Milestone 13 (Complete — v0.6)** ✅ Workshop Credit Tracking (`EchoMonitor` & `EchoMonitorBot`) — Tracks Workshop Credit balance and session deltas in EchoMonitor telemetry, history, and the Web UI HUD Credits KPI card, and includes Workshop Credit balance and session deltas in EchoMonitorBot Session Digest and `/status` Discord embeds.
- **Milestone 14 (Complete — v0.6)** ✅ Dedicated Discord Bot Settings Tab in Web UI (`EchoMonitor` & `EchoMonitorBot`) — Moved Discord Item Alerts out of the Enhanced tab into a dedicated **Discord Bot** tab in the EchoMonitor Web UI configuring all item-detection, game/empire alert, session digest, siege `@mention`, and bot lifecycle settings with live SSE sync to `EchoMonitorBot`.
- **Milestone 15 (Complete — v0.6)** ✅ Cross-System Autopilot (`EchoEnhanced` & `EchoMonitor`) — Breadth-first cross-system POI fallback for Mining, Salvage, and Combat when the current system has no suitable POIs (and ECHO's `No Travel` toggle is off), with configurable max jumps, per-activity toggles, same-sector/discovered-only/skip-hostile safety filters, system level bounds, and a live **Cross-System** sub-tab in the EchoMonitor Web UI.
- **Milestone 16 (Complete — v0.6)** ✅ Artificial "Global Depots" (`EchoEnhanced`, `EchoMonitor` & `EchoMonitorBot`) — Automated galaxy-wide resource consolidation via scheduled and on-demand self-cleaning one-off `CargoRoute`s, per-rule source scopes (`OutsideDestinationNetwork` default, `NpcStationsOnly`, `SpecificSources`, `AllUsableStations` respecting vanilla outpost keep-rules), full vanilla `MaterialSelection`, batch/fee/credit-reserve/destination-fill safeguards with in-flight cargo accounting, a live **Global Depots** Web UI sub-tab with preview and quick one-off sweep, and batched `EchoMonitorBot` Discord alerts.
- **Milestone 17 (Complete)** ✅ Custom Outpost Framework & Depot Outpost (`CustomOutposts` & `EchoMonitor`) — Standalone BepInEx 5 + Harmony mod (`mods/CustomOutposts/`) with an extensible `CustomOutpostRegistry` framework (high `PlayerStationType` IDs + vanilla-safe `ConstructionYard` JSON save fallback) and the **Depot Outpost** (`"depot"`, T1–T5 storage `500k–3M m³`, T4/T5 neighbor-sector reach & transitive supply-network bridging, native build/station/Empire UI integration, and **EchoMonitor** depot & storage tracking).
- **Milestone 19 (Complete)** ✅ Empire & Refining UI Filtering & Collapsible Refining Queues (`EchoMonitor`) — Added Sector, System, Outpost Type, and text search filtering plus per-outpost and bulk collapsible refining queues (with collapsed progress/ETA/stalled summary and `localStorage` persistence) on the **Empire & Refining** Web UI tab (suggested by Jacob Evans).
- **FleetSkills v1 (Retired)** 🗄️ Fleet Mining Skill Inheritance (`mods/FleetSkills/`) — Extends Commander **Mining** skill tree stat boosts, passive mastery bonuses, and behavioral skills (*Core Bleed*, *Yield Stacks / Resonance Yield*, *Combat Share*) to non-flagship player fleet ships, with BepInEx config toggles (`EnableMiningTree`, `IncludeMiningMastery`, `IncludeMiningBehaviors`, `DebugLogging`). *Superseded by the official Ship Captains system (0.8.3.12+) and broken by 0.8.3.13; replaced by the Milestone 20 retool below.*
- **Milestone 21 (Complete)** ✅ Officer Academy Outpost (`CustomOutposts` & `EchoMonitor`) — Second custom outpost type (`PlayerStationType` 101, `"academy"`) with T1–T5 Officer Roster (`+25..+150`) & Ship Captain (`+1..+6`) cap expansion (max 1/sector, default 3 empire-wide), manual passive bench training slots (`2..12`) with autopilot-free XP and credit-reserve tuition guard, periodic Officer Headhunting with T2+ Profession Focus & Scout Now cooldown, empire-wide Ship Captain promotion discount (`10%..50%`), timed Officer Skill Retraining (T2+) & fresh-roll Ship Captain Tree Retraining with `Regular`/`Drones` variant choice (T3+), T4/T5 reserve Ship Captain Implant Upgrades preserving existing `captainNodes`, native 4-subtab `StationOptionsWindow` UI, and read-only **EchoMonitor** Empire & Refining Web UI visibility.
- **Milestone 11 (Complete — v0.9)** ✅ Automated Exploration (`EchoEnhanced` & `EchoMonitor`) — Dedicated Exploration Run + optional Passive Fallback mode that plots routes through unvisited systems, docks safely to top off warp fuel, and unlocks locked JumpGates automatically using stored Data inventory passes.
- **Milestone 5 (Complete)** ✅ Freeform ECHO Shopping Tours (`EchoEnhanced`, `EchoMonitor`, `EchoMonitorBot`) — Plain-English shopping lists from the Web UI **AI Shopping Tour** card or Discord `/shop`, parsed by the BYO LLM into a strictly validated tour checked against known items and stations. Shows a deterministic nearest-first route preview under a credit cap, and does nothing until you confirm. Confirm re-checks the preview against live shop data and refuses stale tours, and execution never exceeds the cap or the previewed prices.
- **Natural Language Rule Generation (Complete — v0.9)** ✅ BYO LLM Rule Builder (`EchoEnhanced`, `EchoMonitor`, `EchoMonitorBot`) — Generate Auto-Favorite, Auto-Sell, and Auto-Buy rules in plain English from the Web UI (with Ollama/OpenAI/Gemini/Groq presets) or Discord `/rule` slash command, with interactive Draft Preview + Confirm/Discard, equipment size & aspect-count support, main-stat exclusion, Fav Only Matching, and conditional type sub-pills.
- **Outpost Leasing (Complete — v0.9)** ✅ Standalone `OutpostLeasing.dll` Mod — Lease up to 1 outpost slot at Distinguished or 2 at Exalted in allied faction space (Turnkey NPC Station Lease or NPC Slot Buyout) with recurring hourly upkeep, automatic host-faction raid defense, native `OutpostLeasingPopup` + Empire window integration, `EchoMonitor` badges, and extensible `OutpostLeasingApi`.
- **Crew Barracks Outpost (Complete — v0.9)** ✅ Third Custom Outpost (`CustomOutposts` & `EchoMonitor`) — Non-officer crew recruitment & reserve hub (`PlayerStationType` 102, `"crew_barracks"`) expanding Crew Reserve (`+25..+250`), granting a `10%–50%` hire discount, passive target-stock recruitment, remote bulk hiring hall, docked-only `CrewTargets`-aware fleet auto-replenish before ECHO buys crew, and native 2-subtab Station Management UI.
- **Milestone 18 (Complete — v0.9)** ✅ Reusable `CustomEquipment.dll` Framework & Large Microcell Swarm Launcher — Declarative `CustomEquipmentDefinition` / `CustomEquipmentRegistry` framework with vanilla-safe save fallbacks (equipment reverts to zero-ammo `LargeCombatLaser`; unlearned blueprints revert to `RecipeLargeLaser`), shipping the Size 3 **Large Microcell Swarm Launcher** with General Shop, loot, and craftable Forge Blueprint (`RecipeLargeMicrocellSwarm`) parity.
- **Craft Planner & Craft Orders (Complete)** ✅ Order a finished piece of equipment once (`EchoEnhanced`, `EchoMonitor`, `EchoMonitorBot`; issue [#26](https://github.com/KoshiirRa/VG-Modpack/issues/26)) — A read-only backwards planner for any owned Forge: stock, intermediate crafts and refines, a dry-run Global Depots quote, shortages and finish time. It opens from the Forge window (**Plan craft**), `Alt+P`, the Web UI and Discord `/craftplan` ([#30](https://github.com/KoshiirRa/VG-Modpack/pull/30)). A plan with no shortages can be confirmed as a **craft order** that ships the inputs, starts crafts and refines at the selected Forge, other Forges and Refineries, ships their outputs back and crafts the final item. Orders are saved with the game, never start or charge a step twice, and pause for the player on cancels, higher fees, level changes, credit-reserve breaches, stalled inputs or unusable sites. Further orders wait in a **queue** of up to 10, run one at a time and are planned again with live stock when their turn comes ([#31](https://github.com/KoshiirRa/VG-Modpack/pull/31)).

---

### Milestone 20 (Complete) ✅ — Dual Fleet Progression Trees (Empire Doctrine & Wing Commander)
- Issues: Phase 1 [#11](../../issues/11), Phase 2 [#12](../../issues/12).
- Full retool of `mods/FleetSkills/` into two complementary, non-competing fleet progression trees (spec: `docs/superpowers/specs/2026-12-08-fleet-skills-retool-design.md`), delivered in two phases:
- **Phase 1 — Empire Doctrine (`EmpireWindow` Tab)** ✅ *(implemented in `FleetSkills/`; see [FleetSkills/README.md](FleetSkills/README.md))*:
  - Powered by **Empire Level (1–20)** at **2 Doctrine Points per level (40 total)**, with points-in-branch tier gating (0 / 5 / 10 / 15 pts) across three branches: **Bastion** for siege defense and station hulls, **Armada** for fleet slots, budget, shipyard discounts and reinforcement delivery, and **Admiralty** for offensive projection, logistics and the Ship Captain academy.
  - Respec (agreed in [#11](../../issues/11)) costs `3M × spent points × CostMultiplier(player level) / CostMultiplier(60)` credits plus 50 Vanguard Marks per point. It is free while 10 or fewer points are spent, and it only works while docked at a station in your empire or an outpost you control.
  - **Grand Admiral** grants +15% battle strength only. Empire Fleets can't seat Ship Captains, so the planned Captain XP line was dropped.
  - Officer Corps stacks with **CustomOutposts** Officer Academy outposts. Captain slots add and promotion discounts multiply.
  - Armada Tier 3 is **Rapid Deployment** (up to -50% travel time for ships heading to Empire Fleets). It replaced *Standing Reserves*, because vanilla replenishment and loadouts are switched off in the current build. **Provisional:** revisit once vanilla reinforcements settle.
  - Engagement bonuses are snapshotted when a battle or intercept starts.
- **Phase 2 — Wing Commander (`CaptainSkillTree` Tree)** ✅ — implemented as the **separate `WingCommander` plugin** (`WingCommander/`, GUID `WingCommander`, config `BepInEx/config/WingCommander.cfg`). It shares the milestone with Phase 1 but no code, config or DLL, and either plugin works with or without the other. See [`WingCommander/README.md`](WingCommander/README.md).
  - Native Commander skill tree auto-unlocking at Level 10 with Personal Fleet (including existing Lv 10+ saves), spending normal Commander skill points (vanilla free respec and skill loadouts included), and earning its own Mastery XP (additive to vanilla) from active Personal Fleet wingmen and carrier-deployed Hangar Bay fighters (`isCarrierFighter = true`). Mastery passive: +0.25% per level to the Personal Fleet budget and escort hull/shield. The budget and ship bonuses apply to `PersonalFleet.MaxPoints` / `MaxShips` only, never to the raw `FleetLevelSteps` table, so they do not raise enemy threat or the Ship Captain cap.
  - **11 nodes / 46 ranks**, gated by points in the tree (**0 / 5 / 10 / 20**): personal fleet budget/ships, wingman & hangar fighter combat/defense/warp/logistics, a flat flagship aura (+10% while any escort is deployed), Ship Captain XP, boarding reinforcements (modifying vanilla's Personal Fleet join-in chance and marine count), **Keystone: Task Force Doctrine**, and **Keystone: Commander's Oversight** (per-tree share, default 50%, of the Commander's Mining & Salvaging stat boosts, procs and mastery on escorts lacking a matching Ship Captain). No node was dropped; reduced `[Builder Call]` effects are listed in the README.
- **Save Safety & Config**: Namespaced inline JSON keys (`fleetSkillsDoctrine` in `empireLevel` / `fleetSkillsWingCommander` in the commander) ignored safely by vanilla if uninstalled. Wing Commander strips its tree from `skillTrees` and every loadout before vanilla JSON is written. Soft-cap grandfathering on respec. Each plugin has its own config: Phase 1 `EmpireDoctrine.cfg` (`EnableEmpireDoctrine`, `GlobalScaleMultiplier`, `DoctrineRespecCostMultiplier`, `DebugLogging`), Phase 2 `WingCommander.cfg` (`EnableWingCommander`, `GlobalScaleMultiplier`, `CommandersOversightSharePct`, `DebugLogging`; no respec cost).

---

## Planned Milestones (v1.0)

### CustomOutposts Expansion (Planned — CustomOutposts) ⏳ — Four New Outpost Types & Subspace Frontier
- Agreed design for the next custom player outposts in **CustomOutposts**, built on `CustomOutpostDefinition` (`Core/CustomOutpostDefinition.cs`) with vanilla-safe `ConstructionYard` save fallback, `BepInEx/config/CustomOutposts.cfg` tuning, and EchoMonitor read-only visibility.
- Implementation order is flexible: each outpost is an independent module (`Comms/`, `Anomaly/`, `JumpGate/`, `Recycler/`) that can be built one at a time.
- Already shipped from this design: **Crew Barracks Outpost** and **Peaceful Expansion Stage 1** (as the standalone **Outpost Leasing** mod). See Completed Milestones above.

#### Comms Beacon Outpost (`comms_beacon`) — [#13](../../issues/13) ✅ Implemented
- **Shipped** in **CustomOutposts** (`CommsBeacon/`, `PlayerStationType` 106) with four selectable channels (Early Warning, Trade, Propaganda, Fleet Telemetry). Differences from the plan below: battle effects work on the off-screen Conquest simulation and strength estimates (not live ship stats), Trade adds sale income but not trade range, Propaganda weakens attackers and adds reputation but does not change raid frequency, and Fleet Telemetry covers Empire fleets only. See the CustomOutposts README.
- **Role**: Multi-channel subspace broadcast array supporting trade, psyops/diplomacy, and fleet telemetry.
- **Broadcast Channels** (selectable in Station Window):
  - **Active Channels**: `1` simultaneous channel at **T1–T3**, `2` simultaneous channels at **T4–T5**.
  - **Trade Boost**: Increases `TradeBay` profit margins and grants bonus trade search jump range (`TradeBay.GetRangeJumps` / `TradePlanner`) for Trading Outposts in range.
  - **Propaganda**: Anti-enemy psyops—lowers raid frequency/threat against player outposts in range, debuffs hostile ships and enemy conquest fleets in range (e.g., reduced damage/accuracy or slower siege/raid progress), and provides steady passive reputation gain with non-hostile local factions.
  - **Fleet Telemetry**: Combat & mobility buff for player, personal, patrol, and conquest fleets (plus allied faction ships) in range—`+%` weapon damage/accuracy and `+%` shield/armor or speed, scaling by tier.
  - **Early Warning**: Off-screen siege defense grid—boosts defending station/garrison firepower (`StationDefense` / `ConquestCombat`, e.g., `+15%` to `+60%` across T1–T5) and slows off-screen siege hull drain / extends siege duration (`+20%` to `+75%`), plus posts an early **Empire Log** alert when a hostile Conquest fleet targets a system in broadcast range before the siege begins.
- **Range & Stacking**:
  - **T1–T3**: Home sector.
  - **T4**: Home sector + 1 neighbor sector hop.
  - **T5**: Home sector + 2 neighbor sector hops.
  - **Stacking**: Highest-tier active beacon wins per channel (no additive stacking).
- **Engine Hooks**: `TradeBay`, `TradePlanner`, `PlayerStation` raid/security hooks, `ConquestCombat`, `StationDefense`, `BattleManager`, `ConquestFleetOrders`, `EmpireLogBook`, faction reputation tick, unit stat/buff modifiers.

#### Rift / Anomaly Generator Outpost (`anomaly_generator`) — [#14](../../issues/14)
- **Role**: On-demand artificial **Rift Site** and **Expedition Wormhole** generator in the outpost's host system.
- **Tier Progression**:
  - **T1**: Generate random **Rift Site** (`RiftCombatSite`, `RiftMiningSite`, or `RiftSalvageSite`).
  - **T2–T3**: Unlocks **Rift type targeting** (Combat / Mining / Salvage), larger Rift sizes, longer collapse duration, and shorter cooldowns.
  - **T4–T5**: Unlocks generating **Expedition Wormholes** (`ExpeditionWormhole`) in addition to Rift Sites, with further size/duration/cooldown improvements.
- **Triggering, Cost & Limits**:
  - **On-Demand Activation**: Triggered via Station Window action button.
  - **Cost**: Credits + materials/refined parts pulled from outpost storage or connected `SupplyNetwork` / Depot Outposts.
  - **Cooldown & Cap**: Tier-scaled cooldown; capped at **1 active artificial Rift Site** per outpost (plus **1 active artificial Expedition Wormhole** at T4–T5).
- **Level & Size Scaling**:
  - Matches **host system level** by default.
  - Higher tiers unlock larger Rift sizes, longer collapse timers, and a small optional **level boost** (up to `CommanderLevel` or `system.level + 10`, configurable).
- **Engine Hooks**: `RiftCombatSite`, `RiftMiningSite`, `RiftSalvageSite`, `IRiftSite`, `RiftRenewal`, `ExpeditionWormhole`, `SupplyNetwork`.

#### Jump Gate Outpost (`jump_gate`) — [#15](../../issues/15) ✅ Implemented
- **Shipped** in **CustomOutposts** (`JumpGates/`, `PlayerStationType` 105). Player gates are a non-persistent `JumpGate` subclass rather than an `EmbassyJumpgate` (the Conquest storyteller re-links or deletes embassy gates in faction systems), rebuilt from `jumpGateData` before the player's location loads and never written to the save. Link cost, placement caps and the allied standing threshold are set in `CustomOutposts.cfg` (see the CustomOutposts README).
- **Role**: Player-built subspace jump gate network modeled on faction `EmbassyJumpgate` links (`JumpGate` POIs with galaxy map `JumpgateLineVisual` lines).
- **Link Topology**:
  - **T1–T3**: **1-to-1 paired link** between two Jump Gate Outposts (like Embassy ↔ Conquest HQ).
  - **T4**: Up to **2 simultaneous links** (regional hub-and-spoke).
  - **T5**: Up to **3 simultaneous links** (empire jump hub).
  - **Re-linking**: Links can be created, broken, or re-assigned anytime via the Station Window; dismantling/destroying/raiding a Jump Gate cleanly closes/tears down its links and invalidates `JumpPathCache`.
- **Jump Range (Sector Hops)**:
  - Scales by tier (e.g., T1 same sector, T2 +1 sector hop, T3 +2 hops, T4 +4 hops, **T5 galaxy-wide**; configurable in `CustomOutposts.cfg`), validated against the lower or higher linked gate's tier.
- **Traffic Permissions**:
  - **Allowed**: Player ship, wingmen, personal ships, `TradeBay` ships, `SupplyNetwork` convoys, patrol fleets, player conquest fleets, **and allied faction ships/fleets** (`EmpireFleets.IsAlly` / high standing).
  - **Blocked**: Neutral and hostile NPC faction traffic, and excluded from `ConquestScope` war-zone border checks (matching `EmbassyJumpgate`).
- **Vanilla-Safe Persistence**:
  - Outpost persists as `ConstructionYard` + `"customOutpostType": "jump_gate"` + `"jumpGateData"` link targets; managed `JumpGate` POIs are reconstructed on load and stripped/cleaned before vanilla save if needed so uninstalling the mod never leaves orphaned or broken gates.
- **Engine Hooks**: `JumpGate`, `EmbassyJumpgate`, `JumpgateLineVisual`, `SystemMapData.GetJumpGateList`, `GalaxyMapData.GetJumpPath`, `JumpPathCache`, `ConquestScope`, `EmpireFleets`.

#### Recycler Outpost (`recycler`) — [#16](../../issues/16)
- **Role**: Unified item, crafted-part, salvage, and ship-breaking recycling facility that turns unwanted gear, surplus Forge parts, salvage loot, and spare/captured ships back into **Refined Materials** and components feeding directly into your `SupplyNetwork` / Depots (keeps Workshop Credit exclusive to vanilla Salvage Workshops).
- **Tier Progression (T1–T5)**:
  - **T1–T2**: Breaks down unwanted equipment/turrets/modules, excess crafted parts, and salvage items into Refined Materials & components.
  - **T3+**: Unlocks the **Shipbreaker Bay** to dismantle spare/captured ships into hull alloys, parts, and Refined Materials—automatically stripping and returning fitted modules/equipment intact before scrapping the hull.
  - **T4–T5**: Adds a small tier-scaled chance to recover an **Aspect** chip when breaking down high-rarity gear.
  - **Throughput & Yield**: Timed jobs (like Refinery/Forge) with tier-scaled material recovery rate (e.g., `40%` → `80%` of recipe/hull value), faster processing speed, and more concurrent recycling slots per tier.
- **Workflow & Safety**:
  - **Manual Batch Queue**: Select gear, parts, or unassigned ships in the Station Window to queue for recycling.
  - **Opt-In Auto-Recycle Rules**: Configurable rules to automatically break down incoming low-rarity salvage gear (by rarity/level filter) or deconstruct surplus crafted parts above a user-defined stock floor.
  - **Safety Guards**: Never touches equipped, favorited, or locked items, and never touches active player/wingman/assigned fleet ships.
- **Engine Hooks**: `SupplyNetwork`, `CraftingRecipe`, `InventoryItemType`, `SpaceShipData`, `EquipAspect`, `StationOptionsWindow`.

#### Peaceful Expansion Stage 2: Subspace Frontier System Charting — [#17](../../issues/17) ✅ Implemented
- **Shipped** in **CustomOutposts** (`SubspaceFrontier/`), built to the agreed spec in the issue. Differences from the plan below: the sector uses the game's expedition quadrant and is not flagged `isPlayerSector` (the game expects exactly one player sector), links are `PlayerJumpGate` pairs rather than a vanilla wormhole (an `ExpeditionWormhole` is a one-shot door and cannot be pathed), the cost is `10M x 1.5^n`, systems have 4 outpost slots, and the sector is saved whole under `frontierData` instead of in the vanilla map. See the CustomOutposts README.
Late-game personal empire expansion powered by the **Anomaly Generator** (T5).

- **Galaxy Map Layout**:
  - Creates a dedicated **"Subspace Frontier"** Pocket Sector (`SectorMapData` with `isPlayerSector = true`) positioned cleanly off the outer edge of the Galaxy Map with zero overlap against vanilla sectors.
  - The first charted system anchors back to the sovereign **Anomaly Generator's** host system via a permanent Wormhole/Jump Gate link; subsequent charted systems branch outward inside the Subspace Frontier sector.
- **Unlock, Cost & Pacing**:
  - **Unlock**: **T5 Anomaly Generator** (sovereign player space only).
  - **Cost**: Escalating credit + material/refined-part investment per charted system (similar to `PlayerSectorPurchase`'s `1.5×` curve) + a charting duration timer.
  - **System Cap**: Configurable cap (default `12` Frontier systems) to keep the Galaxy Map tidy.
- **Selectable Biome / Specialty**:
  - When initiating a Frontier chart, the player chooses the new system's specialty:
    - **Rich Mining** (extra/richer asteroid & ore POIs)
    - **Rich Salvage** (extra wreckage/salvage POIs)
    - **High-Level Combat** (combat POIs & elevated threat/level)
    - **Quiet Industrial** (safe/low-threat system optimized for Forges, Refineries, Depots, and Hubs)
  - Each charted system is owned by `Faction.player` (`2` fresh outpost slots), scales from host system / Commander level, and integrates natively into `GalaxyMapData`, `SupplyNetwork`, and `JumpPathCache`.
- **Engine Hooks**: `GalaxyMapData.AddSector`, `SectorMapData.AddSystem`, `SectorMapData.isPlayerSector`, `SystemMapData`, `ConquestSystem` storyteller, `JumpGate`, `PlayerSectorPurchase`.

### Craft Job Splitting (Phase A in review — EchoEnhanced) ⏳ — Faster Craft Orders
- Follow-up to the craft orders of issue [#26](https://github.com/KoshiirRa/VG-Modpack/issues/26). Every job in a Forge's slots crafts at the same time (`Forge.ProgressJobs`), and a Forge has `2 + industrialBasicJobs + industrialEnhancedJobs` slots, so one large step can finish several times sooner when split.
- **Phase A — same-Forge splitting (in review)**: a large craft step (or the final craft) is started as several smaller jobs across the free slots of the selected Forge. The next step waits for all of them. There is no extra freight and no extra fee; the total ingredients only change by per-job canister rounding (at most one extra canister per material per extra job). The planner counts those canisters and doesn't split when they would be missing or cost fees or freight.
  - Guards: a minimum job length (`SplitMinJobMinutes`, default 10), free slots shared fairly with the plan's other steps that could run at the same time, a further job never taking the last free slot another step of the order still needs, and the plan preview shows the split and the new finish time before confirming. Orders that have already started keep their jobs. `SplitJobs = false` turns it off.
- **Phase B — other Forges (later)**: hand part of a step to another owned Forge only when shipping the inputs there, crafting and shipping the output back still finishes sooner, within a cap on extra Global Depots fees and a minimum time saved.
- **Engine Hooks**: `Forge.maxJobs`, `Forge.craftingSpeed`, `Forge.TryStartJob`, `CraftingRecipe.GetIngredientCanisters`, `CargoRoute.PreviewTripFee`.

## Future Work

### Mod Manager — Browse, Install, Update, and Uninstall

- Browse the [VG-Mod-Registry](https://github.com/KoshiirRa/VG-Mod-Registry) catalog in the main menu. Show publisher, release version, game compatibility, and dependencies.
- Download and verify selected packages, then apply queued installs, updates, and uninstalls before BepInEx discovers plugins on restart.
- Track files installed by the manager in a local ownership manifest. Preserve enable/disable state on update and leave manually installed files, configuration, and saves in place.
- Support reviewed community packages when the registry can validate releases from third-party publishers.

See the [package registry and local ownership design](registry/README.md).
