using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Behaviour.Equipment;
using Behaviour.Item;
using Behaviour.Item.Usable;
using Behaviour.Managers;
using Behaviour.Unit;
using Behaviour.Util;
using Behaviour.Weapons;
using Source.Combat;
using Source.Data;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Item;
using Source.Player;
using Source.Simulation;
using Source.SpaceShip;
using Source.Util;
using UnityEngine;

namespace EchoMonitor
{
    public sealed class BossKillTracker
    {
        private static readonly Regex HighlightMarkupRegex = new Regex("#([^<>#]*)#", RegexOptions.Compiled);
        private static readonly DamageType[] AllDamageTypes = (DamageType[])Enum.GetValues(typeof(DamageType));

        private sealed class DamageStats
        {
            public double RawDamage;
            public double AppliedDamage;
            public double ShieldDamage;
            public double ArmorDamage;
            public double HullDamage;
            public double Overkill;
            public double MitigatedDamage;
            public int Hits;
            public int Crits;
            public int MegaCrits;
            public int BlockedHits;
            public double MaxHit;
            public double DotDamage;
            public double SecondaryDamage;
            public double ReflectedDamage;
            public double EmpDamage;
            public readonly Dictionary<string, double> ByDamageType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            public void AddHit(
                double raw,
                double applied,
                double shield,
                double armor,
                double hull,
                double overkill,
                double mitigated,
                int critCount,
                bool blocked,
                bool isDot,
                bool isSecondary,
                bool isReflected,
                double empHit,
                string damageTypeName)
            {
                RawDamage += raw;
                AppliedDamage += applied;
                ShieldDamage += shield;
                ArmorDamage += armor;
                HullDamage += hull;
                Overkill += overkill;
                MitigatedDamage += mitigated;
                Hits++;
                if (critCount > 0) Crits++;
                if (critCount >= 2) MegaCrits++;
                if (blocked) BlockedHits++;
                if (applied > MaxHit) MaxHit = applied;
                if (isDot) DotDamage += applied;
                if (isSecondary) SecondaryDamage += applied;
                if (isReflected) ReflectedDamage += applied;
                if (empHit > 0) EmpDamage += empHit;

                if (!string.IsNullOrEmpty(damageTypeName) && applied > 0)
                {
                    ByDamageType[damageTypeName] = ByDamageType.TryGetValue(damageTypeName, out double prev)
                        ? prev + applied
                        : applied;
                }
            }
        }

        private sealed class WeaponContribution
        {
            public string Key;
            public string Name;
            public string Rarity = string.Empty;
            public int ItemLevel;
            public string Category = "turret";
            public readonly DamageStats Stats = new DamageStats();
        }

        private sealed class FighterContribution
        {
            public string Key;
            public string Name;
            public string ShipClass;
            public string Rarity = string.Empty;
            public readonly DamageStats Stats = new DamageStats();
            public readonly Dictionary<string, WeaponContribution> Weapons = new Dictionary<string, WeaponContribution>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class MemberContribution
        {
            public string Key;
            public string Name;
            public string ShipClass;
            public string Rarity = string.Empty;
            public bool IsFlagship;
            public readonly DamageStats Stats = new DamageStats();
            public readonly DamageStats DirectStats = new DamageStats();
            public readonly DamageStats FightersStats = new DamageStats();
            public readonly DamageStats DronesStats = new DamageStats();
            public readonly Dictionary<string, WeaponContribution> Weapons = new Dictionary<string, WeaponContribution>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, FighterContribution> Fighters = new Dictionary<string, FighterContribution>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, WeaponContribution> Drones = new Dictionary<string, WeaponContribution>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class IncomingMemberDamage
        {
            public string Key;
            public string Name;
            public string ShipClass;
            public bool IsFlagship;
            public double TotalTaken;
            public double ShieldTaken;
            public double ArmorTaken;
            public double HullTaken;
            public double MaxHitTaken;
            public int HitsTaken;
            public int CritsTaken;
        }

        private sealed class TimelineSample
        {
            public double ElapsedSec;
            public double ShieldPct;
            public double ArmorPct;
            public double HullPct;
            public double Dps;
            public double RawDps;
            public double RegenPerSec;
            public double IncomingDps;
            public bool Paused;
            public bool Breach;
        }

        private sealed class BossLootItem
        {
            public string Name;
            public string Rarity;
            public string Category;
            public int ItemLevel;
            public long Amount;
            public bool FromAdd;
            public List<ModuleAspectInfo> Aspects = new List<ModuleAspectInfo>();
        }

        private sealed class ActiveEncounter
        {
            public AbstractUnit BossUnit;
            public string SaveId = "default";
            public string BossId = string.Empty;
            public string BossName = string.Empty;
            public string ShipClass = string.Empty;
            public string ShipSize = string.Empty;
            public string Faction = string.Empty;
            public string Rank = string.Empty;
            public int Level;
            public bool IsInfiniteCore;
            public int InfiniteCoreTier;
            public int CareerKillNumber;
            public string SystemName = string.Empty;
            public string PoiName = string.Empty;
            public MapPointOfInterest LurePoi;

            public DateTime SpawnUtc;
            public DateTime? FirstHitUtc;
            public DateTime? LastHitUtc;
            public float SpawnUnscaledTime;
            public float FirstHitUnscaledTime = -1f;
            public float LastSampleUnscaledTime;
            public double PausedSec;
            public int Reentries;
            public bool CurrentlyPaused;

            public double BaseMaxShield;
            public double BaseMaxArmor;
            public double BaseMaxHull;
            public double InitialShield;
            public double InitialArmor;
            public double InitialHull;
            public double LastKnownShield;
            public double LastKnownArmor;
            public double LastKnownHull;

            public readonly List<string> BossWeapons = new List<string>();
            public readonly List<string> BossBuffs = new List<string>();
            public readonly Dictionary<string, double> BossResists = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            public readonly DamageStats Totals = new DamageStats();
            public readonly Dictionary<string, MemberContribution> Members = new Dictionary<string, MemberContribution>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, IncomingMemberDamage> Incoming = new Dictionary<string, IncomingMemberDamage>(StringComparer.OrdinalIgnoreCase);
            public readonly List<BossLootItem> Loot = new List<BossLootItem>();
            public readonly List<TimelineSample> Timeline = new List<TimelineSample>();

            public double TotalIncomingDamage;
            public double PeakDps;
            public double PeakIncomingDps;
            public int DronesLost;
            public int FightersLost;
            public int EmergencyWarps;

            // Per-second bucket accumulators
            public double BucketApplied;
            public double BucketRaw;
            public double BucketIncoming;
            public double PrevTotalRegen;
            public bool BucketBreach;

            public bool KillInProgress;
            public bool Finalized;
        }

        private sealed class StoredBossKill
        {
            public string Id;
            public string Timestamp;
            public string BossId;
            public string BossName;
            public string ShipClass;
            public string Faction;
            public int Level;
            public bool IsInfiniteCore;
            public int InfiniteCoreTier;
            public int CareerKillNumber;
            public bool DefeatedByBoarding;
            public string SystemName;
            public string FinalBlowShip;
            public string FinalBlowWeapon;
            public double CombatTtkSec;
            public double TotalEncounterSec;
            public double BaseMaxTotal;
            public double TotalRegen;
            public double RegenMultiplier;
            public double PostResistEhp;
            public double PreResistGrossDamage;
            public double CombatDps;
            public double PeakDps;
            public int LootCount;
            public string RawJson;
        }

        private readonly string _rootDir;
        private readonly object _lock = new object();
        private readonly List<StoredBossKill> _kills = new List<StoredBossKill>();
        private readonly Dictionary<string, StoredBossKill> _byId = new Dictionary<string, StoredBossKill>(StringComparer.Ordinal);
        private string _loadedSaveId;
        private int _seq;

        private ActiveEncounter _active;
        private AbstractUnit _lastFinalizedUnit;
        private string _lastFinalizedBossKillId;
        private float _lastFinalizedTime;

        public BossKillTracker(string configRootPath)
        {
            _rootDir = Path.Combine(configRootPath, "EchoMonitor");
            Directory.CreateDirectory(_rootDir);
        }

        public bool HasActiveBoss
        {
            get
            {
                lock (_lock)
                {
                    return _active != null && !_active.Finalized;
                }
            }
        }

        public bool IsActiveBoss(AbstractUnit unit)
        {
            if (unit == null) return false;
            lock (_lock)
            {
                return _active != null && !_active.Finalized && ReferenceEquals(_active.BossUnit, unit);
            }
        }

        public bool IsEnemyInActiveBossEncounter(AbstractUnit unit)
        {
            if (unit == null) return false;
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return false;
                if (ReferenceEquals(_active.BossUnit, unit)) return true;
                if (unit.unitData == null || !unit.unitData.IsPlayerEnemy()) return false;
                if (unit is SpaceShip ss && ss.isCarrierFighter && ReferenceEquals(ss.carrierCommander, _active.BossUnit)) return true;
                if (unit is Drone dr && ReferenceEquals(dr.droneCommander, _active.BossUnit)) return true;
                if (_active.LurePoi != null && GamePlayer.current != null && ReferenceEquals(GamePlayer.current.currentPointOfInterest, _active.LurePoi))
                {
                    return true;
                }
                return false;
            }
        }

