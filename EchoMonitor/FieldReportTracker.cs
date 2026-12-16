using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Behaviour.Equipment.Turret;
using Behaviour.Item;
using Behaviour.Item.Usable;
using Behaviour.Managers;
using Behaviour.Mining;
using Behaviour.Salvage;
using Behaviour.Unit;
using Behaviour.Weapons;
using Source.Data;
using Source.Data.Persistable;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.SpaceShip;
using Source.Util;
using UnityEngine;

namespace EchoMonitor
{
    public sealed class FieldReportTracker
    {
        private const int MaxStoredReports = 200;
        private static readonly Regex HighlightMarkupRegex = new Regex("#([^<>#]*)#", RegexOptions.Compiled);

        private sealed class ExtractionStats
        {
            public double TotalPower;
            public double SurfacePower;
            public double CorePower;
            public int Hits;
            public int Crits;
            public double MaxHit;
            public int TargetsCleared;

            public void AddHit(double power, bool isCore, int critCount)
            {
                TotalPower += power;
                if (isCore) CorePower += power;
                else SurfacePower += power;
                Hits++;
                if (critCount > 0) Crits++;
                if (power > MaxHit) MaxHit = power;
            }
        }

        private sealed class ToolContribution
        {
            public string Key;
            public string Name;
            public string Rarity = string.Empty;
            public int ItemLevel;
            public string Category = "turret";
            public readonly ExtractionStats Stats = new ExtractionStats();
        }

        private sealed class FighterExtraction
        {
            public string Key;
            public string Name;
            public string ShipClass;
            public string Rarity = string.Empty;
            public readonly ExtractionStats Stats = new ExtractionStats();
            public readonly Dictionary<string, ToolContribution> Tools = new Dictionary<string, ToolContribution>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class MemberExtraction
        {
            public string Key;
            public string Name;
            public string ShipClass;
            public string Rarity = string.Empty;
            public bool IsFlagship;
            public readonly ExtractionStats Stats = new ExtractionStats();
            public readonly Dictionary<string, ToolContribution> Tools = new Dictionary<string, ToolContribution>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, FighterExtraction> Fighters = new Dictionary<string, FighterExtraction>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, ToolContribution> Drones = new Dictionary<string, ToolContribution>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class FieldYieldItem
        {
            public string Name;
            public string Rarity;
            public string Category;
            public int ItemLevel;
            public long Amount;
            public double VolumeM3;
            public long EstValue;
            public List<ModuleAspectInfo> Aspects = new List<ModuleAspectInfo>();
        }

        private sealed class FieldTimelineSample
        {
            public double ElapsedSec;
            public double SurfacePct;
            public double CorePct;
            public double PowerPerSec;
            public double M3PerSec;
            public bool Away;
        }

        private sealed class ActiveFieldRun
        {
            public MapPointOfInterest Poi;
            public string PoiGuid = string.Empty;
            public string SaveId = "default";
            public string FieldType = "Mining"; // "Mining" or "Salvage"
            public bool IsRift;
            public string PoiName = string.Empty;
            public string SystemName = string.Empty;
            public string Faction = string.Empty;
            public int Level;

            public DateTime StartedUtc;
            public DateTime? FirstWorkUtc;
            public float LastSampleUnscaledTime;
            public double ActiveWorkSec;
            public double AwaySec;
            public int Trips = 1;
            public bool CurrentlyAway;

            public int InitialTargets;
            public int RemainingTargets;
            public int TargetsCleared;
            public double InitialSurfaceHp;
            public double InitialCoreHp;
            public double RemainingSurfaceHp;
            public double RemainingCoreHp;
            public double SurfaceRemainingPct = 100.0;
            public double CoreRemainingPct = 100.0;

            public readonly ExtractionStats Totals = new ExtractionStats();
            public readonly Dictionary<string, MemberExtraction> Members = new Dictionary<string, MemberExtraction>(StringComparer.OrdinalIgnoreCase);
            public readonly List<FieldYieldItem> Yields = new List<FieldYieldItem>();
            public readonly List<FieldTimelineSample> Timeline = new List<FieldTimelineSample>();

            public long TotalItems;
            public double TotalVolumeM3;
            public long TotalCreditsLooted;
            public long TotalEstValue;
            public double PeakPowerPerSec;

            // 1s bucket accumulators
            public double BucketPower;
            public double BucketM3;

            public bool Finalized;
        }

        private sealed class StoredFieldReport
        {
            public string Id;
            public string Timestamp;
            public string FieldType;
            public bool IsRift;
            public bool IsFullClear;
            public string PoiName;
            public string SystemName;
            public string Faction;
            public int Level;
            public double ActiveWorkSec;
            public double TotalElapsedSec;
            public double AwaySec;
            public int Trips;
            public int InitialTargets;
            public int TargetsCleared;
            public double TotalPower;
            public double PowerPerSec;
            public long TotalItems;
            public double TotalVolumeM3;
            public double M3PerMin;
            public long TotalCreditsLooted;
            public long TotalEstValue;
            public string RawJson;
        }

        private readonly string _rootDir;
        private readonly object _lock = new object();
        private readonly List<StoredFieldReport> _reports = new List<StoredFieldReport>();
        private readonly Dictionary<string, StoredFieldReport> _byId = new Dictionary<string, StoredFieldReport>(StringComparer.Ordinal);
        private string _loadedSaveId;
        private int _seq;

        private ActiveFieldRun _active;
        private string _suppressedPoiGuid = string.Empty;

        public FieldReportTracker(string configRootPath)
        {
            _rootDir = Path.Combine(configRootPath, "EchoMonitor");
            Directory.CreateDirectory(_rootDir);
        }

        public bool IsTrackingCurrentPoi
        {
            get
            {
                lock (_lock)
                {
                    return _active != null && !_active.Finalized && !_active.CurrentlyAway;
                }
            }
        }

        public void EnsureLoadedForSave(string saveId)
        {
            string normalized = SanitizeSaveId(saveId);
            lock (_lock)
            {
                if (string.Equals(_loadedSaveId, normalized, StringComparison.Ordinal)) return;
                _loadedSaveId = normalized;
                _reports.Clear();
                _byId.Clear();
                LoadFromDiskLocked(normalized);
            }
        }

        public void SampleOnMainThread()
        {
            var gp = GamePlayer.current;
            if (gp == null) return;

            string saveId = GetCurrentSaveId();
            if (!string.IsNullOrEmpty(saveId))
            {
                EnsureLoadedForSave(saveId);
            }

            var poi = gp.currentPointOfInterest;
            bool isFieldPoi = poi is Mining || poi is Salvage;
            bool isStation = poi is SpaceStation;

            bool shouldFinalizePrevious = false;
            bool finalizeAsFullClear = false;
            bool startNewAfter = false;

            lock (_lock)
            {
                if (isFieldPoi)
                {
                    string poiGuid = poi.guid ?? poi.name ?? string.Empty;
                    if (_active == null || _active.Finalized)
                    {
                        if (!string.Equals(_suppressedPoiGuid, poiGuid, StringComparison.Ordinal))
                        {
                            _active = BuildActiveRun(poi, saveId);
                        }
                    }
                    else if (ReferenceEquals(_active.Poi, poi) || string.Equals(_active.PoiGuid, poiGuid, StringComparison.Ordinal))
                    {
                        if (_active.CurrentlyAway)
                        {
                            _active.CurrentlyAway = false;
                            _active.Trips++;
                        }
                    }
                    else
                    {
                        // Moved to a different mining/salvage POI
                        shouldFinalizePrevious = true;
                        finalizeAsFullClear = _active.InitialTargets > 0 && _active.RemainingTargets == 0;
                        startNewAfter = true;
                    }
                }
                else if (isStation)
                {
                    if (_active != null && !_active.Finalized)
                    {
                        _active.CurrentlyAway = true;
                    }
                }
                else if (poi != null)
                {
                    // Warped to a non-station, non-field POI (e.g. Combat, Beacon, Jumpgate)
                    _suppressedPoiGuid = string.Empty;
                    if (_active != null && !_active.Finalized)
                    {
                        shouldFinalizePrevious = true;
                        finalizeAsFullClear = _active.InitialTargets > 0 && _active.RemainingTargets == 0;
                    }
                }
            }

            if (shouldFinalizePrevious)
            {
                FinalizeActiveRun(finalizeAsFullClear, suppressPoi: false);
            }

            if (startNewAfter && poi != null)
            {
                lock (_lock)
                {
                    _suppressedPoiGuid = string.Empty;
                    _active = BuildActiveRun(poi, saveId);
                }
            }

            // Sample active run metrics
            bool autoFullClear = false;
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;

                float now = Time.unscaledTime;
                double dt = Math.Max(0.05, now - _active.LastSampleUnscaledTime);
                _active.LastSampleUnscaledTime = now;

                if (_active.CurrentlyAway)
                {
                    if (_active.FirstWorkUtc.HasValue)
                    {
                        _active.AwaySec += dt;
                    }
                }
                else
                {
                    if (_active.FirstWorkUtc.HasValue)
                    {
                        _active.ActiveWorkSec += dt;
                    }
                    RefreshFieldRemainingLocked(_active, _active.Poi);
                }

                double pwrPerSec = _active.BucketPower / dt;
                double m3PerSec = _active.BucketM3 / dt;
                if (pwrPerSec > _active.PeakPowerPerSec) _active.PeakPowerPerSec = pwrPerSec;
                _active.BucketPower = 0.0;
                _active.BucketM3 = 0.0;

                if (_active.FirstWorkUtc.HasValue && _active.Timeline.Count < 1800)
                {
                    double elapsed = (DateTime.UtcNow - _active.FirstWorkUtc.Value).TotalSeconds;
                    _active.Timeline.Add(new FieldTimelineSample
                    {
                        ElapsedSec = Math.Max(0.0, elapsed),
                        SurfacePct = _active.SurfaceRemainingPct,
                        CorePct = _active.CoreRemainingPct,
                        PowerPerSec = pwrPerSec,
                        M3PerSec = m3PerSec,
                        Away = _active.CurrentlyAway
                    });
                }

                bool hasWork = _active.Totals.TotalPower > 0.0 || _active.TotalItems > 0 || _active.TotalCreditsLooted > 0;
                if (!_active.CurrentlyAway && hasWork && _active.InitialTargets > 0 && _active.RemainingTargets == 0)
                {
                    autoFullClear = true;
                }
            }

            if (autoFullClear)
            {
                FinalizeActiveRun(isFullClear: true, suppressPoi: true);
            }
        }

