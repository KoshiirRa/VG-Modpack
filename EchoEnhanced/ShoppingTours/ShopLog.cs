using System;
using System.Collections.Generic;
using LightJson;
using Source.Item;

namespace EchoEnhanced.ShoppingTours
{
    /// <summary>
    /// What ECHO has seen in station shops, saved inside the game save so it travels with the playthrough.
    ///
    /// Each station's shops restock on an hourly game-time epoch (<c>SpaceStation.shopRefreshTime</c>). A record is
    /// current while the station is still in the epoch ECHO docked in: until then the shop holds exactly the stock ECHO
    /// saw, less whatever was bought since, so tours may plan from it. Once the station restocks the record expires and
    /// the station becomes a scouting candidate again. Sightings outlive expiry: they only rank where to scout first.
    /// </summary>
    public sealed class ShopLog
    {
        public const string SaveKey = "echoEnhancedShopLog";
        private const int MaxSightingsPerStation = 400;
        private const int Version = 1;

        public sealed class Entry
        {
            public string StationId = string.Empty;
            public string StationName = string.Empty;
            /// <summary>The station's <c>shopRefreshTime</c> when ECHO docked: the restock epoch the record is valid for.</summary>
            public double Epoch = -1.0;
            /// <summary>Game elapsed time of the observation.</summary>
            public double ObservedAt;
            public List<TourSighting> Sightings = new List<TourSighting>();
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly object _lock = new object();

        public int Count
        {
            get { lock (_lock) { return _entries.Count; } }
        }

        /// <summary>
        /// True when ECHO docked at the station during its current restock epoch and that epoch has not lapsed.
        /// </summary>
        public static bool IsCurrent(Entry entry, double stationEpoch, double elapsed, double refreshInterval)
        {
            if (entry == null || stationEpoch < 0.0 || entry.Epoch < 0.0) return false;
            if (Math.Abs(entry.Epoch - stationEpoch) > 0.5) return false;
            return elapsed <= stationEpoch + refreshInterval;
        }

        public Entry Get(string stationId)
        {
            if (string.IsNullOrEmpty(stationId)) return null;
            lock (_lock) { return _entries.TryGetValue(stationId, out var e) ? e : null; }
        }

        public bool IsCurrent(string stationId, double stationEpoch, double elapsed, double refreshInterval)
            => IsCurrent(Get(stationId), stationEpoch, elapsed, refreshInterval);

        /// <summary>
        /// Records a dock. Returns true when this was a new epoch for the station (a fresh look at its stock), false when
        /// the station was already logged for this epoch.
        /// </summary>
        public bool Observe(string stationId, string stationName, double epoch, double elapsed, IEnumerable<TourSighting> stock)
        {
            if (string.IsNullOrEmpty(stationId) || epoch < 0.0) return false;
            lock (_lock)
            {
                if (_entries.TryGetValue(stationId, out var existing) && Math.Abs(existing.Epoch - epoch) <= 0.5) return false;

                var entry = existing ?? new Entry { StationId = stationId };
                entry.StationName = stationName ?? string.Empty;
                entry.Epoch = epoch;
                entry.ObservedAt = elapsed;

                // Newest stock first, then older sightings not seen this time, capped.
                var merged = new List<TourSighting>();
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (stock != null)
                {
                    foreach (var s in stock) if (s != null && keys.Add(Key(s))) merged.Add(s);
                }
                foreach (var s in entry.Sightings)
                {
                    if (merged.Count >= MaxSightingsPerStation) break;
                    if (keys.Add(Key(s))) merged.Add(s);
                }
                if (merged.Count > MaxSightingsPerStation) merged.RemoveRange(MaxSightingsPerStation, merged.Count - MaxSightingsPerStation);
                entry.Sightings = merged;
                _entries[stationId] = entry;
                return true;
            }
        }

        public void Clear()
        {
            lock (_lock) { _entries.Clear(); }
        }

        private static string Key(TourSighting s) => s.Category + "|" + s.Identifier + "|" + s.DisplayName;

        // ------------------------------------------------------------------ save JSON

        public JsonObject ToJson()
        {
            var stations = new JsonArray();
            lock (_lock)
            {
                foreach (var e in _entries.Values)
                {
                    var seen = new JsonArray();
                    foreach (var s in e.Sightings)
                    {
                        seen.Add(new JsonObject { { "c", s.Category.ToString() }, { "n", s.DisplayName }, { "i", s.Identifier } });
                    }
                    stations.Add(new JsonObject
                    {
                        { "id", e.StationId },
                        { "name", e.StationName },
                        { "epoch", e.Epoch },
                        { "at", e.ObservedAt },
                        { "seen", seen }
                    });
                }
            }
            return new JsonObject { { "version", Version }, { "stations", stations } };
        }

        /// <summary>Replaces the log with a saved one. Malformed records are skipped; a missing log loads empty.</summary>
        public void LoadJson(JsonValue value)
        {
            lock (_lock)
            {
                _entries.Clear();
                if (!value.IsJsonObject || !value.AsJsonObject["stations"].IsJsonArray) return;
                foreach (var item in value.AsJsonObject["stations"].AsJsonArray)
                {
                    if (!item.IsJsonObject) continue;
                    var o = item.AsJsonObject;
                    if (!o["id"].IsString || !o["epoch"].IsNumber) continue;
                    var e = new Entry
                    {
                        StationId = o["id"].AsString,
                        StationName = o["name"].IsString ? o["name"].AsString : string.Empty,
                        Epoch = o["epoch"].AsNumber,
                        ObservedAt = o["at"].IsNumber ? o["at"].AsNumber : 0.0
                    };
                    if (o["seen"].IsJsonArray)
                    {
                        foreach (var sv in o["seen"].AsJsonArray)
                        {
                            if (!sv.IsJsonObject || e.Sightings.Count >= MaxSightingsPerStation) continue;
                            var so = sv.AsJsonObject;
                            if (!so["c"].IsString || !Enum.TryParse(so["c"].AsString, out ItemCategory cat)) continue;
                            e.Sightings.Add(new TourSighting
                            {
                                Category = cat,
                                DisplayName = so["n"].IsString ? so["n"].AsString : string.Empty,
                                Identifier = so["i"].IsString ? so["i"].AsString : string.Empty
                            });
                        }
                    }
                    if (!string.IsNullOrEmpty(e.StationId)) _entries[e.StationId] = e;
                }
            }
        }
    }
}
