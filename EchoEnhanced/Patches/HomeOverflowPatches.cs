using System;
using System.Reflection;
using Behaviour.Gameplay;
using Behaviour.Item;
using Behaviour.Managers;
using Behaviour.Util;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.SpaceShip;
using UnityEngine;

namespace EchoEnhanced.Patches
{
    /// <summary>
    /// Keeps ECHO productive when the station it unloads at (usually the Home Station outpost)
    /// has no material storage left.
    ///
    /// Vanilla behaviour this works around:
    ///  1. IdleManager.TryDropCargoOf falls back to SellItemFromMaterials when storage is full and
    ///     autoSell is on. That method dereferences spaceStation.shopInventory unconditionally, and
    ///     player outposts have no shop, so it throws a NullReferenceException every activity tick.
    ///  2. Even without the crash, a full station just parks ECHO ("Material storage full") forever,
    ///     and the cargo-full trip always heads to the Home Station without checking for room.
    ///
    /// With HomeOverflow enabled, ECHO instead unloads at the nearest friendly full-service (non-outpost)
    /// station that still has material storage room.
    /// </summary>
    public static class HomeOverflowPatches
    {
        private const string CargoFullMessage = "@IdleTravelCargoFull";
        private const float LogThrottleSeconds = 60f;

        public static EchoEnhancedConfig Config;

        private static MethodInfo _shouldKeepInCargo;
        private static MethodInfo _travelToPoi;

        private static bool _restorePrioritizeHome;
        private static string _lastThrottledKey;
        private static float _lastThrottledAt = -999f;

        private static bool Enabled => Config != null && Config.HomeOverflowEnabled.Value;

        public static void Apply(Harmony harmony)
        {
            _shouldKeepInCargo = AccessTools.Method(typeof(IdleManager), "ShouldKeepInCargo",
                new[] { typeof(SpaceShipData), typeof(Inventory.InventoryItem) });
            _travelToPoi = AccessTools.Method(typeof(IdleManager), "TravelToPoi",
                new[] { typeof(MapPointOfInterest), typeof(string), typeof(object[]) });

            // Bug fix: applied regardless of the HomeOverflow toggle.
            PatchPrefix(harmony, "SellItemFromMaterials", new[] { typeof(SpaceStation), typeof(float) },
                nameof(SellItemFromMaterials_Prefix));

            if (_shouldKeepInCargo == null || _travelToPoi == null)
            {
                Plugin.Log?.LogWarning("[HomeOverflow] Could not find IdleManager.ShouldKeepInCargo / TravelToPoi; overflow diversion is disabled (the outpost autosell crash fix is still active).");
                return;
            }

            PatchPrefix(harmony, "TryDropCargo", new[] { typeof(SpaceStation) }, nameof(TryDropCargo_Prefix));
            PatchPrefix(harmony, "IdleTravelToSpaceStation", new[] { typeof(string), typeof(bool), typeof(Func<SpaceStation, bool>) },
                nameof(IdleTravelToSpaceStation_Prefix));

            var handleAtStation = AccessTools.Method(typeof(IdleManager), "HandleAtSpaceStation");
            if (handleAtStation != null)
            {
                harmony.Patch(handleAtStation,
                    prefix: new HarmonyMethod(typeof(HomeOverflowPatches), nameof(HandleAtSpaceStation_Prefix)),
                    finalizer: new HarmonyMethod(typeof(HomeOverflowPatches), nameof(HandleAtSpaceStation_Finalizer)));
            }
            else
            {
                Plugin.Log?.LogWarning("[HomeOverflow] Could not find IdleManager.HandleAtSpaceStation; ECHO may still make idle trips back to a full Home Station.");
            }

            Plugin.Log?.LogInfo("[HomeOverflow] Hooked IdleManager cargo unloading (full-storage diversion + outpost autosell crash fix).");
        }

        private static void PatchPrefix(Harmony harmony, string method, Type[] args, string prefix)
        {
            var target = AccessTools.Method(typeof(IdleManager), method, args);
            if (target == null)
            {
                Plugin.Log?.LogWarning($"[HomeOverflow] Could not find IdleManager.{method} to patch.");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(HomeOverflowPatches), prefix));
        }

        // ── 1. Crash fix ────────────────────────────────────────────────────────────

