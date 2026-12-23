# EchoEnhanced (BepInEx 5 Mod for Vanguard Galaxy)

Automation and quality-of-life companion plugin for **Vanguard Galaxy** (Unity `6000.4.7f1`, Mono, `.NET Standard 2.1`).

## Features

### Milestone 7 — Auto-Favorite Modules
Automatically marks newly acquired equipment/modules in player inventories (active ship cargo, fleet ship cargo, and global/station storage) as **Favourite** (`Inventory.InventoryItem.favourite = true`) so they are protected from ECHO auto-sell and accidental selling/extraction.

- **Hot-reloading JSON rules**: `BepInEx\config\EchoEnhanced\auto_favorite_rules.json` (auto-created with starter examples on first run).
- **Criteria supported per rule**:
  - `categories`: `Turret`, `Module`, `Booster`, `Drone`, `DefensiveTurret` (defaults to all equippable categories if omitted).
  - `nameContains` / `nameExcludes`: Case-insensitive substring matching against localized display name or item identifier.
  - `minRarity` / `maxRarity`: `Standard`, `Enhanced`, `HighGrade`, `Exotic`, `Legendary`.
  - `minItemLevel` / `maxItemLevel`: Item level (`iLvl`) bounds.
  - `hasAspect` / `aspectContains`: Filter by aspect presence or aspect name/description.
  - `substats` (**Workshop Reroll-Aware "N of M"**):
    - `minMatches`: Minimum number of patterns from `anyOf` that must match rolled substats.
    - `anyOf`: List of desired substat substrings (e.g., `["Turret Rotation Speed", "Critical Damage", "Energy Damage", "Reload Speed"]`).
    - `requireAll`: Optional substats that must all be present.
- **Dry-Run Mode**: Set `DryRun = true` in `BepInEx\config\EchoEnhanced.cfg` to test rules in the log without modifying items.
- **On-Demand Rescan**: Press `Ctrl+F9` (configurable via `RescanHotkey`) to reload rules and scan all player inventories immediately.

### Milestone 9 — Auto-Sell Modules
Automatically sells non-favourited equipment/modules matching user-defined rules in `BepInEx\config\EchoEnhanced\auto_sell_rules.json` (auto-created with disabled starter examples on first run).

- **Safety Guards**:
  - **Never sells favourited items** (`entry.favourite == true`).
  - **Auto-Favorite priority**: Auto-Favorite always runs before Auto-Sell, and Auto-Sell skips any item matching an enabled Auto-Favorite rule.
  - **Safe defaults**: `AutoSell.Enabled = false`, `AutoSell.DryRun = true`, `AutoSell.ArmoryOnly = true`.
  - **Mission item protection**: Respects `GamePlayer.RequiredItemCountForMissions(...)`.
  - **Buyback support**: When docked at a space station, sold items are added to the station's shop inventory for buyback.
  - **Deferred execution**: Newly added items are queued and sold on the next `Update()` frame to avoid mutating inventories inside `Inventory.Add`.
- **On-Demand Scan**: Press `Ctrl+F10` (configurable via `AutoSell.ScanHotkey`) to reload rules and run an Auto-Sell scan immediately.
- **HTTP API (via EchoMonitor)**:
  - `GET /api/enhanced/status` (includes `autoFavorite` and `autoSell` status, session sold count, credits earned, and recent events)
  - `GET/POST /api/enhanced/autosell/rules`
  - `POST /api/enhanced/autosell/config`
  - `POST /api/enhanced/autosell/preview`
  - `POST /api/enhanced/autosell/scan`

### Milestone 10 — Auto-Extract Aspects
Keeps a stockpile of **Aspect** items by extracting them from Armory equipment at a Salvage Workshop while the ECHO autopilot is running.

