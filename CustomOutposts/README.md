# CustomOutposts (Vanguard Galaxy BepInEx 5 Mod)

Extensible custom player outpost framework for **Vanguard Galaxy** (Unity 6 Mono, `netstandard2.1`), featuring the **Depot Outpost**, **Officer Academy Outpost**, **Crew Barracks**, **Recycler Outpost**, **Anomaly Generator Outpost**, **Jump Gate Outpost** and **Comms Beacon Outpost**.

## Features

### Extensible Outpost Framework (`Core/`)
- `CustomOutpostDefinition` + `CustomOutpostRegistry` map high, non-colliding `PlayerStationType` enum IDs (`100+`) to declarative outpost definitions (display name, build card description, accent color, icon fallback, signature part, tier storage/stats, tier upgrade rows, tooltips, status, and removal hooks).
- **Vanilla-Safe Save Persistence** (`CustomOutpostSavePatches`): serializes a valid vanilla fallback (`ConstructionYard`) in `stationType` alongside `"customOutpostType": "<id>"` for both `PlayerStation` and `PendingStationConstruction`. Uninstalling the mod never breaks save loading or loses stored materials. **Exception:** items waiting in a Recycler queue are held in the mod's own save data. Return them first (see the Recycler section).

### Depot Outpost (`Depot/`)
- **Additional Active Supply Depot**: Integrates directly into `SupplyNetwork` alongside conquered `ConquestStation` depots. Outposts export to and pull materials from the nearest reachable depot with automatic spillover.
- **Tier Progression (T1–T5, configurable in `BepInEx/config/CustomOutposts.cfg`)**:
  - **Storage**: `500,000` / `1,000,000` / `1,500,000` / `2,000,000` / `3,000,000` m³
  - **Sector Reach**: Home sector (T1–T3), `+1 neighbor sector hop` (T4), `+2 neighbor sector hops` (T5)
- **Transitive Cross-Sector Bridging**: At T4/T5, Depot Outposts directly serve outposts in neighboring sectors and transitively bridge overlapping sector depot clusters into a shared regional/galaxy logistics network.
- **Placement & Operations**: Standard outpost build/upgrade costs & durations (Signature Part: `Bulkhead`), counts toward the 2-outpost-per-system cap, max 1 Depot Outpost per system (configurable). Stays active at current tier while upgrading, pauses if raided or toggled off, and redirects incoming convoys if dismantled or destroyed.
- **UI & Ecosystem**: Native `PlayerStationBuildPopup` card, upgrade preview rows, Station Window live status & toggle, **Empire Depots** tab cards, Galaxy Map Supply Depots ring highlight, and **EchoMonitor** Empire & Refining visibility.

### Officer Academy Outpost (`Academy/`)
- **Placement & Cap Expansion (T1–T5, configurable in `BepInEx/config/CustomOutposts.cfg`)**:
  - Max 1 per sector, configurable empire cap (default 3), linear per-tier bonuses: `+25 / +50 / +75 / +100 / +150` Officer Roster cap (above vanilla 200) and `+1 / +2 / +3 / +4 / +6` Ship Captain cap (above vanilla `PersonalShips + 5`). Pauses if raided; soft-cap grandfathered if lost or dismantled.
- **Passive Bench Training**:
  - Manual tier-scaled slots (`2 / 4 / 6 / 8 / 12`) for unassigned officers and reserve Ship Captains earning autopilot-penalty-free XP/min up to `CommanderLevel - TrainingLevelOffset`, with small credit tuition upkeep (pauses cleanly below credit reserve).
- **Officer Headhunting**:
  - Periodically scouts `2 / 3 / 4 / 5 / 6` hireable officer candidates with tier-improved rarity odds, Profession Focus unlocked at T2+, and a paid **Scout Now** refresh with cooldown.
- **Retraining & Ship Captain Services**:
  - Highest active Academy grants an empire-wide Ship Captain promotion cost discount (`10% / 20% / 30% / 40% / 50%` off vanilla `2.25×`).
  - Timed **Officer Skill Retraining** (T2+, `RerollSkills`) and non-deterministic **Ship Captain Tree Retraining** (T3+, choosing both `ShipCaptainTreeType` and `Regular`/`Drones` variant) for unassigned personnel.
  - **Reserve Ship Captain Implant Upgrades** (T4 up to Exotic, T5 up to Legendary) consuming vanilla Officer Upgrade Implants while preserving existing `captainNodes` and appending newly unlocked higher-rarity slots.
