using BepInEx.Configuration;

namespace EchoEnhanced
{
    public sealed class EchoEnhancedConfig
    {
        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<bool> AutoFavoriteEnabled { get; }
        public ConfigEntry<bool> AutoFavoriteArmoryOnly { get; }
        public ConfigEntry<bool> AutoFavoriteDryRun { get; }
        public ConfigEntry<bool> AutoFavoriteScanOnLoad { get; }
        public ConfigEntry<bool> AutoFavoriteVerboseLog { get; }
        public ConfigEntry<bool> AutoFavoriteOnlyMatching { get; }
        public ConfigEntry<KeyboardShortcut> RescanHotkey { get; }

        public ConfigEntry<bool> AutoSellEnabled { get; }
        public ConfigEntry<bool> AutoSellArmoryOnly { get; }
        public ConfigEntry<bool> AutoSellDryRun { get; }
        public ConfigEntry<bool> AutoSellScanOnLoad { get; }
        public ConfigEntry<bool> AutoSellDiscordAlert { get; }
        public ConfigEntry<bool> AutoSellVerboseLog { get; }
        public ConfigEntry<bool> AutoSellTriggerOnLoot { get; }
        public ConfigEntry<bool> AutoSellTriggerOnUnequip { get; }
        public ConfigEntry<bool> AutoSellTriggerOnMissionReward { get; }
        public ConfigEntry<bool> AutoSellDiscordAlertOnLoot { get; }
        public ConfigEntry<bool> AutoSellDiscordAlertOnUnequip { get; }
        public ConfigEntry<bool> AutoSellDiscordAlertOnMissionReward { get; }
        public ConfigEntry<KeyboardShortcut> AutoSellScanHotkey { get; }

        public ConfigEntry<bool> AutoBuyEnabled { get; }
        public ConfigEntry<bool> AutoBuyDryRun { get; }
        public ConfigEntry<long> AutoBuyMinCreditsReserve { get; }
        public ConfigEntry<bool> AutoBuyDiscordAlert { get; }
        public ConfigEntry<bool> AutoBuyVerboseLog { get; }
        public ConfigEntry<KeyboardShortcut> AutoBuyScanHotkey { get; }

        public ConfigEntry<bool> ShoppingToursEnabled { get; }
        public ConfigEntry<long> ShoppingTourCreditCeiling { get; }
        public ConfigEntry<long> ShoppingTourScoutingMargin { get; }
        public ConfigEntry<int> ShoppingTourMaxJumps { get; }
        public ConfigEntry<int> ShoppingTourMaxJumpsLimit { get; }
        public ConfigEntry<long> ShoppingTourMinCreditsReserve { get; }
        public ConfigEntry<float> ShoppingTourStopTimeoutMinutes { get; }
        public ConfigEntry<bool> ShoppingTourDiscordAlert { get; }
        public ConfigEntry<int> ShoppingTourMaxScoutStops { get; }

        public ConfigEntry<bool> DroneLoadoutsEnabled { get; }
        public ConfigEntry<float> DroneLoadoutUiScale { get; }
        public ConfigEntry<KeyboardShortcut> DroneLoadoutUiHotkey { get; }
        public ConfigEntry<KeyboardShortcut> DroneCombatHotkey { get; }
        public ConfigEntry<KeyboardShortcut> DroneSalvageHotkey { get; }
        public ConfigEntry<KeyboardShortcut> DroneMiningHotkey { get; }

        public ConfigEntry<bool> CrossSystemEnabled { get; }
        public ConfigEntry<bool> CrossSystemMiningEnabled { get; }
        public ConfigEntry<bool> CrossSystemSalvageEnabled { get; }
        public ConfigEntry<bool> CrossSystemCombatEnabled { get; }
        public ConfigEntry<int> CrossSystemMaxJumps { get; }
        public ConfigEntry<bool> CrossSystemSameSectorOnly { get; }
        public ConfigEntry<bool> CrossSystemDiscoveredOnly { get; }
        public ConfigEntry<bool> CrossSystemSkipHostileSystems { get; }
        public ConfigEntry<int> CrossSystemMinSystemLevel { get; }
        public ConfigEntry<int> CrossSystemMaxSystemLevel { get; }
        public ConfigEntry<int> CrossSystemMaxLevelAboveCurrent { get; }
        public ConfigEntry<bool> CrossSystemVerboseLog { get; }

