# VG-Modpack

**VG-Modpack** *(formerly VG-EchoMonitor)* is a suite of **Vanguard Galaxy** BepInEx 5 (Unity 6 Mono) mods and companion tools — including the **EchoMonitor** live telemetry dashboard & stuck-ECHO recovery mod, **EchoEnhanced** automation companion, **CustomOutposts** player outpost expansion (Depot Outpost, Officer Academy, Crew Barracks, Recycler, Anomaly Generator, Jump Gate & Comms Beacon, plus the Subspace Frontier pocket sector), **OutpostLeasing** allied-space leasing mod, **CustomEquipment** weapon/equipment expansion (Large Microcell Swarm Launcher), **Mod Manager** in the main menu, **FleetSkills** Empire Doctrine fleet progression, the **Wing Commander** Personal Fleet skill tree, and the **EchoMonitorBot** standalone C# Discord bot.

Monitor your overnight ECHO autopilot sessions from desktop or mobile, get alerted if ECHO gets stuck or an Empire station is raided/under siege, and trigger safe recovery actions remotely.

## Features

### `EchoMonitor/` — BepInEx 5 Mod (`netstandard2.1`)
- **Embedded Web Dashboard (`http://127.0.0.1:8778`)**:
  - Single-file Vanguard Galaxy HUD-styled web UI (zero CDN dependencies, responsive desktop/mobile, SSE live updates with 2s polling fallback).
  - **ECHO Status Banner**: live ECHO active/manual state, translated system/POI/mission, Shield (blue) / Armor (orange) / Hull (red) bars, and quick recovery controls.
  - **Session Progress KPIs**: Credits (+ Cr/hr), Workshop Credits (+ session deltas), Vanguard Marks + Commendation Dog Tags VM value, Commander & Empire levels (`+X Lv`, `% to next`, cumulative `+XP` / `XP/hr`), and Guild Ranks (Patrol / Bounty / Industry).
  - **Ship & Fleet**: Active fleet ships (flagship + wingmen) with stance/activity, Shield/Armor/Hull bars, per-ship Drone Bay & Hangar Bay status, Ship Captains & Acting Captains (with skill trees), Crew complement, and Assigned Officers (`+X` session level deltas).
  - **Empire & Refining**: Real-time outpost storage & job status (Production, Forge, Refinery, Construction, Upgrade, Officer Academy trainees, Depot Outposts, Recycler jobs, Anomaly Generator rifts, Jump Gate links, Comms Beacon channels & Subspace Frontier charting), **Sector / System / Outpost Type / text filtering**, **per-outpost & bulk collapsible refining queues**, depot raw/refined stock tracking, per-station inventory browser, and one-click storage relief.
  - **Loot & Modules**: Session module drops with exact in-game rarity colors (`Standard` / `Enhanced` / `HighGrade` / `Exotic` / `Legendary`), rolled substats, formatted aspects, locked crates, and captured ships.
  - **Blueprints, Faction Rep, Mission Log & Session Timeline**: Ship blueprint completion progress bars, module blueprints, faction standing deltas, running mission log (`Accepted`/`Completed`/`Abandoned`/`Failed`) with **inline completion reward pills** (Credits, XP, localized Faction Rep, rarity-colored Items, Workshop Credits, Skillpoints, Officers, Ships), dedicated **Discord Bot** settings tab, and historical snapshot charts.
  - **Per-Save Persistent Sessions**: Auto-resumes across game restarts (`BepInEx/config/EchoMonitor/<saveId>/`).
- **Stuck ECHO & Empire Raid Detection + Remote Recovery**:
  - Detects **Destroyed / Hostile Station** dock loops, **Emergency Warp Loops** (repeated emergency warps on the same mission/POI), and active **Empire Station Raids / Sieges**.
  - Main-thread-safe recovery actions: **Warp to Safe Station** (adjacent system), **Abandon Active Mission** (protects story quests), **Warp to Defend** (Empire raids), **Reset ECHO**, and **Pause/Resume ECHO**.