- **UI & Ecosystem**: Native 4-subtab `OfficerAcademyOperationsSection` inside `StationOptionsWindow` (**Overview**, **Training**, **Headhunting**, **Retraining & Implants**) with paged officer pickers, vanilla-safe `"academyData"` JSON persistence, and read-only **EchoMonitor** Empire & Refining visibility.

### Recycler Outpost (`Recycler/`)
- **What it does**: Breaks down Armory gear (turrets, modules, boosters, defensive turrets) and the crafted parts and salvage in its own storage into **Refined Material** canisters. The canisters land in the outpost's storage and export to the nearest depot like Refinery output. Parts and salvage waiting to be recycled are not exported by default. It never grants Workshop Credit, which stays with vanilla Salvage Workshops.
- **Tiers (T1–T5, configurable under `[Recycler.*]` in `BepInEx/config/CustomOutposts.cfg`)**:
  - **Yield**: `40% / 50% / 60% / 70% / 80%` of recipe value (Forge recipe for crafted gear and parts, refining contents for salvage, base value when neither exists) or of hull value (`shipCost`) for ships. Leftover fractions carry over to the next job.
  - **Throughput**: `1 / 2 / 3 / 4 / 5` jobs at once at `x1.0 / x1.25 / x1.5 / x1.75 / x2.0` speed. Up to 30 queued jobs.
  - **Shipbreaker Bay (T3+)**: Breaks spare hangar ships and captured ships. Fitted modules, turrets and boosters go back to the Armory intact and hired crew go back to the Crew Reserve.
  - **Aspect recovery (T4–T5)**: `5% / 10%` chance per broken-down Exotic or Legendary item with an installed Aspect to recover one of them.
- **Manual batch queue**: Station Window **Recycler Operations** section with **Queue**, **Armory Gear**, **Parts & Salvage**, **Shipbreaker** and **Auto Rules** tabs. Queued items are held by the job and go back to where they came from if you cancel it, press **Return All Held Items**, or the outpost is lost. If an item cannot be handed back when the outpost is lost, it is kept in the save (`customOutpostsRecyclerRecovery`) and retried on every load instead of being deleted.
- **Before removing the mod**: back up your saves, then empty every Recycler queue with **Return All Held Items** or by setting `PrepareForUninstall = true` under `[Recycler.Safety]` and loading the save (every Recycler hands its items back and takes no new jobs). Save, then disable the mod. Held items exist only in this mod's save data, so the game cannot return them without the mod.
- **Opt-in auto-recycle rules** (all off by default, set per outpost): Armory gear up to a chosen rarity and level with no Aspect installed; all salvage in storage; crafted parts above a stock floor (station construction parts are always kept, and the parts and salvage rules pause while the outpost upgrades).
- **Safety**: Never touches equipped, favourite or locked items (vanilla has no player item lock, so "locked" means mission, critical or unsellable items). Never touches your flagship, Personal Fleet ships, ships with a carrier, patrol, work bay or Empire Fleet assignment, ships with officers, a Ship Captain, assigned fighters or cargo, ships tied to a mission or in a Dry Dock repair, or ships being boarded. Ships stay in the hangar until their job finishes and are checked again then.
- **Placement**: Max 1 per system, 1 per sector and 3 empire-wide (configurable). Signature part: `Tungsten Carbide`. Pauses while raided.
- **EchoMonitor**: Read-only Empire & Refining rows via `RecyclerTelemetryBridge`: a summary (yield, busy slots, waiting jobs, canisters produced, ships broken, active auto rules, output-full or raided) plus a progress bar with ETA for each running job.

### Anomaly Generator Outpost (`AnomalyGenerator/`)
- **On-Demand Rift Sites**: Opens an artificial **Rift Site** in the host system from the Station Window. The Rift is a normal game Rift created by `RiftSpawner.Place`, so entry, waves, mining fields, wrecks, the cache and renewal all run on vanilla code.
  - **T1**: random type (combat, mining or salvage), with the game's own size roll.
  - **T2+**: choose the type; the game's roll is raised to a tier minimum (`2 ships / Size 3` at T2 up to `4 ships / Size 6` at T5), never past what the Rift's level allows or the game's limit of 4 ships / Size 6.
  - **Collapse / cooldown**: `30 / 45 / 60 / 75 / 90` min open, then `60 / 45 / 30 / 20 / 15` min before the next. Never collapses while your fleet is inside or at it; an uncollected cache holds it open up to 60 more minutes. **Close Rift Site** ends it early.
  - Generated Rifts skip the hourly vanilla shift (their size is kept) and are ignored by the natural Rift spawner's sector counts.