- **Known aspects only**: an aspect is listed in the Web UI (**ECHO Enhanced → Aspects**) once it has been seen on any equipment or Aspect item entering a player inventory (`Inventory.Add` hook, since aspects normally drop installed on gear), or is already present on owned/equipped items. Set a **Desired** quantity per aspect; quantities are persisted in `BepInEx\config\EchoEnhanced\aspect_extraction.json`.
- **Autopilot integration**: every `IntervalMinutes` of autopilot run time, `IdleManager.FindActivity` is intercepted, the ship travels to the nearest friendly station with a Salvage Workshop (`MaxJumps`), docks, extracts, and the normal autopilot logic resumes in the same cycle.
- **Priority**: items are consumed lowest `iLvl` first (then lowest rarity, then cheapest). Only one aspect is taken per item because extraction **destroys the item**.
- **Item limits**: `MaxItemLevel` (0 = no limit) and `MaxRarity` (default `Legendary` = no limit) and `OnlyBelowPlayerLevel` (items must be strictly below your level) restrict which Armory items may be consumed.
- **Credit threshold**: if available credits are below `CreditThreshold` the trip is skipped until the next interval (re-checked before every extraction). Workshop credit is spent before player credits.
- **Safety**: `AspectExtraction.Enabled = false` and `DryRun = true` by default; never touches favourited items, equipped items, or ship cargo; capped by `MaxExtractionsPerRun`.
- **HTTP API**: `GET /api/enhanced/aspects`, `POST /api/enhanced/aspects/desired`, `POST /api/enhanced/aspects/config`, `POST /api/enhanced/aspects/run`; `GET /api/enhanced/status` includes `aspectExtraction`.

### Auto-Buy (Blueprints & Modules/Turrets)
Automatically purchases matching **blueprints** and **equipment/modules/turrets** from docked station stores (`BepInEx\config\EchoEnhanced\auto_buy_rules.json`, auto-created with disabled starter examples).

- **Blueprint-aware**:
  - Supports `"Blueprint"` in `categories` alongside `Turret`, `Module`, `Booster`, `Drone`, `DefensiveTurret`.
  - `onlyUnknownBlueprints` (default `true`): skips ship blueprints (`GamePlayer.HasShipBlueprint`) and crafting blueprints (`GamePlayer.HasBlueprint`) you already own, and for leveled Module/Turret blueprints checks `GamePlayer.GetBlueprintMaxLevel(...) < state.blueprintLevel` so higher-level upgrades are still bought.
- **Store & Safety Guards**:
  - Runs automatically when docking at a `SpaceStation` with a store (`shopInventory != null`), and on demand via `Ctrl+F11` (`AutoBuy.ScanHotkey`).
  - Checks faction reputation (`EnoughRepWithFaction`), player level requirement, credit-only purchases (`costItem == null`), `MinCreditsReserve` (default `100,000`), optional per-rule `maxPrice`, and Armory/cargo space.
  - Safe defaults: `AutoBuy.Enabled = false`, `AutoBuy.DryRun = true`.
- **HTTP API (via EchoMonitor)**:
  - `GET/POST /api/enhanced/autobuy/rules`
  - `POST /api/enhanced/autobuy/config`
  - `POST /api/enhanced/autobuy/preview`
  - `POST /api/enhanced/autobuy/scan`

### Fleet Drone Loadouts
Save, manage, and apply fleet-wide drone presets across your entire fleet (`BepInEx\config\EchoEnhanced\drone_loadouts.json`).

- **In-Game Overlay**: Press `Alt+D` to open the Fleet Drone Loadouts overlay to capture current loadouts, apply presets, or delete presets.
- **Quick-Apply Hotkeys**: `Alt+1` (Combat), `Alt+2` (Salvage), `Alt+3` (Mining).
- **Auto-Swap by ECHO Mission Type**: Automatically switches your fleet to the matching drone preset when ECHO changes mission type.
- **Web UI**: Managed from the **Drone Loadouts** sub-tab in the EchoMonitor dashboard.
- **HTTP API (via EchoMonitor)**:
  - `GET /api/enhanced/drones/store`
  - `POST /api/enhanced/drones/config`
  - `POST /api/enhanced/drones/apply`
  - `POST /api/enhanced/drones/capture`
  - `POST /api/enhanced/drones/delete`

### Natural Language Rule Generation (WIP — Backend Only)
> **Note:** The core rule-compiler engine and HTTP API endpoints are in place, but Web UI and Discord bot wiring are not implemented yet.

Compile plain-English instructions (e.g., *"Auto-buy any unknown ship blueprints under 500k credits"* or *"Favorite Legendary turrets iLvl 90+ with Punch Through or 2+ of Crit Damage, Reload Speed"*) into validated JSON rules for **Auto-Favorite**, **Auto-Sell**, or **Auto-Buy**.