        public bool IsActiveOrJustFinalizedBoss(AbstractUnit unit)
        {
            if (unit == null) return false;
            lock (_lock)
            {
                if (_active != null && ReferenceEquals(_active.BossUnit, unit)) return true;
                if (_lastFinalizedUnit != null && ReferenceEquals(_lastFinalizedUnit, unit) && (Time.unscaledTime - _lastFinalizedTime) < 5f)
                {
                    return true;
                }
                return false;
            }
        }

        public string GetJustFinalizedBossKillId(AbstractUnit unit)
        {
            if (unit == null) return string.Empty;
            lock (_lock)
            {
                if (_lastFinalizedUnit != null && ReferenceEquals(_lastFinalizedUnit, unit) && (Time.unscaledTime - _lastFinalizedTime) < 5f)
                {
                    return _lastFinalizedBossKillId ?? string.Empty;
                }
                return string.Empty;
            }
        }

        public void EnsureLoadedForSave(string saveId)
        {
            string normalized = SanitizeSaveId(saveId);
            lock (_lock)
            {
                if (string.Equals(_loadedSaveId, normalized, StringComparison.Ordinal)) return;
                _loadedSaveId = normalized;
                _kills.Clear();
                _byId.Clear();
                LoadFromDiskLocked(normalized);
            }
        }

        public void OnBossRegistered(AbstractUnit boss, string bossId)
        {
            if (boss == null || string.IsNullOrWhiteSpace(bossId)) return;
            try
            {
                string saveId = GetCurrentSaveId();
                EnsureLoadedForSave(saveId);

                lock (_lock)
                {
                    if (_active != null && !_active.Finalized && ReferenceEquals(_active.BossUnit, boss))
                    {
                        // Refresh base HP if buffs were just applied
                        RefreshBossStatsLocked(_active, boss);
                        return;
                    }

                    var enc = BuildEncounter(boss, bossId, saveId);
                    _active = enc;
                    Plugin.Log?.LogInfo($"BossKillTracker: tracking Boss Signal '{enc.BossName}' ({bossId}, Lv {enc.Level}, Base HP {enc.BaseMaxShield + enc.BaseMaxArmor + enc.BaseMaxHull:F0})");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"BossKillTracker.OnBossRegistered error: {ex.Message}");
            }
        }

        public void EnsureActiveBossFromDamage(AbstractUnit unit)
        {
            if (unit == null) return;
            string bossId = unit.unitData?.pocketBossId;
            if (string.IsNullOrWhiteSpace(bossId)) return;
            lock (_lock)
            {
                if (_active != null && !_active.Finalized && ReferenceEquals(_active.BossUnit, unit)) return;
            }
            OnBossRegistered(unit, bossId);
        }

        public void MarkBossKillInProgress(string bossId)
        {
            lock (_lock)
            {
                if (_active != null && !_active.Finalized &&
                    (string.IsNullOrEmpty(bossId) || string.Equals(_active.BossId, bossId, StringComparison.OrdinalIgnoreCase)))
                {
                    _active.KillInProgress = true;
                }
            }
        }

        public void OnBossCleared()
        {
            lock (_lock)
            {
                if (_active != null && !_active.Finalized)
                {
                    if (_active.KillInProgress)
                    {
                        // ClearActiveBoss() was called from PocketBossManager.OnBossKilled()
                        // while DropBossLoot() is still running; keep encounter alive until
                        // HandleHullDestroyedPostfix finalizes it with all dropped loot.
                        return;
                    }
                    Plugin.Log?.LogInfo($"BossKillTracker: discarding unfinished encounter for '{_active.BossName}'");
                    _active = null;
                }
            }
        }

        public void RecordDamageToBoss(
            AbstractUnit boss,
            DamageData damageData,
            float rawDamageBefore,
            float shieldBefore,
            float armorBefore,
            float hullBefore,
            int critCountBefore)
        {
            if (boss == null || damageData == null) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized || !ReferenceEquals(_active.BossUnit, boss)) return;

                float now = Time.unscaledTime;
                DateTime nowUtc = DateTime.UtcNow;
                if (!_active.FirstHitUtc.HasValue)
                {
                    _active.FirstHitUtc = nowUtc;
                    _active.FirstHitUnscaledTime = now;
                    // Refresh base HP at first hit in case boss buffs settled after spawn
                    RefreshBossStatsLocked(_active, boss);
                }
                _active.LastHitUtc = nowUtc;

                double raw = Math.Max(0.0, rawDamageBefore);
                double shieldDmg = Math.Max(0.0, damageData.absorbedByShield);
                double armorDmg = Math.Max(0.0, damageData.absorbedByArmor);
                double hullAfter = Math.Max(0.0, boss.currentHullHP);
                double hullActual = Math.Max(0.0, hullBefore - hullAfter);
                double hullAttempt = Math.Max(0.0, damageData.damageAmount);
                double overkill = Math.Max(0.0, hullAttempt - hullActual);
                double applied = shieldDmg + armorDmg + hullActual;
                double postResistTotal = shieldDmg + armorDmg + hullAttempt;
                double mitigated = Math.Max(0.0, raw - postResistTotal);
                bool blocked = raw > 0.001 && postResistTotal <= 0.001;
                int crits = Math.Max(critCountBefore, damageData.critCount);

                string dmgTypeName;
                try
                {
                    dmgTypeName = TranslateIfNeeded(damageData.type.GetDisplayName());
                    if (string.IsNullOrWhiteSpace(dmgTypeName)) dmgTypeName = damageData.type.ToString();
                }
                catch
                {
                    dmgTypeName = damageData.type.ToString();
                }

                _active.LastKnownShield = Math.Max(0.0, boss.currentShieldHP);
                _active.LastKnownArmor = Math.Max(0.0, boss.currentArmorHP);
                _active.LastKnownHull = hullAfter;

                _active.BucketApplied += applied;
                _active.BucketRaw += raw;

                _active.Totals.AddHit(
                    raw, applied, shieldDmg, armorDmg, hullActual, overkill, mitigated,
                    crits, blocked, damageData.isDamageOverTime, damageData.isSecondaryHit,
                    damageData.reflectedDamage, damageData.empHit, dmgTypeName);

                AttributeDamageLocked(
                    _active,
                    damageData,
                    raw, applied, shieldDmg, armorDmg, hullActual, overkill, mitigated,
                    crits, blocked, dmgTypeName);
            }
        }

        public void RecordDirectSkillDamageToBoss(
            AbstractUnit boss,
            AbstractUnit sourceShip,
            string skillName,
            double shieldDmg,
            double armorDmg,
            double hullDmg)
        {
            if (boss == null) return;
            double applied = Math.Max(0.0, shieldDmg) + Math.Max(0.0, armorDmg) + Math.Max(0.0, hullDmg);
            if (applied <= 0.0001) return;

            lock (_lock)
            {
                if (_active == null || _active.Finalized || !ReferenceEquals(_active.BossUnit, boss)) return;

                float now = Time.unscaledTime;
                DateTime nowUtc = DateTime.UtcNow;
                if (!_active.FirstHitUtc.HasValue)
                {
                    _active.FirstHitUtc = nowUtc;
                    _active.FirstHitUnscaledTime = now;
                    RefreshBossStatsLocked(_active, boss);
                }
                _active.LastHitUtc = nowUtc;

                _active.LastKnownShield = Math.Max(0.0, boss.currentShieldHP);
                _active.LastKnownArmor = Math.Max(0.0, boss.currentArmorHP);
                _active.LastKnownHull = Math.Max(0.0, boss.currentHullHP);

                // Do not add instant % HP strip (Breaching Charge) into 1s DPS buckets
                // so the timeline DPS scale and Peak 1s DPS reflect sustained weapon output.
                _active.BucketBreach = true;

                const string dmgTypeName = "Direct / Breach";
                _active.Totals.AddHit(
                    applied, applied, shieldDmg, armorDmg, hullDmg, 0.0, 0.0,
                    0, false, false, false, false, 0.0, dmgTypeName);

                var member = GetOrCreateMember(_active, sourceShip ?? GameplayManager.Instance?.spaceShip);
                member.Stats.AddHit(applied, applied, shieldDmg, armorDmg, hullDmg, 0.0, 0.0, 0, false, false, false, false, 0.0, dmgTypeName);
                member.DirectStats.AddHit(applied, applied, shieldDmg, armorDmg, hullDmg, 0.0, 0.0, 0, false, false, false, false, 0.0, dmgTypeName);

                string sName = string.IsNullOrWhiteSpace(skillName) ? "Active Skill" : skillName;
                string key = $"skill:{sName}";
                if (!member.Weapons.TryGetValue(key, out var w))
                {
                    w = new WeaponContribution
                    {
                        Key = key,
                        Name = sName,
                        Category = "skill"
                    };
                    member.Weapons[key] = w;
                }
                w.Stats.AddHit(applied, applied, shieldDmg, armorDmg, hullDmg, 0.0, 0.0, 0, false, false, false, false, 0.0, dmgTypeName);
            }
        }

