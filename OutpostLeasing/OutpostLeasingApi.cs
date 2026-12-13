using System;
using System.Collections.Generic;
using Source.Galaxy;
using Source.Galaxy.POI;

namespace OutpostLeasing
{
    /// <summary>
    /// Public extensibility &amp; query API for OutpostLeasing.
    /// Any custom outpost mod (such as CustomOutposts) can call RegisterDisallowedType or RegisterBuildValidator
    /// via soft reference or reflection to disallow specific outpost types in allied leased systems.
    /// </summary>
    public static class OutpostLeasingApi
    {
        private static readonly object LockObj = new object();
        private static readonly Dictionary<PlayerStationType, string> DisallowedTypes = new Dictionary<PlayerStationType, string>();
        private static readonly List<Func<SystemMapData, PlayerStationType, string>> BuildValidators = new List<Func<SystemMapData, PlayerStationType, string>>();

        /// <summary>
        /// Disallow a specific PlayerStationType (vanilla or custom high-ID) from being built in allied leased systems.
        /// </summary>
        public static void RegisterDisallowedType(PlayerStationType stationType, string reason = null)
        {
            lock (LockObj)
            {
                DisallowedTypes[stationType] = string.IsNullOrWhiteSpace(reason)
                    ? $"{stationType} outposts cannot be built in allied leased systems."
                    : reason.Trim();
            }
        }

        /// <summary>
        /// Register a custom build validator for allied leased systems. Return null/empty if allowed,
        /// or a non-empty refusal message to block construction in allied space.
        /// </summary>
        public static void RegisterBuildValidator(Func<SystemMapData, PlayerStationType, string> validator)
        {
            if (validator == null) return;
            lock (LockObj)
            {
                if (!BuildValidators.Contains(validator))
                {
                    BuildValidators.Add(validator);
                }
            }
        }

        /// <summary>
        /// Returns null if the stationType is permitted in an allied leased system, or a human-readable refusal reason.
        /// </summary>
        public static string GetAlliedTypeRefusal(SystemMapData system, PlayerStationType stationType)
        {
            if (system == null || system.faction == null || system.faction == Faction.player)
            {
                return null;
            }

            lock (LockObj)
            {
                if (DisallowedTypes.TryGetValue(stationType, out string reason))
                {
                    return reason;
                }

                for (int i = 0; i < BuildValidators.Count; i++)
                {
                    try
                    {
                        string err = BuildValidators[i]?.Invoke(system, stationType);
                        if (!string.IsNullOrWhiteSpace(err))
                        {
                            return err;
                        }
                    }
                    catch { }
                }
            }

            return null;
        }

        public static bool IsAlliedLeasableSystem(SystemMapData system)
        {
            return LeaseManager.IsAlliedLeasableSystem(system);
        }

        public static bool IsLeasedStation(PlayerStation station)
        {
            return LeaseManager.IsLeasedStation(station);
        }

        public static bool IsTurnkeyLeased(PlayerStation station)
        {
            return LeaseManager.IsTurnkeyLeased(station);
        }

        public static bool IsLeaseSuspended(PlayerStation station, out string reason)
        {
            return LeaseManager.IsLeaseSuspended(station, out reason);
        }

        /// <summary>
        /// Zero-dependency reflection helper used by EchoMonitor to display lease badges &amp; upkeep.
        /// Returns null for sovereign (non-leased) stations.
        /// </summary>
        public static Dictionary<string, object> GetLeaseInfoDict(PlayerStation station)
        {
            if (!LeaseManager.IsLeasedStation(station))
            {
                return null;
            }

            bool suspended = LeaseManager.IsLeaseSuspended(station, out string suspendReason);
            bool turnkey = LeaseManager.IsTurnkeyLeased(station);
            long upkeepPerHour = LeaseManager.GetUpkeepPerHour(station);
            string hostFaction = LeaseManager.GetLocalizedHostFactionName(station);

            return new Dictionary<string, object>
            {
                { "leased", true },
                { "turnkey", turnkey },
                { "hostFaction", hostFaction },
                { "upkeepPerHour", (double)upkeepPerHour },
                { "suspended", suspended },
                { "suspendReason", suspendReason ?? string.Empty }
            };
        }
    }
}