#### LLM Configuration
`NaturalLanguageRuleEngine` uses any OpenAI-compatible Chat Completions endpoint grounded by the live in-game Vanguard Galaxy item/aspect/substat catalog.

Configure `BepInEx\config\EchoEnhanced\llm.json` (an `llm.example.json` template is auto-created on first run):
```json
{
  "endpoint": "https://api.openai.com/v1/chat/completions",
  "apiKey": "PASTE_YOUR_API_KEY_HERE",
  "model": "gpt-4o-mini"
}
```
- Works with **OpenAI**, **Gemini** (`https://generativelanguage.googleapis.com/v1beta/openai/chat/completions`), **Groq**, **OpenRouter**, or local **Ollama** (`http://localhost:11434/v1/chat/completions` with an empty `apiKey`).
- Environment variable overrides: `ECHO_LLM_ENDPOINT`, `ECHO_LLM_API_KEY`, `ECHO_LLM_MODEL` (values in `llm.json` take precedence if present).

#### Draft -> Confirm Workflow & HTTP API
Parsed rules are **never applied automatically** — they are stored as a temporary pending draft (`draftId`) with a human-readable summary and preview JSON until explicitly confirmed:

- `POST /api/enhanced/nl/rule/parse` — Body: `{"instruction": "...", "target": "autofav|autosell|autobuy"}` (target is optional; inferred if omitted). Returns `{ok, draftId, target, summary, rule, sources}`.
- `POST /api/enhanced/nl/rule/confirm` — Body: `{"draftId": "..."}`. Commits the drafted rule to the target rule file (`auto_favorite_rules.json`, `auto_sell_rules.json`, or `auto_buy_rules.json`).
- `POST /api/enhanced/nl/rule/cancel` — Body: `{"draftId": "..."}`. Discards the pending draft.

### Freeform Shopping Tours (Milestone 5)
Describe a shopping list in plain English (e.g. *"Buy 20 warp fuel cells and an Exotic large railgun, max 2M credits"*) from the **AI Shopping Tour** card in the EchoMonitor Web UI or Discord `/shop`. ECHO plans a route through friendly station shops, shows it as a preview, and does nothing until you confirm.

It uses the same BYO LLM client (`llm.json`) as the rule compiler, and each line matches items with the same rule matcher as Auto-Buy.

**How a tour is built**
1. EchoEnhanced lists every friendly, safe, dockable station with a shop within `ShoppingTours.MaxJumps` (no hostile, pocket or undiscovered systems). It plans only from the **shop log**: stock ECHO saw when it docked there during the shop's current restock period. It sends those item names, plus names seen on earlier visits, to the LLM so it can use exact names.
2. The LLM returns only the shopping list: `summary`, optional `creditCap`, `maxJumps` and `stations`, and up to 10 `items` (`label`, `quantity`, `nameContains`/`categories`, and optional `sizes`, rarity, item level, `maxUnitPrice` and `onlyUnknownBlueprints` filters).
3. That output is untrusted. It is rejected if it has unknown fields, wrong types, unknown categories or rarities, out-of-range numbers, item names you did not ask for, item names ECHO has never seen that no unlogged station could sell, station names that are not reachable shops, or a cap above the cap you set or `ShoppingTours.CreditCeiling`.
4. EchoEnhanced, not the LLM, picks the stations, quantities and prices. It plans a nearest-first route through logged stock, cheapest first, and the planned total never exceeds the cap.
5. Anything logged stock cannot cover becomes **scouting stops**: unlogged stations that could sell it, up to `MaxScoutStops`. Stations are filtered by what their shops can stock, mirroring the game's shop generator: ship blueprint pieces only at Trading Guild general shops; credit blueprints only at general, mining or salvage shops with a forge or the Trading Guild; rolled equipment only where a general shop (builders flagged for it), mining shop (Mining Power builders) or salvage shop (Salvage Power builders, plus blank general items from level 15) can roll it at the station's level, never non-hardpoints at Bounty Guild stations or hardpoints at Police Guild stations, and at most one level above the station; fixed items such as warp fuel and explosive mines only at general shops. Items the profile does not know stay plausible. Candidates are ranked by whether ECHO saw a matching item there before, then by distance, and ordered by jump count (nearest-neighbour plus 2-opt). The preview lists each stop with its jumps and purchases, marks scouting stops, and shows the total against the cap, shortfalls, and logged shops that restock soon.