- **Expedition Wormholes (T4–T5)**: One Expedition Wormhole at a time via `ExpeditionSpawner.Place` (needs Expeditions unlocked), open `120 / 180` min if unused; cooldown `360 / 240` min.
- **Level**: Host system level; Rift Sites need level 40+ (the outpost cannot be built below it). Optional boost `+2 / +4 / +6` at T3 / T4 / T5 for `x1.25` cost, capped at your commander level by default.
- **Cost**: Credits plus station parts (split by value like vanilla outpost costs), drawn from the outpost's storage first and then connected Depots (if the outpost uses the Supply Network). All-or-nothing: if anything is short, nothing is taken.
  - Rift Site: `250k / 300k / 350k / 400k / 450k` cr + `200k–400k` cr worth of Conduit Cell, Signal Array and Circuit Board.
  - Expedition Wormhole: `2M / 1.75M` cr + `1.5M / 1.25M` cr worth of Signal Array, Computing Unit and Durable Alloy.
- **Caps & placement**: 1 Rift Site (+1 Wormhole at T4–T5) per outpost, counted from the tagged Rifts / Wormholes in the save so the cap survives save and load. Max 1 per system, 1 per sector, 3 empire-wide. Excluded from allied-space leasing through `OutpostLeasingApi.RegisterDisallowedType`.
- **EchoMonitor**: Read-only Empire & Refining rows via `AnomalyGeneratorTelemetryBridge`: a summary (system level, level boost, Rift / Wormhole status, totals opened, raided) plus a bar for an open Rift Site or Wormhole (level, restriction, time until it collapses, fleet inside or cache waiting) or for a recharging slot (time until ready).
- Every number above is configurable under the `AnomalyGenerator.*` sections of `BepInEx/config/CustomOutposts.cfg`.

### Jump Gate Outpost (`JumpGates/`)
- **What it does**: Links two of your Jump Gate Outposts with a pair of jump gates, one in each system, modelled on the factions' embassy gates. The gates are ordinary game jump gates to travel, the gate scene, galaxy map lines and route finding, so you, ECHO, convoys and fleets path through them like any other gate.
- **Tiers (T1–T5, configurable under `[JumpGate.*]` in `BepInEx/config/CustomOutposts.cfg`)**:
  - **Links**: `1 / 1 / 1 / 2 / 3`. A gate holds one link at T1–T3 (1-to-1), two at T4 (regional hub) and three at T5 (empire hub).
  - **Range**: same sector / `+1` / `+2` / `+4` sector hops / galaxy-wide. Hops follow the game's own gates between sectors (player gates never shorten the count). A link's range uses the **lower** tier of its two gates by default (`RangeTierRule = Higher` to use the higher one).
  - **Link cost**: `100k / 150k / 200k / 300k / 400k` cr, by the tier of the gate you link from. Breaking a link is free.
