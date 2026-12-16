using System;
using System.Reflection;
using Behaviour.Item;
using Behaviour.Managers;
using Behaviour.Unit;
using Behaviour.Weapons;
using HarmonyLib;
using Source.Galaxy;
using Source.Util;
using UnityEngine;

namespace EchoMonitor.Patches
{
    public static class BossPatches
    {
        public static BossKillTracker Tracker { get; set; }
        public static string ActiveSkillOverride { get; private set; }
        private static int _torpedoHitDepth;
        public static bool ActiveTorpedoHit => _torpedoHitDepth > 0;
        private static bool _capturingBossLoot;
        private static bool _capturingLootFromAdd;

        private struct BreachState
        {
            public bool Track;
            public float ShieldBefore;
            public float ArmorBefore;
        }

        private struct TakeDamageState
        {
            public bool IsToBoss;
            public bool IsFromBoss;
            public float RawDamage;
            public float ShieldBefore;
            public float ArmorBefore;
            public float HullBefore;
            public int CritCount;
        }

        public static void Apply(Harmony harmony)
        {
            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Managers.PocketBossManager:RegisterActiveBoss", new[] { typeof(AbstractUnit), typeof(string) }),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(RegisterActiveBossPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Managers.PocketBossManager:ClearActiveBoss"),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(ClearActiveBossPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Managers.PocketBossManager:OnBossKilled", new[] { typeof(string), typeof(int) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(OnBossKilledPrefix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Unit.AbstractUnit:TakeDamage", new[] { typeof(DamageData) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(TakeDamagePrefix)),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(TakeDamagePostfix)));

