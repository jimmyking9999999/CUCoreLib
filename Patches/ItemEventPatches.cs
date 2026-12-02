using System;
using System.Collections.Generic;
using CUCoreLib.Helpers;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace CUCoreLib.Patches
{
    // CCL dedicated mod hooks!
    internal static class ItemEventPatches
    {
        internal struct InventoryState
        {
            public Body Body;
            public Item Item;
            public bool Possessed;
            public bool Worn;
        }

        internal struct UseState
        {
            public Item Previous;
            public Item Used;
        }

        private static int inventoryDepth;
        private static int drinkDepth;
        private static bool loadingSave;
        private static Item usingItem;
        private static List<Item> craftResults;
        private static bool craftSucceeded;
        private static Item hoverCandidate;
        private static Item lastHovered;

        // Held in a slot, worn, or inside a held/worn container at any depth.
        private static bool IsPossessed(Body body, Item item)
        {
            if (body == null || item == null) return false;

            var t = item.transform.parent;
            for (var depth = 0; t != null && depth < 16; depth++, t = t.parent)
            {
                if (t.TryGetComponent(out InventorySlot slot)) return slot.body == body;
                if (t.TryGetComponent(out Limb limb)) return limb.body == body;
            }

            return false;
        }

        private static bool IsWorn(Body body, Item item)
        {
            if (body == null || item == null || item.Stats == null || !item.Stats.wearable) return false;

            var parent = item.transform.parent;
            return parent != null && parent.TryGetComponent(out Limb limb) && limb.body == body;
        }

        private static InventoryState BeginInventory(Body body, Item item)
        {
            inventoryDepth++;
            return new InventoryState
            {
                Body = body,
                Item = item,
                Possessed = IsPossessed(body, item),
                Worn = IsWorn(body, item)
            };
        }

        private static void EndInventory(InventoryState state)
        {
            if (inventoryDepth != 1 || loadingSave || state.Body == null || state.Item == null) return;

            var worn = IsWorn(state.Body, state.Item);
            var possessed = IsPossessed(state.Body, state.Item);
            if (!state.Possessed && possessed) CUCoreUtils.RaiseOnItemPickup(state.Body, state.Item);
            if (state.Possessed && !possessed) CUCoreUtils.RaiseOnItemDrop(state.Body, state.Item);
            if (!state.Worn && worn) CUCoreUtils.RaiseOnWearableEquip(state.Body, state.Item);
            if (state.Worn && !worn) CUCoreUtils.RaiseOnWearableRemove(state.Body, state.Item);
        }

        private static void ExitInventory()
        {
            if (inventoryDepth > 0) inventoryDepth--;
        }

        // Mirrors vanilla's inventory UI hit order, i.e. slot buttons, then item labels.
        private static Item FindUiItem(List<RaycastResult> uiCasts)
        {
            if (uiCasts == null) return null;

            for (var i = 0; i < uiCasts.Count; i++)
            {
                var gameObject = uiCasts[i].gameObject;
                if (gameObject == null) continue;

                if (gameObject.TryGetComponent(out InvButton button) && button.Overlaps(uiCasts))
                {
                    var item = button.GetItem();
                    if (item != null) return item;
                }

                if (gameObject.TryGetComponent(out ItemLabel label) && label.refItem != null) return label.refItem;
            }

            return null;
        }

        private static Item FindWorldItem(Item exclude)
        {
            if (Camera.main == null) return null;

            var hits = Physics2D.OverlapPointAll(Camera.main.ScreenToWorldPoint(Input.mousePosition),
                LayerMask.GetMask("Item"));
            for (var i = 0; i < hits.Length; i++)
                if (hits[i] != null && hits[i].TryGetComponent(out Item item) && item != exclude)
                    return item;

            return null;
        }

        [HarmonyPatch]
        private static class SaveLoadPatches
        {
            // Restoring a save re-picks and re-wears everything, which isn't a player action.
            [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TryLoadGame))]
            [HarmonyPrefix]
            private static void TryLoadGame_Prefix() => loadingSave = true;

            [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TryLoadGame))]
            [HarmonyFinalizer]
            private static void TryLoadGame_Finalizer() => loadingSave = false;
        }

        [HarmonyPatch]
        private static class InventoryPatches
        {
            [HarmonyPatch(typeof(Body), nameof(Body.PickUpItem))]
            [HarmonyPrefix]
            private static void PickUpItem_Prefix(Body __instance, Item item, out InventoryState __state) =>
                __state = BeginInventory(__instance, item);

            [HarmonyPatch(typeof(Body), nameof(Body.PickUpItem))]
            [HarmonyPostfix]
            private static void PickUpItem_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(Body), nameof(Body.PickUpItem))]
            [HarmonyFinalizer]
            private static void PickUpItem_Finalizer() => ExitInventory();

            [HarmonyPatch(typeof(Body), nameof(Body.AutoPickUpItem))]
            [HarmonyPrefix]
            private static void AutoPickUpItem_Prefix(Body __instance, Item item, out InventoryState __state)
            {
                if (craftResults != null && item != null) craftResults.Add(item);
                __state = BeginInventory(__instance, item);
            }

            [HarmonyPatch(typeof(Body), nameof(Body.AutoPickUpItem))]
            [HarmonyPostfix]
            private static void AutoPickUpItem_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(Body), nameof(Body.AutoPickUpItem))]
            [HarmonyFinalizer]
            private static void AutoPickUpItem_Finalizer(Exception __exception)
            {
                ExitInventory();
                if (__exception != null)
                    CUCoreLibPlugin.Log?.LogError("Body.AutoPickUpItem threw:\n" + __exception);
            }

            [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
            [HarmonyPrefix]
            private static void WearWearable_Prefix(Body __instance, Item item, out InventoryState __state) =>
                __state = BeginInventory(__instance, item);

            [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
            [HarmonyPostfix]
            private static void WearWearable_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
            [HarmonyFinalizer]
            private static void WearWearable_Finalizer() => ExitInventory();

            [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
            [HarmonyPrefix]
            private static void DropWearable_Prefix(Body __instance, Item item, out InventoryState __state) =>
                __state = BeginInventory(__instance, item);

            [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
            [HarmonyPostfix]
            private static void DropWearable_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
            [HarmonyFinalizer]
            private static void DropWearable_Finalizer() => ExitInventory();

            [HarmonyPatch(typeof(Body), nameof(Body.SwapSlots))]
            [HarmonyPrefix]
            private static void SwapSlots_Prefix() => inventoryDepth++;

            [HarmonyPatch(typeof(Body), nameof(Body.SwapSlots))]
            [HarmonyFinalizer]
            private static void SwapSlots_Finalizer() => ExitInventory();

            [HarmonyPatch(typeof(Body), nameof(Body.SwitchHands))]
            [HarmonyPrefix]
            private static void SwitchHands_Prefix() => inventoryDepth++;

            [HarmonyPatch(typeof(Body), nameof(Body.SwitchHands))]
            [HarmonyFinalizer]
            private static void SwitchHands_Finalizer() => ExitInventory();

            // DropItem(int) forwards here.
            [HarmonyPatch(typeof(Body), nameof(Body.DropItem), typeof(Item))]
            [HarmonyPrefix]
            private static void DropItem_Prefix(Body __instance, Item item, out InventoryState __state) =>
                __state = BeginInventory(__instance, item);

            [HarmonyPatch(typeof(Body), nameof(Body.DropItem), typeof(Item))]
            [HarmonyPostfix]
            private static void DropItem_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(Body), nameof(Body.DropItem), typeof(Item))]
            [HarmonyFinalizer]
            private static void DropItem_Finalizer() => ExitInventory();

            [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
            [HarmonyPrefix]
            private static void HandleReleaseDragging_Prefix(PlayerCamera __instance, List<RaycastResult> uiCasts,
                out InventoryState __state)
            {
                var body = __instance.body;
                var dragged = __instance.dragItem;
                __state = BeginInventory(body, dragged);

                if (body == null || dragged == null || !body.DoPickupCheck(dragged, noAlerts: true)) return;

                var target = FindUiItem(uiCasts);
                if (target == null && (uiCasts == null || uiCasts.Count == 0)) target = FindWorldItem(dragged);
                if (target != null && target != dragged) CUCoreUtils.RaiseOnItemHoverDrop(body, dragged, target);
            }

            [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
            [HarmonyPostfix]
            private static void HandleReleaseDragging_Postfix(InventoryState __state) => EndInventory(__state);

            [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
            [HarmonyFinalizer]
            private static void HandleReleaseDragging_Finalizer() => ExitInventory();
        }

        [HarmonyPatch]
        private static class ConsumePatches
        {
            [HarmonyPatch(typeof(Body), nameof(Body.UseItem))]
            [HarmonyPrefix]
            private static void UseItem_Prefix(Item item, out UseState __state)
            {
                __state = new UseState
                {
                    Previous = usingItem,
                    Used = item != null && item.Stats != null && item.Stats.usable ? item : null
                };
                usingItem = item;
            }

            [HarmonyPatch(typeof(Body), nameof(Body.UseItem))]
            [HarmonyPostfix]
            private static void UseItem_Postfix(Body __instance, UseState __state)
            {
                if (__state.Used != null) CUCoreUtils.RaiseOnItemUse(__instance, __state.Used);
            }

            [HarmonyPatch(typeof(Body), nameof(Body.UseItem))]
            [HarmonyFinalizer]
            private static void UseItem_Finalizer(UseState __state) => usingItem = __state.Previous;

            [HarmonyPatch(typeof(Body), nameof(Body.UseItemInHand))]
            [HarmonyPrefix]
            private static void UseItemInHand_Prefix(Body __instance, out UseState __state)
            {
                var held = __instance.HoldingItem(__instance.handSlot) ? __instance.GetItem(__instance.handSlot) : null;
                __state = new UseState
                {
                    Previous = usingItem,
                    Used = __instance.conscious && held != null && held.Stats != null && held.Stats.usable &&
                           held.Stats.usableWithLMB
                        ? held
                        : null
                };
                usingItem = held;
            }

            [HarmonyPatch(typeof(Body), nameof(Body.UseItemInHand))]
            [HarmonyPostfix]
            private static void UseItemInHand_Postfix(Body __instance, UseState __state)
            {
                if (__state.Used != null) CUCoreUtils.RaiseOnItemUse(__instance, __state.Used);
            }

            [HarmonyPatch(typeof(Body), nameof(Body.UseItemInHand))]
            [HarmonyFinalizer]
            private static void UseItemInHand_Finalizer(UseState __state) => usingItem = __state.Previous;

            [HarmonyPatch(typeof(Body), nameof(Body.Eat), typeof(float), typeof(float), typeof(int))]
            [HarmonyPostfix]
            private static void Eat_Postfix(Body __instance)
            {
                CUCoreUtils.RaiseOnEat(__instance, usingItem);
            }

            // Liquid onDrink callbacks call Body.Drink themselves
            // only counts outside a drink scope.
            [HarmonyPatch(typeof(Body), nameof(Body.Drink))]
            [HarmonyPostfix]
            private static void BodyDrink_Postfix(Body __instance)
            {
                if (drinkDepth == 0) CUCoreUtils.RaiseOnDrink(__instance, usingItem);
            }

            [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
            [HarmonyPrefix]
            private static void ContainerDrink_Prefix(WaterContainerItem __instance, out float __state)
            {
                drinkDepth++;
                __state = __instance.CurrentTotal;
            }

            [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
            [HarmonyPostfix]
            private static void ContainerDrink_Postfix(WaterContainerItem __instance, Body body, float __state)
            {
                if (drinkDepth == 1 && __instance != null && __instance.CurrentTotal < __state)
                    CUCoreUtils.RaiseOnDrink(body, __instance.GetComponent<Item>());
            }

            [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
            [HarmonyFinalizer]
            private static void ContainerDrink_Finalizer() => ExitDrink();

            // Drinking straight from world liquid
            [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.DrinkLiquid))]
            [HarmonyPrefix]
            private static void DrinkLiquid_Prefix(FluidManager __instance, Vector2Int pos, out bool __state)
            {
                drinkDepth++;
                __state = __instance.HasWetLiquid(pos);
            }

            [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.DrinkLiquid))]
            [HarmonyPostfix]
            private static void DrinkLiquid_Postfix(Body body, bool __state)
            {
                if (drinkDepth == 1 && __state) CUCoreUtils.RaiseOnDrink(body, null);
            }

            [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.DrinkLiquid))]
            [HarmonyFinalizer]
            private static void DrinkLiquid_Finalizer() => ExitDrink();

            // Non-descript cans eat, drink, then apply each liquid's onDrink via a singular sip
            [HarmonyPatch(typeof(NonDescriptCan), nameof(NonDescriptCan.Eat))]
            [HarmonyPrefix]
            private static void CanEat_Prefix(NonDescriptCan __instance, out float __state)
            {
                drinkDepth++;
                var item = __instance.GetComponent<Item>();
                __state = item != null ? item.condition : 0f;
            }

            [HarmonyPatch(typeof(NonDescriptCan), nameof(NonDescriptCan.Eat))]
            [HarmonyPostfix]
            private static void CanEat_Postfix(NonDescriptCan __instance, Body body, float __state)
            {
                var item = __instance != null ? __instance.GetComponent<Item>() : null;
                if (drinkDepth == 1 && item != null && item.condition < __state) CUCoreUtils.RaiseOnDrink(body, item);
            }

            [HarmonyPatch(typeof(NonDescriptCan), nameof(NonDescriptCan.Eat))]
            [HarmonyFinalizer]
            private static void CanEat_Finalizer() => ExitDrink();

            private static void ExitDrink()
            {
                if (drinkDepth > 0) drinkDepth--;
            }
        }

        [HarmonyPatch]
        private static class CraftPatches
        {
            [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
            [HarmonyPrefix]
            private static void TryMake_Prefix()
            {
                craftResults = new List<Item>();
                craftSucceeded = false;
            }

            // TryMake only works if ingredients are found, and also nicely integrates with QoL
            [HarmonyPatch(typeof(Recipe), nameof(Recipe.GetItemsForRecipe))]
            [HarmonyPostfix]
            private static void GetItemsForRecipe_Postfix(List<Item> __result)
            {
                if (craftResults != null && __result != null) craftSucceeded = true;
            }

            [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
            [HarmonyPostfix]
            private static void TryMake_Postfix(Recipe __instance)
            {
                if (!craftSucceeded || craftResults == null) return;

                var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                CUCoreUtils.RaiseOnCrafted(body, __instance, craftResults.AsReadOnly());
            }

            [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
            [HarmonyFinalizer]
            private static void TryMake_Finalizer()
            {
                craftResults = null;
                craftSucceeded = false;
            }
        }

        [HarmonyPatch]
        private static class HoverPatches
        {
            [HarmonyPatch(typeof(PlayerCamera), "HandleItemHover")]
            [HarmonyPostfix]
            private static void HandleItemHover_Postfix(Item item) => hoverCandidate = item;

            // Should..? be performant enough
            [HarmonyPatch(typeof(PlayerCamera), "HandleWhileDragging")]
            [HarmonyPostfix]
            private static void HandleWhileDragging_Postfix(List<RaycastResult> uiCasts)
            {
                var uiItem = FindUiItem(uiCasts);
                if (uiItem != null) hoverCandidate = uiItem;
            }

            [HarmonyPatch(typeof(PlayerCamera), "Update")]
            [HarmonyPostfix]
            private static void PlayerCameraUpdate_Postfix(PlayerCamera __instance)
            {
                var hovered = hoverCandidate;
                hoverCandidate = null;
                if (hovered != null && hovered == __instance.dragItem) hovered = null;
                if (hovered == lastHovered) return;

                lastHovered = hovered;
                if (hovered != null) CUCoreUtils.RaiseOnItemHover(__instance.body, hovered);
            }
        }
    }
}
