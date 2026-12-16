using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CUCoreLib.Helpers;
using CUCoreLib.Saving;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CUCoreLib.Patches
{
    [HarmonyPatch(typeof(SaveSystem))]
    [HarmonyAfter("CasualtiesMP")]
    internal static class SaveSystemPatches
    {
        private static readonly MethodInfo JObjectParseMethod =
            AccessTools.Method(typeof(JObject), nameof(JObject.Parse), new[] { typeof(string) });

        private static readonly MethodInfo ParseSaveMethod =
            AccessTools.Method(typeof(SaveSystemPatches), nameof(ParseSave));

        [HarmonyPatch("SaveGame")]
        [HarmonyPostfix]
        private static void SaveGame_Postfix()
        {
            SaveCoordinator.EmbedIntoSaveFile();
        }

        [HarmonyPatch("TryLoadGame")]
        [HarmonyPrefix]
        private static void TryLoadGame_Prefix(out SaveCoordinator.LoadState __state)
        {
            __state = SaveCoordinator.PrepareRestoreFromSaveFile();
        }

        [HarmonyPatch("TryLoadGame")]
        [HarmonyPostfix]
        private static void TryLoadGame_Postfix(SaveCoordinator.LoadState __state)
        {
            SaveCoordinator.ApplyRestore(__state);
        }

        [HarmonyPatch("TryLoadGame")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> TryLoadGame_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(JObjectParseMethod))
                {
                    yield return new CodeInstruction(OpCodes.Call, ParseSaveMethod);
                    continue;
                }

                yield return instruction;
            }
        }

        // Drop any unknown run settings from the save, so that it doesn't yell at users to make bug reports >.>
        [HarmonyPatch(nameof(SaveSystem.TupleListToDic))]
        [HarmonyPrefix]
        private static void TupleListToDic_Prefix(ref List<(string, string)> tupleList)
        {
            if (tupleList == null) return;

            var unknown = tupleList.Where(t => !RunSettings.settingTypes.Any(s => s.name == t.Item1)).ToList();
            if (unknown.Count == 0) return;

            CUCoreLibPlugin.Log?.LogWarning("Skipping unknown run settings in save: " + string.Join(", ", unknown.Select(t => t.Item1)));
            tupleList = tupleList.Except(unknown).ToList();
        }

        [HarmonyPatch("TryLoadGame")]
        [HarmonyFinalizer]
        private static Exception TryLoadGame_Finalizer(Exception __exception)
        {
            if (__exception == null) return null;

            CUCoreLibPlugin.Log?.LogError("Save loading failed inside SaveSystem.TryLoadGame... Continuing so the world can (hopefully!) still generate.\n" + __exception);

            var console = ConsoleScript.instance;
            if (console != null)
                console.Alert(LocaleLoader.Format(
                    "ccl_save_load_error",
                    "Error occurred during loading the save.\n{0}\n{1}",
                    __exception.Message,
                    __exception.StackTrace));

            return null;
        }

        private static JObject ParseSave(string json)
        {
            var root = JObject.Parse(json);
            try
            {
                if (root["bodyComponents"] is JObject body) SanitizeSavedComponents(body);
                else root["bodyComponents"] = new JObject();

                if (root["limbComponents"] is JArray limbs)
                {
                    foreach (var limb in limbs.OfType<JObject>())
                        SanitizeSavedComponents(limb);
                }

                if (root["savedRecipeData"]?["saved"] is JArray savedRecipes) AlignSavedRecipes(root, savedRecipes);
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log?.LogWarning("CCL couldn't clean up your save! : " + ex);
            }

            return root;
        }

        internal const string RecipeKeysSaveKey = "cuRecipeKeys";

        // Vanilla restores recipe state by list index...
        // Instead, carry recipe keys in the save and restore by key. This way, our modded recipes can be added/removed without breaking saves.
        private static void AlignSavedRecipes(JObject root, JArray saved)
        {
            var current = Recipes.recipes;
            if (root[RecipeKeysSaveKey] is JArray keys && keys.Count == saved.Count)
            {
                var byKey = new Dictionary<string, Queue<JToken>>(StringComparer.Ordinal);
                for (int i = 0; i < keys.Count; i++)
                {
                    var key = (string)keys[i] ?? string.Empty;
                    if (!byKey.TryGetValue(key, out var entries)) byKey[key] = entries = new Queue<JToken>();
                    entries.Enqueue(saved[i]);
                }

                var aligned = new JArray();
                foreach (var recipe in current)
                {
                    aligned.Add(byKey.TryGetValue(Registries.RecipeRegistry.BuildRecipeKey(recipe), out var entries) && entries.Count > 0
                        ? entries.Dequeue()
                        : new JObject { ["Item1"] = recipe.hasMadeBefore, ["Item2"] = recipe.INT });
                }

                root["savedRecipeData"]["saved"] = aligned;
                return;
            }

            // Backfill
            while (saved.Count > current.Count)
                saved.RemoveAt(saved.Count - 1);
        }

        internal static JArray CaptureRecipeKeys()
        {
            var keys = new JArray();
            foreach (var recipe in Recipes.recipes)
                keys.Add(Registries.RecipeRegistry.BuildRecipeKey(recipe));
            return keys;
        }

        private static void SanitizeSavedComponents(JObject components)
        {
            foreach (var entry in components.Properties().ToList())
            {
                var vanillaType = typeof(SaveSystem).Assembly.GetType(entry.Name);
                var type = vanillaType ?? AccessTools.TypeByName(entry.Name);
                if (type == null || !typeof(Component).IsAssignableFrom(type) || !(entry.Value is JObject fields))
                {
                    CUCoreLibPlugin.Log?.LogWarning("CCL couldn't find a matching type for saved component '" + entry.Name + "'. Removing from save.");
                    entry.Remove();
                    continue;
                }

                foreach (var field in fields.Properties().ToList())
                {
                    if (type.GetField(field.Name) != null && field.Value is JValue) continue;

                    CUCoreLibPlugin.Log?.LogWarning("It looks like field '" + entry.Name + "." + field.Name + "' had no match, so we're removing it from the save file. Might be a modlist change?");
                    field.Remove();
                }

                // Mod types need the assembly-qualified name for vanilla's Type.GetType to find them.
                // Should be fine to use due to that
                if (vanillaType == null)
                {
                    entry.Remove();
                    components[type.AssemblyQualifiedName] = fields;
                }
            }
        }
    }
}