- **Reverse-Proxy Ready**:
  - Strictly relative `./api/...` paths, SSE `Cache-Control: no-cache` & `X-Accel-Buffering: no`, and a `RequireAuth` toggle for hosting behind **Pangolin**, **Tailscale**, or Nginx/Caddy.
  - The dashboard listens on `127.0.0.1` only unless you set `AllowRemote = true`. Any non-loopback listener always requires the `[Security] AuthToken`. EchoMonitor serves plain HTTP: to reach it from another network, keep it on loopback and put a TLS reverse proxy in front of it (see [Remote access](#remote-access-lan-or-reverse-proxy)).
  - `[Security] AllowedOrigins` lists the public URL(s) you open the dashboard from (e.g. `https://echo.example.com`) so its buttons and settings work through the proxy.

### `EchoEnhanced/` — BepInEx 5 Automation Companion (`netstandard2.1`)
- **Fleet Drone Loadouts & Auto-Swapping**: Save and apply fleet-wide drone presets via in-game overlay (`Alt+D`), quick-apply hotkeys (`Alt+1`/`2`/`3`), and automatic mission-type drone swapping.
- **Auto-Favorite, Auto-Sell & Auto-Buy**: Hot-reloading JSON rules with rarity, item level, equipment size (`Small`/`Medium`/`Large`), aspect count (`minAspects`/`maxAspects`), conditional type sub-pills (`Module`, `Turret`, `Booster`, `Mining`, `Usable`), main-stat-excluded Workshop reroll-aware substat matching, and optional **Fav Only Matching** strict sync; safe Auto-Sell protecting favorites/mission items; Auto-Buy for unknown blueprints, Officer Upgrade Items, and qualifying gear with credit-reserve & rep guards.
- **Natural Language Rule Generation (BYO LLM)**: Describe Auto-Favorite, Auto-Sell, or Auto-Buy rules in plain English from the Web UI or Discord `/rule` (presets for Ollama, OpenAI, Gemini, Groq) with interactive Draft Preview and Confirm/Discard.
- **Freeform Shopping Tours (BYO LLM)**: Describe a shopping list in plain English from the Web UI or Discord `/shop`. ECHO shows a route preview with a credit cap and travels or buys nothing until you confirm. See [`EchoEnhanced/README.md`](EchoEnhanced/README.md#freeform-shopping-tours-milestone-5).
- **Craft Planner & Orders**: Plan a Forge recipe backwards from the Forge window (**Plan craft** button or `Alt+P`), the Web UI or Discord `/craftplan`: stock, intermediate crafts and refines, a dry-run Global Depots quote, shortages and finish time. Planning changes nothing. A plan with no shortages can be started as a **craft order** that ships the inputs, runs the intermediate crafts and refines and crafts the final item, saved with your game and pausing for you when something needs a decision. Further orders wait in a **queue** and run one after another (`/craftorder` in Discord). See [`EchoEnhanced/README.md`](EchoEnhanced/README.md#craft-planner).
- **Automated Exploration**: Dedicated Exploration Run mode + optional Passive Fallback that plots routes through unvisited systems, docks safely to top off warp fuel, and unlocks locked JumpGates automatically using stored Data inventory passes.
- **Auto-Extract Aspects**: Periodically visits the nearest Salvage Workshop to extract target aspects from non-favorited Armory gear (lowest item level first).
- **Cross-System Autopilot & Artificial Global Depots**: Breadth-first cross-system POI fallback for Mining, Salvage, and Combat; automated galaxy-wide resource consolidation via self-cleaning one-off `CargoRoute`s with in-flight cargo accounting and EchoMonitor Web UI controls.

### `CustomOutposts/` — Custom Player Outpost Expansion (`netstandard2.1`)
- **Extensible Vanilla-Safe Framework**: Registers custom player outposts with non-colliding `PlayerStationType` IDs and `ConstructionYard` JSON save fallback so uninstalling never breaks existing saves. Items waiting in a Recycler queue are the exception: they live only in the mod's save data, so empty every queue before you remove the mod (see [Disabling or removing a mod](#disabling-or-removing-a-mod)).
- **Depot Outpost (`depot`, T1–T5)**: Acts as an active `SupplyNetwork` Depot (`500k–3M m³` storage) with nearest-first routing, spillover, T4/T5 neighbor-sector reach (`+1`/`+2` hops), and transitive supply-network bridging across overlapping relays.
- **Officer Academy Outpost (`academy`, T1–T5)**: Expands Officer Roster (`+25..+150`) & Ship Captain (`+1..+6`) caps, adds passive bench training slots (`2..12`) with credit-reserve tuition guard, periodic Officer Headhunting (T2+ Profession Focus + Scout Now), empire-wide Ship Captain promotion discounts (`10%..50%`), timed Officer & Ship Captain tree retraining (`Regular`/`Drones`), T4/T5 reserve Captain Implant upgrades, native 4-subtab Station Window UI, and read-only **EchoMonitor** Empire & Refining visibility.

- **Crew Barracks (`crew_barracks`, T1–T5)**: Non-officer crew recruitment & reserve hub expanding Crew Reserve (`+25..+250`), granting a `10%–50%` hire discount, passive target-stock recruitment, remote bulk hiring hall, docked-only `CrewTargets`-aware fleet auto-replenish before ECHO buys crew, and a native 2-subtab Station Management UI.
- **Recycler Outpost (`recycler`, T1–T5)**: Breaks down Armory gear, crafted parts, salvage and (T3+ **Shipbreaker Bay**) spare ships into **Refined Material** canisters at `40%–80%` yield, running `1–5` jobs at once from a batch queue in the Station Window. Opt-in auto-recycle rules are off by default, T4–T5 can recover installed Aspects, and it never touches equipped, favourite, mission or locked items or assigned ships. No Workshop Credit; read-only **EchoMonitor** Empire & Refining visibility.
- **Anomaly Generator (`anomaly_generator`, T1–T5)**: Opens artificial **Rift Sites** in its host system on demand through the game's own Rift code (random type at T1, chosen type from T2, larger Rifts, longer collapse and shorter cooldown per tier) and, at T4–T5, an **Expedition Wormhole**. Paid in credits plus station parts from the outpost's storage or connected Depots, capped at 1 Rift (+1 Wormhole) per outpost, at system level with an optional level boost from T3; excluded from allied-space leasing; read-only **EchoMonitor** Empire & Refining visibility.
- **Jump Gate Outpost (`jump_gate`, T1–T5)**: Player-built subspace links between your own outposts, modelled on faction embassy gates and run on the game's own jump gate travel and route finding. One link at T1–T3, two at T4 and three at T5; range grows from the same sector (T1) through `+1`/`+2`/`+4` sector hops to galaxy-wide (T5). Your ships, wingmen, personal ships, trade and supply convoys, Empire fleets and allied ships may jump; neutral and hostile NPC traffic may not. Gates are rebuilt from `jumpGateData` on load and never written to the vanilla save, so removing the mod leaves no broken gates; read-only **EchoMonitor** Empire & Refining visibility.
- **Comms Beacon Outpost (`comms_beacon`, T1–T5)**: A subspace broadcast array running one channel at T1–T3 and two at T4–T5 across its home sector (`+1`/`+2` neighbouring sectors at T4/T5): **Early Warning** (`+15..+60%` station firepower and `+20..+75%` longer hull hold in off-screen sieges and raids, plus an Empire Log alert when a hostile Conquest fleet sets out for a system of yours in range), **Trade** (`+5..+15%` Trade Bay sale income), **Propaganda** (attackers `-5..-18%` strength, slow reputation with non-hostile local factions) or **Fleet Telemetry** (`+5..+18%` Empire fleet battle strength). Beacons do not stack: the highest tier wins per channel. Channels change for free from the Station Window; read-only **EchoMonitor** Empire & Refining visibility.
- **Subspace Frontier**: A Tier 5 Anomaly Generator charts a personal pocket sector of up to 12 player-owned systems (Rich Mining, Rich Salvage, High-Level Combat or Quiet Industrial, with a level you choose per system), linked to the generator's system and to each other by permanent "Subspace Wormholes". Credits `10M x 1.5^n` plus parts, `6 h + 2 h` per system to chart, 4 outpost slots per system, never raided. Depots in reach pay for builds there, including the first outpost in a system, which has no station for a convoy to deliver to. The sector is stored in `frontierData` and kept out of the vanilla save, so removing the mod leaves no Frontier; read-only **EchoMonitor** Empire & Refining visibility.

### `OutpostLeasing/` — Allied-Space Outpost Leasing (`netstandard2.1`)
- Lease up to **1** outpost slot at **Distinguished** or **2** at **Exalted** reputation in allied faction systems without conquering them — either via **Turnkey NPC Station Lease** (`2.5×` hourly upkeep, starts clean with **End Lease** returning it to the host faction) or **NPC Slot Buyout** (`2.5M–100M cr`).
- Host factions automatically dispatch a `DefensePatrol` to defend leased stations during raids (Defense Stations are disallowed in allied space).
- Includes native `OutpostLeasingPopup` from station Airlocks, **Leased Outposts** section in the Empire window, `EchoMonitor` Empire tab badges, and `OutpostLeasingApi` for custom outpost mods.

### `FleetSkills/` — Empire Doctrine Fleet Progression (`netstandard2.1`)
- Adds an **Empire Doctrine** tab to the Empire window. Empire Level 1–20 grants **2 Doctrine Points per level** (40 total) to spend across three branches: **Bastion** (siege defense and station hulls), **Armada** (fleet slots, budget, shipyards and reinforcement delivery) and **Admiralty** (offense, logistics and Ship Captains). A tier unlocks after you spend 0 / 5 / 10 / 15 points in its branch.
- Respec costs credits that scale with player level, plus 50 Vanguard Marks per point. It is free while 10 or fewer points are spent, and it works only while docked at a station in your empire or at an outpost you control.
- Ranks are saved inline under `fleetSkillsDoctrine` in the save. The vanilla game ignores that key, so uninstalling the mod leaves the save loadable. See [FleetSkills/README.md](FleetSkills/README.md).

### `CustomEquipment/` — Custom Equipment Framework & Large Microcell Swarm Launcher (`netstandard2.1`)
- Reusable `CustomEquipmentDefinition` / `CustomEquipmentRegistry` framework for cloning and scaling vanilla turrets, modules, and boosters with General Shop, loot, Forge Blueprint, and vanilla-safe save fallback support.
- Ships the Size 3 **Large Microcell Swarm Launcher** (`LargeMicrocellMissileTurretBuilder` + `RecipeLargeMicrocellSwarm`), falling back cleanly to zero-ammo `LargeCombatLaser` / `RecipeLargeLaser` if uninstalled.

### `WingCommander/` — Wing Commander Skill Tree (`netstandard2.1`)
- Milestone 20 Phase 2 (FleetSkills): a native **Wing Commander** Commander skill tree for Personal Fleet play. It unlocks at Level 10, spends normal Commander skill points and earns its own Mastery XP from wingmen and carrier-deployed fighters.
- 11 nodes (46 ranks) for fleet budget and ship cap, wingman and fighter combat, defense, warp and logistics, flagship aura, Ship Captain XP, boarding reinforcements, and the **Commander's Oversight** keystone.
- A separate plugin from the Phase 1 FleetSkills plugin, with its own `WingCommander.cfg`. It is save-safe: the tree is stored under `fleetSkillsWingCommander`, so the save loads in vanilla if the plugin is removed. See [`WingCommander/README.md`](WingCommander/README.md).

### `MainMenuMods/` — Mod Manager (`netstandard2.1`)

- **Installed** lists BepInEx plugin DLLs in the plugins directory, including DLLs disabled by the manager. Select a DLL to queue an enable or disable for the next launch. Cancel queued changes from the same row.
- **This Launch** lists plugins BepInEx loaded and startup skips or failures it reported, with a coverage notice when startup diagnostics are incomplete.
- Select **Mods** in the compact layout, then use the mouse or the game's keyboard/controller navigation. Select **Close** or use UI Cancel to return to the menu.
- Place `MainMenuMods.dll` in `BepInEx/plugins/` and `MainMenuMods.Preloader.dll` in `BepInEx/patchers/` to enable changes. The menu and launch report work with the plugin DLL alone. The preloader applies queued changes before BepInEx discovers plugins.
- The manager toggles every plugin contained in a DLL together. Disabling a DLL adds the `.vgmod-disabled` suffix in its original folder. BepInEx handles dependencies on the next launch, so a dependent mod can be skipped if its required DLL is disabled.
- Disabling asks for a save backup first; for CustomOutposts it also asks you to empty Recycler queues (see [Disabling or removing a mod](#disabling-or-removing-a-mod)).
- To restore a disabled DLL manually, cancel any queued change for it in the manager, close the game, and remove the `.vgmod-disabled` suffix. To discard all queued changes while the game is closed, clear `BepInEx/config/MainMenuMods/pending-v1/`.

### `EchoMonitorBot/` — Standalone C# / .NET 8 Companion Discord Bot
- Zero third-party NuGet dependencies (native `ClientWebSocket`, `HttpClient`, `System.Text.Json`), publishes as a self-contained single-file `win-x64` `EchoMonitorBot.exe`.
- Connects to EchoMonitor's `/api/events` SSE stream with **Crash vs. Clean Shutdown** detection (`event: shutdown`).
- Real-time Discord alert embeds with interactive recovery buttons (`[Warp Safe Station]`, `[Abandon Mission]`, `[Warp to Defend]`, `[Reset ECHO]`, `[Dismiss]`), rare loot (with equipment size) & ready blueprint alerts, periodic session digests, and slash commands (`/status`, `/fleet`, `/empire`, `/loot`, `/missions`, `/rule` — powered by EchoEnhanced's BYO LLM Natural Language Rule Engine, `/shop` shopping tours, `/craftplan` craft plan summaries, `/craftorder` craft order status, `/recover`, `/reset_session`).
- Optional `AutoLaunchBot = true` in `EchoMonitor.cfg` launches `EchoMonitorBot.exe` automatically when the game starts.

## Installation

1. Install **BepInEx 5 (x64)** into your Vanguard Galaxy game folder.
2. Download the desired DLLs from [Releases](../../releases) (or build from source) and copy `EchoMonitor.dll`, `EchoEnhanced.dll`, `CustomOutposts.dll`, `OutpostLeasing.dll`, `CustomEquipment.dll`, `EmpireDoctrine.dll`, `WingCommander.dll`, and/or `MainMenuMods.dll` into `BepInEx/plugins/`.
   - `EchoEnhanced.dll` needs `EchoMonitor.dll`: install them as a pair from the same release. BepInEx skips EchoEnhanced when EchoMonitor is missing. The other DLLs are independent choices.
3. For Mod Manager controls, copy `MainMenuMods.Preloader.dll` into `BepInEx/patchers/`. Launch Vanguard Galaxy and look for the side panel or **Mods** button on the main menu.
4. If you installed EchoMonitor, the first launch generates `BepInEx/config/EchoMonitor.cfg`. Open `http://127.0.0.1:8778/` in your browser.
5. *(Optional)* See [`EchoMonitorBot/README.md`](EchoMonitorBot/README.md) to set up the Discord companion bot.

### Disabling or removing a mod

1. **Back up your saves first** (copy the `Saves` folder somewhere else). A save written without a mod can drop that mod's data for good.
2. **CustomOutposts:** items queued in a Recycler are taken out of your Armory or storage and exist only in the mod's save data. The game cannot give them back without the mod. Before disabling it, either press **Return All Held Items** on each Recycler's **Queue** tab, or set `PrepareForUninstall = true` under `[Recycler.Safety]` in `BepInEx/config/CustomOutposts.cfg` and load your save so every Recycler hands its items back. Save once the queues are empty, then disable the mod.
3. Disable the DLL in the Mod Manager (or move it out of `BepInEx/plugins/`) and restart the game.

## Discord Bot Setup & Configuration

You can optionally run `EchoMonitorBot.exe` alongside `EchoMonitor.dll` to receive real-time Discord alerts (Stuck ECHO, Empire Raids/Sieges, Crash vs. Clean Exit, Rare Loot, Ready Ship Blueprints) and trigger recovery actions remotely via interactive buttons and slash commands.

### 1. Create a Discord Application & Bot Token
1. Open the [Discord Developer Portal](https://discord.com/developers/applications) and click **New Application** (e.g. `EchoMonitor`).
2. Go to the **Bot** tab, click **Reset Token** (or **Add Bot**), and copy the generated bot token. *(Keep this secret — never commit it.)*
3. No privileged gateway intents are required (the bot uses slash commands, interactive buttons, and channel embeds only).

### 2. Invite the Bot to Your Server
1. Go to **OAuth2 → URL Generator**.
2. Under **Scopes**, check:
   - `bot`
   - `applications.commands`
3. Under **Bot Permissions**, check:
   - `View Channels`
   - `Send Messages`
   - `Embed Links`
4. Open the generated URL in your browser and authorize the bot on your server.
5. If you plan to use a **private channel**, open the channel's **Edit Channel → Permissions** and explicitly add the bot role/member with **View Channel**, **Send Messages**, and **Embed Links**.

### 3. Copy Your Channel ID & User ID
1. In Discord, open **User Settings → Advanced** and enable **Developer Mode**.
2. Right-click your target alerts channel → **Copy Channel ID** (`DISCORD_CHANNEL_ID`).
3. Right-click your own Discord username → **Copy User ID** (`DISCORD_ALLOWED_USER_IDS`) so only you (and any other listed user IDs) can click recovery buttons or run control commands.

### 4. Create `echomonitor_bot.json`
Copy `EchoMonitorBot.exe` into `BepInEx/plugins/EchoMonitor/` (next to `EchoMonitor.dll`), then copy `EchoMonitorBot/echomonitor_bot.example.json` to `echomonitor_bot.json` in the same folder and fill it in. Keys are upper case with underscores, and several user IDs go in one comma-separated string:

```json
{
  "DISCORD_BOT_TOKEN": "YOUR_DISCORD_BOT_TOKEN",
  "DISCORD_CHANNEL_ID": "123456789012345678",
  "DISCORD_ALLOWED_USER_IDS": "987654321098765432",
  "SIEGE_MENTION_USER_IDS": "",
  "ECHOMONITOR_URL": "http://127.0.0.1:8778",
  "ECHOMONITOR_TOKEN": "",
  "OFFLINE_ALERT_SECONDS": 30,
  "DIGEST_INTERVAL_MINUTES": 60,
  "MIN_LOOT_ALERT_RARITY": "Exotic",
  "EXIT_ON_CLEAN_SHUTDOWN": true
}
```

### 5. Enable Auto-Launch (or Run Manually)
- **Auto-launch with the game**: Open `BepInEx/config/EchoMonitor.cfg` and set:
  ```ini
  [DiscordBot]
  AutoLaunchBot = true
  ```
  When Vanguard Galaxy starts, `EchoMonitor.dll` will automatically launch `EchoMonitorBot.exe` in the background (if not already running).
- **Manual / Remote**: You can also run `EchoMonitorBot.exe` manually (or on another machine/server pointed at your `ECHOMONITOR_URL`).

See [`EchoMonitorBot/README.md`](EchoMonitorBot/README.md) for all environment variable overrides, slash commands, and configuration options.

## Building from Source

Every project reads the game's managed DLLs from `GameManagedDir`: pass `-p:GameManagedDir=...` as below, or set the `VG_MANAGED_DIR` environment variable once. Without either, the default Steam folder on Windows is used (`Directory.Build.props`).

```bash
# Build the BepInEx 5 mods
dotnet build EchoMonitor/EchoMonitor.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build EchoEnhanced/EchoEnhanced.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build CustomOutposts/CustomOutposts.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build OutpostLeasing/OutpostLeasing.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build CustomEquipment/CustomEquipment.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build FleetSkills/FleetSkills.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build WingCommander/WingCommander.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build MainMenuMods/MainMenuMods.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet build MainMenuMods.Preloader/MainMenuMods.Preloader.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"

# Run unit tests
dotnet test MainMenuMods.Tests/MainMenuMods.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test CustomOutposts.Tests/CustomOutposts.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test EchoEnhanced.Tests/EchoEnhanced.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test FleetSkills.Tests/FleetSkills.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test WingCommander.Tests/WingCommander.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test EchoMonitor.Tests/EchoMonitor.Tests.csproj -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
dotnet test EchoMonitorBot.Tests/EchoMonitorBot.Tests.csproj -c Release

# Publish the standalone Discord bot (Windows or Linux)
cd ../EchoMonitorBot
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
dotnet publish -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true
```

## Linux / Steam Deck (Proton)

Vanguard Galaxy does not have a native Linux branch and runs via **Steam Proton**. `EchoMonitor.dll` runs inside Proton via Windows BepInEx 5, while `EchoMonitorBot` runs natively on Linux (`linux-x64`).

### 1. Install BepInEx 5 & `EchoMonitor.dll` (Proton)
1. Download the **Windows x64** release of [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (`BepInEx_win_x64_5.4.x.zip`) and extract it into your Vanguard Galaxy game folder (typically `~/.local/share/Steam/steamapps/common/Vanguard Galaxy`).
2. Make sure `winhttp.dll` has executable permissions (some Proton/Wine builds require `+x` on overridden native DLLs):
   ```bash
   chmod +x ~/.local/share/Steam/steamapps/common/Vanguard\ Galaxy/winhttp.dll
   ```
3. Copy `EchoMonitor.dll` into `BepInEx/plugins/EchoMonitor/EchoMonitor.dll`.
4. In Steam → **Vanguard Galaxy → Properties → General → Launch Options**, set:
   ```bash
   WINEDLLOVERRIDES="winhttp=n,b" %command%
   ```
5. Launch the game once to generate `BepInEx/config/EchoMonitor.cfg`.

### 2. Install Native `EchoMonitorBot` (`linux-x64`)
Proton shares the host network namespace, so a native Linux `EchoMonitorBot` connects directly to `http://127.0.0.1:8778`:
1. Download and extract `EchoMonitorBot-linux-x64.tar.gz` from the [Releases](../../releases) page.
2. Install the binary and config:
   ```bash
   mkdir -p ~/.local/bin ~/.config/echomonitor-bot ~/.config/systemd/user
   cp EchoMonitorBot ~/.local/bin/EchoMonitorBot
   chmod +x ~/.local/bin/EchoMonitorBot
   cp echomonitor_bot.example.json ~/.config/echomonitor-bot/echomonitor_bot.json
   chmod 600 ~/.config/echomonitor-bot/echomonitor_bot.json
   # Edit ~/.config/echomonitor-bot/echomonitor_bot.json with your Discord token & channel ID
   ```
3. *(Optional)* Run it persistently via `systemd --user`:
   ```bash
   cp echomonitor-bot.service.example ~/.config/systemd/user/echomonitor-bot.service
   systemctl --user daemon-reload
   systemctl --user enable --now echomonitor-bot.service
   ```
4. Keep `AutoLaunchBot = false` (default) in `BepInEx/config/EchoMonitor.cfg` so Proton does not try to spawn a Windows `.exe` inside Wine.

### Remote access (LAN or reverse proxy)

EchoMonitor can press buttons in your game (warp, abandon mission, sell, buy), so it only listens on `127.0.0.1` by default.

- **Reverse proxy on the same PC (recommended):** keep `AllowRemote = false` and point a TLS reverse proxy (Caddy, Nginx, Pangolin, Tailscale Serve) at `http://127.0.0.1:8778`. Turn on authentication in the proxy, or set `RequireAuth = true` so EchoMonitor asks for its token as well. Add the public URL to `AllowedOrigins`.
- **Signing in:** when EchoMonitor requires its token, the dashboard shows a sign-in page. Paste the `AuthToken`; the browser keeps a session cookie (HttpOnly, SameSite=Strict, Secure behind HTTPS) until the game restarts or 7 days pass. Tokens in the URL (`?token=`) are not accepted. The Discord bot sends the token as a Bearer header (`ECHOMONITOR_TOKEN`).
- **LAN access:** set `AllowRemote = true` (and optionally `BindAddress` to your LAN address). EchoMonitor then always requires the `AuthToken` from `[Security]` in `BepInEx/config/EchoMonitor.cfg`, even if `RequireAuth = false`. Traffic is plain HTTP, so only do this on a network you trust.
- Do not forward port `8778` to the internet directly. Use a TLS proxy with its own authentication in front of a loopback-only EchoMonitor.
- Discord alert settings and the AI Search (LLM) settings hold Discord IDs, the bot launch options and your LLM endpoint and key, so they can only be viewed or changed on the game PC itself. A remote or proxied dashboard gets "These settings can only be viewed or changed on the game PC." To change them remotely, set `AllowRemoteSettings = true` under `[Security]`; it only takes effect when requests need the `AuthToken` (`RequireAuth = true`, or `AllowRemote = true`), so a remote client must sign in first.

### Linux / Proton Quirks & Troubleshooting
- **Game exits immediately on launch (no `BepInEx/LogOutput.log` created):** Check `~/.local/share/Steam/logs/console-linux.txt`. A typo or missing closing quote in Steam Launch Options causes `/bin/sh` to fail before Proton even starts. Also verify `chmod +x winhttp.dll`.
- **Reverse proxy / LAN access returns connection refused:** Even after opening port `8778` in your firewall (`ufw allow 8778`), `EchoMonitor` binds `127.0.0.1` only, and `BindAddress` is ignored while `AllowRemote = false`. See [Remote access](#remote-access-lan-or-reverse-proxy).
- **Buttons or settings fail with "Cross-origin request rejected" behind a reverse proxy:** EchoMonitor only accepts browser POSTs from its own address unless you list the proxy URL. Set `AllowedOrigins = https://echo.example.com` (your public URL, comma-separated if several) under `[Security]` in `BepInEx/config/EchoMonitor.cfg` and restart the game. The error message shows the exact origin to add.

## Extending VG-Modpack (Modder Guides)

- **Custom Outposts & OutpostLeasing**: See [docs/CREATING_CUSTOM_OUTPOSTS.md](docs/CREATING_CUSTOM_OUTPOSTS.md) for building custom outpost types with `CustomOutpostDefinition`, enum ID reservations, vanilla-safe save persistence, `OutpostLeasingApi` integration, and `EchoMonitor` telemetry hooks.
- **Custom Equipment**: See [docs/CREATING_CUSTOM_EQUIPMENT.md](docs/CREATING_CUSTOM_EQUIPMENT.md) for building custom turrets, modules, and boosters with `CustomEquipmentDefinition`, Forge Blueprint cloning, scaling rules, and zero-ammo vanilla save fallbacks.

## Roadmap

See [ROADMAP.md](ROADMAP.md) for completed milestones and planned features across **EchoMonitor**, **EchoEnhanced**, **EchoMonitorBot**, **FleetSkills**, and upcoming **VG-Modpack** mods.

## AI / LLM Disclosure

This modpack (`EchoMonitor`, `EchoMonitorBot`, `EchoEnhanced`, `CustomOutposts`, `OutpostLeasing`, `CustomEquipment`, `FleetSkills`) and the accompanying modding skills under `.agents/skills/` were developed with AI assistance (**Google Antigravity / Gemini**, **Claude**, and **ChatGPT**) and verified directly against Vanguard Galaxy's `Assembly-CSharp.dll` and live in-game testing.

## Disclaimer

This is an unofficial community modpack for **Vanguard Galaxy** and is not affiliated with or endorsed by **Bat Roost Games**.

## License

MIT License — see [LICENSE](LICENSE).