- **Links**: Made, broken or re-assigned at any time from the Station Window **Jump Gate Operations** section, which lists this gate's links and every other Jump Gate Outpost you own with its distance and, if it cannot be linked, why. A link cannot be broken while you are at one of its gates. Dismantling or losing an outpost closes all its links at both ends, cancels a route of yours that ran through them, and forces routes through them to be re-planned.
- **Traffic**:
  - **Allowed**: your ship, wingmen, personal ships, trade and supply convoys and Empire fleets (all of which use the game's player routing), plus NPC ships and fleets of factions allied with you: not at war with you and at least **Friendly** standing (`AlliedMinReputation`; `AllowAlliedTraffic = false` shuts them out).
  - **Blocked**: neutral and hostile NPC traffic. The game's NPC route finding does not say whose route it is, so the faction planners, fleet movement, warship deliveries, NPC cargo routes and the intertrade market are wrapped to tell the gate which faction is asking; with no faction known the gate stays shut to NPCs.
  - Like embassy gates, player gates do not count as war-zone borders (`ConquestScope.IsWarZoneEdge`), are left out of the sector link layout (`ConquestLinkClassifier`), and do not extend Depot Outpost sector reach.
- **Raids**: a gate locks while either of its outposts is being raided and reopens when the raid ends. It stays open while upgrading.
- **Vanilla-safe persistence**: The outpost saves as `ConstructionYard` + `"customOutpostType": "jump_gate"` + `"jumpGateData"` (partner outposts, gate guids and positions). The gates themselves are never written to the save (`persistent` is false), and if you save while at a gate or with one on your route, the save names the outpost (or another station in that system) instead. On load the gates are rebuilt before your location is restored, with the same guids. Removing the mod therefore leaves no gates, broken or otherwise, and the outposts load as Construction Yards.
- **Placement**: Max 1 per system, 3 per sector and 10 empire-wide (configurable). Signature part: `Conduit Cell`.
- **EchoMonitor**: Read-only Empire & Refining rows via `JumpGateTelemetryBridge`: a summary (links used of the tier's maximum, how many are open, link range, links made and credits spent, raided) plus one row per link with the partner outpost's system, sector and tier, the sector hops between them and whether the link is open, locked by a raid, being rebuilt or waiting to close because its partner is gone.

### Comms Beacon Outpost (`CommsBeacon/`)
- **What it does**: A subspace broadcast array. Each beacon broadcasts one or two **channels** across a range of sectors; every effect applies only to your systems, outposts and fleets inside that range.
- **Tiers (T1–T5, configurable under `[CommsBeacon.*]` in `BepInEx/config/CustomOutposts.cfg`)**:
  - **Channels**: `1 / 1 / 1 / 2 / 2` at once. Chosen in the Station Window **Comms Beacon Operations** section, free and instant; with one slot, turning on another channel switches to it. A new beacon starts on **Early Warning** (`DefaultChannel`).
  - **Range**: home sector at T1–T3, `+1` sector hop at T4, `+2` at T5. Hops follow the game's own gates between sectors, the same graph as Depot Outpost reach (Subspace Frontier links count, Jump Gate Outpost links do not).
  - **No stacking**: in each sector the highest-tier active beacon on a channel sets that channel's strength (ties go to one beacon, never both). Two beacons in one sector can still run different channels.
- **Channels** (default values T1 → T5):
  - **Early Warning**: station firepower `+15 / 25 / 35 / 45 / 60%` for your systems under siege (`ConquestCombat.GetStationFirepower`, which also feeds the defence strength the AI plans attacks with) and your outposts under raid; hull drains slower in sieges and raids fought while you are elsewhere, holding out `+20 / 30 / 45 / 60 / 75%` longer (the hull lost each round is divided by `1 + %`). When a hostile Conquest fleet is sent to attack one of your systems in range, or to raid one of your outposts there, an **Empire Log** alert (Combat, *Under Siege* / *Under Raid*) and a notification name the fleet, its faction, the target and the arrival time. The same fleet and target are reported once per 10 minutes (`AlertCooldownMinutes`).
  - **Trade**: every Trade Bay sale by one of your Trading outposts in range pays `+5 / 7 / 9 / 12 / 15%` extra credits, booked as Trade Bay income and added to the run's earnings.
  - **Propaganda**: hostile fleets besieging or raiding you in range fight at `-5 / 8 / 11 / 14 / 18%` strength (off-screen rounds; capped at 90%). Once an hour of game time, every faction not at war with you that owns a system in range gains `+20 / 30 / 40 / 60 / 80` reputation with you, from its strongest beacon only, up to **Respected** (`ReputationCap`).
  - **Fleet Telemetry**: your Empire fleets stationed (not travelling) in a system in range get `+5 / 8 / 11 / 14 / 18%` of their points as battle strength, in the Conquest battle simulation and strength estimates.
- **What it does not do**: battles you watch in person run on the game's real ships and turrets, so the battle effects apply to fights simulated while you are elsewhere (and to the AI's strength estimates). Trade range, raid frequency and live ship stats are unchanged.
- **Raids and leases**: a beacon is silent while raided and, if it is leased in allied space (allowed), while its lease is suspended. It keeps broadcasting while upgrading.
- **Vanilla-safe persistence**: The outpost saves as `ConstructionYard` + `"customOutpostType": "comms_beacon"` + `"commsBeaconData"` (channels by name, the reputation clock and lifetime totals). Alerts already in the Empire Log keep their text key; with the mod removed they show the raw key.
- **Placement**: Max 1 per system, 2 per sector, unlimited empire-wide (configurable). Signature part: `Signal Array`.
- **EchoMonitor**: Read-only Empire & Refining rows via `CommsBeaconTelemetryBridge`: a summary (channels used of the tier's maximum, range, alerts posted, trade bonus paid, reputation gained, silent) plus one row per broadcasting channel with what it does at this tier and, if a stronger beacon covers part of its range, in how many sectors it counts.

## Building (via `dev-vm`)

```bash
dotnet build mods/CustomOutposts/CustomOutposts.csproj -c Release -p:GameManagedDir=/home/marty/projects/vanguard-galaxy/Managed
```

Output DLL: `bin/Release/netstandard2.1/CustomOutposts.dll` (does not bundle game DLLs).

### Subspace Frontier (`SubspaceFrontier/`)
- **What it is**: A late-game personal pocket sector charted from a **Tier 5 Anomaly Generator**. Open the generator's Station Window, find **Subspace Frontier**, pick a specialty and chart a system. One Frontier per empire, up to `12` systems (`MaxSystems`; lowering it only blocks new charts).
- **Specialties** (the content comes from the game's own builders, seeded so a system always rolls the same): **Rich Mining** (4–5 larger, richer ore fields), **Rich Salvage** (4–5 ancient wreck sites), **High-Level Combat** (4–5 combat sites with marauder guards) and **Quiet Industrial** (a few ore fields and no hostile sites at all). Systems start empty and owned by you; there are no NPC stations, so you build everything.
- **Level, chosen per system at chart time**: a **base** (the generator's system level, or your commander level including Vanguard levels) plus an **offset** from `-20` to `+20` (`MaxLevelOffset`). Each specialty has its own default in `[SubspaceFrontier.Level]` (`+10` host level for Combat, host level for the rest). The choice is saved with the system and does not change the price. There is no level cap by default (`MaxSystemLevel = 1000`), since the game has systems above level 100.
- **Cost and time** (one chart at a time, in game time, **no cancel**):
  - Credits: `10M x 1.5^n` for the next system when `n` are already charted (`10M`, `15M`, `22.5M` ... `865M` for the 12th, `2.57B` for all twelve).
  - Parts: worth `2.5M x 1.5^n` credits, split `0.3 / 0.3 / 0.2 / 0.2` across Signal Array, Computing Unit, Durable Alloy and Conduit Cell and divided by each part's base value. Taken from the generator's storage first, then connected Depots, all-or-nothing.
  - Time: `6 h` for the first system, `+2 h` for every system already charted (`28 h` for the 12th, `204 h` in all). A raid on the generator, or losing the host system, pauses the chart.
- **Links ("Subspace Wormholes")**: System 1 links to the generator's host system, and every later system links to system 1 (a hub, so every system is at most two jumps from the host). Each is a pair of `PlayerJumpGate` gates marked `IsFrontierLink`: permanent, they use no Jump Gate Outpost link slots, your ships, convoys and Empire fleets route through them like any gate, and they **extend Depot reach** into the Frontier sector. They lock while the host system is raided or lost and reopen when it is back.
- **Never raided (v1)**: Frontier gates carry **no NPC traffic at all**, so no raid or conquest fleet can path in, and the systems have no conquest storyteller. Letting raids through player Jump Gate Outposts is a separate follow-up.
- **Outposts**: `4` per Frontier system (`OutpostSlotsPerSystem`; the game allows 2 everywhere else). Frontier systems are not charged **empire upkeep** unless `CountsTowardEmpireUpkeep = true`.
- **Home station**: outposts in Frontier systems can be set as your home station from the airlock (the game never allows it for outposts, and a Frontier system has no other station). Turn it off with `OutpostsCanBeHome = false`; outposts elsewhere are unchanged.
- **If the generator is dismantled**: the Frontier stays and keeps its links; only new charting is blocked until a Tier 5 generator stands in the host system again (it takes over the anchor).
- **Vanilla-safe persistence**: the Frontier sector is never written into the vanilla `map`. On save it is lifted out and stored whole under `frontierData` at the top of the save (the game's own sector JSON, so outposts, mined-out fields, cleared sites and docked ships survive), together with the systems, links and the chart in progress. On load it is put back, and its links rebuilt, before your location, routes and waypoints are resolved. If you save inside the Frontier, the vanilla save puts you at the host system and `frontierData` remembers where you were. A save made with the mod removed has no Frontier. **Before uninstalling**, cancel trade and supply routes that end in the Frontier (they are saved by the game, outside `frontierData`).
- **Galaxy map**: the sector sits in the game's expedition quadrant (a quadrant of its own would break the backdrop, which holds seven quadrants plus that one), so the quadrant is labelled "Expeditions & Subspace Frontier".
- **EchoMonitor**: Read-only Empire & Refining rows via `SubspaceFrontierTelemetryBridge` (reported by the anchoring generator): systems charted, specialties, link state, and a bar with ETA for the chart in progress.
- Every number is configurable under the `SubspaceFrontier.*` sections of `BepInEx/config/CustomOutposts.cfg`.
