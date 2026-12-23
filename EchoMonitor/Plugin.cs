using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using EchoMonitor.Patches;
using HarmonyLib;

namespace EchoMonitor
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        /// <summary>
        /// Adds an API route. The handler runs on an HTTP worker thread, not Unity's: anything that reads game objects
        /// must go through <see cref="RunOnMainThread{T}"/>, and only the finished result should be serialized here.
        /// </summary>
        public static void RegisterExtensionRoute(string method, string path, Func<string, string> handler)
        {
            Instance?._server?.RegisterRoute(method, path, handler);
        }

        public static void UnregisterExtensionRoute(string method, string path)
        {
            Instance?._server?.UnregisterRoute(method, path);
        }

        public static void BroadcastSseEvent(string eventName, string jsonData)
        {
            Instance?._server?.BroadcastEvent(eventName, jsonData);
        }

        public static T RunOnMainThread<T>(Func<T> func, int timeoutMs = 5000)
        {
            var disp = Instance?._dispatcher;
            if (disp == null) throw new InvalidOperationException("EchoMonitor dispatcher is not initialized.");
            return disp.Invoke(func, timeoutMs);
        }

        private Harmony _harmony;
        private EchoConfig _config;
        public static EchoConfig CurrentConfig => Instance?._config;
        private MainThreadDispatcher _dispatcher;
        private TelemetryCollector _collector;
        private StuckDetector _stuckDetector;
        private SessionManager _sessionManager;
        private KillTracker _killTracker;
        private BossKillTracker _bossKillTracker;
        private FieldReportTracker _fieldReportTracker;
        private HttpServer _server;
        private Process _botProcess;
        private bool _shutdownDone;

        private string _latestStateJson = "{\"inGame\":false,\"timestamp\":\"\",\"saveId\":\"\",\"sessionStartedAt\":\"\",\"sessionDurationHours\":0,\"echo\":null,\"crew\":null,\"droneBay\":null,\"hangarBay\":null,\"fleet\":null,\"alerts\":null,\"empire\":null,\"missionLog\":[],\"current\":null,\"baseline\":null,\"deltas\":null}";
        private readonly object _stateLock = new object();
        private int _jsonBuildInFlight;
        private float _nextSampleTime;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            _config = new EchoConfig(Config);

            if (!_config.Enabled.Value)
            {
                Log.LogInfo("EchoMonitor is disabled in config.");
                return;
            }

            // Requests are bound to the save that was loaded when they were queued (issue #44, H4).
            _dispatcher = new MainThreadDispatcher(() => Source.Player.GamePlayer.current);
            _collector = new TelemetryCollector();
            _sessionManager = new SessionManager(Paths.ConfigPath);
            _stuckDetector = new StuckDetector();
            _killTracker = new KillTracker();
            _bossKillTracker = new BossKillTracker(Paths.ConfigPath);
            _fieldReportTracker = new FieldReportTracker(Paths.ConfigPath);

            EchoPatches.OnPlayerEmergencyWarp = (poi, mission) =>
            {
                _stuckDetector.RecordEmergencyWarp(poi, mission);
                _bossKillTracker.RecordPlayerEmergencyWarp();
            };
            EchoPatches.OnMissionEvent = entry => _sessionManager.RecordMissionEvent(entry);
            EchoPatches.OnEmpireRefined = (item, amt) => _sessionManager.RecordEmpireRefined(item, amt);
            EchoPatches.OnEmpireProduced = (item, amt) => _sessionManager.RecordEmpireProduced(item, amt);
            EchoPatches.OnEmpireCrafted = (item, amt) => _sessionManager.RecordEmpireCrafted(item, amt);
            EchoPatches.OnEmpireTradeRun = (earned, spent, profit) => _sessionManager.RecordEmpireTradeRun(earned, spent, profit);
            EchoPatches.OnEmpireSale = credits => _sessionManager.RecordEmpireSale(credits);
            EchoPatches.OnEnemyKilled = kill => _killTracker.RecordKill(kill);
            EchoPatches.OnWaveSpawned = wave => _killTracker.RecordWave(wave);
            BossPatches.Tracker = _bossKillTracker;
            FieldPatches.Tracker = _fieldReportTracker;
            CratePatches.OnCrateObtained = (saveId, name, rarity, ilvl, count) =>
                _sessionManager.RecordLockedCrateObtained(saveId, name, rarity, ilvl, count);

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            Patches.InventoryTriggerPatches.Apply(_harmony);
            EchoPatches.Apply(_harmony);
            BossPatches.Apply(_harmony);
            FieldPatches.Apply(_harmony);
            CratePatches.Apply(_harmony);

            UnityEngine.Application.quitting += Shutdown;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

            _server = new HttpServer(
                _config,
                GetCachedOrLiveStateJson,
                () => _sessionManager.GetHistoryJson(),
                () => _sessionManager.GetMissionLogJson(),
                HandleGetDepots,
                HandleResetSession,
                HandleWarpSafeStation,
                HandleResetEcho,
                HandleToggleEcho,
                HandleAbandonMission,
                HandleWarpDefend,
                HandleDismissAlerts,
                HandleRelieveOutpost);

            _server.RegisterRoute("GET", "/api/kills", _ => _killTracker.GetKillsJson());
            _server.RegisterRoute("POST", "/api/kills/clear", _ => { _killTracker.Clear(); return "{\"ok\":true}"; });
            _server.RegisterRoute("GET", "/api/boss-kills", _ => _bossKillTracker.GetBossKillsListJson());
            _server.RegisterRoute("GET", "/api/boss-kills/detail", q => _bossKillTracker.GetBossKillDetailJson(q));
            _server.RegisterRoute("POST", "/api/boss-kills/delete", b => _bossKillTracker.DeleteBossKill(b));
            _server.RegisterRoute("GET", "/api/field-reports", _ => _fieldReportTracker.GetFieldReportsListJson());
            _server.RegisterRoute("GET", "/api/field-reports/detail", q => _fieldReportTracker.GetFieldReportDetailJson(q));
            _server.RegisterRoute("POST", "/api/field-reports/finalize", _ => _fieldReportTracker.FinalizeCurrentNowJson());
            _server.RegisterRoute("POST", "/api/field-reports/delete", b => _fieldReportTracker.DeleteFieldReport(b));

            try
            {
                _server.Start();
                if (_config.OpenBrowserOnStart.Value)
                {
                    string url = $"http://127.0.0.1:{_config.Port.Value}/";
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch (Exception ex) { Log.LogWarning($"Could not open browser: {ex.Message}"); }
                }

                if (_config.AutoLaunchBot.Value)
                {
                    TryLaunchCompanionBot();
                }
            }
            catch (Exception ex)
            {
                Log.LogError($"Failed to start EchoMonitor HTTP server: {ex}");
            }

            Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} is loaded!");
        }

        private void Update()
        {
            if (_dispatcher == null) return;

            _dispatcher.Drain();

            // Sample telemetry on the Unity main thread every ~1 second
            if (UnityEngine.Time.unscaledTime >= _nextSampleTime)
            {
                _nextSampleTime = UnityEngine.Time.unscaledTime + 1.0f;
                _bossKillTracker?.SampleActiveEncounterOnMainThread();
                _fieldReportTracker?.SampleOnMainThread();
                RefreshStateOnMainThread();
            }
        }

        private void OnApplicationQuit()
        {
            Shutdown();
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            Shutdown();
        }

        private void Shutdown()
        {
            if (_shutdownDone) return;
            _shutdownDone = true;

            try { UnityEngine.Application.quitting -= Shutdown; } catch { }
            try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }

            _fieldReportTracker?.FlushOnShutdown();

            _server?.Dispose();
            _server = null;

            StopCompanionBot();

            _harmony?.UnpatchSelf();
            _harmony = null;
        }

        private void StopCompanionBot()
        {
            var proc = _botProcess;
            _botProcess = null;
            if (proc == null) return;

            try
            {
                if (!proc.HasExited)
                {
                    // Give the bot a brief window to receive the SSE shutdown event,
                    // post its Discord clean-exit embed, and exit on its own.
                    if (!proc.WaitForExit(3000))
                    {
                        Log.LogWarning("EchoMonitorBot did not exit within 3s of shutdown; terminating.");
                        proc.Kill();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Error stopping EchoMonitorBot: {ex.Message}");
            }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        private void RefreshStateOnMainThread()
        {
            if (Interlocked.CompareExchange(ref _jsonBuildInFlight, 1, 0) != 0)
            {
                return;
            }

            LiveTelemetry telemetry;
            int intervalMinutes;
            try
            {
                telemetry = _collector.Collect(_stuckDetector);
                intervalMinutes = _config.SnapshotIntervalMinutes.Value;
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _jsonBuildInFlight, 0);
                Log.LogWarning($"Telemetry refresh error: {ex.Message}");
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    if (_shutdownDone) return;
                    string json = _sessionManager.BuildStateJson(telemetry, intervalMinutes);
                    lock (_stateLock)
                    {
                        _latestStateJson = json;
                    }
                }
                catch (Exception ex)
                {
                    Log?.LogWarning($"Telemetry JSON build error: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _jsonBuildInFlight, 0);
                }
            });
        }

        private string GetCachedOrLiveStateJson()
        {
            lock (_stateLock)
            {
                return _latestStateJson;
            }
        }

        private string HandleResetSession()
        {
            var telemetry = _dispatcher.Invoke(() => _collector.Collect(_stuckDetector), timeoutMs: 5000);
            if (telemetry == null || !telemetry.InGame || telemetry.Snapshot == null)
            {
                return JsonUtil.SerializeResetResponse(false, string.Empty, string.Empty);
            }

            var (saveId, startedAt) = _sessionManager.ResetSession(telemetry.Snapshot);
            string updated = _sessionManager.BuildStateJson(telemetry, _config.SnapshotIntervalMinutes.Value);
            lock (_stateLock)
            {
                _latestStateJson = updated;
            }
            return JsonUtil.SerializeResetResponse(true, saveId, startedAt);
        }

        private string HandleWarpSafeStation()
        {
            var res = _dispatcher.Invoke(() => RecoveryController.WarpToSafeStation(_stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleResetEcho()
        {
            var res = _dispatcher.Invoke(() => RecoveryController.ResetEcho(_stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleToggleEcho()
        {
            var res = _dispatcher.Invoke(() => RecoveryController.ToggleEcho(_stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleAbandonMission()
        {
            var res = _dispatcher.Invoke(() => RecoveryController.AbandonActiveMission(_stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleWarpDefend()
        {
            var res = _dispatcher.Invoke(() => RecoveryController.WarpToDefend(_stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleDismissAlerts()
        {
            _stuckDetector?.DismissAll();
            return "{\"ok\":true}";
        }

        private string HandleRelieveOutpost(string stationGuid)
        {
            var res = _dispatcher.Invoke(() => RecoveryController.RelieveOutpostStorage(stationGuid, _stuckDetector), timeoutMs: 5000);
            return JsonUtil.SerializeRecoveryResponse(res);
        }

        private string HandleGetDepots()
        {
            var res = _dispatcher.Invoke(() => TelemetryCollector.CollectStationInventories(), timeoutMs: 5000);
            return JsonUtil.SerializeDepotInventory(res);
        }

        private void TryLaunchCompanionBot()
        {
            try
            {
                var existing = Process.GetProcessesByName("EchoMonitorBot");
                if (existing != null && existing.Length > 0)
                {
                    Log.LogInfo("EchoMonitorBot is already running; skipping auto-launch.");
                    return;
                }

                string exePath = _config.BotExePath.Value?.Trim();
                if (string.IsNullOrEmpty(exePath))
                {
                    string pluginDir = Path.GetDirectoryName(Info.Location);
                    if (!string.IsNullOrEmpty(pluginDir))
                    {
                        exePath = Path.Combine(pluginDir, "EchoMonitorBot.exe");
                    }
                }

                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    Log.LogWarning($"AutoLaunchBot is enabled, but EchoMonitorBot.exe was not found at: {exePath}");
                    return;
                }

                int currentPid = Process.GetCurrentProcess().Id;
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--parent-pid {currentPid}",
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["ECHOMONITOR_PARENT_PID"] = currentPid.ToString();
                _botProcess = Process.Start(psi);
                Log.LogInfo($"Auto-launched EchoMonitorBot from {exePath}");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Failed to auto-launch EchoMonitorBot: {ex.Message}");
            }
        }
    }
}
