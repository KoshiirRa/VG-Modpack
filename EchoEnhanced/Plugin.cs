using System;
using BepInEx;
using BepInEx.Logging;
using Behaviour.Managers;
using Behaviour.UI.Spacestation;
using EchoEnhanced.AspectExtraction;
using EchoEnhanced.AutoBuy;
using EchoEnhanced.AutoFavorite;
using EchoEnhanced.AutoSell;
using EchoEnhanced.CraftPlanner.Game;
using EchoEnhanced.CrossSystemAutopilot;
using EchoEnhanced.Exploration;
using EchoEnhanced.DroneLoadouts;
using EchoEnhanced.GlobalDepots;
using EchoEnhanced.NaturalLanguage;
using EchoEnhanced.Patches;
using EchoEnhanced.ShoppingTours;
using HarmonyLib;
using LightJson;
using Source.Player;

namespace EchoEnhanced
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency("EchoMonitor", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log { get; private set; }

        private Harmony _harmony;
        private EchoEnhancedConfig _config;
        private AutoFavoriteEngine _autoFavorite;
        private AutoSellEngine _autoSell;
        private AutoBuyEngine _autoBuy;
        private AspectExtractionEngine _aspects;
        private CrossSystemPoiFinder _crossSystemFinder;
        private AutoExplorer _autoExplorer;
        private DroneLoadoutEngine _droneLoadouts;
        private DroneLoadoutOverlay _droneOverlay;
        private GlobalDepotsEngine _globalDepots;
        private DirectLlmClient _directLlm;
        private NaturalLanguageRuleEngine _nlRules;
        private ShoppingTourEngine _shoppingTours;
        private CraftPlannerEngine _craftPlanner;
        private CraftPlannerOverlay _craftOverlay;
        private CraftOrderEngine _craftOrders;
        private GamePlayer _lastScannedPlayer;
        private Source.Galaxy.POI.SpaceStation _lastDockedShopStation;
        private Source.Galaxy.POI.SpaceStation _lastDockedAnyStation;

        private void Awake()
        {
            Log = Logger;
            _config = new EchoEnhancedConfig(Config);

            if (!_config.Enabled.Value)
            {
                Log.LogInfo("EchoEnhanced is disabled in config.");
                return;
            }

            _autoFavorite = new AutoFavoriteEngine(_config, Paths.ConfigPath);
            _autoSell = new AutoSellEngine(_config, _autoFavorite, Paths.ConfigPath);
            _autoBuy = new AutoBuyEngine(_config, Paths.ConfigPath);
            _aspects = new AspectExtractionEngine(_config, Paths.ConfigPath);
            _crossSystemFinder = new CrossSystemPoiFinder(_config, Config);
            _autoExplorer = new AutoExplorer(_config, Config);
            _droneLoadouts = new DroneLoadoutEngine(_config, Paths.ConfigPath);
            _droneOverlay = new DroneLoadoutOverlay(_droneLoadouts, _config);
            _globalDepots = new GlobalDepotsEngine(_config, Paths.ConfigPath);
            _directLlm = new DirectLlmClient(Paths.ConfigPath);
            _nlRules = new NaturalLanguageRuleEngine(_directLlm, _autoFavorite, _autoSell, _autoBuy);
            _shoppingTours = new ShoppingTourEngine(_config, _directLlm, _autoBuy, _autoExplorer);
            _craftPlanner = new CraftPlannerEngine(_config);
            _craftOrders = new CraftOrderEngine(_config, _craftPlanner);
            _craftPlanner.DraftFactory = plan => _craftOrders.CreateDraft(plan);
            _craftPlanner.StartWouldQueue = () => _craftOrders.WouldQueue;
            _craftOverlay = new CraftPlannerOverlay(_craftPlanner, _config, _craftOrders);

            InventoryPatches.AutoFavorite = _autoFavorite;
            InventoryPatches.AutoSell = _autoSell;
            DroneLoadoutPatches.Engine = _droneLoadouts;
            CrossSystemAutopilotPatches.Finder = _crossSystemFinder;
            ExplorationPatches.Explorer = _autoExplorer;
            InventoryPatches.Aspects = _aspects;
            AspectExtractionPatches.Engine = _aspects;
            ShoppingTourPatches.Engine = _shoppingTours;
            CraftPlannerPatches.Config = _config;
            CraftPlannerPatches.Overlay = _craftOverlay;
            CraftOrderPatches.Engine = _craftOrders;
            HomeOverflowPatches.Config = _config;

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            InventoryPatches.Apply(_harmony);
            ShoppingTourPatches.Apply(_harmony);
            DroneLoadoutPatches.Apply(_harmony);
            CrossSystemAutopilotPatches.Apply(_harmony);
            ExplorationPatches.Apply(_harmony);
            AspectExtractionPatches.Apply(_harmony);
            GlobalDepotsPatches.Apply(_harmony);
            CraftPlannerPatches.Apply(_harmony);
            CraftOrderPatches.Apply(_harmony);
            HomeOverflowPatches.Apply(_harmony);

            RegisterEchoMonitorRoutes();

            Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} is loaded! AutoFavorite: {_autoFavorite.RulesPath} | AutoSell: {_autoSell.RulesPath} | AutoBuy: {_autoBuy.RulesPath} | DroneLoadouts: {_droneLoadouts.StorePath}");
        }

        private void RegisterEchoMonitorRoutes()
        {
            // Every engine status reads live game objects (stations, skills, unlocks), so the whole object is built on
            // Unity's thread and only serialized here on the HTTP worker (issue #44, M3).
            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/status", _ => StatusSnapshot.Serialize(
                () => new JsonObject
                {
                    { "installed", true },
                    { "version", MyPluginInfo.PLUGIN_VERSION },
                    { "autoFavorite", _autoFavorite.GetStatusObject() },
                    { "autoSell", _autoSell.GetStatusObject() },
                    { "autoBuy", _autoBuy.GetStatusObject() },
                    { "aspectExtraction", _aspects.GetStatusObject() },
                    { "crossSystem", _crossSystemFinder.GetStatusObject() },
                    { "exploration", _autoExplorer.GetStatusObject() },
                    { "droneLoadouts", _droneLoadouts.GetStatusObject() },
                    { "globalDepots", _globalDepots.GetStatusObject() },
                    { "aiSearch", _nlRules.GetStatusObject() },
                    { "shoppingTour", _shoppingTours.GetStatusObject() },
                    { "craftPlanner", _craftPlanner.GetStatusObject() },
                    { "craftOrder", _craftOrders.StatusObject() }
                },
                build => EchoMonitor.Plugin.RunOnMainThread(build, 5000),
                ex => new JsonObject
                {
                    { "installed", true },
                    { "version", MyPluginInfo.PLUGIN_VERSION },
                    { "busy", true },
                    { "error", "The game did not answer in time (loading or changing saves?). Try again." }
                }));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/crosssystem/config",
                body => _crossSystemFinder.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/explore",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => new JsonObject { { "ok", true }, { "exploration", _autoExplorer.GetStatusObject() } }.ToString(), 5000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/explore/config",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _autoExplorer.UpdateConfigJson(body), 5000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/explore/start",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => _autoExplorer.StartDedicatedRunJson(), 5000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/explore/stop",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => _autoExplorer.StopDedicatedRunJson("Stopped from Web UI"), 5000));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/autofav/rules",
                _ => _autoFavorite.GetRulesJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autofav/rules",
                body => _autoFavorite.SaveRulesJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autofav/config",
                body => _autoFavorite.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/autofav/catalog",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => _autoFavorite.GetCatalogJson(), 5000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autofav/preview",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _autoFavorite.PreviewRuleJson(body), 10000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autofav/scan", _ =>
            {
                try
                {
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _autoFavorite.ScanAllPlayerInventories(manual: true), 10000);
                    return new JsonObject
                    {
                        { "ok", true },
                        { "matched", res.Matched },
                        { "itemsScanned", res.ItemsScanned },
                        { "inventoriesScanned", res.InventoriesScanned },
                        { "alreadyFavourited", res.AlreadyFavourited },
                        { "unfavourited", res.Unfavourited },
                        { "dryRun", res.DryRun }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject
                    {
                        { "ok", false },
                        { "error", ex.Message }
                    }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/autosell/rules",
                _ => _autoSell.GetRulesJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autosell/rules",
                body => _autoSell.SaveRulesJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autosell/config",
                body => _autoSell.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autosell/preview",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _autoSell.PreviewRuleJson(body), 10000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autosell/scan", _ =>
            {
                try
                {
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _autoSell.ScanAllPlayerInventories(manual: true), 10000);
                    return new JsonObject
                    {
                        { "ok", true },
                        { "matched", res.Matched },
                        { "sold", res.Sold },
                        { "creditsEarned", (double)res.CreditsEarned },
                        { "itemsScanned", res.ItemsScanned },
                        { "inventoriesScanned", res.InventoriesScanned },
                        { "skippedFavourited", res.SkippedFavourited },
                        { "dryRun", res.DryRun }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject
                    {
                        { "ok", false },
                        { "error", ex.Message }
                    }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/autobuy/rules",
                _ => _autoBuy.GetRulesJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autobuy/rules",
                body => _autoBuy.SaveRulesJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autobuy/config",
                body => _autoBuy.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autobuy/preview",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _autoBuy.PreviewRuleJson(body), 10000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/autobuy/scan", _ =>
            {
                try
                {
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _autoBuy.ScanDockedStore(manual: true), 10000);
                    return new JsonObject
                    {
                        { "ok", true },
                        { "dockedWithStore", res.DockedWithStore },
                        { "stationName", res.StationName },
                        { "itemsScanned", res.ItemsScanned },
                        { "matched", res.Matched },
                        { "bought", res.Bought },
                        { "creditsSpent", (double)res.CreditsSpent },
                        { "dryRun", res.DryRun }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject
                    {
                        { "ok", false },
                        { "error", ex.Message }
                    }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/aspects",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => _aspects.GetAspectsJson(), 5000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/aspects/desired",
                body => _aspects.SaveDesiredJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/aspects/config",
                body => _aspects.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/aspects/run", _ =>
            {
                try
                {
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _aspects.RunNow(), 10000);
                    return new JsonObject
                    {
                        { "ok", true },
                        { "ran", res.Ran },
                        { "message", res.Message },
                        { "planned", res.Planned },
                        { "extracted", res.Extracted },
                        { "creditsSpent", (double)res.CreditsSpent },
                        { "dryRun", res.DryRun }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/drones/store",
                _ => _droneLoadouts.GetStoreJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/drones/config",
                body => _droneLoadouts.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/drones/apply", body =>
            {
                try
                {
                    var parsed = LightJson.Serialization.JsonReader.Parse(body ?? "{}");
                    string preset = parsed.IsJsonObject && parsed.AsJsonObject["preset"].IsString ? parsed.AsJsonObject["preset"].AsString : string.Empty;
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _droneLoadouts.ApplyPreset(preset, "Web UI"), 5000);
                    return new JsonObject
                    {
                        { "ok", res.Ok },
                        { "preset", res.PresetName },
                        { "message", res.Message },
                        { "shipsUpdated", res.ShipsUpdated },
                        { "slotsChanged", res.SlotsChanged },
                        { "lockedDronesSkipped", res.LockedDronesSkipped }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/drones/capture", body =>
            {
                try
                {
                    var parsed = LightJson.Serialization.JsonReader.Parse(body ?? "{}");
                    string preset = parsed.IsJsonObject && parsed.AsJsonObject["preset"].IsString ? parsed.AsJsonObject["preset"].AsString : string.Empty;
                    var res = EchoMonitor.Plugin.RunOnMainThread(() => _droneLoadouts.CaptureCurrentFleetAsPreset(preset), 5000);
                    return new JsonObject
                    {
                        { "ok", res.Ok },
                        { "preset", res.PresetName },
                        { "message", res.Message },
                        { "shipsUpdated", res.ShipsUpdated }
                    }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
                }
            });

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/drones/delete", body =>
            {
                try
                {
                    var parsed = LightJson.Serialization.JsonReader.Parse(body ?? "{}");
                    string preset = parsed.IsJsonObject && parsed.AsJsonObject["preset"].IsString ? parsed.AsJsonObject["preset"].AsString : string.Empty;
                    bool ok = _droneLoadouts.DeletePreset(preset);
                    return new JsonObject { { "ok", ok }, { "preset", preset } }.ToString();
                }
                catch (Exception ex)
                {
                    return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
                }
            });


            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/nl/config",
                _ => new JsonObject { { "ok", true }, { "llm", _directLlm.GetConfigSummaryObject() } }.ToString());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/config",
                body => _directLlm.SaveConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/rule/parse",
                body => _nlRules.ParseRuleJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/rule/confirm",
                body => _nlRules.ConfirmDraftJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/rule/cancel",
                body => _nlRules.CancelDraftJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/nl/tour",
                _ => _shoppingTours.GetStatusJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/tour/parse",
                body => _shoppingTours.ParseTourJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/tour/confirm",
                body => _shoppingTours.ConfirmTourJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/tour/cancel",
                body => _shoppingTours.CancelTourJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/nl/tour/abort",
                _ => _shoppingTours.AbortTourJson("Aborted by user."));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/globaldepots/rules",
                _ => _globalDepots.GetRulesJson());

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/globaldepots/rules",
                body => _globalDepots.SaveRulesJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/globaldepots/config",
                body => _globalDepots.UpdateConfigJson(body));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/globaldepots/catalog",
                _ => EchoMonitor.Plugin.RunOnMainThread(() => _globalDepots.GetCatalogJson(), 5000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/globaldepots/preview",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _globalDepots.PreviewRuleJson(body), 10000));

            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/globaldepots/run",
                body => EchoMonitor.Plugin.RunOnMainThread(() => _globalDepots.RunJson(body), 10000));

            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/globaldepots/log",
                _ => _globalDepots.GetLogJson());

            // Craft planner (read-only): catalogue and plan read live game state on the main thread.
            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/craftplanner/catalog",
                _ => SafeMainThread(() => _craftPlanner.GetCatalogJson(), 10000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftplanner/plan",
                body => SafeMainThread(() => _craftPlanner.PlanJson(body), 15000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftplanner/config",
                body => _craftPlanner.UpdateConfigJson(body));
            EchoMonitor.Plugin.RegisterExtensionRoute("GET", "/api/enhanced/craftorders",
                _ => SafeMainThread(() => _craftOrders.OrdersJson(), 10000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftorders/start",
                body => SafeMainThread(() => _craftOrders.StartJson(body), 20000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftorders/stop",
                _ => SafeMainThread(() => _craftOrders.StopJson(), 10000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftorders/resume",
                _ => SafeMainThread(() => _craftOrders.ResumeJson(), 20000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftorders/queue/remove",
                body => SafeMainThread(() => _craftOrders.RemoveQueuedJson(body), 10000));
            EchoMonitor.Plugin.RegisterExtensionRoute("POST", "/api/enhanced/craftorders/queue/pause",
                _ => SafeMainThread(() => _craftOrders.PauseQueueJson(), 10000));

            Log.LogInfo("[EchoEnhanced] Registered /api/enhanced/* routes with EchoMonitor HTTP server.");
        }

        private static string SafeMainThread(Func<string> func, int timeoutMs)
        {
            try
            {
                return EchoMonitor.Plugin.RunOnMainThread(func, timeoutMs);
            }
            catch (Exception ex)
            {
                return new JsonObject { { "ok", false }, { "error", ex.Message } }.ToString();
            }
        }

        private void Update()
        {
            if (_autoFavorite == null || !_config.Enabled.Value) return;

            try
            {
                if (_config.RescanHotkey.Value.IsDown())
                {
                    Log.LogInfo("[AutoFavorite] Manual rescan triggered via hotkey.");
                    _autoFavorite.ScanAllPlayerInventories(manual: true);
                }

                if (_autoSell != null && _config.AutoSellScanHotkey.Value.IsDown())
                {
                    Log.LogInfo("[AutoSell] Manual scan triggered via hotkey.");
                    _autoSell.ScanAllPlayerInventories(manual: true);
                }

                if (_autoBuy != null && _config.AutoBuyScanHotkey.Value.IsDown())
                {
                    Log.LogInfo("[AutoBuy] Manual store scan triggered via hotkey.");
                    _autoBuy.ScanDockedStore(manual: true);
                }

                if (_droneLoadouts != null && _config.DroneLoadoutsEnabled.Value)
                {
                    if (_config.DroneLoadoutUiHotkey.Value.IsDown() && _droneOverlay != null)
                    {
                        _droneOverlay.Visible = !_droneOverlay.Visible;
                    }
                    else if (_config.DroneCombatHotkey.Value.IsDown())
                    {
                        _droneLoadouts.ApplyPreset(_droneLoadouts.Store.EchoBindings.CombatPreset, "Hotkey: Combat");
                    }
                    else if (_config.DroneSalvageHotkey.Value.IsDown())
                    {
                        _droneLoadouts.ApplyPreset(_droneLoadouts.Store.EchoBindings.SalvagePreset, "Hotkey: Salvage");
                    }
                    else if (_config.DroneMiningHotkey.Value.IsDown())
                    {
                        _droneLoadouts.ApplyPreset(_droneLoadouts.Store.EchoBindings.MiningPreset, "Hotkey: Mining");
                    }
                }

                if (_craftOverlay != null && _config.CraftPlannerEnabled.Value && _config.CraftPlannerOverlayHotkey.Value.IsDown())
                {
                    _craftOverlay.Toggle();
                }

                _autoSell?.ProcessPendingQueue();
                _aspects?.Tick(UnityEngine.Time.unscaledDeltaTime);
                _globalDepots?.Tick();
                _shoppingTours?.Tick();
                // Always ticked: with the planner or orders off it starts nothing, keeps tracking paid work and pauses the order.
                _craftOrders?.Tick();
                EchoEnhanced.CraftPlanner.Game.CraftPerf.Report();

                if (_autoExplorer != null)
                {
                    _autoExplorer.TickState();
                    if (_config.ExploreToggleHotkey.Value.IsDown())
                    {
                        _autoExplorer.ToggleDedicatedRun();
                    }
                }

                // Automatically run Auto-Sell and Auto-Buy when docking at a SpaceStation with a store
                var dockedShopStation = AutoSellEngine.GetDockedShopStation();
                if (dockedShopStation != null && !ReferenceEquals(dockedShopStation, _lastDockedShopStation))
                {
                    _lastDockedShopStation = dockedShopStation;
                    if (_config.AutoSellEnabled.Value)
                    {
                        Log.LogInfo($"[AutoSell] Docked at {dockedShopStation.name} (store available) — scanning for Auto-Sell matches.");
                        _autoSell?.ScanAllPlayerInventories();
                    }
                    if (_config.AutoBuyEnabled.Value)
                    {
                        Log.LogInfo($"[AutoBuy] Docked at {dockedShopStation.name} (store available) — scanning store for Auto-Buy matches.");
                        _autoBuy?.ScanDockedStore();
                    }
                }
                else if (dockedShopStation == null)
                {
                    _lastDockedShopStation = null;
                }

                var dockedAnyStation = SpaceStationInterior.instance != null
                    ? (Source.Galaxy.MapPointOfInterest.current as Source.Galaxy.POI.SpaceStation)
                    : null;
                if (dockedAnyStation != null) _shoppingTours?.ObserveDockedStation(dockedAnyStation);
                if (dockedAnyStation != null && !ReferenceEquals(dockedAnyStation, _lastDockedAnyStation))
                {
                    _lastDockedAnyStation = dockedAnyStation;
                    _autoExplorer?.OnDockedAtStation(dockedAnyStation);
                }
                else if (dockedAnyStation == null)
                {
                    _lastDockedAnyStation = null;
                }

                _droneLoadouts?.TickFleetAutoDeploy();

                if (_config.AutoFavoriteScanOnLoad.Value || _config.AutoSellScanOnLoad.Value)
                {
                    var gp = GamePlayer.current;
                    bool inGame = gp != null
                        && (GameplayManager.initialized || SpaceStationInterior.instance != null)
                        && gp.elapsedTime > 0.0;

                    if (inGame && !ReferenceEquals(gp, _lastScannedPlayer))
                    {
                        _lastScannedPlayer = gp;
                        if (_config.AutoFavoriteScanOnLoad.Value)
                        {
                            _autoFavorite.ScanAllPlayerInventories();
                        }
                        if (_config.AutoSellScanOnLoad.Value)
                        {
                            _autoSell?.ScanAllPlayerInventories();
                        }
                    }
                    else if (!inGame)
                    {
                        _lastScannedPlayer = null;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogError($"[EchoEnhanced] Update error: {ex}");
            }
        }

        private void OnGUI()
        {
            if (_droneOverlay != null && _config != null && _config.Enabled.Value && _config.DroneLoadoutsEnabled.Value)
            {
                _droneOverlay.Draw();
            }
            if (_craftOverlay != null && _config != null && _config.Enabled.Value && _config.CraftPlannerEnabled.Value)
            {
                _craftOverlay.Draw();
            }
        }

        private void OnDestroy()
        {
            try
            {
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/status");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/autofav/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autofav/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autofav/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/autofav/catalog");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autofav/preview");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autofav/scan");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/autosell/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autosell/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autosell/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autosell/preview");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autosell/scan");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/autobuy/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autobuy/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autobuy/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autobuy/preview");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/autobuy/scan");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/aspects");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/aspects/desired");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/aspects/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/aspects/run");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/drones/store");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/drones/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/drones/apply");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/drones/capture");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/drones/delete");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/globaldepots/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/globaldepots/rules");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/globaldepots/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/globaldepots/catalog");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/globaldepots/preview");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/globaldepots/run");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/globaldepots/log");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/crosssystem/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/explore");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/explore/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/explore/start");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/explore/stop");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/nl/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/rule/parse");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/rule/confirm");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/rule/cancel");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/nl/tour");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/tour/parse");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/tour/confirm");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/tour/cancel");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/nl/tour/abort");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/craftplanner/catalog");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftplanner/plan");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftplanner/config");
                EchoMonitor.Plugin.UnregisterExtensionRoute("GET", "/api/enhanced/craftorders");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftorders/start");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftorders/stop");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftorders/resume");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftorders/queue/remove");
                EchoMonitor.Plugin.UnregisterExtensionRoute("POST", "/api/enhanced/craftorders/queue/pause");
                _harmony?.UnpatchSelf();
            }
            catch { }
        }
    }
}