        /// <summary>
        /// Vanilla calls spaceStation.shopInventory.facility with no null check. Stations without any shop
        /// (player outposts) cannot sell, so report "nothing sold" and let vanilla fall through.
        /// </summary>
        private static bool SellItemFromMaterials_Prefix(SpaceStation spaceStation, ref bool __result)
        {
            if (spaceStation?.shopInventory != null) return true;

            __result = false;
            LogThrottled("nosell:" + spaceStation?.guid,
                $"[HomeOverflow] Skipped vanilla autosell at '{spaceStation?.name}': the station has no shop (prevents IdleManager.SellItemFromMaterials NRE).");
            return false;
        }

        // ── 2. Divert when docked at a full station ─────────────────────────────────

        private static bool TryDropCargo_Prefix(IdleManager __instance, SpaceStation ss, ref bool __result)
        {
            if (!Enabled) return true;
            try
            {
                var gp = GamePlayer.current;
                if (gp == null || ss?.materialStorage == null) return true;

                // A shop + autoSell lets vanilla free room by selling the cheapest material; keep that path.
                if (ss.shopInventory != null && gp.autopilotSettings.autoSell) return true;

                InventoryItemType blocked = FindBlockedMaterial(__instance, ss);
                if (blocked == null) return true;

                if (gp.autopilotSettings.noTravel || !Singleton<TravelManager>.Instance.CanWeTravel()) return true;

                float load = DepositableMaterialM3(__instance);
                SpaceStation target = FindOverflowStation(ss, load, blocked.m3);
                if (target == null)
                {
                    LogThrottled("notarget:" + ss.guid,
                        $"[HomeOverflow] '{ss.name}' material storage is full ({ss.materialStorage.spaceUsed:N0}/{ss.materialStorage.capacity:N0} m³) and no friendly full-service station with room was found; ECHO will wait.");
                    return true;
                }

                if (!(_travelToPoi.Invoke(__instance, new object[] { target, CargoFullMessage, Array.Empty<object>() }) is bool ok) || !ok)
                    return true;

                Plugin.Log?.LogInfo($"[HomeOverflow] '{ss.name}' material storage is full ({ss.materialStorage.spaceUsed:N0}/{ss.materialStorage.capacity:N0} m³); diverting {load:N0} m³ of fleet cargo to '{target.name}' ({target.system?.name}).");
                __result = true;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[HomeOverflow] TryDropCargo prefix error: {ex}");
                return true;
            }
        }

        // ── 3. Skip the trip home when the cargo would not fit ──────────────────────

        private static void IdleTravelToSpaceStation_Prefix(IdleManager __instance, string messageOverride,
            ref bool overrideClosests, ref Func<SpaceStation, bool> stationFilter)
        {
            if (!Enabled || messageOverride != CargoFullMessage) return;
            try
            {
                var gp = GamePlayer.current;
                SpaceStation home = gp?.homeStation;
                if (home?.materialStorage == null || !home.PlayerIsFriendly()) return;
                if (home.shopInventory != null && gp.autopilotSettings.autoSell) return;

                float load = DepositableMaterialM3(__instance);
                if (load <= 0f || !home.materialStorage.IsFull(load)) return;

                SpaceStation target = FindOverflowStation(home, load, 1f);
                if (target == null) return; // nowhere better: let vanilla head home and wait there

                // Route vanilla's own "closest station" search to the overflow station; the mission
                // station still wins if it qualifies.
                Func<SpaceStation, bool> existing = stationFilter;
                float need = target.materialStorage.IsFull(load) ? 1f : load;
                stationFilter = s => (existing == null || existing(s)) && IsOverflowCandidate(s, home, need);
                overrideClosests = true;

                Plugin.Log?.LogInfo($"[HomeOverflow] Cargo full but Home Station '{home.name}' cannot take {load:N0} m³ ({home.materialStorage.spaceUsed:N0}/{home.materialStorage.capacity:N0} m³); unloading at '{target.name}' ({target.system?.name}) instead.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[HomeOverflow] IdleTravelToSpaceStation prefix error: {ex}");
            }
        }

        // ── 4. Don't idle back to a Home Station that can't absorb a full load ──────