**Shop log**
- Every dock at a station records its restock epoch and what its shops listed (all of them, not just the first). A record stays usable until that station restocks (hourly, in game time); after that the station is a scouting candidate again. Older sightings are kept to rank where to scout.
- The log is stored inside the game save (`echoEnhancedShopLog`), so loading an older save brings back the log that matches it.

**Confirmation and execution**
- Drafts are single-use and expire after 10 minutes.
- On confirm, the plan is rebuilt from live shop data. If anything changed (you moved system, the save changed, or stock, prices or reachability differ from the preview), the tour is refused and nothing starts. Turn off No Travel before confirming a tour.
- A confirmed tour turns ECHO on and drives the autopilot one stop at a time: travel, dock, buy, next stop. Aspect Extraction and Exploration stand down while it runs.
- At a planned stop it first buys the previewed item (same item, rarity and level, still matching the line) at no more than the previewed unit price. If the shop restocked on the way and the item is gone, it buys a matching replacement there instead.
- At a scouting stop it docks, logs the shop, and buys the cheapest items matching any line still open, at the shop's price. Scouting stops are skipped once the list is filled.
- **Checks on the way**: before a planned stop that needs travel, ECHO also docks at up to 3 unlogged stations that lie on a shortest path there (no extra jumps, including other stations in the system it starts from) and could sell a line planned further along. It buys there only at or below the lowest planned price for that line, and a planned stop whose lines are already filled is skipped. These checks share the `MaxScoutStops` budget (shortfall scouting comes first) and need no scouting margin.
- Every purchase stops at the credit cap and at `ShoppingTours.MinCreditsReserve`, and only credit-priced items are bought (never Vanguard Marks or other currency items). Purchases go to the Armory, then ship cargo.
- The tour aborts, keeping what it already bought, if you turn ECHO off, enable No Travel, load another save, a stop becomes unsafe, or a stop is not reached within `StopTimeoutMinutes`. You can also abort from the Web UI or Discord.
- When the tour finishes or aborts, a Discord summary is posted (`ShoppingTours.DiscordAlert`).

**Credit cap**: a budget you name (in the instruction or the cap field) is the cap. With no budget named, ECHO plans against your spendable credits (credits less `MinCreditsReserve`), then caps the tour at the planned cost. With shortfall scouting stops, scouting may spend up to those spendable credits (or only the planned cost plus `ScoutingBudget`, if that is set above 0). Checks on the way never raise the cap: they only replace planned purchases at or below the planned price. Name a budget to limit any tour. A logged item that costs more than the cap is reported with its price, never scouted for.

**Config (`[ShoppingTours]`)**: `Enabled` (true), `CreditCeiling` (0 = none; optional hard ceiling on any cap), `ScoutingBudget` (0 = scouting may use your spendable credits when no budget is named; above 0 = planned cost plus this much). The older `ScoutingMargin` key is ignored, `MaxJumps` (5; range searched when the request names none), `MaxJumpsLimit` (30; furthest any tour may go, e.g. "search 20 jumps"), `MinCreditsReserve` (0), `StopTimeoutMinutes` (20), `DiscordAlert` (true), `MaxScoutStops` (8; 0 = plan only from logged shops).

**HTTP API**
- `POST /api/enhanced/nl/tour/parse` — Body: `{"instruction": "...", "creditCap": 2000000, "maxJumps": 3}` (cap and jumps optional). Returns `{ok, draftId, summary, credits, lines, plan}` or `{ok: false, error, errors}`.
- `POST /api/enhanced/nl/tour/confirm` — Body: `{"draftId": "..."}`. Re-validates and starts the tour.
- `POST /api/enhanced/nl/tour/cancel` — Body: `{"draftId": "..."}`. Discards the draft.
- `POST /api/enhanced/nl/tour/abort` — Stops the running tour.
- `GET /api/enhanced/nl/tour` — Current or last tour status, also included in `/api/enhanced/status` as `shoppingTour`.

Limits: only credit-priced items in each station's main shop are bought (never Vanguard Marks or other currency items). Your other spending, such as Auto-Buy, does not count toward the tour cap.