        public void RecordExtractionHit(DamageData damageData, double power, bool isCore, string skillOverride)
        {
            if (damageData == null || power <= 0.0001) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized || _active.CurrentlyAway) return;

                if (!_active.FirstWorkUtc.HasValue)
                {
                    _active.FirstWorkUtc = DateTime.UtcNow;
                }

                int crits = damageData.critCount;
                _active.BucketPower += power;
                _active.Totals.AddHit(power, isCore, crits);

                AttributeExtractionLocked(_active, damageData, power, isCore, crits, skillOverride);
            }
        }

        public void RecordTargetCleared(DamageData finishingHit)
        {
            lock (_lock)
            {
                if (_active == null || _active.Finalized || _active.CurrentlyAway) return;
                if (!_active.FirstWorkUtc.HasValue)
                {
                    _active.FirstWorkUtc = DateTime.UtcNow;
                }
                _active.TargetsCleared++;
                _active.Totals.TargetsCleared++;

                if (finishingHit?.sourceUnit != null)
                {
                    var m = GetOrCreateMember(_active, finishingHit.sourceUnit);
                    m.Stats.TargetsCleared++;
                }
            }
        }

        public void RecordLootBoxDropped(int level)
        {
            try
            {
                var builder = Behaviour.Item.Builder.ItemBuilder.Get("LootBox");
                if (builder != null)
                {
                    var item = builder.CreateLootboxItem(level);
                    if (item != null)
                    {
                        RecordFieldLoot(item, 1, null);
                        return;
                    }
                }
            }
            catch { }

            lock (_lock)
            {
                if (_active == null || _active.Finalized || _active.CurrentlyAway) return;
                if (!_active.FirstWorkUtc.HasValue) _active.FirstWorkUtc = DateTime.UtcNow;
                _active.TotalItems += 1;
                var existing = _active.Yields.FirstOrDefault(x =>
                    x.Aspects.Count == 0 &&
                    string.Equals(x.Name, "Locked Container", StringComparison.OrdinalIgnoreCase) &&
                    x.ItemLevel == level);
                if (existing != null)
                {
                    existing.Amount += 1;
                }
                else
                {
                    _active.Yields.Add(new FieldYieldItem
                    {
                        Name = "Locked Container",
                        Rarity = "HighGrade",
                        Category = "Usable",
                        ItemLevel = level,
                        Amount = 1,
                        VolumeM3 = 1.0,
                        EstValue = 0
                    });
                }
            }
        }

        public void RecordFieldLoot(InventoryItemType item, int amount, string skillOverride)
        {
            if (item == null || amount <= 0) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized || _active.CurrentlyAway) return;

                if (!_active.FirstWorkUtc.HasValue)
                {
                    _active.FirstWorkUtc = DateTime.UtcNow;
                }

                string name = ResolveItemName(item);
                string rarity = item.rarity.ToString();
                string category = item.itemCategory.ToString();
                int ilvl = item.itemLevel;
                long effectiveAmount = amount;
                double volumeM3 = Math.Max(0.0, item.m3 * amount);
                long estValue = Math.Max(0L, item.cost * amount);
                bool isCredits = false;

                if (item.TryGetState<CreditsState>(out var creditsState) && creditsState.amount > 0)
                {
                    effectiveAmount = creditsState.amount * amount;
                    ilvl = 0;
                    volumeM3 = 0.0;
                    estValue = effectiveAmount;
                    isCredits = true;
                }

                if (isCredits)
                {
                    _active.TotalCreditsLooted += effectiveAmount;
                }
                else
                {
                    _active.TotalItems += effectiveAmount;
                }

                _active.TotalVolumeM3 += volumeM3;
                _active.TotalEstValue += estValue;
                _active.BucketM3 += volumeM3;

