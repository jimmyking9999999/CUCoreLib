using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using BepInEx.Logging;
using CUCoreLib.Helpers;
using HarmonyLib;

namespace CUCoreLib.Patches
{
    [HarmonyPatch]
    internal static class MusicManagerPatches
    {
        private static void HandleDroneOverrides(MusicManager manager, bool[] musicPlaying, float[] volumeArray)
        {
            var n1 = musicPlaying.Length;
            var n2 = volumeArray.Length;
            var n3 = DroneManager.ActiveOverrides.Length;
            var n = Math.Min(n1,Math.Min(n2,n3));
            for (int i = 0; i < n; i++)
            {
                if (!DroneManager.ActiveOverrides[i].HasValue)
                {
                    continue;
                }
                var ovr = DroneManager.ActiveOverrides[i].Value;


                musicPlaying[i] = ovr.Playing;
                volumeArray[i] = ovr.Volume;
            }

            /*
            // dump drone names to console for documentation
            for (int i = 0; i < manager.droneTracks.Count; i++)
            {
                CUCoreLibPlugin.Log.LogDebug($"{i}: {manager.droneTracks[i].clip.name}");
            }
            */


            DroneManager.NotifyOverridesApplied();
        }

        [HarmonyPatch(typeof(MusicManager), "Update")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> TryTranspileUpdate(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            try
            {
                return TranspileUpdate(instructions, il);
            }
            catch (Exception e)
            {
                CUCoreLibPlugin.Log.LogError($"MusicManager.Update transpiler failed: {e}");
                return instructions;
            }
        }


        private static IEnumerable<CodeInstruction> TranspileUpdate(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var cm = new CodeMatcher(instructions, il);
            // find the local indexes of the first 2 arrays created.
            // They are the "playing" and "volume" arrays respectively.
            // Hard-coding these indexes would be ill-advised because the compiler can change their order at will.
            var boolsArr = cm.MatchForward(true,
                    new CodeMatch(OpCodes.Newarr, typeof(bool))
                )
                .Advance(1)
                .ThrowIfFalse("Failed to find flag array creation",
                    (cm2) => cm2.Instruction.IsStloc()
                ).Instruction;
            sbyte flagArrLocalIndex = (sbyte)GetLocalIndex(boolsArr); // was 2, last I checked
            var numArr = cm.Start().MatchForward(true,
                    new CodeMatch(OpCodes.Newarr, typeof(float))
                )
                .Advance(1)
                .ThrowIfFalse("Failed to find float array creation",
                    (cmi) => cmi.Instruction.IsStloc()
                ).Instruction;
            sbyte volumeArrLocalIndex = (sbyte)GetLocalIndex(numArr); // was 3, last I checked

            // find this sequence, the start of the first for loop
            //ldc.i4.0
            //stloc.s      index
            //br           IL_0676
            var postPatch = cm
                .MatchForward(
                true,
                // The end of the start of the for loop
                new CodeMatch(OpCodes.Ldc_I4_0),
                new CodeMatch(OpCodes.Stloc_S), // some index
                // call gets inserted right here
                new CodeMatch(OpCodes.Br)
            )
                .ThrowIfInvalid("Failed to find for loop")
                .Advance(-1) // step backwards to just before the branch
                .ThrowIfInvalid("Failed to advance backwards 1 instruction to before branch")
                .Insert(
                    //push the 3 arguments to the stack
                    new CodeInstruction(OpCodes.Ldarg_0), // music manager ptr
                    new CodeInstruction(OpCodes.Ldloc_S, flagArrLocalIndex),
                    new CodeInstruction(OpCodes.Ldloc_S, volumeArrLocalIndex),
                    // make the call
                    CodeInstruction.Call(typeof(MusicManagerPatches), nameof(HandleDroneOverrides))
                )
                .ThrowIfInvalid("Failed to insert delegate call")
                .Instructions();

            return postPatch;
        }

        /// <summary>
        /// Given any ldloc instruction variant, return the actual index being accessed.
        /// </summary>
        /// <param name="code">a ldloc instruction</param>
        /// <returns>the index the given instruction accesses</returns>
        /// <exception cref="ArgumentException">if the given instruction is not a ldloc variant</exception>
        private static int GetLocalIndex(CodeInstruction code)
        {
            int codeval = code.opcode.Value;
            if (codeval >= OpCodes.Ldloc_0.Value && codeval <= OpCodes.Ldloc_3.Value) {
                return codeval - OpCodes.Ldloc_0.Value;
            } else if (codeval >= OpCodes.Stloc_0.Value && codeval <= OpCodes.Stloc_3.Value) {
                return codeval - OpCodes.Stloc_0.Value;
            }
            switch (code.operand)
            {
                case LocalBuilder lb:
                    return lb.LocalIndex;
                default:
                    throw new ArgumentException($"CodeInstruction {code} is not ldloc or stloc variant");
            }
        }
    }
}
