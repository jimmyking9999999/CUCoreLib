using CUCoreLib.Helpers;
using HarmonyLib;
using UnityEngine;

// Probably don't need another file for this, but...
namespace CUCoreLib.Patches
{
    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput))]
    internal static class CUCoreUITypingPatch
    {
        private static bool Prefix()
        {
            return !CUCoreUI.IsTyping;
        }
    }

    [HarmonyPatch(typeof(PauseHandler), nameof(PauseHandler.TogglePause))]
    internal static class CUCoreUIPauseKeyPatch
    {
        private static bool Prefix()
        {
            if (CUCoreUI.EscapeConsumedThisFrame) return false;
            if (!Input.GetKeyDown(KeyBinds.GetBind("pause"))) return true;
            return !CUCoreUI.CloseTopForEscape();
        }
    }
}
