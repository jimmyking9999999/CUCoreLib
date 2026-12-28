using System.Collections;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using CUCoreLib.Saving;
using HarmonyLib;

namespace CUCoreLib.Patches
{
    [HarmonyPatch]
    internal static class WorldGenerationLootPoolPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(WorldGeneration), "WorldPreprocess")]
        private static IEnumerator RefreshLootPools(IEnumerator __result)
        {
            // Run when the coroutine starts, before structures, corpses and trader stock are created.
            DropPoolRegistry.BeginGeneration();
            while (__result.MoveNext()) yield return __result.Current;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(WorldGeneration), "Awake")]
        private static void ResetLootPools()
        {
            if (!MultiplayerBridge.IsRunning || MultiplayerBridge.IsServer)
            {
                ItemRegistry.RevertNetworkSnapshot();
                DropPoolRegistry.ResetGeneration();
            }
        }
    }

    [HarmonyPatch(typeof(WorldGeneration), "Clear")]
    internal static class WorldGenerationCleanupPatches
    {
        [HarmonyPrefix]
        private static void ClearCUCoreLibWorldState()
        {
            BuiltInBuildingEntitySaveProvider.ClearPendingRestore();
            BuildingEntityRegistry.ClearWorldInstances();
            LiquidTileRegistry.ClearWorldState();
            ItemRegistryPatches.ClearWorldState();
        }
    }

    [HarmonyPatch]
    internal static class WorldGenerationBuildingPatches
    {
        private static bool _placingEntities;
        private static bool _distributedBuildings;

        [HarmonyPatch(typeof(WorldGeneration), "WorldPlaceEntities")]
        [HarmonyPostfix]
        private static IEnumerator TrackEntityGeneration(IEnumerator __result, WorldGeneration __instance)
        {
            _placingEntities = true;
            _distributedBuildings = false;
            try
            {
                while (__result.MoveNext()) yield return __result.Current;

                // The scripted lab and override scenes are not procedural spawn layers.
                if (__instance.biomeOverride == WorldGeneration.OverrideSceneType.None &&
                    (!GameBuildInfo.IsFullGame || __instance.biomeDepth != 11))
                    DistributeRegisteredBuildings(__instance);
            }
            finally
            {
                _placingEntities = false;
            }
        }

        [HarmonyPatch(typeof(WorldGeneration), "PlaceCrystals")]
        [HarmonyPostfix]
        private static void DistributeRegisteredBuildings(WorldGeneration __instance)
        {
            if (_placingEntities && _distributedBuildings) return;
            _distributedBuildings = true;
            foreach (var id in BuildingEntityRegistry.GetRegisteredIds())
            {
                if (!BuildingEntityRegistry.TryGetDefinition(id, out var definition)) continue;
                if (definition.GenerationStyle == BuildingGenerationStyle.None) continue;

                BuildingEntityRegistry.DistributeInWorld(id, __instance);
            }

            DropPoolRegistry.ScatterWorldSpawns(__instance);
        }

        [HarmonyPatch(typeof(WorldGeneration), "FinishWorldGeneration")]
        [HarmonyPostfix]
        private static void RestoreSavedBuildingsAfterGeneration(WorldGeneration __instance, ref IEnumerator __result)
        {
            if (__result == null)
            {
                BuiltInBuildingEntitySaveProvider.ApplyPendingRestore(__instance);
                return;
            }

            __result = RunThenRestoreBuildings(__result, __instance);
        }

        private static IEnumerator RunThenRestoreBuildings(IEnumerator inner, WorldGeneration world)
        {
            while (inner.MoveNext()) yield return inner.Current;
            BuiltInBuildingEntitySaveProvider.ApplyPendingRestore(world);
        }
    }
}
