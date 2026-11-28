using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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

        [HarmonyPatch("TryLoadGame")]
        [HarmonyFinalizer]
        private static Exception TryLoadGame_Finalizer(Exception __exception)
        {
            if (__exception == null) return null;

            CUCoreLibPlugin.Log?.LogError("Save loading failed inside SaveSystem.TryLoadGame... Continuing so the world can (hopefully!) still generate.\n" + __exception);

            var console = ConsoleScript.instance;
            if (console != null)
                console.Alert("Error occured during loading the save.\n" + __exception.Message + "\n" + __exception.StackTrace + "");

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
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log?.LogWarning("CCL couldn't clean up your save! : " + ex);
            }

            return root;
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