        public ConfigEntry<bool> ExplorePassiveFallbackEnabled { get; }
        public ConfigEntry<bool> ExploreDockAtSafeStations { get; }
        public ConfigEntry<bool> ExploreTopOffWarpFuel { get; }
        public ConfigEntry<int> ExploreWarpFuelTargetCells { get; }
        public ConfigEntry<long> ExploreWarpFuelMinCreditsReserve { get; }
        public ConfigEntry<int> ExploreMaxJumps { get; }
        public ConfigEntry<bool> ExploreSameSectorOnly { get; }
        public ConfigEntry<bool> ExploreSkipHostileSystems { get; }
        public ConfigEntry<int> ExploreMinSystemLevel { get; }
        public ConfigEntry<int> ExploreMaxSystemLevel { get; }
        public ConfigEntry<int> ExploreMaxLevelAboveCurrent { get; }
        public ConfigEntry<bool> ExploreReturnHomeOnComplete { get; }
        public ConfigEntry<bool> ExploreUnlockGatesWithPass { get; }
        public ConfigEntry<KeyboardShortcut> ExploreToggleHotkey { get; }
        public ConfigEntry<bool> ExploreVerboseLog { get; }

        public ConfigEntry<bool> AspectExtractEnabled { get; }
        public ConfigEntry<bool> AspectExtractDryRun { get; }
        public ConfigEntry<float> AspectExtractIntervalMinutes { get; }
        public ConfigEntry<long> AspectExtractCreditThreshold { get; }
        public ConfigEntry<int> AspectExtractMaxPerRun { get; }
        public ConfigEntry<int> AspectExtractMaxJumps { get; }
        public ConfigEntry<bool> AspectExtractVerboseLog { get; }
        public ConfigEntry<int> AspectExtractMaxItemLevel { get; }
        public ConfigEntry<bool> AspectExtractBelowPlayerLevel { get; }
        public ConfigEntry<Source.Item.Rarity> AspectExtractMaxRarity { get; }
        public ConfigEntry<bool> AspectExtractSingleAspectOnly { get; }

        public ConfigEntry<bool> GlobalDepotsEnabled { get; }
        public ConfigEntry<bool> GlobalDepotsDryRun { get; }
        public ConfigEntry<long> GlobalDepotsMinCreditReserve { get; }
        public ConfigEntry<bool> GlobalDepotsDiscordAlert { get; }
        public ConfigEntry<bool> GlobalDepotsVerboseLog { get; }

        public ConfigEntry<bool> HomeOverflowEnabled { get; }
        public ConfigEntry<bool> HomeOverflowSkipReturnHomeWhenFull { get; }
        public ConfigEntry<bool> HomeOverflowVerboseLog { get; }

        public ConfigEntry<bool> CraftPlannerEnabled { get; }
        public ConfigEntry<bool> CraftPlannerForgeButton { get; }
        public ConfigEntry<KeyboardShortcut> CraftPlannerOverlayHotkey { get; }
        public ConfigEntry<int> CraftPlannerMaxJumps { get; }
        public ConfigEntry<long> CraftPlannerMaxFeePerLeg { get; }
        public ConfigEntry<long> CraftPlannerMinCreditReserve { get; }
        public ConfigEntry<int> CraftPlannerMaxExpansionDepth { get; }
        public ConfigEntry<float> CraftPlannerUiScale { get; }
        public ConfigEntry<bool> CraftOrdersEnabled { get; }
        public ConfigEntry<int> CraftOrdersStallMinutes { get; }
        public ConfigEntry<bool> CraftOrdersDiscordAlert { get; }
        public ConfigEntry<bool> CraftPlannerSplitJobs { get; }
        public ConfigEntry<int> CraftPlannerSplitMinJobMinutes { get; }

