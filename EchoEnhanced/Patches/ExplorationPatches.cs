using System;
using System.Reflection;
using Behaviour.Gameplay;
using Behaviour.Managers;
using Behaviour.UI.Spacestation;
using Behaviour.Util;
using EchoEnhanced.Exploration;
using HarmonyLib;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;

namespace EchoEnhanced.Patches
{
    public static class ExplorationPatches
    {
        public static AutoExplorer Explorer { get; set; }

        private static MethodInfo _travelToPoiMethod;
        private static MethodInfo _handleTravelInProgressMethod;
        private static MethodInfo _setActivityDelayMethod;
        private static MethodInfo _requestDockingMethod;
        private static MethodInfo _homeStationIsUsableMethod;
        private static MethodInfo _updateActivityMethod;

        public static void Apply(Harmony harmony)
        {
            _travelToPoiMethod = AccessTools.Method(
                typeof(IdleManager),
                "TravelToPoi",
                new[] { typeof(MapPointOfInterest), typeof(string), typeof(object[]) });
            _handleTravelInProgressMethod = AccessTools.Method(typeof(IdleManager), "HandleTravelInProgress", Type.EmptyTypes);
            _setActivityDelayMethod = AccessTools.Method(typeof(IdleManager), "SetActivityDelay", Type.EmptyTypes);
            _requestDockingMethod = AccessTools.Method(typeof(IdleManager), "RequestDocking", Type.EmptyTypes);
            _homeStationIsUsableMethod = AccessTools.Method(typeof(IdleManager), "HomeStationIsUsable", Type.EmptyTypes);
            _updateActivityMethod = AccessTools.Method(
                typeof(IdleManager),
                "UpdateActivity",
                new[] { typeof(string), typeof(object[]) });

            MethodInfo findActivity = AccessTools.Method(typeof(IdleManager), "FindActivity", Type.EmptyTypes);
            if (findActivity != null)
            {
                harmony.Patch(
                    findActivity,
                    prefix: new HarmonyMethod(typeof(ExplorationPatches), nameof(FindActivity_Prefix)));
            }
            else
            {
                Plugin.Log?.LogWarning("[Explore] Could not locate IdleManager.FindActivity.");
            }

            MethodInfo findForEquip = AccessTools.Method(typeof(IdleManager), "FindActivityForEquipment", Type.EmptyTypes);
            if (findForEquip != null)
            {
                harmony.Patch(
                    findForEquip,
                    postfix: new HarmonyMethod(typeof(ExplorationPatches), nameof(FindActivityForEquipment_Postfix)));
            }
            else
            {
                Plugin.Log?.LogWarning("[Explore] Could not locate IdleManager.FindActivityForEquipment.");
            }
        }

        private static bool FindActivity_Prefix(IdleManager __instance)
        {
            if (Explorer == null || !Explorer.IsDedicatedRunActive || _travelToPoiMethod == null || ShoppingTourPatches.TourActive)
            {
                return true;
            }

            try
            {
                _setActivityDelayMethod?.Invoke(__instance, null);

                if (_handleTravelInProgressMethod != null && _handleTravelInProgressMethod.Invoke(__instance, null) is bool traveling && traveling)
                {
                    return false;
                }

                var gp = GamePlayer.current;
                if (gp?.autopilotSettings != null && gp.autopilotSettings.noTravel)
                {
                    Explorer.StopDedicatedRunJson("ECHO 'No Travel' is enabled");
                    return true;
                }

                // If we arrived at a friendly SpaceStation, dock first so Auto-Sell/Auto-Buy/Warp Fuel top-off run.
                var activeShip = GameplayManager.Instance?.spaceShip;
                if (MapPointOfInterest.current is SpaceStation ss
                    && ss.PlayerIsFriendly()
                    && (activeShip == null || ss.DockingAvailableFor(activeShip)))
                {
                    if (SpaceStationInterior.instance == null)
                    {
                        if (Explorer.ShouldWaitAtDockedStation(ss))
                        {
                            _requestDockingMethod?.Invoke(__instance, null);
                            return false;
                        }
                    }
                    else
                    {
                        if (Explorer.ShouldWaitAtDockedStation(ss))
                        {
                            return false;
                        }

                        // Wait briefly if ship is actively repairing at the station
                        var ship = gp?.currentSpaceShip;
                        if (ship != null && (ship.currentHullHP < ship.maxHullHP || ship.currentArmorHP < ship.maxArmorHP))
                        {
                            _updateActivityMethod?.Invoke(__instance, new object[] { "@IdleWaitRepairs", Array.Empty<object>() });
                            return false;
                        }
                    }
                }

                if (Explorer.TrySelectNextExplorationTarget(out var targetPoi, out var targetSystem, out _, out _))
                {
                    _travelToPoiMethod.Invoke(__instance, new object[]
                    {
                        targetPoi,
                        $"Exploring {targetSystem.name}",
                        Array.Empty<object>()
                    });
                    return false;
                }

                // No eligible unvisited systems remain — finish Dedicated Run cleanly
                Explorer.StopDedicatedRunJson("All eligible systems discovered");
                if (Explorer.ReturnHomeOnComplete
                    && _homeStationIsUsableMethod?.Invoke(null, null) is bool homeUsable && homeUsable
                    && gp?.homeStation != null
                    && !ReferenceEquals(gp.homeStation, MapPointOfInterest.current))
                {
                    _travelToPoiMethod.Invoke(__instance, new object[]
                    {
                        gp.homeStation,
                        "@IdleReturnToHomeBase",
                        Array.Empty<object>()
                    });
                }
                else
                {
                    _updateActivityMethod?.Invoke(__instance, new object[] { "@IdleNothingToDo", Array.Empty<object>() });
                }

                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[Explore] Error in FindActivity_Prefix: {ex}");
                return true;
            }
        }

        private static void FindActivityForEquipment_Postfix(IdleManager __instance)
        {
            if (Explorer == null || Explorer.IsDedicatedRunActive || !Explorer.IsPassiveFallbackEnabled() || _travelToPoiMethod == null)
            {
                return;
            }

            try
            {
                var travel = Singleton<TravelManager>.Instance;
                var gp = GamePlayer.current;
                if (travel == null || gp == null) return;

                // Only trigger passive exploration when ECHO found nothing else to do:
                // either not traveling at all, or falling back to homeStation with no active activity.
                bool idleNoTravel = !travel.TravelActive() && gp.waypoints.Count == 0;
                bool idleReturnHome = travel.TravelActive()
                    && gp.homeStation != null
                    && ReferenceEquals(travel.targetPoi, gp.homeStation);

                if (!idleNoTravel && !idleReturnHome)
                {
                    return;
                }

                if (Explorer.TrySelectNextExplorationTarget(out var targetPoi, out var targetSystem, out _, out _))
                {
                    _travelToPoiMethod.Invoke(__instance, new object[]
                    {
                        targetPoi,
                        $"Exploring {targetSystem.name} (Passive)",
                        Array.Empty<object>()
                    });
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[Explore] Error in FindActivityForEquipment_Postfix: {ex}");
            }
        }
    }
}