        private static void HandleAtSpaceStation_Prefix()
        {
            _restorePrioritizeHome = false;
            if (!Enabled || !Config.HomeOverflowSkipReturnHomeWhenFull.Value) return;
            try
            {
                var gp = GamePlayer.current;
                SpaceStation home = gp?.homeStation;
                if (home?.materialStorage == null || !gp.autopilotSettings.prioritizeHomestation) return;
                if (ReferenceEquals(MapPointOfInterest.current, home)) return;
                if (home.shopInventory != null && gp.autopilotSettings.autoSell) return;

                float fleetCapacity = 0f;
                foreach (SpaceShipData cargoShip in gp.GetCargoShips())
                    fleetCapacity += cargoShip?.cargoCapacity ?? 0f;
                if (fleetCapacity <= 0f || !home.materialStorage.IsFull(fleetCapacity)) return;

                gp.autopilotSettings.prioritizeHomestation = false;
                _restorePrioritizeHome = true;
                LogThrottled("skiphome:" + home.guid,
                    $"[HomeOverflow] Not returning to Home Station '{home.name}': it cannot take a full fleet load ({home.materialStorage.spaceUsed:N0}/{home.materialStorage.capacity:N0} m³, fleet cargo {fleetCapacity:N0} m³).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[HomeOverflow] HandleAtSpaceStation prefix error: {ex}");
            }
        }

        private static Exception HandleAtSpaceStation_Finalizer(Exception __exception)
        {
            if (_restorePrioritizeHome)
            {
                _restorePrioritizeHome = false;
                var settings = GamePlayer.current?.autopilotSettings;
                if (settings != null) settings.prioritizeHomestation = true;
            }
            return __exception;
        }

        // ── Helpers ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Mirrors IdleManager.TryDropCargo/TryDropCargoOf: returns the material vanilla would try to
        /// deposit next if the station cannot fit even one unit of it, otherwise null.
        /// </summary>
        private static InventoryItemType FindBlockedMaterial(IdleManager idle, SpaceStation ss)
        {
            foreach (SpaceShipData cargoShip in GamePlayer.current.GetCargoShips())
            {
                if (cargoShip?.cargo?.items == null) continue;
                foreach (Inventory.InventoryItem stack in cargoShip.cargo.items)
                {
                    if (stack?.item == null || ShouldKeepInCargo(idle, cargoShip, stack)) continue;
                    if (stack.item.CanGoInMaterials())
                        return ss.materialStorage.IsFull(stack.item.m3) ? stack.item : null;
                    if (stack.item.CanGoInArmory())
                        return null;
                }
            }
            return null;
        }

        private static float DepositableMaterialM3(IdleManager idle)
        {
            float total = 0f;
            foreach (SpaceShipData cargoShip in GamePlayer.current.GetCargoShips())
            {
                if (cargoShip?.cargo?.items == null) continue;
                foreach (Inventory.InventoryItem stack in cargoShip.cargo.items)
                {
                    if (stack?.item == null || !stack.item.CanGoInMaterials()) continue;
                    if (ShouldKeepInCargo(idle, cargoShip, stack)) continue;
                    total += stack.spaceRequired;
                }
            }
            return total;
        }

        private static bool ShouldKeepInCargo(IdleManager idle, SpaceShipData cargoShip, Inventory.InventoryItem stack)
        {
            return _shouldKeepInCargo.Invoke(idle, new object[] { cargoShip, stack }) is bool keep && keep;
        }

        /// <summary>
        /// Nearest (fewest jumps, then distance) friendly full-service station with room for the whole
        /// load, falling back to one that can at least take <paramref name="minM3"/>.
        /// Uses vanilla TravelManager.FindClosestStation, which already excludes hostile, hidden,
        /// under-attack and undockable stations.
        /// </summary>
        private static SpaceStation FindOverflowStation(SpaceStation exclude, float loadM3, float minM3)
        {
            var travel = Singleton<TravelManager>.Instance;
            if (travel == null) return null;

            if (loadM3 > minM3 && travel.FindClosestStation(s => IsOverflowCandidate(s, exclude, loadM3)) is SpaceStation full)
                return full;
            return travel.FindClosestStation(s => IsOverflowCandidate(s, exclude, Mathf.Max(minM3, 1f))) as SpaceStation;
        }

        private static bool IsOverflowCandidate(SpaceStation s, SpaceStation exclude, float requiredM3)
        {
            return s != null
                && !ReferenceEquals(s, exclude)
                && !(s is PlayerStation)
                && s.materialStorage != null
                && !s.materialStorage.IsFull(requiredM3);
        }

        private static void LogThrottled(string key, string message)
        {
            float now = Time.realtimeSinceStartup;
            if (key == _lastThrottledKey && now - _lastThrottledAt < LogThrottleSeconds && !(Config?.HomeOverflowVerboseLog.Value ?? false))
                return;
            _lastThrottledKey = key;
            _lastThrottledAt = now;
            Plugin.Log?.LogInfo(message);
        }
    }
}
