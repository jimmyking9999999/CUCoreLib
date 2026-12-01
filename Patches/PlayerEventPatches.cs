using System.Collections;
using System.Runtime.CompilerServices;
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CUCoreLib.Patches
{
    [HarmonyPatch(typeof(Body), nameof(Body.TryLastStand))]
    internal static class PlayerEventPatches
    {
        internal static void NotifyHeal(Body player)
        {
            CUCoreUtils.RaiseOnHeal(player);
        }

        [HarmonyPrefix]
        private static void Prefix(Body __instance, out bool __state)
        {
            __state = __instance != null && __instance.succesfullyRolledLastStand;
        }

        [HarmonyPostfix]
        private static void Postfix(Body __instance, bool __state)
        {
            if (__state || __instance == null || !__instance.succesfullyRolledLastStand) return;

            if (!MultiplayerBridge.IsRunning && (PlayerCamera.main == null || PlayerCamera.main.body != __instance))
                return;

            CUCoreUtils.RaiseOnLastStand(__instance);
        }
    }

    [HarmonyPatch(typeof(WorldGeneration), "Start")]
    internal static class RunStartPatch
    {
        [HarmonyPostfix]
        private static void Postfix(WorldGeneration __instance)
        {
            var loadedSave = SaveSystem.loadedRun;
            CUCoreUtils.StartCoroutine(WaitForRun(__instance, loadedSave));
        }

        private static IEnumerator WaitForRun(WorldGeneration world, bool loadedSave)
        {
            while (world != null && (WorldGeneration.world != world || !CUCoreUtils.IsInWorld()))
                yield return null;

            if (world != null) CUCoreUtils.RaiseOnRunStart(loadedSave);
        }
    }

    // todo: maybe remove this, I dunno about the perf impact
    [HarmonyPatch(typeof(Body), "FixedUpdate")]
    internal static class DamagePatch
    {
        private const float MinDamage = 1f;

        private sealed class Snapshot
        {
            public float FixedTime;
            public float[] Health; // skin + muscle
            public float[] Pending;
        }

        private static readonly ConditionalWeakTable<Body, Snapshot> Snapshots =
            new ConditionalWeakTable<Body, Snapshot>();

        [HarmonyPostfix]
        private static void Postfix(Body __instance)
        {
            if (!CUCoreUtils.HasDamageSubscribers || __instance == null || __instance.limbs == null) return;

            var limbs = __instance.limbs;
            var snapshot = Snapshots.GetOrCreateValue(__instance);

            var fresh = snapshot.Health == null || snapshot.Health.Length != limbs.Length ||
                        Time.fixedTime - snapshot.FixedTime > Time.fixedDeltaTime * 1.5f ||
                        !CUCoreUtils.IsWorldGenerationReady();
            snapshot.FixedTime = Time.fixedTime;

            if (snapshot.Health == null || snapshot.Health.Length != limbs.Length)
            {
                snapshot.Health = new float[limbs.Length];
                snapshot.Pending = new float[limbs.Length];
            }

            for (var i = 0; i < limbs.Length; i++)
            {
                var limb = limbs[i];
                if (limb == null) continue;

                var health = limb.skinHealth + limb.muscleHealth;
                var loss = snapshot.Health[i] - health;
                snapshot.Health[i] = health;

                if (fresh)
                {
                    snapshot.Pending[i] = 0f;
                    continue;
                }

                if (loss <= 0f) continue;

                var pending = snapshot.Pending[i] + loss;
                if (pending < MinDamage)
                {
                    snapshot.Pending[i] = pending;
                    continue;
                }

                snapshot.Pending[i] = 0f;
                CUCoreUtils.RaiseOnDamaged(__instance, limb, pending);
            }
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.AddExp))]
    internal static class LevelUpPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Skills __instance, int stat, out int __state)
        {
            __state = GetLevel(__instance, stat);
        }

        [HarmonyPostfix]
        private static void Postfix(Skills __instance, int stat, int __state)
        {
            var level = GetLevel(__instance, stat);
            if (level <= __state) return;

            var body = FindOwner(__instance);
            if (body != null) CUCoreUtils.RaiseOnLevelUp(body, (CUCoreUtils.SkillStat)ClampStat(stat), __state, level);
        }

        // AddExp treats every stat other than 0 and 1 as INT.
        private static int ClampStat(int stat) => stat == 0 || stat == 1 ? stat : 2;

        private static int GetLevel(Skills skills, int stat)
        {
            switch (ClampStat(stat))
            {
                case 0: return skills.STR;
                case 1: return skills.RES;
                default: return skills.INT;
            }
        }

        private static Body FindOwner(Skills skills)
        {
            if (CUCoreUtils.TryGetBody(out var local) && local.skills == skills) return local;

            foreach (var body in Object.FindObjectsOfType<Body>())
                if (body != null && body.skills == skills) return body;

            return null;
        }
    }
}