                var aspects = new List<ModuleAspectInfo>();
                try
                {
                    var aspectSlots = item.GetAspectSlots();
                    if (aspectSlots != null)
                    {
                        foreach (var aSlot in aspectSlots)
                        {
                            var asp = aSlot?.equipAspect;
                            if (asp == null) continue;
                            string aspName = TranslateIfNeeded(asp.displayName ?? asp.name ?? string.Empty);
                            string aspDesc = TranslateIfNeeded(asp.description ?? string.Empty);
                            if (!string.IsNullOrWhiteSpace(aspName))
                            {
                                aspects.Add(new ModuleAspectInfo
                                {
                                    Name = aspName,
                                    Description = aspDesc
                                });
                            }
                        }
                    }
                }
                catch { }

                var existing = aspects.Count == 0
                    ? _active.Yields.FirstOrDefault(x =>
                        x.Aspects.Count == 0 &&
                        string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Rarity, rarity, StringComparison.OrdinalIgnoreCase) &&
                        x.ItemLevel == ilvl)
                    : null;

                if (existing != null)
                {
                    existing.Amount += effectiveAmount;
                    existing.VolumeM3 += volumeM3;
                    existing.EstValue += estValue;
                }
                else
                {
                    _active.Yields.Add(new FieldYieldItem
                    {
                        Name = name,
                        Rarity = rarity,
                        Category = category,
                        ItemLevel = ilvl,
                        Amount = effectiveAmount,
                        VolumeM3 = volumeM3,
                        EstValue = estValue,
                        Aspects = aspects
                    });
                }

                // If this came from Salvage Credit Drone, also register a named skill entry on the flagship
                if (!string.IsNullOrEmpty(skillOverride) && isCredits)
                {
                    var m = GetOrCreateMember(_active, GameplayManager.Instance?.spaceShip);
                    string key = $"skill:{skillOverride}";
                    if (!m.Tools.TryGetValue(key, out var tool))
                    {
                        tool = new ToolContribution
                        {
                            Key = key,
                            Name = skillOverride,
                            Category = "skill"
                        };
                        m.Tools[key] = tool;
                    }
                    tool.Stats.Hits++;
                }
            }
        }

        public string FinalizeCurrentNowJson()
        {
            string id = FinalizeActiveRun(isFullClear: false, suppressPoi: true);
            if (string.IsNullOrEmpty(id))
            {
                return "{\"ok\":false,\"error\":\"No active field run with extraction data to save.\"}";
            }
            return "{\"ok\":true,\"id\":\"" + id + "\"}";
        }

        public void FlushOnShutdown()
        {
            try
            {
                FinalizeActiveRun(isFullClear: false, suppressPoi: false);
            }
            catch { }
        }

        private string FinalizeActiveRun(bool isFullClear, bool suppressPoi)
        {
            string savedJson;
            string saveId;
            List<string> prunedLines = null;
            StoredFieldReport stored;

            lock (_lock)
            {
                if (_active == null || _active.Finalized) return string.Empty;

                bool hasWork = _active.Totals.TotalPower > 0.0 || _active.TotalItems > 0 || _active.TotalCreditsLooted > 0;
                if (!hasWork)
                {
                    if (suppressPoi) _suppressedPoiGuid = _active.PoiGuid;
                    _active = null;
                    return string.Empty;
                }

                _active.Finalized = true;
                if (suppressPoi) _suppressedPoiGuid = _active.PoiGuid;

                DateTime nowUtc = DateTime.UtcNow;
                double totalElapsedSec = _active.FirstWorkUtc.HasValue
                    ? Math.Max(1.0, (nowUtc - _active.FirstWorkUtc.Value).TotalSeconds)
                    : Math.Max(1.0, (nowUtc - _active.StartedUtc).TotalSeconds);
                double activeWorkSec = Math.Max(1.0, _active.ActiveWorkSec > 0.5 ? _active.ActiveWorkSec : (totalElapsedSec - _active.AwaySec));

                int cleared = Math.Max(_active.TargetsCleared, Math.Max(0, _active.InitialTargets - _active.RemainingTargets));
                if (isFullClear && _active.InitialTargets > 0)
                {
                    cleared = Math.Max(cleared, _active.InitialTargets);
                    _active.RemainingTargets = 0;
                    _active.SurfaceRemainingPct = 0.0;
                    _active.CoreRemainingPct = 0.0;
                }

                string id = $"fr_{nowUtc.Ticks}_{++_seq}";
                double pwrPerSec = _active.Totals.TotalPower / activeWorkSec;
                double m3PerMin = _active.TotalVolumeM3 / (activeWorkSec / 60.0);

                savedJson = SerializeFinalReport(
                    _active,
                    id,
                    nowUtc.ToString("o"),
                    isFullClear,
                    activeWorkSec,
                    totalElapsedSec,
                    cleared);

                stored = new StoredFieldReport
                {
                    Id = id,
                    Timestamp = nowUtc.ToString("o"),
                    FieldType = _active.FieldType,
                    IsRift = _active.IsRift,
                    IsFullClear = isFullClear,
                    PoiName = _active.PoiName,
                    SystemName = _active.SystemName,
                    Faction = _active.Faction,
                    Level = _active.Level,
                    ActiveWorkSec = activeWorkSec,
                    TotalElapsedSec = totalElapsedSec,
                    AwaySec = _active.AwaySec,
                    Trips = _active.Trips,
                    InitialTargets = _active.InitialTargets,
                    TargetsCleared = cleared,
                    TotalPower = _active.Totals.TotalPower,
                    PowerPerSec = pwrPerSec,
                    TotalItems = _active.TotalItems,
                    TotalVolumeM3 = _active.TotalVolumeM3,
                    M3PerMin = m3PerMin,
                    TotalCreditsLooted = _active.TotalCreditsLooted,
                    TotalEstValue = _active.TotalEstValue,
                    RawJson = savedJson
                };

                _reports.Add(stored);
                _byId[id] = stored;
                saveId = _active.SaveId;

                if (_reports.Count > MaxStoredReports)
                {
                    int removeCount = _reports.Count - MaxStoredReports;
                    for (int i = 0; i < removeCount; i++)
                    {
                        _byId.Remove(_reports[i].Id);
                    }
                    _reports.RemoveRange(0, removeCount);
                    prunedLines = _reports.Select(x => x.RawJson).ToList();
                }

                _active = null;
            }

            if (prunedLines != null)
            {
                RewriteDisk(saveId, prunedLines);
            }
            else
            {
                AppendToDisk(saveId, savedJson);
            }

            Plugin.Log?.LogInfo($"FieldReportTracker: saved {stored.FieldType} report {stored.Id} for '{stored.PoiName}' ({(stored.IsFullClear ? "Full Clear" : "Partial")}, {stored.ActiveWorkSec:F1}s, {stored.TotalVolumeM3:F1} m3)");
            return stored.Id;
        }

        public string GetFieldReportsListJson()
        {
            string currentSave = GetCurrentSaveId();
            if (!string.IsNullOrEmpty(currentSave))
            {
                EnsureLoadedForSave(currentSave);
            }

            lock (_lock)
            {
                var sb = new StringBuilder(8192);
                sb.Append('{');
                sb.Append("\"activeRun\":");
                if (_active != null && !_active.Finalized)
                {
                    AppendActiveRunSummary(sb, _active);
                }
                else
                {
                    sb.Append("null");
                }

                // Personal bests grouped by FieldType ("Mining", "Salvage")
                sb.Append(",\"records\":[");
                bool firstRec = true;
                foreach (var g in _reports.GroupBy(r => r.FieldType ?? "Mining", StringComparer.OrdinalIgnoreCase))
                {
                    if (!firstRec) sb.Append(',');
                    firstRec = false;
                    var list = g.ToList();
                    var fullClears = list.Where(x => x.IsFullClear).ToList();
                    var fastestFull = fullClears.OrderBy(x => x.ActiveWorkSec).FirstOrDefault();
                    var bestM3Min = list.OrderByDescending(x => x.M3PerMin).First();
                    var biggestHaul = list.OrderByDescending(x => x.TotalVolumeM3).First();
                    var bestValue = list.OrderByDescending(x => x.TotalEstValue).First();

                    sb.Append('{');
                    sb.Append("\"fieldType\":"); JsonUtil.AppendString(sb, g.Key);
                    sb.Append(",\"runCount\":").Append(list.Count);
                    sb.Append(",\"fullClearCount\":").Append(fullClears.Count);
                    sb.Append(",\"fastestFullClearSec\":"); JsonUtil.AppendDouble(sb, fastestFull != null ? fastestFull.ActiveWorkSec : 0.0);
                    sb.Append(",\"fastestFullClearId\":"); JsonUtil.AppendString(sb, fastestFull != null ? fastestFull.Id : string.Empty);
                    sb.Append(",\"bestM3PerMin\":"); JsonUtil.AppendDouble(sb, bestM3Min.M3PerMin);
                    sb.Append(",\"bestM3PerMinId\":"); JsonUtil.AppendString(sb, bestM3Min.Id);
                    sb.Append(",\"biggestHaulM3\":"); JsonUtil.AppendDouble(sb, biggestHaul.TotalVolumeM3);
                    sb.Append(",\"biggestHaulId\":"); JsonUtil.AppendString(sb, biggestHaul.Id);
                    sb.Append(",\"bestEstValue\":").Append(bestValue.TotalEstValue);
                    sb.Append('}');
                }
                sb.Append(']');

                // Report summaries (newest first)
                sb.Append(",\"reports\":[");
                for (int i = _reports.Count - 1; i >= 0; i--)
                {
                    if (i < _reports.Count - 1) sb.Append(',');
                    var r = _reports[i];
                    sb.Append('{');
                    sb.Append("\"id\":"); JsonUtil.AppendString(sb, r.Id);
                    sb.Append(",\"timestamp\":"); JsonUtil.AppendString(sb, r.Timestamp);
                    sb.Append(",\"fieldType\":"); JsonUtil.AppendString(sb, r.FieldType);
                    sb.Append(",\"isRift\":"); JsonUtil.AppendBool(sb, r.IsRift);
                    sb.Append(",\"isFullClear\":"); JsonUtil.AppendBool(sb, r.IsFullClear);
                    sb.Append(",\"poiName\":"); JsonUtil.AppendString(sb, r.PoiName);
                    sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, r.SystemName);
                    sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, r.Faction);
                    sb.Append(",\"level\":").Append(r.Level);
                    sb.Append(",\"activeWorkSec\":"); JsonUtil.AppendDouble(sb, r.ActiveWorkSec);
                    sb.Append(",\"totalElapsedSec\":"); JsonUtil.AppendDouble(sb, r.TotalElapsedSec);
                    sb.Append(",\"awaySec\":"); JsonUtil.AppendDouble(sb, r.AwaySec);
                    sb.Append(",\"trips\":").Append(r.Trips);
                    sb.Append(",\"initialTargets\":").Append(r.InitialTargets);
                    sb.Append(",\"targetsCleared\":").Append(r.TargetsCleared);
                    sb.Append(",\"totalPower\":"); JsonUtil.AppendDouble(sb, r.TotalPower);
                    sb.Append(",\"powerPerSec\":"); JsonUtil.AppendDouble(sb, r.PowerPerSec);
                    sb.Append(",\"totalItems\":").Append(r.TotalItems);
                    sb.Append(",\"totalVolumeM3\":"); JsonUtil.AppendDouble(sb, r.TotalVolumeM3);
                    sb.Append(",\"m3PerMin\":"); JsonUtil.AppendDouble(sb, r.M3PerMin);
                    sb.Append(",\"totalCreditsLooted\":").Append(r.TotalCreditsLooted);
                    sb.Append(",\"totalEstValue\":").Append(r.TotalEstValue);
                    sb.Append('}');
                }
                sb.Append("]}");
                return sb.ToString();
            }
        }

        public string GetFieldReportDetailJson(string queryOrId)
        {
            string id = ExtractIdParam(queryOrId);
            if (string.IsNullOrWhiteSpace(id)) return "{\"error\":\"Missing id\"}";

            string currentSave = GetCurrentSaveId();
            if (!string.IsNullOrEmpty(currentSave))
            {
                EnsureLoadedForSave(currentSave);
            }

            lock (_lock)
            {
                if (_byId.TryGetValue(id, out var found) && !string.IsNullOrEmpty(found.RawJson))
                {
                    return found.RawJson;
                }
            }
            return "{\"error\":\"Field report not found\"}";
        }

        public string DeleteFieldReport(string bodyOrQuery)
        {
            string id = ExtractIdParam(bodyOrQuery);
            if (string.IsNullOrWhiteSpace(id)) return "{\"ok\":false,\"error\":\"Missing id\"}";

            string saveId;
            List<string> remaining;
            lock (_lock)
            {
                if (!_byId.TryGetValue(id, out var found))
                {
                    return "{\"ok\":false,\"error\":\"Not found\"}";
                }
                _byId.Remove(id);
                _reports.Remove(found);
                saveId = _loadedSaveId ?? GetCurrentSaveId();
                remaining = _reports.Select(x => x.RawJson).ToList();
            }

            RewriteDisk(saveId, remaining);
            return "{\"ok\":true}";
        }

        // ------------------------------------------------------------------
        // Internal helpers
        // ------------------------------------------------------------------

        private static ActiveFieldRun BuildActiveRun(MapPointOfInterest poi, string saveId)
        {
            bool isMining = poi is Mining;
            var run = new ActiveFieldRun
            {
                Poi = poi,
                PoiGuid = poi.guid ?? poi.name ?? string.Empty,
                SaveId = saveId,
                FieldType = isMining ? "Mining" : "Salvage",
                IsRift = poi is IRiftSite,
                PoiName = TranslateIfNeeded(poi.name),
                SystemName = TranslateIfNeeded(poi.system?.name ?? GamePlayer.current?.currentSystem?.name),
                Faction = TranslateIfNeeded(poi.faction?.name ?? poi.system?.faction?.name),
                Level = poi.level,
                StartedUtc = DateTime.UtcNow,
                LastSampleUnscaledTime = Time.unscaledTime
            };

            RefreshFieldRemainingLocked(run, poi, isInitial: true);
            return run;
        }

        private static void RefreshFieldRemainingLocked(ActiveFieldRun run, MapPointOfInterest poi, bool isInitial = false)
        {
            if (run == null || poi == null) return;
            try
            {
                var persistables = poi.GetPersistables();
                if (persistables == null) return;

                int remainingTargets = 0;
                double curSurface = 0.0;
                double maxSurface = 0.0;
                double curCore = 0.0;
                double maxCore = 0.0;

                if (run.FieldType == "Mining")
                {
                    foreach (var p in persistables)
                    {
                        if (p is AsteroidData ad)
                        {
                            bool hasSurf = ad.surfaceAmount > 0 || ad.currentSurfaceHealth > 0;
                            bool hasCore = ad.innerCoreAmount > 0 || ad.currentInnerCoreHealth > 0;
                            if (hasSurf || hasCore) remainingTargets++;
                            curSurface += Math.Max(0, ad.currentSurfaceHealth);
                            maxSurface += Math.Max(0, ad.surfaceMaxHealth);
                            curCore += Math.Max(0, ad.currentInnerCoreHealth);
                            maxCore += Math.Max(0, ad.innerCoreMaxHealth);
                        }
                    }
                }
                else
                {
                    foreach (var p in persistables)
                    {
                        if (p is SalvageData sd)
                        {
                            int sHp = Math.Max(0, sd.surfaceHealth);
                            int cHp = Math.Max(0, sd.structureHealth);
                            if (sHp > 0 || cHp > 0) remainingTargets++;
                            curSurface += sHp;
                            maxSurface += Math.Max(sHp, sd.maxHealth);
                            curCore += cHp;
                            maxCore += Math.Max(cHp, sd.maxStructuralHealth);
                        }
                    }
                }

                if (isInitial || remainingTargets > run.InitialTargets)
                {
                    run.InitialTargets = Math.Max(run.InitialTargets, remainingTargets);
                }
                if (isInitial || maxSurface > run.InitialSurfaceHp)
                {
                    run.InitialSurfaceHp = Math.Max(run.InitialSurfaceHp, maxSurface);
                }
                if (isInitial || maxCore > run.InitialCoreHp)
                {
                    run.InitialCoreHp = Math.Max(run.InitialCoreHp, maxCore);
                }

                run.RemainingTargets = remainingTargets;
                run.RemainingSurfaceHp = curSurface;
                run.RemainingCoreHp = curCore;
                run.SurfaceRemainingPct = run.InitialSurfaceHp > 0 ? Math.Min(100.0, 100.0 * curSurface / run.InitialSurfaceHp) : 0.0;
                run.CoreRemainingPct = run.InitialCoreHp > 0 ? Math.Min(100.0, 100.0 * curCore / run.InitialCoreHp) : 0.0;
            }
            catch { }
        }

        private static void AttributeExtractionLocked(
            ActiveFieldRun run,
            DamageData damageData,
            double power,
            bool isCore,
            int crits,
            string skillOverride)
        {
            var src = damageData.sourceUnit;

            if (src is Drone drone)
            {
                var carrier = drone.droneCommander;
                var member = GetOrCreateMember(run, carrier);
                member.Stats.AddHit(power, isCore, crits);

                string droneClass = ResolveUnitClassName(drone, drone.unitData);
                string droneKey = $"drone:{droneClass}";
                if (!member.Drones.TryGetValue(droneKey, out var dEntry))
                {
                    dEntry = new ToolContribution
                    {
                        Key = droneKey,
                        Name = droneClass,
                        Category = "drone"
                    };
                    member.Drones[droneKey] = dEntry;
                }
                dEntry.Stats.AddHit(power, isCore, crits);
                return;
            }

            if (src is SpaceShip fighter && fighter.isCarrierFighter && fighter.carrierCommander != null)
            {
                var carrier = fighter.carrierCommander;
                var member = GetOrCreateMember(run, carrier);
                member.Stats.AddHit(power, isCore, crits);

                ResolveDirectUnitIdentity(fighter, out string fKey, out string fName, out string fClass, out string fRarity);
                if (!member.Fighters.TryGetValue(fKey, out var fEntry))
                {
                    fEntry = new FighterExtraction
                    {
                        Key = fKey,
                        Name = fName,
                        ShipClass = fClass,
                        Rarity = fRarity
                    };
                    member.Fighters[fKey] = fEntry;
                }
                fEntry.Stats.AddHit(power, isCore, crits);

                var tool = GetOrCreateTool(fEntry.Tools, damageData, skillOverride);
                tool.Stats.AddHit(power, isCore, crits);
                return;
            }

            var directMember = GetOrCreateMember(run, src ?? GameplayManager.Instance?.spaceShip);
            directMember.Stats.AddHit(power, isCore, crits);

            var directTool = GetOrCreateTool(directMember.Tools, damageData, skillOverride);
            directTool.Stats.AddHit(power, isCore, crits);
        }

        private static MemberExtraction GetOrCreateMember(ActiveFieldRun run, AbstractUnit unit)
        {
            if (unit is Drone d && d.droneCommander != null) unit = d.droneCommander;
            else if (unit is SpaceShip f && f.isCarrierFighter && f.carrierCommander != null) unit = f.carrierCommander;

            ResolveDirectUnitIdentity(unit, out string key, out string name, out string shipClass, out string rarity);
            bool isFlagship = unit != null && GameplayManager.Instance != null && ReferenceEquals(unit, GameplayManager.Instance.spaceShip);

            if (!run.Members.TryGetValue(key, out var member))
            {
                member = new MemberExtraction
                {
                    Key = key,
                    Name = name,
                    ShipClass = shipClass,
                    Rarity = rarity,
                    IsFlagship = isFlagship
                };
                run.Members[key] = member;
            }
            return member;
        }

        private static ToolContribution GetOrCreateTool(Dictionary<string, ToolContribution> dict, DamageData damageData, string skillOverride)
        {
            string tName;
            string rarity = string.Empty;
            int ilvl = 0;
            string cat = "turret";

            if (!string.IsNullOrEmpty(skillOverride))
            {
                tName = skillOverride;
                cat = "skill";
            }
            else if (damageData.sourceTurret != null)
            {
                tName = ResolveTurretName(damageData.sourceTurret, out rarity, out ilvl);
            }
            else if (damageData.isDamageOverTime)
            {
                tName = "Extraction DoT";
                cat = "skill";
            }
            else
            {
                tName = "Industry Skill / Effect";
                cat = "skill";
            }

            string key = $"{cat}:{tName}:{rarity}:{ilvl}";
            if (!dict.TryGetValue(key, out var tool))
            {
                tool = new ToolContribution
                {
                    Key = key,
                    Name = tName,
                    Rarity = rarity,
                    ItemLevel = ilvl,
                    Category = cat
                };
                dict[key] = tool;
            }
            return tool;
        }

        private static void ResolveDirectUnitIdentity(AbstractUnit unit, out string key, out string name, out string shipClass, out string rarity)
        {
            rarity = string.Empty;
            if (unit == null)
            {
                key = "unknown";
                name = "Fleet";
                shipClass = "Unknown";
                return;
            }

            var data = unit.unitData;
            shipClass = ResolveUnitClassName(unit, data);
            if (data is SpaceShipData ssd)
            {
                rarity = ssd.shipRarity.ToString();
                name = !string.IsNullOrWhiteSpace(ssd.name) ? TranslateIfNeeded(ssd.name) : shipClass;
                key = !string.IsNullOrWhiteSpace(ssd.guid) ? ssd.guid : $"{name}|{shipClass}";
                return;
            }

            name = shipClass;
            key = $"{name}|{unit.GetHashCode()}";
        }

        private static string ResolveTurretName(AbstractTurret turret, out string rarity, out int ilvl)
        {
            rarity = string.Empty;
            ilvl = 0;
            if (turret == null) return "Unknown Tool";

            if (turret.item != null)
            {
                rarity = turret.item.rarity.ToString();
                ilvl = turret.item.itemLevel;
                string itemName = ResolveItemName(turret.item);
                if (!string.IsNullOrWhiteSpace(itemName) && itemName != "Unknown") return itemName;
            }
            if (!string.IsNullOrWhiteSpace(turret.typeDisplayName)) return TranslateIfNeeded(turret.typeDisplayName);
            string raw = TranslateIfNeeded(turret.name);
            if (raw.EndsWith("(Clone)", StringComparison.Ordinal)) raw = raw.Substring(0, raw.Length - 7).Trim();
            return string.IsNullOrWhiteSpace(raw) ? "Unknown Tool" : raw;
        }

        private static string ResolveUnitClassName(AbstractUnit unit, AbstractUnitData data)
        {
            if (data is SpaceShipData ssd && ssd.shipClass != null)
            {
                string dn = TranslateIfNeeded(ssd.shipClass.displayName);
                if (!string.IsNullOrWhiteSpace(dn)) return dn;
                if (!string.IsNullOrWhiteSpace(ssd.shipClass.name)) return ssd.shipClass.name;
            }
            if (data?.unitDefinition != null)
            {
                string raw = TranslateIfNeeded(data.unitDefinition.name);
                if (!string.IsNullOrWhiteSpace(raw)) return raw;
            }
            if (unit != null)
            {
                string uName = unit.name ?? string.Empty;
                if (uName.EndsWith("(Clone)", StringComparison.Ordinal)) uName = uName.Substring(0, uName.Length - 7).Trim();
                if (!string.IsNullOrWhiteSpace(uName)) return uName;
            }
            return "Unknown";
        }

        private static string ResolveItemName(InventoryItemType item)
        {
            if (item == null) return "Unknown";
            string raw = !string.IsNullOrEmpty(item.displayName) ? item.displayName : item.identifier;
            if (string.IsNullOrEmpty(raw)) return "Unknown";
            return TranslateIfNeeded(raw);
        }

        private static string TranslateIfNeeded(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string resolved = raw.StartsWith("@", StringComparison.Ordinal) ? (Translation.Translate(raw) ?? raw) : raw;
            return resolved.IndexOf('#') >= 0 ? HighlightMarkupRegex.Replace(resolved, "$1") : resolved;
        }

        private static string GetCurrentSaveId()
        {
            try
            {
                var gp = GamePlayer.current;
                if (gp == null) return string.Empty;
                string name = gp.commander?.GetFullName();
                return !string.IsNullOrWhiteSpace(name) ? name : "default";
            }
            catch
            {
                return "default";
            }
        }

        private static string SanitizeSaveId(string saveId)
        {
            if (string.IsNullOrWhiteSpace(saveId)) return "default";
            var sb = new StringBuilder(saveId.Length);
            foreach (char c in saveId)
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            string s = sb.ToString().Trim('_');
            return string.IsNullOrEmpty(s) ? "default" : s;
        }

        private string GetReportsFilePath(string saveId)
        {
            string dir = Path.Combine(_rootDir, SanitizeSaveId(saveId));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "field_reports.jsonl");
        }

        private void AppendToDisk(string saveId, string jsonLine)
        {
            try
            {
                File.AppendAllText(GetReportsFilePath(saveId), jsonLine + "\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"FieldReportTracker: failed to persist report: {ex.Message}");
            }
        }

        private void RewriteDisk(string saveId, List<string> lines)
        {
            try
            {
                File.WriteAllLines(GetReportsFilePath(saveId), lines, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"FieldReportTracker: failed to rewrite field_reports.jsonl: {ex.Message}");
            }
        }

        private void LoadFromDiskLocked(string saveId)
        {
            try
            {
                string path = GetReportsFilePath(saveId);
                if (!File.Exists(path)) return;

                foreach (string line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        if (JsonUtil.Parse(line) is Dictionary<string, object> obj)
                        {
                            string id = GetStr(obj, "id");
                            if (string.IsNullOrEmpty(id)) continue;
                            var stored = new StoredFieldReport
                            {
                                Id = id,
                                Timestamp = GetStr(obj, "timestamp"),
                                FieldType = GetStr(obj, "fieldType"),
                                IsRift = GetBool(obj, "isRift"),
                                IsFullClear = GetBool(obj, "isFullClear"),
                                PoiName = GetStr(obj, "poiName"),
                                SystemName = GetStr(obj, "systemName"),
                                Faction = GetStr(obj, "faction"),
                                Level = GetInt(obj, "level"),
                                ActiveWorkSec = GetDouble(obj, "activeWorkSec"),
                                TotalElapsedSec = GetDouble(obj, "totalElapsedSec"),
                                AwaySec = GetDouble(obj, "awaySec"),
                                Trips = GetInt(obj, "trips"),
                                InitialTargets = GetInt(obj, "initialTargets"),
                                TargetsCleared = GetInt(obj, "targetsCleared"),
                                TotalPower = GetDouble(obj, "totalPower"),
                                PowerPerSec = GetDouble(obj, "powerPerSec"),
                                TotalItems = GetLong(obj, "totalItems"),
                                TotalVolumeM3 = GetDouble(obj, "totalVolumeM3"),
                                M3PerMin = GetDouble(obj, "m3PerMin"),
                                TotalCreditsLooted = GetLong(obj, "totalCreditsLooted"),
                                TotalEstValue = GetLong(obj, "totalEstValue"),
                                RawJson = line.Trim()
                            };
                            _reports.Add(stored);
                            _byId[id] = stored;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"FieldReportTracker: failed to load field_reports.jsonl: {ex.Message}");
            }
        }

        private static string ExtractIdParam(string payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return string.Empty;
            string s = payload.Trim();
            if (s.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    if (JsonUtil.Parse(s) is Dictionary<string, object> obj) return GetStr(obj, "id");
                }
                catch { }
                return string.Empty;
            }
            if (s.StartsWith("?", StringComparison.Ordinal)) s = s.Substring(1);
            foreach (string part in s.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq).Equals("id", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part.Substring(eq + 1));
                }
            }
            return s;
        }

        private static string GetStr(Dictionary<string, object> obj, string key) =>
            obj.TryGetValue(key, out var v) && v != null ? v.ToString() : string.Empty;

        private static int GetInt(Dictionary<string, object> obj, string key)
        {
            if (!obj.TryGetValue(key, out var v) || v == null) return 0;
            if (v is int i) return i;
            if (v is long l) return (int)l;
            if (v is double d) return (int)Math.Round(d);
            return int.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out int r) ? r : 0;
        }

        private static long GetLong(Dictionary<string, object> obj, string key)
        {
            if (!obj.TryGetValue(key, out var v) || v == null) return 0L;
            if (v is long l) return l;
            if (v is int i) return i;
            if (v is double d) return (long)Math.Round(d);
            return long.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out long r) ? r : 0L;
        }

        private static double GetDouble(Dictionary<string, object> obj, string key)
        {
            if (!obj.TryGetValue(key, out var v) || v == null) return 0.0;
            if (v is double d) return d;
            if (v is long l) return l;
            if (v is int i) return i;
            return double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double r) ? r : 0.0;
        }

        private static bool GetBool(Dictionary<string, object> obj, string key)
        {
            if (!obj.TryGetValue(key, out var v) || v == null) return false;
            if (v is bool b) return b;
            return bool.TryParse(v.ToString(), out bool r) && r;
        }

        // ------------------------------------------------------------------
        // JSON Serialization (100% thread-safe: uses DateTime.UtcNow only)
        // ------------------------------------------------------------------

        private static void AppendActiveRunSummary(StringBuilder sb, ActiveFieldRun run)
        {
            DateTime nowUtc = DateTime.UtcNow;
            double totalElapsed = run.FirstWorkUtc.HasValue
                ? Math.Max(0.1, (nowUtc - run.FirstWorkUtc.Value).TotalSeconds)
                : Math.Max(0.1, (nowUtc - run.StartedUtc).TotalSeconds);
            double activeSec = Math.Max(0.1, run.ActiveWorkSec > 0.1 ? run.ActiveWorkSec : (run.FirstWorkUtc.HasValue ? Math.Max(0.1, totalElapsed - run.AwaySec) : 0.0));
            double m3PerMin = activeSec > 0.5 ? run.TotalVolumeM3 / (activeSec / 60.0) : 0.0;
            double pwrPerSec = activeSec > 0.5 ? run.Totals.TotalPower / activeSec : 0.0;
            int cleared = Math.Max(run.TargetsCleared, Math.Max(0, run.InitialTargets - run.RemainingTargets));

            sb.Append('{');
            sb.Append("\"fieldType\":"); JsonUtil.AppendString(sb, run.FieldType);
            sb.Append(",\"isRift\":"); JsonUtil.AppendBool(sb, run.IsRift);
            sb.Append(",\"poiName\":"); JsonUtil.AppendString(sb, run.PoiName);
            sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, run.SystemName);
            sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, run.Faction);
            sb.Append(",\"level\":").Append(run.Level);
            sb.Append(",\"away\":"); JsonUtil.AppendBool(sb, run.CurrentlyAway);
            sb.Append(",\"trips\":").Append(run.Trips);
            sb.Append(",\"activeWorkSec\":"); JsonUtil.AppendDouble(sb, activeSec);
            sb.Append(",\"totalElapsedSec\":"); JsonUtil.AppendDouble(sb, totalElapsed);
            sb.Append(",\"awaySec\":"); JsonUtil.AppendDouble(sb, run.AwaySec);
            sb.Append(",\"initialTargets\":").Append(run.InitialTargets);
            sb.Append(",\"remainingTargets\":").Append(run.RemainingTargets);
            sb.Append(",\"targetsCleared\":").Append(cleared);
            sb.Append(",\"hasSurface\":"); JsonUtil.AppendBool(sb, run.InitialSurfaceHp > 0);
            sb.Append(",\"hasCore\":"); JsonUtil.AppendBool(sb, run.InitialCoreHp > 0);
            sb.Append(",\"surfacePct\":"); JsonUtil.AppendDouble(sb, run.SurfaceRemainingPct);
            sb.Append(",\"corePct\":"); JsonUtil.AppendDouble(sb, run.CoreRemainingPct);
            sb.Append(",\"totalPower\":"); JsonUtil.AppendDouble(sb, run.Totals.TotalPower);
            sb.Append(",\"powerPerSec\":"); JsonUtil.AppendDouble(sb, pwrPerSec);
            sb.Append(",\"totalItems\":").Append(run.TotalItems);
            sb.Append(",\"totalVolumeM3\":"); JsonUtil.AppendDouble(sb, run.TotalVolumeM3);
            sb.Append(",\"m3PerMin\":"); JsonUtil.AppendDouble(sb, m3PerMin);
            sb.Append(",\"totalCreditsLooted\":").Append(run.TotalCreditsLooted);
            sb.Append(",\"totalEstValue\":").Append(run.TotalEstValue);
            sb.Append('}');
        }

        private static string SerializeFinalReport(
            ActiveFieldRun run,
            string id,
            string timestampIso,
            bool isFullClear,
            double activeWorkSec,
            double totalElapsedSec,
            int targetsCleared)
        {
            var sb = new StringBuilder(16384);
            double totalPwr = run.Totals.TotalPower;
            double pwrPerSec = totalPwr / activeWorkSec;
            double m3PerMin = run.TotalVolumeM3 / (activeWorkSec / 60.0);
            double itemsPerMin = run.TotalItems / (activeWorkSec / 60.0);

            sb.Append('{');
            sb.Append("\"id\":"); JsonUtil.AppendString(sb, id);
            sb.Append(",\"timestamp\":"); JsonUtil.AppendString(sb, timestampIso);
            sb.Append(",\"fieldType\":"); JsonUtil.AppendString(sb, run.FieldType);
            sb.Append(",\"isRift\":"); JsonUtil.AppendBool(sb, run.IsRift);
            sb.Append(",\"isFullClear\":"); JsonUtil.AppendBool(sb, isFullClear);
            sb.Append(",\"poiName\":"); JsonUtil.AppendString(sb, run.PoiName);
            sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, run.SystemName);
            sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, run.Faction);
            sb.Append(",\"level\":").Append(run.Level);

            sb.Append(",\"activeWorkSec\":"); JsonUtil.AppendDouble(sb, activeWorkSec);
            sb.Append(",\"totalElapsedSec\":"); JsonUtil.AppendDouble(sb, totalElapsedSec);
            sb.Append(",\"awaySec\":"); JsonUtil.AppendDouble(sb, run.AwaySec);
            sb.Append(",\"trips\":").Append(run.Trips);

            sb.Append(",\"initialTargets\":").Append(run.InitialTargets);
            sb.Append(",\"remainingTargets\":").Append(run.RemainingTargets);
            sb.Append(",\"targetsCleared\":").Append(targetsCleared);
            sb.Append(",\"initialSurfaceHp\":"); JsonUtil.AppendDouble(sb, run.InitialSurfaceHp);
            sb.Append(",\"initialCoreHp\":"); JsonUtil.AppendDouble(sb, run.InitialCoreHp);
            sb.Append(",\"surfaceRemainingPct\":"); JsonUtil.AppendDouble(sb, run.SurfaceRemainingPct);
            sb.Append(",\"coreRemainingPct\":"); JsonUtil.AppendDouble(sb, run.CoreRemainingPct);

            sb.Append(",\"totalPower\":"); JsonUtil.AppendDouble(sb, totalPwr);
            sb.Append(",\"surfacePower\":"); JsonUtil.AppendDouble(sb, run.Totals.SurfacePower);
            sb.Append(",\"corePower\":"); JsonUtil.AppendDouble(sb, run.Totals.CorePower);
            sb.Append(",\"powerPerSec\":"); JsonUtil.AppendDouble(sb, pwrPerSec);
            sb.Append(",\"peakPowerPerSec\":"); JsonUtil.AppendDouble(sb, run.PeakPowerPerSec);

            sb.Append(",\"totalItems\":").Append(run.TotalItems);
            sb.Append(",\"itemsPerMin\":"); JsonUtil.AppendDouble(sb, itemsPerMin);
            sb.Append(",\"totalVolumeM3\":"); JsonUtil.AppendDouble(sb, run.TotalVolumeM3);
            sb.Append(",\"m3PerMin\":"); JsonUtil.AppendDouble(sb, m3PerMin);
            sb.Append(",\"totalCreditsLooted\":").Append(run.TotalCreditsLooted);
            sb.Append(",\"totalEstValue\":").Append(run.TotalEstValue);

            sb.Append(",\"totals\":"); AppendExtractionStats(sb, run.Totals, activeWorkSec, totalPwr);

            sb.Append(",\"members\":[");
            bool firstM = true;
            foreach (var m in run.Members.Values.OrderByDescending(x => x.Stats.TotalPower))
            {
                if (!firstM) sb.Append(',');
                firstM = false;
                sb.Append('{');
                sb.Append("\"name\":"); JsonUtil.AppendString(sb, m.Name);
                sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, m.ShipClass);
                sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, m.Rarity);
                sb.Append(",\"isFlagship\":"); JsonUtil.AppendBool(sb, m.IsFlagship);
                sb.Append(",\"stats\":"); AppendExtractionStats(sb, m.Stats, activeWorkSec, totalPwr);

                sb.Append(",\"tools\":[");
                bool firstT = true;
                foreach (var t in m.Tools.Values.OrderByDescending(x => x.Stats.TotalPower).ThenByDescending(x => x.Stats.Hits))
                {
                    if (!firstT) sb.Append(',');
                    firstT = false;
                    AppendTool(sb, t, activeWorkSec, totalPwr);
                }
                sb.Append(']');

                sb.Append(",\"fighters\":[");
                bool firstF = true;
                foreach (var f in m.Fighters.Values.OrderByDescending(x => x.Stats.TotalPower))
                {
                    if (!firstF) sb.Append(',');
                    firstF = false;
                    sb.Append('{');
                    sb.Append("\"name\":"); JsonUtil.AppendString(sb, f.Name);
                    sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, f.ShipClass);
                    sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, f.Rarity);
                    sb.Append(",\"stats\":"); AppendExtractionStats(sb, f.Stats, activeWorkSec, totalPwr);
                    sb.Append(",\"tools\":[");
                    bool firstFt = true;
                    foreach (var ft in f.Tools.Values.OrderByDescending(x => x.Stats.TotalPower))
                    {
                        if (!firstFt) sb.Append(',');
                        firstFt = false;
                        AppendTool(sb, ft, activeWorkSec, totalPwr);
                    }
                    sb.Append("]}");
                }
                sb.Append(']');

                sb.Append(",\"drones\":[");
                bool firstD = true;
                foreach (var d in m.Drones.Values.OrderByDescending(x => x.Stats.TotalPower))
                {
                    if (!firstD) sb.Append(',');
                    firstD = false;
                    AppendTool(sb, d, activeWorkSec, totalPwr);
                }
                sb.Append("]}");
            }
            sb.Append(']');

            sb.Append(",\"yields\":[");
            var sortedYields = run.Yields.OrderByDescending(y => y.Aspects.Count > 0).ThenByDescending(y => y.EstValue).ThenByDescending(y => y.Amount).ToList();
            for (int i = 0; i < sortedYields.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var y = sortedYields[i];
                sb.Append('{');
                sb.Append("\"name\":"); JsonUtil.AppendString(sb, y.Name);
                sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, y.Rarity);
                sb.Append(",\"category\":"); JsonUtil.AppendString(sb, y.Category);
                sb.Append(",\"itemLevel\":").Append(y.ItemLevel);
                sb.Append(",\"amount\":").Append(y.Amount);
                sb.Append(",\"volumeM3\":"); JsonUtil.AppendDouble(sb, Math.Round(y.VolumeM3, 2));
                sb.Append(",\"estValue\":").Append(y.EstValue);
                if (y.Aspects != null && y.Aspects.Count > 0)
                {
                    sb.Append(",\"aspects\":[");
                    for (int a = 0; a < y.Aspects.Count; a++)
                    {
                        if (a > 0) sb.Append(',');
                        sb.Append("{\"name\":"); JsonUtil.AppendString(sb, y.Aspects[a].Name);
                        sb.Append(",\"description\":"); JsonUtil.AppendString(sb, y.Aspects[a].Description);
                        sb.Append('}');
                    }
                    sb.Append(']');
                }
                sb.Append('}');
            }
            sb.Append(']');

            sb.Append(",\"timeline\":[");
            for (int i = 0; i < run.Timeline.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var s = run.Timeline[i];
                sb.Append('{');
                sb.Append("\"t\":"); JsonUtil.AppendDouble(sb, Math.Round(s.ElapsedSec, 1));
                sb.Append(",\"s\":"); JsonUtil.AppendDouble(sb, Math.Round(s.SurfacePct, 1));
                sb.Append(",\"c\":"); JsonUtil.AppendDouble(sb, Math.Round(s.CorePct, 1));
                sb.Append(",\"pwr\":"); JsonUtil.AppendDouble(sb, Math.Round(s.PowerPerSec, 1));
                sb.Append(",\"m3\":"); JsonUtil.AppendDouble(sb, Math.Round(s.M3PerSec, 2));
                if (s.Away) sb.Append(",\"away\":true");
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendTool(StringBuilder sb, ToolContribution t, double activeWorkSec, double totalPwr)
        {
            sb.Append('{');
            sb.Append("\"name\":"); JsonUtil.AppendString(sb, t.Name);
            sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, t.Rarity);
            sb.Append(",\"itemLevel\":").Append(t.ItemLevel);
            sb.Append(",\"category\":"); JsonUtil.AppendString(sb, t.Category);
            sb.Append(",\"stats\":"); AppendExtractionStats(sb, t.Stats, activeWorkSec, totalPwr);
            sb.Append('}');
        }

        private static void AppendExtractionStats(StringBuilder sb, ExtractionStats s, double activeWorkSec, double totalPwr)
        {
            double sharePct = totalPwr > 0 ? (100.0 * s.TotalPower / totalPwr) : 0.0;
            double rate = activeWorkSec > 0 ? (s.TotalPower / activeWorkSec) : 0.0;
            double critPct = s.Hits > 0 ? (100.0 * s.Crits / s.Hits) : 0.0;

            sb.Append('{');
            sb.Append("\"total\":"); JsonUtil.AppendDouble(sb, s.TotalPower);
            sb.Append(",\"surface\":"); JsonUtil.AppendDouble(sb, s.SurfacePower);
            sb.Append(",\"core\":"); JsonUtil.AppendDouble(sb, s.CorePower);
            sb.Append(",\"rate\":"); JsonUtil.AppendDouble(sb, rate);
            sb.Append(",\"sharePct\":"); JsonUtil.AppendDouble(sb, sharePct);
            sb.Append(",\"hits\":").Append(s.Hits);
            sb.Append(",\"crits\":").Append(s.Crits);
            sb.Append(",\"critPct\":"); JsonUtil.AppendDouble(sb, critPct);
            sb.Append(",\"maxHit\":"); JsonUtil.AppendDouble(sb, s.MaxHit);
            sb.Append(",\"cleared\":").Append(s.TargetsCleared);
            sb.Append('}');
        }
    }
}