### Craft Planner
Pick a Forge outpost, an exact recipe variant (rarity and level) and a quantity, and the planner works backwards through the recipe tree. It lists what you already have, what must be crafted or refined first and where, what the Global Depots would have to ship, and what is missing. **Planning never changes the game**: nothing is crafted, refined, shipped or bought, no Global Depots route is created and no credits are spent. Only an order you confirm (see [Craft Orders](#craft-orders)) does that.

**Where to open it**
- **Forge window**: a **Plan craft** button in the vanilla Forge popup (just left of the result icon; shown only at your own Forge outposts and also when the quantity slider is at zero) opens the in-game overlay for the selected recipe. If the button is missing (for example after a game update), use the hotkey.
- **Hotkey**: `Alt+P` (`[CraftPlanner] OverlayHotkey`) toggles the same overlay, with Forge cycling, recipe search and quantity controls.
- **EchoMonitor Web UI**: *Enhanced → Craft Planner* shows the full table (shortages, steps with site options, stock and demand, Global Depots quote, items that cannot be shipped, ambiguities, warnings and unknowns).
- **Discord**: `/craftplan recipe:<recipe> forge:<forge> [rarity] [quantity]` posts a summary only (shortages and totals). `recipe` and `forge` autocomplete from your Forge recipes and Forge outposts. A recipe with more than one variant needs `rarity`; the planner never picks a rarity for you.

All three use the same planner and the same wording, so the same inputs give the same plan.

**How a plan is built**
- Recipes come from the game's own recipe lists (CustomEquipment recipes appear too and are marked *not validated*). The recipe ID, rarity and adjusted level of the chosen variant are pinned. Locked blueprints are reported, never bought.
- Shared inputs are added up across the whole tree before rounding. Recipe cycles are rounded up to whole crafts and the extra output is carried forward as surplus. Canister ingredients are rounded up per batch, as the Forge does. Refined products use the whole-canister yield at the refinery (including its pending fraction and yield bonuses). Bonus crafts and critical refines are random and never assumed.
- **Stock** is counted once per physical inventory. At the selected Forge it counts station storage, the hold of a ship docked there, and data items (like the Forge does), plus the free supply-depot draw. It does not count the Armory. At your other outposts only stock above the Supply Export keep amount counts.
- **Global Depots quote** (dry run): stock at your outposts, depots and NPC stations (every station Global Depots can use) is quoted to the selected Forge, nearest first, within `MaxJumps`, `MaxFeePerLeg` and `MinCreditReserve`. Sources outside the limits are listed as skipped.
- **Present but not shippable (move manually)**: items in a docked ship's hold, data items, the Armory, mission or unshippable items, and the kept part of a stack. They count as stock only when they are already at the selected Forge and are never listed as a Global Depots source.
- **Sites and time**: every craft or refine step gets a proposed site and an estimated finish time that includes waiting for a job slot and transport. When more than one recipe or site could make an item, every candidate is listed and one is marked default: local first, then earliest finish including transport, then station GUID.
- **Shortages** give the reason (locked recipe, no way to get a raw input, recipe cycle, expansion limit, no refinery, outside the Global Depots limits), the dependency path and the missing quantity. A plan that cannot be built returns a readable message, not an error.

**Config (`[CraftPlanner]`)**: `Enabled` (true), `ForgeButton` (true; adds the Plan craft button to the Forge window), `OverlayHotkey` (`LeftAlt + P`), `MaxJumps` (0 = unlimited; same default as a Global Depots rule), `MaxFeePerLeg` (0 = no cap; same default as a Global Depots rule's `MaxFeePerRoute`), `MinCreditReserve` (100000; same default as `[GlobalDepots] MinCreditReserve`), `MaxExpansionDepth` (8; range 1–32, deepest recipe level expanded), `UiScale` (0 = automatic). The limits can also be edited from the Web UI tab.

**HTTP API** (read-only)
- `GET /api/enhanced/craftplanner/catalog`: your Forge outposts and every recipe group with its variants (`unlocked`, `custom`).
- `POST /api/enhanced/craftplanner/plan`: Body `{"forgeGuid": "...", "recipeId": "...", "quantity": 1}` or, by name, `{"forge": "...", "recipe": "...", "rarity": "Exotic", "quantity": 2}`. Returns the full plan plus `summary {headline, totalsLine, lines}`, `canStart` and a `draftId` for starting an order, or `{ok: false, error}`.
- `POST /api/enhanced/craftplanner/config`: Body with any of `maxJumps`, `maxFeePerLeg`, `minCreditReserve`, `maxExpansionDepth`, `enabled`, `forgeButton`.
- Status is also included in `/api/enhanced/status` as `craftPlanner`.

The planner itself never buys, mines or recycles. To carry a plan out, start a craft order (below).

### Craft Orders
A craft order carries out a plan with no shortages: it ships the inputs, starts the intermediate crafts and refines in order, sends their outputs back to the selected Forge and finally crafts the item you asked for. Orders advance whenever the game is running, even when ECHO is off.

**Starting, stopping and resuming**
- **Forge window / `Alt+P` overlay**: a plan with no shortages shows **Start order** (or **Queue order** while another order is active). Click it, then **Confirm**. The overlay then shows the order's progress with **Resume** and **Stop**, and the queue with **Remove**, **Pause queue** and **Resume queue**.
- **EchoMonitor Web UI**: *Enhanced → Craft Planner* shows a **Start order** / **Queue order** button under a plan with no shortages, an order card with progress, the log and **Resume** / **Stop**, and a queue card.
- **Discord**: `/craftplan` adds a **Start order (N cr fees)** button (**Queue order** while another order is active) when the plan can be started. `/craftorder` shows the active order (or the last one) and the queue, with **Resume** / **Stop**, **Pause queue** / **Resume queue** and **Remove #n** buttons. When `DiscordAlert` is on, the bot also posts when an order pauses, completes or is stopped, when the next queued order starts, and when the queue pauses.

Starting re-plans with live data first. It refuses if the plan now has shortages, if the fees are higher than the preview you confirmed, or if they would take your credits below `MinCreditReserve`. The last 5 finished orders are kept.

**Queue**
- Only one order runs at a time. Confirming a plan while an order is active (or while others are waiting) adds it to the queue instead, up to 10 orders. Queued orders start one after another, in order, when the active one completes.
- A queued order is **planned again with live stock when its turn comes**: orders ahead of it may have used stock it was previewed with. It must still have no shortages, stay within `MinCreditReserve` and cost no more than the fees you confirmed.
- If it can't start as confirmed, **the queue pauses** on it (nothing is skipped) and alerts you. **Resume queue** retries it; when only the fees rose, Resume accepts the new total shown for that order. Or **Remove** it to let the rest continue.
- **Stop** on the running order also pauses the queue, so Stop never starts something new. **Resume queue** continues with the next order once the stopped order's paid jobs finish. **Pause queue** holds the queue without touching the running order.
- The queue is saved with the game, like the active order.

**What an order does**
- Each step of the plan becomes a task: a Global Depots shipment (a one-off route named `ECHO Craft <order>.<task>`), a Forge craft, a refine, or the final craft. A task starts only when everything it needs has been made or delivered, a job slot is free, and its inputs are actually there (the Forge's own depot draw counts, as in the vanilla Forge).
- Fees are charged by the game when each job or shipment starts, exactly as if you started it yourself. The finished item is delivered by the game: to your docked ship's cargo, the Armory or station storage, and the order tells you where.
- **Never twice**: every task records the job or route it started, and the order is stored in your save game next to those jobs. After a reload it carries on from the same point and never starts or pays for a task a second time. A job that disappears counts as finished; it is never recreated.

**Parallel Forge jobs (job splitting)**
- Every job in a Forge's slots crafts at the same time, so the planner starts a long craft step (or the final craft) as several smaller jobs in the selected Forge's free slots. A 4-hour step split into 4 jobs takes about 1 hour. The plan shows it on the step ("4 parallel jobs: 4,068 / 4,067 / …") and in the summary ("ready in ~1h 05m instead of ~4h 10m"), and the order lists each job as `<step> (job 2/4)`. The next step waits for all of them.
- The fee is the same: it is charged per craft. Each job rounds its canisters up on its own, so a split can use up to one extra canister per material per extra job. The planner counts those canisters, and only splits when they are available without extra fees or freight. Otherwise the plan says why it didn't split.
- Free slots are shared fairly with the plan's other steps that could run at the same time. While the order runs, a further job of a split step also waits if starting it would take the last free slot from another step of the order that still needs one.
- Each job runs at least `SplitMinJobMinutes`. Only the selected Forge is used; splitting across other Forges is planned separately. Orders confirmed before this version keep their single jobs.

**When an order pauses** (it never retries on its own; fix the cause, then **Resume**)
- You cancel one of its jobs or shipments in the game. Resume starts that task again.
- A job's fee is higher than quoted, or the final item's level changed (Resume accepts the new value for that task, and for the other jobs of a split step).
- Starting the next task would take your credits below `MinCreditReserve`.
- Inputs are still missing `StallMinutes` after everything they depend on has finished (for example, a vanilla Supply Export, Auto-Refine or another route took them).
- A site is no longer usable (outpost lost, recipe no longer available at the Forge, trade routes locked, item can no longer be shipped) or the game refused to start a job.
- While an outpost recovers from a raid, or its storage is full, the order waits instead of pausing.
- A shipment that has already started but cannot load its items or pay its freight fee stays waiting (its progress says why) until you fix it or cancel the route.

**Stop** drops every task that has not started yet. Jobs and shipments that were already paid for keep running and are not cancelled or refunded; the order ends once they finish.

Limits: items in a ship's hold, the Armory or data items at other outposts are not moved by an order (move them yourself before starting). Other automation (vanilla exports, Auto-Refine, other Global Depots rules) can take inputs and make an order pause.

**Config (`[CraftPlanner]`)**: `Orders` (true; false keeps plans preview only), `StallMinutes` (3; range 1–120, how long missing inputs may wait before the order pauses), `DiscordAlert` (true; post Discord alerts when an order pauses or ends), `SplitJobs` (true; start long craft steps as parallel jobs in the selected Forge's free slots), `SplitMinJobMinutes` (10; range 1–240, the shortest job a split may create). `MinCreditReserve` above also applies to orders. Orders need `Enabled` = true.

**HTTP API**
- `GET /api/enhanced/craftorders`: the active order with its tasks, progress and recent log, plus the last finished orders.
- `GET /api/enhanced/craftorders` also returns `queue {count, max, paused, hold, holdReason, canAcceptFees, heldFees, items}`.
- `POST /api/enhanced/craftorders/start`: Body `{"draftId": "..."}` (the `draftId` returned by `/api/enhanced/craftplanner/plan` when `canStart` is true; valid for 10 minutes; `startMode` says whether it would start now or be queued) or `{"forgeGuid": "...", "recipeId": "...", "quantity": 1, "maxFees": 12345}`. Optional `source` is recorded in the order log. Returns `queued: true` when the order was queued.
- `POST /api/enhanced/craftorders/stop` (stops the active order and pauses the queue) and `POST /api/enhanced/craftorders/resume` (resumes a paused order, or else the paused queue).
- `POST /api/enhanced/craftorders/queue/pause` and `POST /api/enhanced/craftorders/queue/remove` with `{"id": "..."}`.
- Status is also included in `/api/enhanced/status` as `craftOrder` (with `queued` and `queuePaused`).

### Home Overflow (Full Home Station Diversion)

Keeps ECHO working when the station it unloads at, usually a Home Station outpost, runs out of material storage.

- **Crash fix (always on):** vanilla `IdleManager.SellItemFromMaterials` assumes every station has a shop. When storage is full and the autopilot's autoSell is on, it throws a `NullReferenceException` at player outposts on every activity tick. The patch reports "nothing sold" at shop-less stations so vanilla falls through cleanly.
- **Divert when docked at a full station:** when the next material in fleet cargo can't fit, ECHO flies to the nearest friendly full-service (non-outpost) station with room (fewest jumps, then distance, via vanilla `TravelManager.FindClosestStation`) and unloads there. If no station has room, ECHO waits as vanilla does.
- **Skip the trip home:** on a cargo-full trip, if the Home Station can't take the whole load, ECHO goes straight to the overflow station. While the Home Station can't absorb a full fleet load, the idle "return to home base" trip is skipped too (`SkipReturnHomeWhenFull`).
- Stations with a shop where autoSell is on keep vanilla behaviour, which sells the cheapest material to make room.

Config (`[HomeOverflow]` in `EchoEnhanced.cfg`): `Enabled` (default `true`), `SkipReturnHomeWhenFull` (default `true`), `VerboseLog` (default `false`).

## Building

```bash
dotnet build -c Release -p:GameManagedDir="/path/to/VanguardGalaxy_Data/Managed"
```

Output: `bin/Release/netstandard2.1/EchoEnhanced.dll`