        public void RecordDamageFromBoss(
            AbstractUnit victim,
            DamageData damageData,
            float shieldBefore,
            float armorBefore,
            float hullBefore,
            int critCountBefore)
        {
            if (victim == null || damageData == null) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;
                if (damageData.sourceUnit == null || !ReferenceEquals(damageData.sourceUnit, _active.BossUnit)) return;

                double shieldTaken = Math.Max(0.0, damageData.absorbedByShield);
                double armorTaken = Math.Max(0.0, damageData.absorbedByArmor);
                double hullTaken = Math.Max(0.0, hullBefore - Math.Max(0.0, victim.currentHullHP));
                double totalTaken = shieldTaken + armorTaken + hullTaken;
                if (totalTaken <= 0.0001) return;

                _active.TotalIncomingDamage += totalTaken;
                _active.BucketIncoming += totalTaken;

                string key, name, shipClass;
                bool isFlagship;
                if (victim is Torpedo)
                {
                    key = "torpedoes";
                    name = "Torpedoes";
                    shipClass = "Torpedoes";
                    isFlagship = false;
                }
                else
                {
                    // Roll fighter/drone incoming damage into parent carrier or track per fleet ship
                    ResolveFleetMemberIdentity(victim, out key, out name, out shipClass, out string _, out isFlagship);
                }
                if (!_active.Incoming.TryGetValue(key, out var entry))
                {
                    entry = new IncomingMemberDamage
                    {
                        Key = key,
                        Name = name,
                        ShipClass = shipClass,
                        IsFlagship = isFlagship
                    };
                    _active.Incoming[key] = entry;
                }

                entry.TotalTaken += totalTaken;
                entry.ShieldTaken += shieldTaken;
                entry.ArmorTaken += armorTaken;
                entry.HullTaken += hullTaken;
                entry.HitsTaken++;
                if (Math.Max(critCountBefore, damageData.critCount) > 0) entry.CritsTaken++;
                if (totalTaken > entry.MaxHitTaken) entry.MaxHitTaken = totalTaken;
            }
        }

        public void RecordBossLoot(InventoryItemType item, int amount, bool fromAdd = false)
        {
            if (item == null || amount <= 0) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;

                string name = ResolveItemName(item);
                string rarity = item.rarity.ToString();
                string category = item.itemCategory.ToString();
                int ilvl = item.itemLevel;
                long effectiveAmount = amount;

                if (item.TryGetState<CreditsState>(out var creditsState) && creditsState.amount > 0)
                {
                    effectiveAmount = creditsState.amount * amount;
                    ilvl = 0;
                }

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
                    ? _active.Loot.FirstOrDefault(x =>
                        x.Aspects.Count == 0 &&
                        x.FromAdd == fromAdd &&
                        string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Rarity, rarity, StringComparison.OrdinalIgnoreCase) &&
                        x.ItemLevel == ilvl)
                    : null;

                if (existing != null)
                {
                    existing.Amount += effectiveAmount;
                }
                else
                {
                    _active.Loot.Add(new BossLootItem
                    {
                        Name = name,
                        Rarity = rarity,
                        Category = category,
                        ItemLevel = ilvl,
                        Amount = effectiveAmount,
                        FromAdd = fromAdd,
                        Aspects = aspects
                    });
                }
            }
        }

        public void RecordFriendlyUnitLost(AbstractUnit unit)
        {
            if (unit == null) return;
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;
                if (unit is Drone)
                {
                    _active.DronesLost++;
                }
                else if (unit is SpaceShip ss && ss.isCarrierFighter)
                {
                    _active.FightersLost++;
                }
            }
        }

        public void RecordPlayerEmergencyWarp()
        {
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;
                _active.EmergencyWarps++;
            }
        }

        public void SampleActiveEncounterOnMainThread()
        {
            lock (_lock)
            {
                if (_active == null || _active.Finalized) return;

                float now = Time.unscaledTime;
                double dt = Math.Max(0.05, now - _active.LastSampleUnscaledTime);
                _active.LastSampleUnscaledTime = now;

                var boss = _active.BossUnit;
                bool inSamePoi = GamePlayer.current != null &&
                                 (_active.LurePoi == null || ReferenceEquals(GamePlayer.current.currentPointOfInterest, _active.LurePoi));

                if (!inSamePoi)
                {
                    if (!_active.CurrentlyPaused)
                    {
                        _active.CurrentlyPaused = true;
                    }
                    _active.PausedSec += dt;
                }
                else
                {
                    if (_active.CurrentlyPaused)
                    {
                        _active.CurrentlyPaused = false;
                        _active.Reentries++;
                    }
                }

                double curShield = boss != null ? Math.Max(0.0, boss.currentShieldHP) : _active.LastKnownShield;
                double curArmor = boss != null ? Math.Max(0.0, boss.currentArmorHP) : _active.LastKnownArmor;
                double curHull = boss != null ? Math.Max(0.0, boss.currentHullHP) : _active.LastKnownHull;
                _active.LastKnownShield = curShield;
                _active.LastKnownArmor = curArmor;
                _active.LastKnownHull = curHull;

                ComputeCurrentRegenLocked(_active, curShield, curArmor, curHull, out _, out _, out _, out double totalRegen);
                double deltaRegen = Math.Max(0.0, totalRegen - _active.PrevTotalRegen);
                _active.PrevTotalRegen = totalRegen;

                double dps = _active.BucketApplied / dt;
                double rawDps = _active.BucketRaw / dt;
                double incDps = _active.BucketIncoming / dt;
                double regenPerSec = deltaRegen / dt;

                if (dps > _active.PeakDps) _active.PeakDps = dps;
                if (incDps > _active.PeakIncomingDps) _active.PeakIncomingDps = incDps;

                bool bucketBreach = _active.BucketBreach;
                _active.BucketApplied = 0;
                _active.BucketRaw = 0;
                _active.BucketIncoming = 0;
                _active.BucketBreach = false;

                double elapsed = _active.FirstHitUnscaledTime >= 0f
                    ? Math.Max(0.0, now - _active.FirstHitUnscaledTime)
                    : Math.Max(0.0, now - _active.SpawnUnscaledTime);

                // Cap timeline to 1800 points (30 minutes at 1s resolution)
                if (_active.Timeline.Count < 1800)
                {
                    _active.Timeline.Add(new TimelineSample
                    {
                        ElapsedSec = elapsed,
                        ShieldPct = _active.BaseMaxShield > 0 ? Math.Min(100.0, 100.0 * curShield / _active.BaseMaxShield) : 0.0,
                        ArmorPct = _active.BaseMaxArmor > 0 ? Math.Min(100.0, 100.0 * curArmor / _active.BaseMaxArmor) : 0.0,
                        HullPct = _active.BaseMaxHull > 0 ? Math.Min(100.0, 100.0 * curHull / _active.BaseMaxHull) : 0.0,
                        Dps = dps,
                        RawDps = rawDps,
                        RegenPerSec = regenPerSec,
                        IncomingDps = incDps,
                        Paused = _active.CurrentlyPaused,
                        Breach = bucketBreach
                    });
                }
            }
        }

        public string FinalizeBossKill(AbstractUnit boss, DamageData killingHit, bool defeatedByBoarding)
        {
            if (boss == null) return string.Empty;
            string savedJson;
            string saveId;
            StoredBossKill stored;

            lock (_lock)
            {
                if (_active == null || _active.Finalized || !ReferenceEquals(_active.BossUnit, boss))
                {
                    return string.Empty;
                }

                _active.Finalized = true;
                float now = Time.unscaledTime;
                DateTime nowUtc = DateTime.UtcNow;

                // Flush final partial bucket into timeline
                double finalDt = Math.Max(0.1, now - _active.LastSampleUnscaledTime);
                double finalShield = defeatedByBoarding ? Math.Max(0.0, boss.currentShieldHP) : 0.0;
                double finalArmor = defeatedByBoarding ? Math.Max(0.0, boss.currentArmorHP) : 0.0;
                double finalHull = defeatedByBoarding ? Math.Max(0.0, boss.currentHullHP) : 0.0;

                ComputeCurrentRegenLocked(_active, finalShield, finalArmor, finalHull,
                    out double shieldRegen, out double armorRegen, out double hullRegen, out double totalRegen);

                double finalDps = _active.BucketApplied / finalDt;
                double finalIncDps = _active.BucketIncoming / finalDt;
                if (finalDps > _active.PeakDps) _active.PeakDps = finalDps;
                if (finalIncDps > _active.PeakIncomingDps) _active.PeakIncomingDps = finalIncDps;

                double totalEncounterSec = Math.Max(0.1, now - _active.SpawnUnscaledTime);
                double rawCombatSec = _active.FirstHitUnscaledTime >= 0f
                    ? Math.Max(0.1, now - _active.FirstHitUnscaledTime)
                    : totalEncounterSec;
                double combatTtkSec = Math.Max(0.1, rawCombatSec - _active.PausedSec);

                _active.Timeline.Add(new TimelineSample
                {
                    ElapsedSec = rawCombatSec,
                    ShieldPct = _active.BaseMaxShield > 0 ? Math.Min(100.0, 100.0 * finalShield / _active.BaseMaxShield) : 0.0,
                    ArmorPct = _active.BaseMaxArmor > 0 ? Math.Min(100.0, 100.0 * finalArmor / _active.BaseMaxArmor) : 0.0,
                    HullPct = _active.BaseMaxHull > 0 ? Math.Min(100.0, 100.0 * finalHull / _active.BaseMaxHull) : 0.0,
                    Dps = finalDps,
                    RawDps = _active.BucketRaw / finalDt,
                    RegenPerSec = Math.Max(0.0, totalRegen - _active.PrevTotalRegen) / finalDt,
                    IncomingDps = finalIncDps,
                    Paused = false,
                    Breach = _active.BucketBreach
                });

                string finalBlowShip = "Fleet";
                string finalBlowWeapon = string.Empty;
                if (killingHit != null)
                {
                    if (killingHit.sourceUnit != null)
                    {
                        ResolveFleetMemberIdentity(killingHit.sourceUnit, out _, out finalBlowShip, out _, out _, out _);
                    }
                    if (killingHit.sourceTurret != null)
                    {
                        finalBlowWeapon = ResolveTurretName(killingHit.sourceTurret, out _, out _);
                    }
                }

                string id = $"bk_{nowUtc.Ticks}_{++_seq}";
                double baseTotal = _active.BaseMaxShield + _active.BaseMaxArmor + _active.BaseMaxHull;
                double postResistEhp = _active.Totals.AppliedDamage;
                double preResistGross = _active.Totals.RawDamage;
                double regenMult = baseTotal > 0 ? postResistEhp / baseTotal : 1.0;
                double combatDps = postResistEhp / combatTtkSec;

                savedJson = SerializeFinalBossKill(
                    _active,
                    id,
                    nowUtc.ToString("o"),
                    defeatedByBoarding,
                    finalBlowShip,
                    finalBlowWeapon,
                    combatTtkSec,
                    totalEncounterSec,
                    finalShield,
                    finalArmor,
                    finalHull,
                    shieldRegen,
                    armorRegen,
                    hullRegen,
                    totalRegen);

                stored = new StoredBossKill
                {
                    Id = id,
                    Timestamp = nowUtc.ToString("o"),
                    BossId = _active.BossId,
                    BossName = _active.BossName,
                    ShipClass = _active.ShipClass,
                    Faction = _active.Faction,
                    Level = _active.Level,
                    IsInfiniteCore = _active.IsInfiniteCore,
                    InfiniteCoreTier = _active.InfiniteCoreTier,
                    CareerKillNumber = _active.CareerKillNumber,
                    DefeatedByBoarding = defeatedByBoarding,
                    SystemName = _active.SystemName,
                    FinalBlowShip = finalBlowShip,
                    FinalBlowWeapon = finalBlowWeapon,
                    CombatTtkSec = combatTtkSec,
                    TotalEncounterSec = totalEncounterSec,
                    BaseMaxTotal = baseTotal,
                    TotalRegen = totalRegen,
                    RegenMultiplier = regenMult,
                    PostResistEhp = postResistEhp,
                    PreResistGrossDamage = preResistGross,
                    CombatDps = combatDps,
                    PeakDps = _active.PeakDps,
                    LootCount = _active.Loot.Count,
                    RawJson = savedJson
                };

                _kills.Add(stored);
                _byId[id] = stored;
                saveId = _active.SaveId;
                _lastFinalizedUnit = boss;
                _lastFinalizedBossKillId = id;
                _lastFinalizedTime = now;
                _active = null;
            }

            AppendToDisk(saveId, savedJson);
            Plugin.Log?.LogInfo($"BossKillTracker: saved Boss Killmail {stored.Id} for '{stored.BossName}' (TTK {stored.CombatTtkSec:F1}s, EHP {stored.PostResistEhp:F0}, DPS {stored.CombatDps:F0})");
            return stored.Id;
        }

        public string GetBossKillsListJson()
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
                sb.Append("\"activeEncounter\":");
                if (_active != null && !_active.Finalized)
                {
                    AppendActiveEncounterSummary(sb, _active);
                }
                else
                {
                    sb.Append("null");
                }

                // Personal bests grouped by BossId
                sb.Append(",\"records\":[");
                var groups = _kills.GroupBy(k => k.BossId ?? k.BossName ?? "unknown", StringComparer.OrdinalIgnoreCase);
                bool firstRec = true;
                foreach (var g in groups.OrderByDescending(x => x.Count()).ThenBy(x => x.First().BossName))
                {
                    if (!firstRec) sb.Append(',');
                    firstRec = false;
                    var list = g.ToList();
                    var fastest = list.OrderBy(x => x.CombatTtkSec).First();
                    var highestDps = list.OrderByDescending(x => x.CombatDps).First();
                    var highestLevel = list.OrderByDescending(x => x.Level).First();
                    var maxEhp = list.OrderByDescending(x => x.PostResistEhp).First();
                    var latest = list.OrderByDescending(x => x.Timestamp).First();

                    sb.Append('{');
                    sb.Append("\"bossId\":"); JsonUtil.AppendString(sb, latest.BossId);
                    sb.Append(",\"bossName\":"); JsonUtil.AppendString(sb, latest.BossName);
                    sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, latest.ShipClass);
                    sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, latest.Faction);
                    sb.Append(",\"killCount\":").Append(list.Count);
                    sb.Append(",\"fastestTtkSec\":"); JsonUtil.AppendDouble(sb, fastest.CombatTtkSec);
                    sb.Append(",\"fastestKillId\":"); JsonUtil.AppendString(sb, fastest.Id);
                    sb.Append(",\"bestDps\":"); JsonUtil.AppendDouble(sb, highestDps.CombatDps);
                    sb.Append(",\"bestDpsKillId\":"); JsonUtil.AppendString(sb, highestDps.Id);
                    sb.Append(",\"highestLevel\":").Append(highestLevel.Level);
                    sb.Append(",\"highestInfiniteCoreTier\":").Append(list.Max(x => x.InfiniteCoreTier));
                    sb.Append(",\"maxEhp\":"); JsonUtil.AppendDouble(sb, maxEhp.PostResistEhp);
                    sb.Append(",\"lastKilledAt\":"); JsonUtil.AppendString(sb, latest.Timestamp);
                    sb.Append('}');
                }
                sb.Append(']');

                // Kill summaries (newest first)
                sb.Append(",\"kills\":[");
                for (int i = _kills.Count - 1; i >= 0; i--)
                {
                    if (i < _kills.Count - 1) sb.Append(',');
                    var k = _kills[i];
                    sb.Append('{');
                    sb.Append("\"id\":"); JsonUtil.AppendString(sb, k.Id);
                    sb.Append(",\"timestamp\":"); JsonUtil.AppendString(sb, k.Timestamp);
                    sb.Append(",\"bossId\":"); JsonUtil.AppendString(sb, k.BossId);
                    sb.Append(",\"bossName\":"); JsonUtil.AppendString(sb, k.BossName);
                    sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, k.ShipClass);
                    sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, k.Faction);
                    sb.Append(",\"level\":").Append(k.Level);
                    sb.Append(",\"isInfiniteCore\":"); JsonUtil.AppendBool(sb, k.IsInfiniteCore);
                    sb.Append(",\"infiniteCoreTier\":").Append(k.InfiniteCoreTier);
                    sb.Append(",\"careerKillNumber\":").Append(k.CareerKillNumber);
                    sb.Append(",\"defeatedByBoarding\":"); JsonUtil.AppendBool(sb, k.DefeatedByBoarding);
                    sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, k.SystemName);
                    sb.Append(",\"finalBlowShip\":"); JsonUtil.AppendString(sb, k.FinalBlowShip);
                    sb.Append(",\"finalBlowWeapon\":"); JsonUtil.AppendString(sb, k.FinalBlowWeapon);
                    sb.Append(",\"combatTtkSec\":"); JsonUtil.AppendDouble(sb, k.CombatTtkSec);
                    sb.Append(",\"totalEncounterSec\":"); JsonUtil.AppendDouble(sb, k.TotalEncounterSec);
                    sb.Append(",\"baseMaxTotal\":"); JsonUtil.AppendDouble(sb, k.BaseMaxTotal);
                    sb.Append(",\"totalRegen\":"); JsonUtil.AppendDouble(sb, k.TotalRegen);
                    sb.Append(",\"regenMultiplier\":"); JsonUtil.AppendDouble(sb, k.RegenMultiplier);
                    sb.Append(",\"postResistEhp\":"); JsonUtil.AppendDouble(sb, k.PostResistEhp);
                    sb.Append(",\"preResistGrossDamage\":"); JsonUtil.AppendDouble(sb, k.PreResistGrossDamage);
                    sb.Append(",\"combatDps\":"); JsonUtil.AppendDouble(sb, k.CombatDps);
                    sb.Append(",\"peakDps\":"); JsonUtil.AppendDouble(sb, k.PeakDps);
                    sb.Append(",\"lootCount\":").Append(k.LootCount);
                    sb.Append('}');
                }
                sb.Append("]}");
                return sb.ToString();
            }
        }

        public string GetBossKillDetailJson(string queryOrId)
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
            return "{\"error\":\"Boss killmail not found\"}";
        }

        public string DeleteBossKill(string bodyOrQuery)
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
                _kills.Remove(found);
                saveId = _loadedSaveId ?? GetCurrentSaveId();
                remaining = _kills.Select(x => x.RawJson).ToList();
            }

            RewriteDisk(saveId, remaining);
            return "{\"ok\":true}";
        }

        // ------------------------------------------------------------------
        // Internal helpers
        // ------------------------------------------------------------------

        private static ActiveEncounter BuildEncounter(AbstractUnit boss, string bossId, string saveId)
        {
            var gp = GamePlayer.current;
            var def = Singleton<PocketBossManager>.Instance?.GetDefinition(bossId);
            var lure = gp?.currentPointOfInterest as LureSite;

            string bossName = string.Empty;
            if (def != null && !string.IsNullOrWhiteSpace(def.displayNameKey))
            {
                bossName = TranslateIfNeeded(def.displayNameKey);
            }
            if (string.IsNullOrWhiteSpace(bossName) && boss.unitData is SpaceShipData bssd)
            {
                bossName = TranslateIfNeeded(bssd.commanderData?.GetFullName());
            }
            string shipClass = ResolveUnitClassName(boss, boss.unitData);
            if (string.IsNullOrWhiteSpace(bossName)) bossName = shipClass;

            string shipSize = string.Empty;
            if (boss.unitData is SpaceShipData ssd && ssd.shipClass != null)
            {
                shipSize = ssd.shipClass.shipRoleType.GetShipType().ToString();
            }

            int escTier = 0;
            int prevKills = 0;
            if (gp != null)
            {
                gp.bossSpawnLevels.TryGetValue(bossId, out escTier);
                gp.bossKillCounts.TryGetValue(bossId, out prevKills);
            }

            float now = Time.unscaledTime;
            var enc = new ActiveEncounter
            {
                BossUnit = boss,
                SaveId = saveId,
                BossId = bossId,
                BossName = bossName,
                ShipClass = shipClass,
                ShipSize = shipSize,
                Faction = TranslateIfNeeded(boss.unitData?.faction?.name),
                Rank = boss.unitData?.unitRank.ToString() ?? "Commander",
                Level = boss.level,
                IsInfiniteCore = lure != null && lure.isInfiniteCore,
                InfiniteCoreTier = (lure != null && lure.isInfiniteCore) ? escTier : 0,
                CareerKillNumber = prevKills + 1,
                SystemName = TranslateIfNeeded(gp?.currentSystem?.name),
                PoiName = TranslateIfNeeded(gp?.currentPointOfInterest?.name),
                LurePoi = gp?.currentPointOfInterest,
                SpawnUtc = DateTime.UtcNow,
                SpawnUnscaledTime = now,
                LastSampleUnscaledTime = now
            };

            RefreshBossStatsLocked(enc, boss);

            // Capture boss weapons
            if (boss.unitData is SpaceShipData bossShipData && bossShipData.hardpoints != null)
            {
                for (int i = 0; i < bossShipData.hardpoints.Length; i++)
                {
                    var hp = bossShipData.hardpoints[i];
                    if (hp == null) continue;
                    string wn = ResolveItemName(hp);
                    if (!string.IsNullOrWhiteSpace(wn)) enc.BossWeapons.Add(wn);
                }
            }

            // Capture boss buffs
            if (def?.buffPrefabs != null)
            {
                for (int i = 0; i < def.buffPrefabs.Length; i++)
                {
                    var prefab = def.buffPrefabs[i];
                    if (prefab == null) continue;
                    string bn = TranslateIfNeeded(prefab.name);
                    if (!string.IsNullOrWhiteSpace(bn)) enc.BossBuffs.Add(bn);
                }
            }

            return enc;
        }

        private static void RefreshBossStatsLocked(ActiveEncounter enc, AbstractUnit boss)
        {
            if (enc == null || boss == null) return;
            double ms = Math.Max(0.0, boss.maxShieldHP);
            double ma = Math.Max(0.0, boss.maxArmorHP);
            double mh = Math.Max(0.0, boss.maxHullHP);
            if (ms > enc.BaseMaxShield) enc.BaseMaxShield = ms;
            if (ma > enc.BaseMaxArmor) enc.BaseMaxArmor = ma;
            if (mh > enc.BaseMaxHull) enc.BaseMaxHull = mh;

            if (!enc.FirstHitUtc.HasValue)
            {
                enc.InitialShield = Math.Max(0.0, boss.currentShieldHP);
                enc.InitialArmor = Math.Max(0.0, boss.currentArmorHP);
                enc.InitialHull = Math.Max(0.0, boss.currentHullHP);
                enc.LastKnownShield = enc.InitialShield;
                enc.LastKnownArmor = enc.InitialArmor;
                enc.LastKnownHull = enc.InitialHull;
            }

            enc.BossResists.Clear();
            foreach (var dt in AllDamageTypes)
            {
                try
                {
                    EquipStat rStat = dt.GetResistStat();
                    float val = boss.GetStat(rStat);
                    if (Math.Abs(val) > 0.0001f)
                    {
                        string dtName = TranslateIfNeeded(dt.GetDisplayName());
                        if (string.IsNullOrWhiteSpace(dtName)) dtName = dt.ToString();
                        enc.BossResists[dtName] = Math.Round(val * 100.0, 1);
                    }
                }
                catch { }
            }
        }

        private static void ComputeCurrentRegenLocked(
            ActiveEncounter enc,
            double curShield,
            double curArmor,
            double curHull,
            out double shieldRegen,
            out double armorRegen,
            out double hullRegen,
            out double totalRegen)
        {
            // Conservation identity: TotalRegen = AppliedDamage - (InitialHP - CurrentHP)
            double initS = enc.InitialShield > 0 ? enc.InitialShield : enc.BaseMaxShield;
            double initA = enc.InitialArmor > 0 ? enc.InitialArmor : enc.BaseMaxArmor;
            double initH = enc.InitialHull > 0 ? enc.InitialHull : enc.BaseMaxHull;

            shieldRegen = Math.Max(0.0, enc.Totals.ShieldDamage - Math.Max(0.0, initS - curShield));
            armorRegen = Math.Max(0.0, enc.Totals.ArmorDamage - Math.Max(0.0, initA - curArmor));
            hullRegen = Math.Max(0.0, enc.Totals.HullDamage - Math.Max(0.0, initH - curHull));
            totalRegen = shieldRegen + armorRegen + hullRegen;
        }

        private static void AttributeDamageLocked(
            ActiveEncounter enc,
            DamageData damageData,
            double raw,
            double applied,
            double shield,
            double armor,
            double hull,
            double overkill,
            double mitigated,
            int crits,
            bool blocked,
            string dmgTypeName)
        {
            var src = damageData.sourceUnit;
            bool isDot = damageData.isDamageOverTime;
            bool isSecondary = damageData.isSecondaryHit;
            bool isReflected = damageData.reflectedDamage;
            double empHit = damageData.empHit;

            if (src is Torpedo torpedo)
            {
                var launcher = torpedo.torpedoCommander ?? GameplayManager.Instance?.spaceShip;
                var member = GetOrCreateMember(enc, launcher);
                member.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                member.DirectStats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);

                string tName = damageData.sourceTurret != null
                    ? ResolveTurretName(damageData.sourceTurret, out string tRarity, out int tIlvl)
                    : "Torpedo";
                if (damageData.sourceTurret == null)
                {
                    string key = $"torpedo:{tName}";
                    if (!member.Weapons.TryGetValue(key, out var tw))
                    {
                        tw = new WeaponContribution
                        {
                            Key = key,
                            Name = tName,
                            Category = "torpedo"
                        };
                        member.Weapons[key] = tw;
                    }
                    tw.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                }
                else
                {
                    var tw = GetOrCreateWeapon(member.Weapons, damageData);
                    tw.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                }
                return;
            }

            if (src is Drone drone)
            {
                var carrier = drone.droneCommander;
                var member = GetOrCreateMember(enc, carrier);
                member.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                member.DronesStats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);

                string droneClass = ResolveUnitClassName(drone, drone.unitData);
                string droneKey = $"drone:{droneClass}";
                if (!member.Drones.TryGetValue(droneKey, out var dEntry))
                {
                    dEntry = new WeaponContribution
                    {
                        Key = droneKey,
                        Name = droneClass,
                        Category = "drone"
                    };
                    member.Drones[droneKey] = dEntry;
                }
                dEntry.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                return;
            }

            if (src is SpaceShip fighter && fighter.isCarrierFighter && fighter.carrierCommander != null)
            {
                var carrier = fighter.carrierCommander;
                var member = GetOrCreateMember(enc, carrier);
                member.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                member.FightersStats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);

                ResolveDirectUnitIdentity(fighter, out string fKey, out string fName, out string fClass, out string fRarity);
                if (!member.Fighters.TryGetValue(fKey, out var fEntry))
                {
                    fEntry = new FighterContribution
                    {
                        Key = fKey,
                        Name = fName,
                        ShipClass = fClass,
                        Rarity = fRarity
                    };
                    member.Fighters[fKey] = fEntry;
                }
                fEntry.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);

                var w = GetOrCreateWeapon(fEntry.Weapons, damageData);
                w.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
                return;
            }

            // Direct fleet ship (Flagship or Escort) or unknown
            var directMember = GetOrCreateMember(enc, src);
            directMember.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
            directMember.DirectStats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);

            var weapon = GetOrCreateWeapon(directMember.Weapons, damageData);
            weapon.Stats.AddHit(raw, applied, shield, armor, hull, overkill, mitigated, crits, blocked, isDot, isSecondary, isReflected, empHit, dmgTypeName);
        }

        private static MemberContribution GetOrCreateMember(ActiveEncounter enc, AbstractUnit unit)
        {
            ResolveFleetMemberIdentity(unit, out string key, out string name, out string shipClass, out string rarity, out bool isFlagship);
            if (!enc.Members.TryGetValue(key, out var member))
            {
                member = new MemberContribution
                {
                    Key = key,
                    Name = name,
                    ShipClass = shipClass,
                    Rarity = rarity,
                    IsFlagship = isFlagship
                };
                enc.Members[key] = member;
            }
            return member;
        }

        private static WeaponContribution GetOrCreateWeapon(Dictionary<string, WeaponContribution> dict, DamageData damageData)
        {
            string wName;
            string rarity = string.Empty;
            int ilvl = 0;
            string cat = "turret";

            string activeSkill = Patches.BossPatches.ActiveSkillOverride;
            if (!string.IsNullOrEmpty(activeSkill))
            {
                wName = activeSkill;
                cat = "skill";
            }
            else if (Patches.BossPatches.ActiveTorpedoHit)
            {
                cat = "torpedo";
                if (damageData.sourceTurret != null)
                {
                    string baseName = ResolveTurretName(damageData.sourceTurret, out rarity, out ilvl);
                    wName = baseName.IndexOf("Torpedo", StringComparison.OrdinalIgnoreCase) >= 0
                        ? baseName
                        : $"{baseName} (Torpedo)";
                }
                else
                {
                    wName = "Torpedo";
                }
            }
            else if (damageData.sourceTurret != null)
            {
                wName = ResolveTurretName(damageData.sourceTurret, out rarity, out ilvl);
            }
            else if (damageData.reflectedDamage)
            {
                wName = "Reflected Damage";
                cat = "reflected";
            }
            else if (damageData.isDamageOverTime)
            {
                wName = "Damage Over Time";
                cat = "dot";
            }
            else if (damageData.isSecondaryHit)
            {
                wName = "Secondary / Aspect Proc";
                cat = "proc";
            }
            else
            {
                wName = "Ability / Ship Effect";
                cat = "ability";
            }

            string key = $"{cat}:{wName}:{rarity}:{ilvl}";
            if (!dict.TryGetValue(key, out var w))
            {
                w = new WeaponContribution
                {
                    Key = key,
                    Name = wName,
                    Rarity = rarity,
                    ItemLevel = ilvl,
                    Category = cat
                };
                dict[key] = w;
            }
            return w;
        }

        private static void ResolveFleetMemberIdentity(
            AbstractUnit unit,
            out string key,
            out string name,
            out string shipClass,
            out string rarity,
            out bool isFlagship)
        {
            // Unwrap Torpedo / Drone / Carrier Fighter to parent carrier when attributing top-level member
            if (unit is Torpedo t && t.torpedoCommander != null)
            {
                unit = t.torpedoCommander;
            }
            if (unit is Drone d && d.droneCommander != null)
            {
                unit = d.droneCommander;
            }
            else if (unit is SpaceShip f && f.isCarrierFighter && f.carrierCommander != null)
            {
                unit = f.carrierCommander;
            }

            ResolveDirectUnitIdentity(unit, out key, out name, out shipClass, out rarity);
            isFlagship = unit != null && GameplayManager.Instance != null && ReferenceEquals(unit, GameplayManager.Instance.spaceShip);
        }

        private static void ResolveDirectUnitIdentity(
            AbstractUnit unit,
            out string key,
            out string name,
            out string shipClass,
            out string rarity)
        {
            rarity = string.Empty;
            if (unit == null)
            {
                key = "unknown";
                name = "Fleet / Unknown";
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

        private static string ResolveTurretName(Behaviour.Equipment.Turret.AbstractTurret turret, out string rarity, out int ilvl)
        {
            rarity = string.Empty;
            ilvl = 0;
            if (turret == null) return "Unknown Weapon";

            if (turret.item != null)
            {
                rarity = turret.item.rarity.ToString();
                ilvl = turret.item.itemLevel;
                string itemName = ResolveItemName(turret.item);
                if (!string.IsNullOrWhiteSpace(itemName) && itemName != "Unknown")
                {
                    return itemName;
                }
            }

            if (!string.IsNullOrWhiteSpace(turret.typeDisplayName))
            {
                return TranslateIfNeeded(turret.typeDisplayName);
            }

            string raw = TranslateIfNeeded(turret.name);
            if (raw.EndsWith("(Clone)", StringComparison.Ordinal))
            {
                raw = raw.Substring(0, raw.Length - 7).Trim();
            }
            return string.IsNullOrWhiteSpace(raw) ? "Unknown Weapon" : raw;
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
                if (uName.EndsWith("(Clone)", StringComparison.Ordinal))
                {
                    uName = uName.Substring(0, uName.Length - 7).Trim();
                }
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
                if (!string.IsNullOrWhiteSpace(name)) return name;
                return "default";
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

        private string GetBossKillsFilePath(string saveId)
        {
            string dir = Path.Combine(_rootDir, SanitizeSaveId(saveId));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "boss_kills.jsonl");
        }

        private void AppendToDisk(string saveId, string jsonLine)
        {
            try
            {
                string path = GetBossKillsFilePath(saveId);
                File.AppendAllText(path, jsonLine + "\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"BossKillTracker: failed to persist boss killmail: {ex.Message}");
            }
        }

        private void RewriteDisk(string saveId, List<string> lines)
        {
            try
            {
                string path = GetBossKillsFilePath(saveId);
                File.WriteAllLines(path, lines, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"BossKillTracker: failed to rewrite boss_kills.jsonl: {ex.Message}");
            }
        }

        private void LoadFromDiskLocked(string saveId)
        {
            try
            {
                string path = GetBossKillsFilePath(saveId);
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
                            var stored = new StoredBossKill
                            {
                                Id = id,
                                Timestamp = GetStr(obj, "timestamp"),
                                BossId = GetStr(obj, "bossId"),
                                BossName = GetStr(obj, "bossName"),
                                ShipClass = GetStr(obj, "shipClass"),
                                Faction = GetStr(obj, "faction"),
                                Level = GetInt(obj, "level"),
                                IsInfiniteCore = GetBool(obj, "isInfiniteCore"),
                                InfiniteCoreTier = GetInt(obj, "infiniteCoreTier"),
                                CareerKillNumber = GetInt(obj, "careerKillNumber"),
                                DefeatedByBoarding = GetBool(obj, "defeatedByBoarding"),
                                SystemName = GetStr(obj, "systemName"),
                                FinalBlowShip = GetStr(obj, "finalBlowShip"),
                                FinalBlowWeapon = GetStr(obj, "finalBlowWeapon"),
                                CombatTtkSec = GetDouble(obj, "combatTtkSec"),
                                TotalEncounterSec = GetDouble(obj, "totalEncounterSec"),
                                BaseMaxTotal = GetDouble(obj, "baseMaxTotal"),
                                TotalRegen = GetDouble(obj, "totalRegen"),
                                RegenMultiplier = GetDouble(obj, "regenMultiplier"),
                                PostResistEhp = GetDouble(obj, "postResistEhp"),
                                PreResistGrossDamage = GetDouble(obj, "preResistGrossDamage"),
                                CombatDps = GetDouble(obj, "combatDps"),
                                PeakDps = GetDouble(obj, "peakDps"),
                                LootCount = obj.TryGetValue("loot", out var lv) && lv is List<object> ll ? ll.Count : 0,
                                RawJson = line.Trim()
                            };
                            _kills.Add(stored);
                            _byId[id] = stored;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"BossKillTracker: failed to load boss_kills.jsonl: {ex.Message}");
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
                    if (JsonUtil.Parse(s) is Dictionary<string, object> obj)
                    {
                        return GetStr(obj, "id");
                    }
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
        // JSON Serialization
        // ------------------------------------------------------------------

        private static void AppendActiveEncounterSummary(StringBuilder sb, ActiveEncounter enc)
        {
            DateTime nowUtc = DateTime.UtcNow;
            double totalSec = Math.Max(0.1, (nowUtc - enc.SpawnUtc).TotalSeconds);
            double combatSec = enc.FirstHitUtc.HasValue
                ? Math.Max(0.1, (nowUtc - enc.FirstHitUtc.Value).TotalSeconds - enc.PausedSec)
                : 0.0;
            ComputeCurrentRegenLocked(enc, enc.LastKnownShield, enc.LastKnownArmor, enc.LastKnownHull,
                out double sReg, out double aReg, out double hReg, out double tReg);
            double baseTotal = enc.BaseMaxShield + enc.BaseMaxArmor + enc.BaseMaxHull;
            double liveDps = combatSec > 0.1 ? enc.Totals.AppliedDamage / combatSec : 0.0;

            sb.Append('{');
            sb.Append("\"bossId\":"); JsonUtil.AppendString(sb, enc.BossId);
            sb.Append(",\"bossName\":"); JsonUtil.AppendString(sb, enc.BossName);
            sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, enc.ShipClass);
            sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, enc.Faction);
            sb.Append(",\"level\":").Append(enc.Level);
            sb.Append(",\"isInfiniteCore\":"); JsonUtil.AppendBool(sb, enc.IsInfiniteCore);
            sb.Append(",\"infiniteCoreTier\":").Append(enc.InfiniteCoreTier);
            sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, enc.SystemName);
            sb.Append(",\"paused\":"); JsonUtil.AppendBool(sb, enc.CurrentlyPaused);
            sb.Append(",\"combatElapsedSec\":"); JsonUtil.AppendDouble(sb, combatSec);
            sb.Append(",\"totalElapsedSec\":"); JsonUtil.AppendDouble(sb, totalSec);
            sb.Append(",\"shieldPct\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxShield > 0 ? 100.0 * enc.LastKnownShield / enc.BaseMaxShield : 0.0);
            sb.Append(",\"armorPct\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxArmor > 0 ? 100.0 * enc.LastKnownArmor / enc.BaseMaxArmor : 0.0);
            sb.Append(",\"hullPct\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxHull > 0 ? 100.0 * enc.LastKnownHull / enc.BaseMaxHull : 0.0);
            sb.Append(",\"baseMaxShield\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxShield);
            sb.Append(",\"baseMaxArmor\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxArmor);
            sb.Append(",\"baseMaxHull\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxHull);
            sb.Append(",\"baseMaxTotal\":"); JsonUtil.AppendDouble(sb, baseTotal);
            sb.Append(",\"appliedDamage\":"); JsonUtil.AppendDouble(sb, enc.Totals.AppliedDamage);
            sb.Append(",\"rawDamage\":"); JsonUtil.AppendDouble(sb, enc.Totals.RawDamage);
            sb.Append(",\"totalRegen\":"); JsonUtil.AppendDouble(sb, tReg);
            sb.Append(",\"shieldRegen\":"); JsonUtil.AppendDouble(sb, sReg);
            sb.Append(",\"armorRegen\":"); JsonUtil.AppendDouble(sb, aReg);
            sb.Append(",\"hullRegen\":"); JsonUtil.AppendDouble(sb, hReg);
            sb.Append(",\"liveDps\":"); JsonUtil.AppendDouble(sb, liveDps);
            sb.Append(",\"peakDps\":"); JsonUtil.AppendDouble(sb, enc.PeakDps);
            sb.Append(",\"totalIncomingDamage\":"); JsonUtil.AppendDouble(sb, enc.TotalIncomingDamage);
            sb.Append('}');
        }

        private static string SerializeFinalBossKill(
            ActiveEncounter enc,
            string id,
            string timestampIso,
            bool defeatedByBoarding,
            string finalBlowShip,
            string finalBlowWeapon,
            double combatTtkSec,
            double totalEncounterSec,
            double finalShield,
            double finalArmor,
            double finalHull,
            double shieldRegen,
            double armorRegen,
            double hullRegen,
            double totalRegen)
        {
            var sb = new StringBuilder(16384);
            double baseTotal = enc.BaseMaxShield + enc.BaseMaxArmor + enc.BaseMaxHull;
            double postResistEhp = enc.Totals.AppliedDamage;
            double preResistGross = enc.Totals.RawDamage;
            double regenMult = baseTotal > 0 ? postResistEhp / baseTotal : 1.0;
            double avgRegenPerSec = totalRegen / combatTtkSec;
            double combatDps = postResistEhp / combatTtkSec;
            double overallDps = postResistEhp / totalEncounterSec;
            double rawCombatDps = preResistGross / combatTtkSec;
            double mitigationPct = preResistGross > 0 ? (100.0 * enc.Totals.MitigatedDamage / preResistGross) : 0.0;

            sb.Append('{');
            sb.Append("\"id\":"); JsonUtil.AppendString(sb, id);
            sb.Append(",\"timestamp\":"); JsonUtil.AppendString(sb, timestampIso);
            sb.Append(",\"bossId\":"); JsonUtil.AppendString(sb, enc.BossId);
            sb.Append(",\"bossName\":"); JsonUtil.AppendString(sb, enc.BossName);
            sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, enc.ShipClass);
            sb.Append(",\"shipSize\":"); JsonUtil.AppendString(sb, enc.ShipSize);
            sb.Append(",\"faction\":"); JsonUtil.AppendString(sb, enc.Faction);
            sb.Append(",\"rank\":"); JsonUtil.AppendString(sb, enc.Rank);
            sb.Append(",\"level\":").Append(enc.Level);
            sb.Append(",\"isInfiniteCore\":"); JsonUtil.AppendBool(sb, enc.IsInfiniteCore);
            sb.Append(",\"infiniteCoreTier\":").Append(enc.InfiniteCoreTier);
            sb.Append(",\"careerKillNumber\":").Append(enc.CareerKillNumber);
            sb.Append(",\"defeatedByBoarding\":"); JsonUtil.AppendBool(sb, defeatedByBoarding);
            sb.Append(",\"systemName\":"); JsonUtil.AppendString(sb, enc.SystemName);
            sb.Append(",\"poiName\":"); JsonUtil.AppendString(sb, enc.PoiName);
            sb.Append(",\"finalBlowShip\":"); JsonUtil.AppendString(sb, finalBlowShip);
            sb.Append(",\"finalBlowWeapon\":"); JsonUtil.AppendString(sb, finalBlowWeapon);

            sb.Append(",\"combatTtkSec\":"); JsonUtil.AppendDouble(sb, combatTtkSec);
            sb.Append(",\"totalEncounterSec\":"); JsonUtil.AppendDouble(sb, totalEncounterSec);
            sb.Append(",\"pausedSec\":"); JsonUtil.AppendDouble(sb, enc.PausedSec);
            sb.Append(",\"reentries\":").Append(enc.Reentries);

            sb.Append(",\"baseMaxShield\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxShield);
            sb.Append(",\"baseMaxArmor\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxArmor);
            sb.Append(",\"baseMaxHull\":"); JsonUtil.AppendDouble(sb, enc.BaseMaxHull);
            sb.Append(",\"baseMaxTotal\":"); JsonUtil.AppendDouble(sb, baseTotal);
            sb.Append(",\"finalShield\":"); JsonUtil.AppendDouble(sb, finalShield);
            sb.Append(",\"finalArmor\":"); JsonUtil.AppendDouble(sb, finalArmor);
            sb.Append(",\"finalHull\":"); JsonUtil.AppendDouble(sb, finalHull);

            sb.Append(",\"shieldRegen\":"); JsonUtil.AppendDouble(sb, shieldRegen);
            sb.Append(",\"armorRegen\":"); JsonUtil.AppendDouble(sb, armorRegen);
            sb.Append(",\"hullRegen\":"); JsonUtil.AppendDouble(sb, hullRegen);
            sb.Append(",\"totalRegen\":"); JsonUtil.AppendDouble(sb, totalRegen);
            sb.Append(",\"avgRegenPerSec\":"); JsonUtil.AppendDouble(sb, avgRegenPerSec);
            sb.Append(",\"regenMultiplier\":"); JsonUtil.AppendDouble(sb, regenMult);

            sb.Append(",\"postResistEhp\":"); JsonUtil.AppendDouble(sb, postResistEhp);
            sb.Append(",\"preResistGrossDamage\":"); JsonUtil.AppendDouble(sb, preResistGross);
            sb.Append(",\"totalMitigated\":"); JsonUtil.AppendDouble(sb, enc.Totals.MitigatedDamage);
            sb.Append(",\"mitigationPct\":"); JsonUtil.AppendDouble(sb, mitigationPct);
            sb.Append(",\"totalOverkill\":"); JsonUtil.AppendDouble(sb, enc.Totals.Overkill);

            sb.Append(",\"combatDps\":"); JsonUtil.AppendDouble(sb, combatDps);
            sb.Append(",\"overallDps\":"); JsonUtil.AppendDouble(sb, overallDps);
            sb.Append(",\"rawCombatDps\":"); JsonUtil.AppendDouble(sb, rawCombatDps);
            sb.Append(",\"peakDps\":"); JsonUtil.AppendDouble(sb, enc.PeakDps);

            sb.Append(",\"bossWeapons\":"); JsonUtil.AppendStringList(sb, enc.BossWeapons);
            sb.Append(",\"bossBuffs\":"); JsonUtil.AppendStringList(sb, enc.BossBuffs);
            sb.Append(",\"bossResists\":"); AppendDoubleDict(sb, enc.BossResists);

            sb.Append(",\"totals\":"); AppendDamageStats(sb, enc.Totals, combatTtkSec, postResistEhp);

            // Members sorted by AppliedDamage desc
            sb.Append(",\"members\":[");
            bool firstM = true;
            foreach (var m in enc.Members.Values.OrderByDescending(x => x.Stats.AppliedDamage))
            {
                if (!firstM) sb.Append(',');
                firstM = false;
                sb.Append('{');
                sb.Append("\"name\":"); JsonUtil.AppendString(sb, m.Name);
                sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, m.ShipClass);
                sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, m.Rarity);
                sb.Append(",\"isFlagship\":"); JsonUtil.AppendBool(sb, m.IsFlagship);
                sb.Append(",\"stats\":"); AppendDamageStats(sb, m.Stats, combatTtkSec, postResistEhp);
                sb.Append(",\"directStats\":"); AppendDamageStats(sb, m.DirectStats, combatTtkSec, postResistEhp);
                sb.Append(",\"fightersStats\":"); AppendDamageStats(sb, m.FightersStats, combatTtkSec, postResistEhp);
                sb.Append(",\"dronesStats\":"); AppendDamageStats(sb, m.DronesStats, combatTtkSec, postResistEhp);

                sb.Append(",\"weapons\":[");
                bool firstW = true;
                foreach (var w in m.Weapons.Values.OrderByDescending(x => x.Stats.AppliedDamage))
                {
                    if (!firstW) sb.Append(',');
                    firstW = false;
                    AppendWeaponContribution(sb, w, combatTtkSec, postResistEhp);
                }
                sb.Append(']');

                sb.Append(",\"fighters\":[");
                bool firstF = true;
                foreach (var f in m.Fighters.Values.OrderByDescending(x => x.Stats.AppliedDamage))
                {
                    if (!firstF) sb.Append(',');
                    firstF = false;
                    sb.Append('{');
                    sb.Append("\"name\":"); JsonUtil.AppendString(sb, f.Name);
                    sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, f.ShipClass);
                    sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, f.Rarity);
                    sb.Append(",\"stats\":"); AppendDamageStats(sb, f.Stats, combatTtkSec, postResistEhp);
                    sb.Append(",\"weapons\":[");
                    bool firstFw = true;
                    foreach (var fw in f.Weapons.Values.OrderByDescending(x => x.Stats.AppliedDamage))
                    {
                        if (!firstFw) sb.Append(',');
                        firstFw = false;
                        AppendWeaponContribution(sb, fw, combatTtkSec, postResistEhp);
                    }
                    sb.Append("]}");
                }
                sb.Append(']');

                sb.Append(",\"drones\":[");
                bool firstD = true;
                foreach (var d in m.Drones.Values.OrderByDescending(x => x.Stats.AppliedDamage))
                {
                    if (!firstD) sb.Append(',');
                    firstD = false;
                    AppendWeaponContribution(sb, d, combatTtkSec, postResistEhp);
                }
                sb.Append("]}");
            }
            sb.Append(']');

            // Incoming pressure
            sb.Append(",\"totalIncomingDamage\":"); JsonUtil.AppendDouble(sb, enc.TotalIncomingDamage);
            sb.Append(",\"peakIncomingDps\":"); JsonUtil.AppendDouble(sb, enc.PeakIncomingDps);
            sb.Append(",\"dronesLost\":").Append(enc.DronesLost);
            sb.Append(",\"fightersLost\":").Append(enc.FightersLost);
            sb.Append(",\"emergencyWarps\":").Append(enc.EmergencyWarps);
            sb.Append(",\"incoming\":[");
            bool firstInc = true;
            foreach (var inc in enc.Incoming.Values.OrderByDescending(x => x.TotalTaken))
            {
                if (!firstInc) sb.Append(',');
                firstInc = false;
                double share = enc.TotalIncomingDamage > 0 ? (100.0 * inc.TotalTaken / enc.TotalIncomingDamage) : 0.0;
                sb.Append('{');
                sb.Append("\"name\":"); JsonUtil.AppendString(sb, inc.Name);
                sb.Append(",\"shipClass\":"); JsonUtil.AppendString(sb, inc.ShipClass);
                sb.Append(",\"isFlagship\":"); JsonUtil.AppendBool(sb, inc.IsFlagship);
                sb.Append(",\"totalTaken\":"); JsonUtil.AppendDouble(sb, inc.TotalTaken);
                sb.Append(",\"sharePct\":"); JsonUtil.AppendDouble(sb, share);
                sb.Append(",\"shieldTaken\":"); JsonUtil.AppendDouble(sb, inc.ShieldTaken);
                sb.Append(",\"armorTaken\":"); JsonUtil.AppendDouble(sb, inc.ArmorTaken);
                sb.Append(",\"hullTaken\":"); JsonUtil.AppendDouble(sb, inc.HullTaken);
                sb.Append(",\"maxHitTaken\":"); JsonUtil.AppendDouble(sb, inc.MaxHitTaken);
                sb.Append(",\"hitsTaken\":").Append(inc.HitsTaken);
                sb.Append(",\"critsTaken\":").Append(inc.CritsTaken);
                sb.Append('}');
            }
            sb.Append(']');

            // Loot
            sb.Append(",\"loot\":[");
            for (int i = 0; i < enc.Loot.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var l = enc.Loot[i];
                sb.Append('{');
                sb.Append("\"name\":"); JsonUtil.AppendString(sb, l.Name);
                sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, l.Rarity);
                sb.Append(",\"category\":"); JsonUtil.AppendString(sb, l.Category);
                sb.Append(",\"itemLevel\":").Append(l.ItemLevel);
                sb.Append(",\"amount\":").Append(l.Amount);
                if (l.FromAdd) sb.Append(",\"fromAdd\":true");
                if (l.Aspects != null && l.Aspects.Count > 0)
                {
                    sb.Append(",\"aspects\":[");
                    for (int a = 0; a < l.Aspects.Count; a++)
                    {
                        if (a > 0) sb.Append(',');
                        sb.Append("{\"name\":"); JsonUtil.AppendString(sb, l.Aspects[a].Name);
                        sb.Append(",\"description\":"); JsonUtil.AppendString(sb, l.Aspects[a].Description);
                        sb.Append('}');
                    }
                    sb.Append(']');
                }
                sb.Append('}');
            }
            sb.Append(']');

            // Timeline
            sb.Append(",\"timeline\":[");
            for (int i = 0; i < enc.Timeline.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var t = enc.Timeline[i];
                sb.Append('{');
                sb.Append("\"t\":"); JsonUtil.AppendDouble(sb, Math.Round(t.ElapsedSec, 1));
                sb.Append(",\"s\":"); JsonUtil.AppendDouble(sb, Math.Round(t.ShieldPct, 1));
                sb.Append(",\"a\":"); JsonUtil.AppendDouble(sb, Math.Round(t.ArmorPct, 1));
                sb.Append(",\"h\":"); JsonUtil.AppendDouble(sb, Math.Round(t.HullPct, 1));
                sb.Append(",\"dps\":"); JsonUtil.AppendDouble(sb, Math.Round(t.Dps, 1));
                sb.Append(",\"rawDps\":"); JsonUtil.AppendDouble(sb, Math.Round(t.RawDps, 1));
                sb.Append(",\"reg\":"); JsonUtil.AppendDouble(sb, Math.Round(t.RegenPerSec, 1));
                sb.Append(",\"inc\":"); JsonUtil.AppendDouble(sb, Math.Round(t.IncomingDps, 1));
                if (t.Paused) sb.Append(",\"paused\":true");
                if (t.Breach) sb.Append(",\"br\":true");
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendWeaponContribution(StringBuilder sb, WeaponContribution w, double combatTtkSec, double totalApplied)
        {
            sb.Append('{');
            sb.Append("\"name\":"); JsonUtil.AppendString(sb, w.Name);
            sb.Append(",\"rarity\":"); JsonUtil.AppendString(sb, w.Rarity);
            sb.Append(",\"itemLevel\":").Append(w.ItemLevel);
            sb.Append(",\"category\":"); JsonUtil.AppendString(sb, w.Category);
            sb.Append(",\"stats\":"); AppendDamageStats(sb, w.Stats, combatTtkSec, totalApplied);
            sb.Append('}');
        }

        private static void AppendDamageStats(StringBuilder sb, DamageStats s, double combatTtkSec, double totalApplied)
        {
            double sharePct = totalApplied > 0 ? (100.0 * s.AppliedDamage / totalApplied) : 0.0;
            double dps = combatTtkSec > 0 ? (s.AppliedDamage / combatTtkSec) : 0.0;
            double critPct = s.Hits > 0 ? (100.0 * s.Crits / s.Hits) : 0.0;

            sb.Append('{');
            sb.Append("\"raw\":"); JsonUtil.AppendDouble(sb, s.RawDamage);
            sb.Append(",\"applied\":"); JsonUtil.AppendDouble(sb, s.AppliedDamage);
            sb.Append(",\"dps\":"); JsonUtil.AppendDouble(sb, dps);
            sb.Append(",\"sharePct\":"); JsonUtil.AppendDouble(sb, sharePct);
            sb.Append(",\"shield\":"); JsonUtil.AppendDouble(sb, s.ShieldDamage);
            sb.Append(",\"armor\":"); JsonUtil.AppendDouble(sb, s.ArmorDamage);
            sb.Append(",\"hull\":"); JsonUtil.AppendDouble(sb, s.HullDamage);
            sb.Append(",\"overkill\":"); JsonUtil.AppendDouble(sb, s.Overkill);
            sb.Append(",\"mitigated\":"); JsonUtil.AppendDouble(sb, s.MitigatedDamage);
            sb.Append(",\"hits\":").Append(s.Hits);
            sb.Append(",\"crits\":").Append(s.Crits);
            sb.Append(",\"critPct\":"); JsonUtil.AppendDouble(sb, critPct);
            sb.Append(",\"megaCrits\":").Append(s.MegaCrits);
            sb.Append(",\"blocked\":").Append(s.BlockedHits);
            sb.Append(",\"maxHit\":"); JsonUtil.AppendDouble(sb, s.MaxHit);
            sb.Append(",\"dot\":"); JsonUtil.AppendDouble(sb, s.DotDamage);
            sb.Append(",\"secondary\":"); JsonUtil.AppendDouble(sb, s.SecondaryDamage);
            sb.Append(",\"reflected\":"); JsonUtil.AppendDouble(sb, s.ReflectedDamage);
            sb.Append(",\"emp\":"); JsonUtil.AppendDouble(sb, s.EmpDamage);
            sb.Append(",\"byType\":"); AppendDoubleDict(sb, s.ByDamageType);
            sb.Append('}');
        }

        private static void AppendDoubleDict(StringBuilder sb, Dictionary<string, double> dict)
        {
            sb.Append('{');
            if (dict != null)
            {
                bool first = true;
                foreach (var kv in dict.OrderByDescending(x => x.Value))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    JsonUtil.AppendString(sb, kv.Key);
                    sb.Append(':');
                    JsonUtil.AppendDouble(sb, kv.Value);
                }
            }
            sb.Append('}');
        }
    }
}
