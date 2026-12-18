# CustomOutposts — Design Roadmap (5 New Outpost Types + Peaceful Expansion)

Agreed-upon design specification for the next five custom player outposts and two peaceful expansion systems in **CustomOutposts**, built on `CustomOutpostDefinition` (`Core/CustomOutpostDefinition.cs`) with vanilla-safe `ConstructionYard` save fallback, `BepInEx/config/CustomOutposts.cfg` tuning, and EchoMonitor read-only visibility.

Implementation order is flexible—each outpost is designed as an independent module (`Comms/`, `Barracks/`, `Anomaly/`, `JumpGate/`, `Recycler/`) that can be built one at a time.

---

## 1. Comms Beacon Outpost (`comms_beacon`)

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

---

## 2. Crew Barracks Outpost (`crew_barracks`)

- **Role**: Dedicated non-officer crew (`Behaviour.Crew.CrewType`) recruitment and reserve hub (independent of vanilla's disabled `PlayerStationType.Recruitment` / `StationCrewEnabled = false`).
- **Core Mechanics**:
  - **Passive Periodic Recruitment**: Recruits non-officer crew directly into the player's **Crew Reserve** (`CrewReserve`) based on user-configured role/crew-type allocation sliders/weights.
  - **Rotating Hireable Crew Market**: Station Window market tab listing available crew candidates for instant hire from anywhere, with role filtering and paid refresh.
  - **Tier Scaling (T1–T5)**: Scales recruitment cadence, market slots, rarity odds (up to Exotic/Legendary at high tiers), crew level, Crew Reserve capacity expansion (if capped), and hiring cost discount.
  - **Economy & Safety**: Pays normal credit recruitment cost (minus tier discount) per passively recruited crew member; pauses cleanly when player credits fall below a configurable credit reserve floor (matching Officer Academy behavior).
- **Engine Hooks**: `Behaviour.Crew.CrewType`, `PersonnelCenterCrewPanel` / `CrewReserve`, `Source.Personnel.CrewData`, `StationOptionsWindow`.

---

## 3. Rift / Anomaly Generator Outpost (`anomaly_generator`)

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

---

## 4. Jump Gate Outpost (`jump_gate`)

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

---

## 5. Recycler Outpost (`recycler`)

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

---

## 6. Peaceful Expansion — Stage 1: Allied System Outpost Leasing

Solves the outpost slot crunch immediately without demolishing existing Forges or fighting Conquest wars, while rewarding high faction standing for peaceful players.

- **Reputation Gate & Slot Limits** (configurable in `CustomOutposts.cfg`):
  - **Distinguished** standing with a faction: unlocks **1** leased outpost slot per system owned by that faction.
  - **Exalted** standing with a faction: unlocks **2** leased outpost slots per system (still respecting the vanilla 2-slot system cap including any existing `FactionStation`s).
- **Allowed Outpost Types**:
  - **Civilian & Support Outposts Only**: Mining, Salvage, Refinery, Forge, Trading, Construction Yard, Depot, Officer Academy, Comms Beacon, Crew Barracks, Jump Gate, and Recycler.
  - **Disallowed in Allied Space**: `Defense` (your ally defends the system) and `Anomaly Generator` (too risky to operate outside sovereign player space).
- **Supply Network & Economy**:
  - Full `SupplyNetwork` integration (patching the two `system.faction == Faction.player` checks in `SupplyNetwork.cs` so leased outposts export/pull materials via reachable Depots cleanly).
  - **Ongoing Credit Lease Upkeep**: Small periodic credit lease fee scaling by outpost tier; pauses cleanly if credits fall below the configured credit reserve floor.
- **Standing Loss / Hostile Takeover Protection**:
  - If faction standing drops below the required threshold—or if an enemy conquers the allied system—the leased outpost enters a safe **"Lease Suspended"** paused state (never auto-destroyed; cargo remains retrievable and dismantling remains allowed) and resumes automatically once standing/control is restored.
- **Vanilla-Safe Persistence**:
  - Standard `PlayerStation` serialization in NPC systems loads cleanly even if the mod is removed.
- **Engine Hooks**: `StationSiteRules.GetRefusal`, `SupplyNetwork` (L721, L917), `Faction.ReputationIsAtLeast`, `PlayerStation` status evaluation & tick.

---

## 7. Peaceful Expansion — Stage 2: Subspace Frontier System Charting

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