            TryPatch(
                harmony,
                AccessTools.Method(
                    "Behaviour.Managers.LootManager:DropKillLoot",
                    new[] { typeof(AbstractUnit), typeof(Vector3), typeof(bool), typeof(AbstractUnit) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(DropKillLootPrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(DropKillLootFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method(
                    "Behaviour.Managers.LootManager:CreateLootItem",
                    new[]
                    {
                        typeof(Vector2),
                        typeof(InventoryItemType),
                        typeof(int),
                        typeof(Faction),
                        typeof(bool),
                        typeof(SeededRandom),
                        typeof(AbstractUnit),
                        typeof(bool)
                    }),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(CreateLootItemPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.Combat.BreachingChargePayload:Breach", new[] { typeof(AbstractUnit) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(BreachingChargePrefix)),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(BreachingChargePostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.Drones.DroneDive:Detonate"),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(DroneDivePrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(ClearSkillOverrideFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.Defense.DamageSoak:Release"),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(DamageSoakPrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(ClearSkillOverrideFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.Salvaging.WreckingBallPayload:HitTarget", new[] { typeof(AbstractUnit), typeof(Vector2) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(WreckingBallPrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(ClearSkillOverrideFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Unit.Torpedo:ProcessHit"),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(TorpedoHitPrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(TorpedoHitFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Unit.Torpedo:Explode", new[] { typeof(DamageData) }),
                prefix: new HarmonyMethod(typeof(BossPatches), nameof(TorpedoHitPrefix)),
                finalizer: new HarmonyMethod(typeof(BossPatches), nameof(TorpedoHitFinalizer)));

            var hullDestroyedPostfix = new HarmonyMethod(typeof(BossPatches), nameof(HandleHullDestroyedPostfix))
            {
                priority = Priority.High
            };
            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Unit.AbstractUnit:HandleHullDestroyed", new[] { typeof(DamageData) }),
                postfix: hullDestroyedPostfix);

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Unit.AbstractUnit:HandleBoardingCheck", new[] { typeof(DamageData) }),
                postfix: new HarmonyMethod(typeof(BossPatches), nameof(HandleBoardingCheckPostfix)));
        }

        private static void TryPatch(Harmony harmony, MethodBase target, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod finalizer = null)
        {
            if (target == null)
            {
                Plugin.Log?.LogWarning("BossPatches: target method not found for optional patch.");
                return;
            }
            try
            {
                harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"BossPatches: failed to patch {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
            }
        }

        private static void RegisterActiveBossPostfix(AbstractUnit boss, string bossId)
        {
            try
            {
                Tracker?.OnBossRegistered(boss, bossId);
            }
            catch { }
        }

        private static void OnBossKilledPrefix(string bossId)
        {
            try
            {
                Tracker?.MarkBossKillInProgress(bossId);
            }
            catch { }
        }

        private static void ClearActiveBossPostfix()
        {
            try
            {
                Tracker?.OnBossCleared();
            }
            catch { }
        }

        private static void TakeDamagePrefix(AbstractUnit __instance, DamageData damageData, out TakeDamageState __state)
        {
            __state = default;
            var tracker = Tracker;
            if (tracker == null || __instance == null || damageData == null) return;
            if (!__instance.enabled || __instance.isDestroyed || __instance.isBoardable) return;

            try
            {
                var unitData = __instance.unitData;
                if (unitData != null && !string.IsNullOrEmpty(unitData.pocketBossId))
                {
                    if (!tracker.IsActiveBoss(__instance))
                    {
                        tracker.EnsureActiveBossFromDamage(__instance);
                    }
                    if (tracker.IsActiveBoss(__instance))
                    {
                        __state.IsToBoss = true;
                        __state.RawDamage = damageData.damageAmount;
                        __state.ShieldBefore = __instance.currentShieldHP;
                        __state.ArmorBefore = __instance.currentArmorHP;
                        __state.HullBefore = __instance.currentHullHP;
                        __state.CritCount = damageData.critCount;
                    }
                    return;
                }

                if (tracker.HasActiveBoss && damageData.sourceUnit != null && tracker.IsActiveBoss(damageData.sourceUnit) && __instance.IsPlayer())
                {
                    __state.IsFromBoss = true;
                    __state.ShieldBefore = __instance.currentShieldHP;
                    __state.ArmorBefore = __instance.currentArmorHP;
                    __state.HullBefore = __instance.currentHullHP;
                    __state.CritCount = damageData.critCount;
                }
            }
            catch { }
        }

        private static void TakeDamagePostfix(AbstractUnit __instance, DamageData damageData, TakeDamageState __state)
        {
            var tracker = Tracker;
            if (tracker == null || __instance == null || damageData == null) return;

            try
            {
                if (__state.IsToBoss)
                {
                    tracker.RecordDamageToBoss(
                        __instance,
                        damageData,
                        __state.RawDamage,
                        __state.ShieldBefore,
                        __state.ArmorBefore,
                        __state.HullBefore,
                        __state.CritCount);
                }
                else if (__state.IsFromBoss)
                {
                    tracker.RecordDamageFromBoss(
                        __instance,
                        damageData,
                        __state.ShieldBefore,
                        __state.ArmorBefore,
                        __state.HullBefore,
                        __state.CritCount);
                }
            }
            catch { }
        }

        private static void DropKillLootPrefix(AbstractUnit unit)
        {
            var tracker = Tracker;
            if (tracker != null && unit != null && tracker.IsEnemyInActiveBossEncounter(unit))
            {
                _capturingBossLoot = true;
                _capturingLootFromAdd = !tracker.IsActiveBoss(unit);
            }
        }

        private static void DropKillLootFinalizer()
        {
            _capturingBossLoot = false;
            _capturingLootFromAdd = false;
        }

        private static void CreateLootItemPostfix(InventoryItemType item, int amount)
        {
            var tracker = Tracker;
            if (tracker == null || !_capturingBossLoot || item == null || amount <= 0) return;
            try
            {
                tracker.RecordBossLoot(item, amount, _capturingLootFromAdd);
            }
            catch { }
        }

        private static void TorpedoHitPrefix() => _torpedoHitDepth++;
        private static void TorpedoHitFinalizer() { if (_torpedoHitDepth > 0) _torpedoHitDepth--; }

        private static void BreachingChargePrefix(AbstractUnit enemy, out BreachState __state)
        {
            __state = default;
            var tracker = Tracker;
            if (tracker == null || enemy == null || enemy.isDestroyed) return;
            try
            {
                if (tracker.IsActiveBoss(enemy))
                {
                    __state.Track = true;
                    __state.ShieldBefore = enemy.currentShieldHP;
                    __state.ArmorBefore = enemy.currentArmorHP;
                }
            }
            catch { }
        }

        private static void BreachingChargePostfix(AbstractUnit enemy, BreachState __state)
        {
            if (!__state.Track || enemy == null) return;
            var tracker = Tracker;
            if (tracker == null) return;
            try
            {
                double shieldStripped = Math.Max(0.0, __state.ShieldBefore - enemy.currentShieldHP);
                double armorStripped = Math.Max(0.0, __state.ArmorBefore - enemy.currentArmorHP);
                if (shieldStripped > 0.0 || armorStripped > 0.0)
                {
                    tracker.RecordDirectSkillDamageToBoss(
                        enemy,
                        GameplayManager.Instance?.spaceShip,
                        "Breaching Charge",
                        shieldStripped,
                        armorStripped,
                        0.0);
                }
            }
            catch { }
        }

        private static void DroneDivePrefix() => ActiveSkillOverride = "Drone Dive";
        private static void DamageSoakPrefix() => ActiveSkillOverride = "Damage Soak";
        private static void WreckingBallPrefix() => ActiveSkillOverride = "Wrecking Ball";
        private static void ClearSkillOverrideFinalizer() => ActiveSkillOverride = null;

        private static void HandleHullDestroyedPostfix(AbstractUnit __instance, DamageData damageData)
        {
            var tracker = Tracker;
            if (tracker == null || __instance == null) return;
            try
            {
                if (tracker.IsActiveBoss(__instance))
                {
                    tracker.FinalizeBossKill(__instance, damageData, defeatedByBoarding: false);
                }
                else if (tracker.HasActiveBoss && __instance.IsPlayer())
                {
                    tracker.RecordFriendlyUnitLost(__instance);
                }
            }
            catch { }
        }

        private static void HandleBoardingCheckPostfix(AbstractUnit __instance, DamageData damageData, bool __result)
        {
            var tracker = Tracker;
            if (!__result || tracker == null || __instance == null) return;
            try
            {
                if (tracker.IsActiveBoss(__instance))
                {
                    tracker.FinalizeBossKill(__instance, damageData, defeatedByBoarding: true);
                }
            }
            catch { }
        }
    }
}
