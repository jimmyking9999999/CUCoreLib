using System;
using System.Collections.Generic;
using CUCoreLib.Helpers;
using UnityEngine;

namespace CUCoreLib.Registries
{
    /// <summary>
    /// Adds extra tabs to the crafting menu. Needs the `category` field
    /// </summary>
    public static class CraftingTabRegistry
    {
        // Surely vanilla's not going to ever add more categories, riiight?
        private const int FirstCustomCategory = 5;

        internal sealed class CraftingTab
        {
            internal string Id;
            internal Recipes.RecipeCategory Category;
            internal Sprite Icon;
            internal string DisplayName;
            internal string Description;
        }

        internal static readonly List<CraftingTab> Tabs = new List<CraftingTab>();

        private static readonly Dictionary<string, CraftingTab> TabsById =
            new Dictionary<string, CraftingTab>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Registers a crafting tab with <paramref name="icon"/> as its cover and returns the category to use on recipes.
        /// Registering the same id again returns the same category and updates its icon/name.
        /// </summary>
        public static Recipes.RecipeCategory Register(string id, Sprite icon, string displayName = null,
            string description = null)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                CUCoreLibPlugin.Log?.LogError("Please add an ID for the crafting tab!");
                return Recipes.RecipeCategory.Materials;
            }

            id = id.Trim();
            if (icon == null)
            {
                CUCoreLibPlugin.Log?.LogWarning($"Crafting tab '{id}' has no (valid) icon!");
                icon = ItemRegistry.GetMissingItemIcon();
            }

            if (!TabsById.TryGetValue(id, out var tab))
            {
                tab = new CraftingTab
                {
                    Id = id,
                    Category = (Recipes.RecipeCategory)(FirstCustomCategory + Tabs.Count)
                };
                Tabs.Add(tab);
                TabsById[id] = tab;
            }

            tab.Icon = icon;
            tab.DisplayName = string.IsNullOrWhiteSpace(displayName) ? id : displayName;
            tab.Description = description ?? string.Empty;

            CraftingTabStrip.RefreshLive();
            return tab.Category;
        }

        public static bool TryGetCategory(string id, out Recipes.RecipeCategory category)
        {
            category = Recipes.RecipeCategory.Materials;
            if (string.IsNullOrWhiteSpace(id) || !TabsById.TryGetValue(id.Trim(), out var tab)) return false;

            category = tab.Category;
            return true;
        }

        public static bool IsCustom(Recipes.RecipeCategory category)
        {
            return TryGetTab(category, out _);
        }

        internal static bool TryGetTab(Recipes.RecipeCategory category, out CraftingTab tab)
        {
            var index = (int)category - FirstCustomCategory;
            tab = index >= 0 && index < Tabs.Count ? Tabs[index] : null;
            return tab != null;
        }
    }
}
