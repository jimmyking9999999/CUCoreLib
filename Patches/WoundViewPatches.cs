using System.Collections.Generic;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CUCoreLib.Patches
{
    /// <summary>
    /// Adds <see cref="WoundViewRegistry"/> icons to the health panel's limb rows!
    /// </summary>
    // [AppliesToBuild(GameBuild.Full)]
    [HarmonyPatch(typeof(WoundView), nameof(WoundView.UpdateView))]
    internal static class WoundViewPatches
    {
        private static readonly AccessTools.FieldRef<WoundView, List<GameObject>> IconObj =
            AccessTools.FieldRefAccess<WoundView, List<GameObject>>("iconObj");

        private static readonly List<WoundViewIconDefinition> Pending = new List<WoundViewIconDefinition>();

        [HarmonyPrefix]
        private static void Prefix(WoundView __instance, out bool __state)
        {
            __state = __instance.checkTime > 0.1f;
        }

        [HarmonyPostfix]
        private static void Postfix(WoundView __instance, bool __state)
        {
            if (!__state || !WoundViewRegistry.HasContributors || __instance.armorMode) return;

            var body = __instance.body;
            var icons = IconObj(__instance);
            if (body == null || body.limbs == null || icons == null) return;

            var limbCount = Mathf.Min(body.limbs.Length, __instance.limbImages.Length,
                __instance.limbImageLerp.Length);

            var vanillaCounts = new int[limbCount];
            var expected = 0;
            for (var l = 0; l < limbCount; l++)
            {
                vanillaCounts[l] = CountVanillaIcons(body.limbs[l], l);
                expected += vanillaCounts[l];
            }

            var rowsKnown = expected == icons.Count;
            var cursor = 0;
            for (var l = 0; l < limbCount; l++)
            {
                var limb = body.limbs[l];
                var vanilla = vanillaCounts[l];
                if (limb == null || limb.dismembered) continue;

                WoundViewRegistry.Build(limb, Pending);
                if (Pending.Count == 0)
                {
                    cursor += vanilla;
                    continue;
                }

                var total = vanilla + Pending.Count;
                if (rowsKnown)
                    for (var m = 0; m < vanilla; m++)
                    {
                        var existing = icons[cursor + m];
                        if (existing != null)
                            existing.GetComponent<RectTransform>().position = SlotPosition(__instance, l, m, total);
                    }

                for (var i = 0; i < Pending.Count; i++)
                {
                    var image = CreateIcon(__instance, Pending[i], SlotPosition(__instance, l, vanilla + i, total));
                    if (rowsKnown)
                        icons.Insert(cursor + vanilla + i, image.gameObject);
                    else
                        icons.Add(image.gameObject);
                }

                cursor += total;
            }

            Pending.Clear();
        }

        private static int CountVanillaIcons(Limb limb, int index)
        {
            if (limb == null || limb.dismembered) return 0;

            var count = 0;
            if (limb.totalBleedAmount > 1f) count++;
            var showInfection = PlayerCamera.main != null ? PlayerCamera.main.showInfection : null;
            if (limb.infectionAmount >= 25f ||
                (showInfection != null && index < showInfection.Length && showInfection[index])) count++;
            if (limb.broken) count++;
            if (limb.dislocated) count++;
            if (limb.disinfectionTime > 0f && !WorldGeneration.unchipped) count++;
            if (limb.hasShrapnel) count++;
            if (limb.TryGetComponent<ChilledLimb>(out _)) count++;
            return count;
        }

        // 50f apart
        private static Vector2 SlotPosition(WoundView view, int limbIndex, int slot, int count)
        {
            var offset = (slot * 50f - (count - 1) * 25f) * (view.limbImageLerp[limbIndex] * 0.8f + 0.2f);
            return new Vector2(offset, offset * 0.2f) + (Vector2)view.limbImages[limbIndex].transform.position;
        }

        private static Image CreateIcon(WoundView view, WoundViewIconDefinition definition, Vector2 position)
        {
            var image = view.GenerateIcon(position, MoodleRegistry.NormalizeIconSprite(definition.Icon));
            image.rectTransform.SetSiblingIndex(view.limbImages[0].transform.parent.GetSiblingIndex() + 1);
            image.color = definition.Color;

            if (!string.IsNullOrEmpty(definition.TooltipName))
            {
                image.raycastTarget = true;
                var tip = image.gameObject.AddComponent<UITooltip>();
                tip.skipLocale = true;
                tip.tipName = definition.TooltipName;
                tip.tipDesc = definition.TooltipDescription ?? string.Empty;
            }

            return image;
        }
    }
}