        public EchoEnhancedConfig(ConfigFile config)
        {
            Enabled = config.Bind(
                "General",
                "Enabled",
                true,
                "Master switch for EchoEnhanced.");

            AutoFavoriteEnabled = config.Bind(
                "AutoFavorite",
                "Enabled",
                true,
                "Automatically favourite modules/equipment matching rules in BepInEx/config/EchoEnhanced/auto_favorite_rules.json when added to player inventories.");

            AutoFavoriteArmoryOnly = config.Bind(
                "AutoFavorite",
                "ArmoryOnly",
                true,
                "When true (recommended), only auto-favourite items when they enter the Armory (globalInventory) so ECHO can still auto-deposit loot from ship cargo.");

            AutoFavoriteDryRun = config.Bind(
                "AutoFavorite",
                "DryRun",
                false,
                "When true, logs which items WOULD be favourited without modifying the favourite flag.");

            AutoFavoriteScanOnLoad = config.Bind(
                "AutoFavorite",
                "ScanExistingOnLoad",
                false,
                "When true, scans all player inventories once after a save finishes loading and applies Auto-Favorite rules.");

            AutoFavoriteVerboseLog = config.Bind(
                "AutoFavorite",
                "VerboseLog",
                false,
                "Log detailed evaluation info for every equippable item added to player inventories.");

            AutoFavoriteOnlyMatching = config.Bind(
                "AutoFavorite",
                "OnlyFavoriteMatching",
                false,
                "When true, unfavorites existing favorited items that do not match any enabled Auto-Favorite rule (requires at least 1 enabled rule).");

            RescanHotkey = config.Bind(
                "AutoFavorite",
                "RescanHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.F9, UnityEngine.KeyCode.LeftControl),
                "Hotkey to reload auto_favorite_rules.json and scan all player inventories immediately.");

            AutoSellEnabled = config.Bind(
                "AutoSell",
                "Enabled",
                false,
                "Automatically sell non-favourited modules/equipment matching rules in BepInEx/config/EchoEnhanced/auto_sell_rules.json.");

            AutoSellArmoryOnly = config.Bind(
                "AutoSell",
                "ArmoryOnly",
                true,
                "When true (recommended), only auto-sell items in the Armory (globalInventory).");

            AutoSellDryRun = config.Bind(
                "AutoSell",
                "DryRun",
                true,
                "When true, logs which items WOULD be sold without selling them. Set to false when ready for live auto-selling.");

            AutoSellScanOnLoad = config.Bind(
                "AutoSell",
                "ScanExistingOnLoad",
                false,
                "When true, scans player inventories once after a save finishes loading and applies Auto-Sell rules.");

            AutoSellDiscordAlert = config.Bind(
                "AutoSell",
                "DiscordAlert",
                true,
                "When true, sends a Discord alert via EchoMonitorBot whenever live Auto-Sell transactions occur.");

            AutoSellVerboseLog = config.Bind(
                "AutoSell",
                "VerboseLog",
                false,
                "Log detailed Auto-Sell evaluation info for equippable items.");

            AutoSellTriggerOnLoot = config.Bind(
                "AutoSell",
                "TriggerOnLoot",
                true,
                "When true, trigger Auto-Sell when items are looted or deposited into player inventory.");

            AutoSellTriggerOnUnequip = config.Bind(
                "AutoSell",
                "TriggerOnUnequip",
                false,
                "When true, trigger Auto-Sell when unequipping or swapping turrets, modules, or boosters from a ship.");

            AutoSellTriggerOnMissionReward = config.Bind(
                "AutoSell",
                "TriggerOnMissionReward",
                true,
                "When true, trigger Auto-Sell when items are received as mission rewards.");

            AutoSellDiscordAlertOnLoot = config.Bind(
                "AutoSell",
                "DiscordAlertOnLoot",
                true,
                "When true (and DiscordAlert is enabled), send a Discord alert when Auto-Sell sells looted or deposited items.");

            AutoSellDiscordAlertOnUnequip = config.Bind(
                "AutoSell",
                "DiscordAlertOnUnequip",
                true,
                "When true (and DiscordAlert is enabled), send a Discord alert when Auto-Sell sells unequipped or swapped items.");

            AutoSellDiscordAlertOnMissionReward = config.Bind(
                "AutoSell",
                "DiscordAlertOnMissionReward",
                true,
                "When true (and DiscordAlert is enabled), send a Discord alert when Auto-Sell sells mission reward items.");

            AutoSellScanHotkey = config.Bind(
                "AutoSell",
                "ScanHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.F10, UnityEngine.KeyCode.LeftControl),
                "Hotkey to reload auto_sell_rules.json and run an Auto-Sell scan immediately.");

            AutoBuyEnabled = config.Bind(
                "AutoBuy",
                "Enabled",
                false,
                "Automatically buy blueprints and modules/equipment from docked station stores matching rules in BepInEx/config/EchoEnhanced/auto_buy_rules.json.");

            AutoBuyDryRun = config.Bind(
                "AutoBuy",
                "DryRun",
                true,
                "When true, logs which store items WOULD be bought without spending credits. Set to false when ready for live auto-buying.");

            AutoBuyMinCreditsReserve = config.Bind(
                "AutoBuy",
                "MinCreditsReserve",
                100000L,
                "Minimum credits to keep in reserve; Auto-Buy will never make a purchase that drops credits below this amount.");

            AutoBuyDiscordAlert = config.Bind(
                "AutoBuy",
                "DiscordAlert",
                true,
                "When true, sends a Discord alert via EchoMonitorBot whenever live Auto-Buy purchases occur.");

            AutoBuyVerboseLog = config.Bind(
                "AutoBuy",
                "VerboseLog",
                false,
                "Log detailed Auto-Buy evaluation info for station store items.");

            AutoBuyScanHotkey = config.Bind(
                "AutoBuy",
                "ScanHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.F11, UnityEngine.KeyCode.LeftControl),
                "Hotkey to reload auto_buy_rules.json and scan the docked station's store immediately.");

            AspectExtractEnabled = config.Bind(
                "AspectExtraction",
                "Enabled",
                false,
                "While the ECHO autopilot is running, periodically fly to the nearest Salvage Workshop and extract aspects from Armory equipment until the desired quantities set in the Web UI are met. NOTE: extracting an aspect DESTROYS the host item.");

            AspectExtractDryRun = config.Bind(
                "AspectExtraction",
                "DryRun",
                true,
                "When true, logs which items WOULD be extracted at the workshop without paying or destroying anything. The autopilot still flies to the workshop. Set to false for live extraction.");

            AspectExtractIntervalMinutes = config.Bind(
                "AspectExtraction",
                "IntervalMinutes",
                30f,
                "How many minutes of autopilot run time to wait between extraction trips.");

            AspectExtractCreditThreshold = config.Bind(
                "AspectExtraction",
                "CreditThreshold",
                0L,
                "If available credits are below this amount, extraction is skipped until the next interval.");

            AspectExtractMaxPerRun = config.Bind(
                "AspectExtraction",
                "MaxExtractionsPerRun",
                20,
                "Safety cap on how many items may be destroyed for aspects in a single workshop visit.");

            AspectExtractMaxJumps = config.Bind(
                "AspectExtraction",
                "MaxJumps",
                3,
                "How many jump-gate hops away the autopilot may search for a Salvage Workshop station.");

            AspectExtractVerboseLog = config.Bind(
                "AspectExtraction",
                "VerboseLog",
                false,
                "Log detailed Aspect Extraction planning info.");

            AspectExtractMaxItemLevel = config.Bind(
                "AspectExtraction",
                "MaxItemLevel",
                0,
                "Only extract from items at or below this item level (0 = no limit).");

            AspectExtractBelowPlayerLevel = config.Bind(
                "AspectExtraction",
                "OnlyBelowPlayerLevel",
                false,
                "When true, only extract from items whose item level is strictly below the player's current level (combines with MaxItemLevel).");

            AspectExtractSingleAspectOnly = config.Bind(
                "AspectExtraction",
                "SingleAspectOnly",
                false,
                "When true, only extract from items that have exactly one installed aspect (skips multi-aspect items).");

            AspectExtractMaxRarity = config.Bind(
                "AspectExtraction",
                "MaxRarity",
                Source.Item.Rarity.Legendary,
                "Only extract from items at or below this rarity (Standard, Enhanced, HighGrade, Exotic, Legendary). Legendary = no limit.");

            DroneLoadoutsEnabled = config.Bind(
                "DroneLoadouts",
                "Enabled",
                true,
                "Enable Fleet Drone Loadout presets and ECHO automatic drone swapping.");

            DroneLoadoutUiScale = config.Bind(
                "DroneLoadouts",
                "UiScale",
                0f,
                "UI scale multiplier for the Fleet Drone Loadouts overlay (0 = auto-scale based on screen height, or set 0.75 to 3.0).");

            DroneLoadoutUiHotkey = config.Bind(
                "DroneLoadouts",
                "ToggleUiHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.D, UnityEngine.KeyCode.LeftAlt),
                "Hotkey to toggle the in-game Fleet Drone Loadouts overlay.");

            DroneCombatHotkey = config.Bind(
                "DroneLoadouts",
                "CombatPresetHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.Alpha1, UnityEngine.KeyCode.LeftAlt),
                "Hotkey to apply the bound Combat drone preset to the active fleet.");

            DroneSalvageHotkey = config.Bind(
                "DroneLoadouts",
                "SalvagePresetHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.Alpha2, UnityEngine.KeyCode.LeftAlt),
                "Hotkey to apply the bound Salvage drone preset to the active fleet.");

            DroneMiningHotkey = config.Bind(
                "DroneLoadouts",
                "MiningPresetHotkey",
                new KeyboardShortcut(UnityEngine.KeyCode.Alpha3, UnityEngine.KeyCode.LeftAlt),
                "Hotkey to apply the bound Mining drone preset to the active fleet.");

            CrossSystemEnabled = config.Bind(
                "CrossSystemAutopilot",
                "Enabled",
                true,
                "Allow ECHO autopilot to search neighboring systems when no suitable Mining, Salvage, or Combat POI is available in the current system.");

            CrossSystemMiningEnabled = config.Bind(
                "CrossSystemAutopilot",
                "MiningEnabled",
                true,
                "Allow cross-system search for Mining POIs when the current system has no suitable mining asteroids.");

            CrossSystemSalvageEnabled = config.Bind(
                "CrossSystemAutopilot",
                "SalvageEnabled",
                true,
                "Allow cross-system search for Salvage POIs when the current system has no suitable salvage.");

            CrossSystemCombatEnabled = config.Bind(
                "CrossSystemAutopilot",
                "CombatEnabled",
                true,
                "Allow cross-system search for Combat POIs when the current system has no suitable combat targets.");

            CrossSystemMaxJumps = config.Bind(
                "CrossSystemAutopilot",
                "MaxJumps",
                3,
                "Maximum number of jump-gate hops from the current system to search (0 = current system only).");

            CrossSystemSameSectorOnly = config.Bind(
                "CrossSystemAutopilot",
                "SameSectorOnly",
                false,
                "When true, only search systems in the same sector as the current system.");

            CrossSystemDiscoveredOnly = config.Bind(
                "CrossSystemAutopilot",
                "DiscoveredSystemsOnly",
                true,
                "When true, only consider systems the player has already discovered.");

            CrossSystemSkipHostileSystems = config.Bind(
                "CrossSystemAutopilot",
                "SkipHostileSystems",
                true,
                "When true, skip systems whose controlling faction is hostile to the player.");

            CrossSystemMinSystemLevel = config.Bind(
                "CrossSystemAutopilot",
                "MinSystemLevel",
                0,
                "Minimum system level to consider (0 = no minimum).");

            CrossSystemMaxSystemLevel = config.Bind(
                "CrossSystemAutopilot",
                "MaxSystemLevel",
                0,
                "Maximum system level to consider (0 = no maximum).");

            CrossSystemMaxLevelAboveCurrent = config.Bind(
                "CrossSystemAutopilot",
                "MaxLevelAboveCurrent",
                0,
                "Maximum levels above the current system's level to consider (0 = no limit).");

            CrossSystemVerboseLog = config.Bind(
                "CrossSystemAutopilot",
                "VerboseLog",
                false,
                "Log detailed cross-system POI search decisions to BepInEx/LogOutput.log.");

            ExplorePassiveFallbackEnabled = config.Bind("Exploration", "PassiveFallbackEnabled", false, "When true, ECHO visits the nearest eligible unvisited system whenever normal local and cross-system activities find nothing to do.");
            ExploreDockAtSafeStations = config.Bind("Exploration", "DockAtSafeStations", true, "When true, route to a friendly dockable Space Station inside an unvisited system; otherwise route to the system's JumpGate.");
            ExploreTopOffWarpFuel = config.Bind("Exploration", "TopOffWarpFuel", true, "When true, top off flagship cargo warp fuel cells whenever docking at a friendly station during exploration.");
            ExploreWarpFuelTargetCells = config.Bind("Exploration", "WarpFuelTargetCells", 5, "Desired number of warp fuel cells in flagship cargo when topping off at a station.");
            ExploreWarpFuelMinCreditsReserve = config.Bind("Exploration", "WarpFuelMinCreditsReserve", 50000L, "Minimum credits to keep in reserve when buying warp fuel cells from a station store.");
            ExploreMaxJumps = config.Bind("Exploration", "MaxJumps", 0, "Maximum jump-gate hops from the current system to explore (0 = unlimited).");
            ExploreSameSectorOnly = config.Bind("Exploration", "SameSectorOnly", false, "When true, only explore unvisited systems in the current sector.");
            ExploreSkipHostileSystems = config.Bind("Exploration", "SkipHostileSystems", true, "When true, skip hostile-faction systems and avoid routing through hostile space.");
            ExploreMinSystemLevel = config.Bind("Exploration", "MinSystemLevel", 0, "Minimum system level to explore (0 = no minimum).");
            ExploreMaxSystemLevel = config.Bind("Exploration", "MaxSystemLevel", 0, "Maximum system level to explore (0 = no maximum).");
            ExploreMaxLevelAboveCurrent = config.Bind("Exploration", "MaxLevelAboveCurrent", 0, "Maximum levels above the current system's level to explore (0 = no limit).");
            ExploreReturnHomeOnComplete = config.Bind("Exploration", "ReturnHomeOnComplete", true, "When true, plot a route back to Home Station when a Dedicated Exploration Run finishes all eligible systems.");
            ExploreUnlockGatesWithPass = config.Bind("Exploration", "UnlockGatesWithPass", true, "When true, also fly to locked jumpgates whose pass is already in your Data Inventory to unlock them and explore beyond.");
            ExploreToggleHotkey = config.Bind("Exploration", "ToggleDedicatedRunHotkey", new KeyboardShortcut(UnityEngine.KeyCode.E, UnityEngine.KeyCode.LeftAlt), "Hotkey to start or stop a Dedicated Exploration Run.");
            ExploreVerboseLog = config.Bind("Exploration", "VerboseLog", false, "Log detailed exploration routing and warp fuel top-off decisions to BepInEx/LogOutput.log.");

            ShoppingToursEnabled = config.Bind("ShoppingTours", "Enabled", true,
                "Allow freeform ECHO shopping tours (parsed by the BYO LLM from the Web UI or Discord /shop). Nothing travels or buys until a previewed tour is confirmed.");
            // New keys on purpose: older configs still hold MaxCreditCap = 10,000,000 / DefaultCreditCap, which are now ignored.
            ShoppingTourCreditCeiling = config.Bind("ShoppingTours", "CreditCeiling", 0L,
                "Optional hard ceiling on any tour's credit cap (0 = none; your credits and MinCreditsReserve still limit every purchase).");
            // New key on purpose: older configs hold ScoutingMargin = 1,000,000, which capped unbudgeted scouting at 1M.
            ShoppingTourScoutingMargin = config.Bind("ShoppingTours", "ScoutingBudget", 0L,
                "When a request names no budget: 0 = scouting may spend up to your spendable credits (credits less MinCreditsReserve, under CreditCeiling); above 0 = the cap is the planned cost plus this much.");
            ShoppingTourMaxJumps = config.Bind("ShoppingTours", "MaxJumps", 5,
                "How far a tour searches from the current system, in jumps, when the request names no limit (0 = current system only).");
            ShoppingTourMaxJumpsLimit = config.Bind("ShoppingTours", "MaxJumpsLimit", 30,
                "Furthest any tour may travel, even when the request asks for more (e.g. \"search 20 jumps\").");
            ShoppingTourMinCreditsReserve = config.Bind("ShoppingTours", "MinCreditsReserve", 0L,
                "Never let a tour purchase drop your credits below this amount.");
            ShoppingTourStopTimeoutMinutes = config.Bind("ShoppingTours", "StopTimeoutMinutes", 20f,
                "Abort the tour if ECHO cannot reach and dock at the next stop within this many minutes.");
            ShoppingTourDiscordAlert = config.Bind("ShoppingTours", "DiscordAlert", true,
                "Broadcast a Discord alert via EchoMonitor SSE when a shopping tour finishes or is aborted.");
            ShoppingTourMaxScoutStops = config.Bind("ShoppingTours", "MaxScoutStops", 8,
                "Most unlogged stations a tour may scout for items no logged shop has (0 = only plan from shops ECHO docked at during their current restock).");

            GlobalDepotsEnabled = config.Bind(
                "GlobalDepots",
                "Enabled",
                false,
                "Enable scheduled Global Depot consolidation sweeps using rules in BepInEx/config/EchoEnhanced/global_depot_rules.json.");

            GlobalDepotsDryRun = config.Bind(
                "GlobalDepots",
                "DryRun",
                true,
                "When true, evaluates Global Depot rules and logs planned routes without actually dispatching trade routes or spending credits.");

            GlobalDepotsMinCreditReserve = config.Bind(
                "GlobalDepots",
                "MinCreditReserve",
                100000L,
                "Never dispatch a Global Depot trade route if its fee would drop player credits below this reserve.");

            GlobalDepotsDiscordAlert = config.Bind(
                "GlobalDepots",
                "DiscordAlert",
                false,
                "Broadcast batched Discord alerts via EchoMonitor SSE when Global Depots dispatches live trade routes.");

            GlobalDepotsVerboseLog = config.Bind(
                "GlobalDepots",
                "VerboseLog",
                false,
                "Log detailed Global Depot sweep decisions to BepInEx/LogOutput.log.");

            // Craft planner (read-only). The freight limits start from the Global Depots defaults: a new GlobalDepotRule has
            // MaxJumps = 0 (unlimited) and MaxFeePerRoute = 0 (no cap), and GlobalDepots.MinCreditReserve defaults to 100,000.
            CraftPlannerEnabled = config.Bind("CraftPlanner", "Enabled", true,
                "Allow the craft planner (Forge window button, Alt+P overlay, Web UI tab and Discord /craftplan). Planning itself never starts jobs, creates routes or spends credits; see Orders.");
            CraftPlannerForgeButton = config.Bind("CraftPlanner", "ForgeButton", true,
                "Add a 'Plan craft' button to the vanilla Forge window at your own Forge outposts. Turn off if it clashes with the game UI; the overlay hotkey still works.");
            CraftPlannerOverlayHotkey = config.Bind("CraftPlanner", "OverlayHotkey", new KeyboardShortcut(UnityEngine.KeyCode.P, UnityEngine.KeyCode.LeftAlt),
                "Hotkey to open or close the craft planner overlay (default Alt+P).");
            CraftPlannerMaxJumps = config.Bind("CraftPlanner", "MaxJumps", 0,
                "Most jumps for one Global Depots leg in a craft plan quote (0 = unlimited). Default copied from GlobalDepotRule.MaxJumps (0).");
            CraftPlannerMaxFeePerLeg = config.Bind("CraftPlanner", "MaxFeePerLeg", 0L,
                "Most credits for one Global Depots leg in a craft plan quote (0 = no cap). Default copied from GlobalDepotRule.MaxFeePerRoute (0).");
            CraftPlannerMinCreditReserve = config.Bind("CraftPlanner", "MinCreditReserve", 100000L,
                "Freight quotes in a craft plan may not take credits below this. Default copied from GlobalDepots.MinCreditReserve (100,000).");
            CraftPlannerMaxExpansionDepth = config.Bind("CraftPlanner", "MaxExpansionDepth", 8,
                "Deepest ingredient chain the planner expands below the chosen recipe (1-32, default 8). Deeper parts are reported as not expanded.");
            CraftPlannerUiScale = config.Bind("CraftPlanner", "UiScale", 0f,
                "Scale of the in-game craft planner overlay (0 = auto from screen height, otherwise 0.75-3.0).");
            CraftOrdersEnabled = config.Bind("CraftPlanner", "Orders", true,
                "Allow confirming a feasible plan as a craft order. ECHO then starts the Forge and Refinery jobs and Global Depots shipments for it, one at a time as inputs arrive, " +
                "and the game charges each fee once. Orders advance whenever the game is running, even with ECHO off. False = plans are preview only.");
            CraftOrdersStallMinutes = config.Bind("CraftPlanner", "StallMinutes", 3,
                "Pause an order when a step's inputs are still missing this many minutes after everything it waits for has finished (1-120, default 3).");
            CraftOrdersDiscordAlert = config.Bind("CraftPlanner", "DiscordAlert", true,
                "Post a Discord alert through EchoMonitor when a craft order pauses, finishes or is stopped.");
            CraftPlannerSplitJobs = config.Bind("CraftPlanner", "SplitJobs", true,
                "Start a long craft step as several smaller jobs in the selected Forge's free slots, which all craft at the same time. " +
                "Same fee; canisters are rounded up per job, so a split can use up to one extra canister per material per extra job. " +
                "Free slots are shared with the plan's other steps that could run at the same time.");
            CraftPlannerSplitMinJobMinutes = config.Bind("CraftPlanner", "SplitMinJobMinutes", 10,
                "Shortest job a split may create, in minutes (1-240, default 10). A step is split only when each job would still run at least this long.");

            HomeOverflowEnabled = config.Bind("HomeOverflow", "Enabled", true,
                "When the station ECHO unloads at (usually the Home Station outpost) has no material storage left, unload at the nearest friendly full-service (non-outpost) station with room instead of parking. The fix for the vanilla autosell crash at outposts is always active.");
            HomeOverflowSkipReturnHomeWhenFull = config.Bind("HomeOverflow", "SkipReturnHomeWhenFull", true,
                "While the Home Station cannot take a full fleet cargo load, skip vanilla's idle 'return to home base' trip and look for work from the current station instead.");
            HomeOverflowVerboseLog = config.Bind("HomeOverflow", "VerboseLog", false,
                "Log every HomeOverflow decision instead of throttling repeats to once per minute.");
        }
    }
}
