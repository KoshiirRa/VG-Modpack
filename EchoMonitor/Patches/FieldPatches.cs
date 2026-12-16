using System;
using System.Reflection;
using Behaviour.Item;
using Behaviour.Mining;
using Behaviour.Salvage;
using Behaviour.Unit;
using Behaviour.Weapons;
using HarmonyLib;
using Source.Galaxy;
using Source.Util;
using UnityEngine;

namespace EchoMonitor.Patches
{
    public static class FieldPatches
    {
        public static FieldReportTracker Tracker { get; set; }
        public static string ActiveSkillOverride { get; private set; }

        public static void Apply(Harmony harmony)
        {
            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Mining.Asteroid:TakeDamage", new[] { typeof(DamageData) }),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(AsteroidTakeDamagePostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Mining.Asteroid:Break", new[] { typeof(DamageData) }),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(AsteroidBreakPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Mining.Asteroid:Implode", new[] { typeof(DamageData) }),
                prefix: new HarmonyMethod(typeof(FieldPatches), nameof(ImplodePrefix)),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(AsteroidBreakPostfix)),
                finalizer: new HarmonyMethod(typeof(FieldPatches), nameof(ClearSkillFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Salvage.SalvageContainer:TakeDamage", new[] { typeof(DamageData) }),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(SalvageTakeDamagePostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Salvage.SalvageContainer:Smash", new[] { typeof(DamageData), typeof(float) }),
                prefix: new HarmonyMethod(typeof(FieldPatches), nameof(WreckingBallSmashPrefix)),
                finalizer: new HarmonyMethod(typeof(FieldPatches), nameof(ClearSkillFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Salvage.SalvageContainer:RemoveDepletedContainer"),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(SalvageDepletedPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.SeismicAsteroidAOE:Explode"),
                prefix: new HarmonyMethod(typeof(FieldPatches), nameof(SeismicAoePrefix)),
                finalizer: new HarmonyMethod(typeof(FieldPatches), nameof(ClearSkillFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.CrackshotDrone:ApplyDamageOverTime"),
                prefix: new HarmonyMethod(typeof(FieldPatches), nameof(CrackshotDronePrefix)),
                finalizer: new HarmonyMethod(typeof(FieldPatches), nameof(ClearSkillFinalizer)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Ability.Payload.SalvageCreditDrone:GainItem"),
                prefix: new HarmonyMethod(typeof(FieldPatches), nameof(SalvageCreditDronePrefix)),
                finalizer: new HarmonyMethod(typeof(FieldPatches), nameof(ClearSkillFinalizer)));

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
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(CreateLootItemPostfix)));

            TryPatch(
                harmony,
                AccessTools.Method("Behaviour.Managers.LootManager:CreateLootBox", new[] { typeof(int), typeof(Vector2) }),
                postfix: new HarmonyMethod(typeof(FieldPatches), nameof(CreateLootBoxPostfix)));
        }

        private static void TryPatch(Harmony harmony, MethodBase target, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod finalizer = null)
        {
            if (target == null)
            {
                Plugin.Log?.LogWarning("FieldPatches: target method not found for optional patch.");
                return;
            }
            try
            {
                harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"FieldPatches: failed to patch {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
            }
        }

        private static void AsteroidTakeDamagePostfix(DamageData data)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi || data == null) return;
            try
            {
                if (data.sourceUnit != null && !data.sourceUnit.IsPlayer()) return;
                double dmg = Math.Max(0.0, data.totalDamageAmount > 0f ? data.totalDamageAmount : data.damageAmount);
                if (dmg > 0.0)
                {
                    tracker.RecordExtractionHit(data, dmg, data.isCoreDamage, ActiveSkillOverride);
                }
            }
            catch { }
        }

        private static void AsteroidBreakPostfix(DamageData source)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi) return;
            try
            {
                tracker.RecordTargetCleared(source);
            }
            catch { }
        }

        private static void SalvageTakeDamagePostfix(DamageData amount)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi || amount == null) return;
            try
            {
                if (amount.sourceUnit != null && !amount.sourceUnit.IsPlayer()) return;
                double dmg = Math.Max(0.0, amount.totalDamageAmount > 0f ? amount.totalDamageAmount : amount.damageAmount);
                if (dmg > 0.0)
                {
                    tracker.RecordExtractionHit(amount, dmg, amount.isCoreDamage, ActiveSkillOverride);
                }
            }
            catch { }
        }

        private static void WreckingBallSmashPrefix(DamageData dmg)
        {
            ActiveSkillOverride = "Wrecking Ball";
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi || dmg == null) return;
            try
            {
                double val = Math.Max(0.0, dmg.totalDamageAmount > 0f ? dmg.totalDamageAmount : dmg.damageAmount);
                if (val > 0.0)
                {
                    tracker.RecordExtractionHit(dmg, val, dmg.isCoreDamage, ActiveSkillOverride);
                }
            }
            catch { }
        }

        private static void SalvageDepletedPostfix(DamageData amount)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi) return;
            try
            {
                tracker.RecordTargetCleared(amount);
            }
            catch { }
        }

        private static void CreateLootItemPostfix(InventoryItemType item, int amount, Faction owner, bool jettisoned)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi || jettisoned || item == null || amount <= 0) return;
            try
            {
                if (owner != null && owner != Faction.player) return;
                tracker.RecordFieldLoot(item, amount, ActiveSkillOverride);
            }
            catch { }
        }

        private static void CreateLootBoxPostfix(int level)
        {
            var tracker = Tracker;
            if (tracker == null || !tracker.IsTrackingCurrentPoi) return;
            try
            {
                tracker.RecordLootBoxDropped(level);
            }
            catch { }
        }

        private static void ImplodePrefix() => ActiveSkillOverride = "Asteroid Implosion";
        private static void SeismicAoePrefix() => ActiveSkillOverride = "Seismic Asteroid AOE";
        private static void CrackshotDronePrefix() => ActiveSkillOverride = "Crackshot Drone";
        private static void SalvageCreditDronePrefix() => ActiveSkillOverride = "Salvage Credit Drone";
        private static void ClearSkillFinalizer() => ActiveSkillOverride = null;
    }
}
