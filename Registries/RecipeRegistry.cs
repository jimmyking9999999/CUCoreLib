using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using CUCoreLib.ContentReload;
using CUCoreLib.Helpers;
using CUCoreLib.Registries.Infrastructure;
using Newtonsoft.Json.Linq;
using UnityEngine;
using CUCoreLib.Registries.Modules;

namespace CUCoreLib.Registries
{
    public static class RecipeRegistry
    {
        internal static List<Recipe> RegisteredRecipes = new List<Recipe>();

        internal static readonly HashSet<string> RegisteredRecipeKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly RegistrationOwnershipIndex<string> RecipeOwners =
            new RegistrationOwnershipIndex<string>(StringComparer.OrdinalIgnoreCase);

        private static List<Recipe> LastRecipeList;

        private static readonly HashSet<string> InjectedRecipeKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> WarnedInvalidRecipeIngredientKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static int PendingHotReloadInjectedRecipeCount;

        // per instance
        private static readonly ConditionalWeakTable<Recipe, Func<bool>> UnlockConditions =
            new ConditionalWeakTable<Recipe, Func<bool>>();

        private static readonly HashSet<string> WarnedUnlockConditionKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool HasUnlockConditions;

        // Recipe key -> host recipe index,
        private static Dictionary<string, int> HostRecipeIndices;

        // Re-applied to every fresh recipe list, since SetUpRecipes rebuilds vanilla and custom recipes each run
        private static readonly List<KeyValuePair<Func<Recipe, bool>, Action<Recipe>>> RecipeEdits =
            new List<KeyValuePair<Func<Recipe, bool>, Action<Recipe>>>();

        internal static void QueueRecipeEdit(Func<Recipe, bool> match, Action<Recipe> edit)
        {
            if (match == null || edit == null) return;

            RecipeEdits.Add(new KeyValuePair<Func<Recipe, bool>, Action<Recipe>>(match, edit));

            if (Recipes.recipes != null)
                foreach (var recipe in Recipes.recipes.ToArray())
                    ApplyRecipeEdit(recipe, match, edit);
        }

        internal static void ApplyRecipeEdits(IEnumerable<Recipe> recipes)
        {
            if (recipes == null || RecipeEdits.Count == 0) return;

            foreach (var recipe in recipes.ToArray())
            foreach (var entry in RecipeEdits.ToArray())
                ApplyRecipeEdit(recipe, entry.Key, entry.Value);
        }

        private static void ApplyRecipeEdit(Recipe recipe, Func<Recipe, bool> match, Action<Recipe> edit)
        {
            if (recipe?.result == null) return;

            try
            {
                if (match(recipe)) edit(recipe);
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log?.LogError($"Recipe edit for '{recipe.result.id}' failed: {ex}");
            }
        }

        public static void Register(Recipe recipe)
        {
            if (recipe?.result == null || string.IsNullOrWhiteSpace(recipe.result.id))
            {
                CUCoreLibPlugin.Log?.LogError("Recipe registration failed: Result ID is missing.");
                return;
            }

            NormalizeRecipeIngredients(recipe);
            if (!ValidateRecipeReferences(recipe)) return;

            var key = BuildRecipeKey(recipe);
            if (!RegisteredRecipeKeys.Add(key))
            {
                CUCoreLibPlugin.Log?.LogWarning(
                    $"Recipe registration ignored duplicate recipe for '{recipe.result.id}'.");
                return;
            }

            RegisteredRecipes.Add(recipe);
            RecipeOwners.Assign(key, ContentReloadSession.ResolveAmbientOwnerId());

            if (Recipes.recipes != null) InjectRegisteredRecipes();
        }

        /// <summary>
        /// Registers a recipe that stays hidden and uncraftable while <paramref name="isUnlocked"/> returns false.
        /// The condition is checked on every crafting list refresh, on top of the vanilla INT visibility rule.
        /// </summary>
        public static void Register(Recipe recipe, Func<bool> isUnlocked)
        {
            SetUnlockCondition(recipe, isUnlocked);
            Register(recipe);
        }

        /// <summary>
        /// Attaches an unlock condition to a recipe instance (a template passed to <see cref="Register(Recipe)"/>,
        /// or a live recipe inside <c>CUCoreUtils.EditRecipe</c>). Or, pass null to remove it.
        /// </summary>
        public static void SetUnlockCondition(Recipe recipe, Func<bool> isUnlocked)
        {
            if (recipe == null) return;

            UnlockConditions.Remove(recipe);
            if (isUnlocked == null) return;

            UnlockConditions.Add(recipe, isUnlocked);
            HasUnlockConditions = true;
        }

        internal static bool IsLocked(Recipe recipe)
        {
            if (!HasUnlockConditions || recipe == null ||
                !UnlockConditions.TryGetValue(recipe, out var isUnlocked)) return false;

            try
            {
                return !isUnlocked();
            }
            catch (Exception ex)
            {
                if (WarnedUnlockConditionKeys.Add(recipe.result?.id ?? string.Empty))
                    CUCoreLibPlugin.Log?.LogError($"Unlock condition for recipe '{recipe.result?.id}' failed: {ex}");
                return true;
            }
        }

        public static IDisposable BeginOwnerRegistration(string ownerId)
        {
            return RecipeOwners.BeginScope(ownerId);
        }

        public static bool TryGetOwnerModGuid(Recipe recipe, out string modGuid)
        {
            modGuid = null;
            if (recipe == null) return false;
            return RecipeOwners.TryGetOwner(BuildRecipeKey(recipe), out modGuid) &&
                   !string.IsNullOrWhiteSpace(modGuid);
        }

        internal static string BuildRecipeKey(Recipe recipe)
        {
            if (recipe?.result == null) return string.Empty;

            var ingredientKey = BuildIngredientKey(recipe.items);
            // The host and client can compare these keys across locales
            return
                $"{recipe.result.id}|{recipe.result.amount}|{recipe.result.resultCondition.ToString(CultureInfo.InvariantCulture)}|{recipe.result.isLiquid}|{ingredientKey}";
        }

        internal static bool InjectSingleRecipe(Recipe recipe)
        {
            if (Recipes.recipes == null || recipe?.result == null) return false;
            EnsureCurrentRecipeList();
            NormalizeRecipeIngredients(recipe);
            if (!ValidateRecipeReferences(recipe, deferVanillaValidation: false)) return false;

            var recipeKey = BuildRecipeKey(recipe);
            if (InjectedRecipeKeys.Contains(recipeKey)) return false;

            if (Recipes.recipes.Any(existing =>
                    BuildRecipeKey(existing).Equals(recipeKey, StringComparison.OrdinalIgnoreCase)))
            {
                InjectedRecipeKeys.Add(recipeKey);
                return false;
            }

            var template = recipe;
            recipe = CloneRecipe(recipe);
            if (HasUnlockConditions && UnlockConditions.TryGetValue(template, out var isUnlocked))
                UnlockConditions.Add(recipe, isUnlocked);

            if (recipe.items != null)
                foreach (var item in recipe.items)
                {
                    if (!string.IsNullOrEmpty(item.specificId))
                        item.specific = true;

                    item.ignoredId = recipe.isRepair ? string.Empty : recipe.result.id;
                }

            ApplyRecipeEdits(new[] { recipe });

            recipe.index = Recipes.recipes.Count;
            Recipes.recipes.Add(recipe);
            InjectedRecipeKeys.Add(recipeKey);
            return true;
        }

        // Inject a copy so per-run state (hasMadeBefore, specialKnown) resets each run like vanilla recipes
        private static Recipe CloneRecipe(Recipe recipe)
        {
            var items = new List<RecipeItem>();
            foreach (var item in recipe.items)
                items.Add(new RecipeItem(item.minimumCondition)
                {
                    specific = item.specific,
                    specificId = item.specificId,
                    isLiquid = item.isLiquid,
                    destroyItem = item.destroyItem,
                    ignoredId = item.ignoredId,
                    quality = item.quality == null ? null : new CraftingQuality(item.quality.id, item.quality.amount)
                });

            return new Recipe
            {
                INT = recipe.INT,
                specialKnown = recipe.specialKnown,
                hasMadeBefore = recipe.hasMadeBefore,
                category = recipe.category,
                isRepair = recipe.isRepair,
                result = new RecipeResult
                {
                    id = recipe.result.id,
                    isLiquid = recipe.result.isLiquid,
                    amount = recipe.result.amount,
                    resultCondition = recipe.result.resultCondition,
                    dontDrainResultLiquid = recipe.result.dontDrainResultLiquid
                },
                items = items
            };
        }

        internal static int InjectRegisteredRecipes()
        {
            if (Recipes.recipes == null) return 0;

            EnsureCurrentRecipeList();

            var added = RegisteredRecipes.Count(InjectSingleRecipe);

            if (added <= 0) return 0;

            if (ContentReloadSession.IsActive)
            {
                PendingHotReloadInjectedRecipeCount += added;
                return added;
            }

            CUCoreLibPlugin.Log?.LogDebug($"Recipes: Added {added} recipes.");

            return added;
        }

        internal static void FlushHotReloadInjectionSummary()
        {
            if (PendingHotReloadInjectedRecipeCount <= 0) return;

            CUCoreLibPlugin.Log?.LogInfo($"Recipes: Added {PendingHotReloadInjectedRecipeCount} recipes.");
            PendingHotReloadInjectedRecipeCount = 0;
        }

        internal static void ResetHotReloadInjectionSummary()
        {
            PendingHotReloadInjectedRecipeCount = 0;
        }

        internal static List<Recipe> CaptureOwnerEntries(string ownerId)
        {
            if (string.IsNullOrWhiteSpace(ownerId)) return new List<Recipe>();

            var normalizedOwnerId = ownerId.Trim();
            return RegisteredRecipes
                .Where(recipe =>
                {
                    var key = BuildRecipeKey(recipe);
                    return RecipeOwners.IsOwnedBy(key, normalizedOwnerId);
                })
                .ToList();
        }

        internal static void RestoreOwnerEntries(string ownerId, IEnumerable<Recipe> recipes)
        {
            if (recipes == null) return;

            foreach (var recipe in recipes) Register(recipe);
        }

        public static void ClearOwnerEntries(string ownerId, ContentReloadResult result)
        {
            if (string.IsNullOrWhiteSpace(ownerId)) return;

            var normalizedOwnerId = ownerId.Trim();
            var ownedKeys = RecipeOwners.GetKeys(normalizedOwnerId);

            if (ownedKeys.Length == 0) return;

            var ownedKeySet = new HashSet<string>(ownedKeys, StringComparer.OrdinalIgnoreCase);

            RegisteredRecipes.RemoveAll(recipe => ownedKeySet.Contains(BuildRecipeKey(recipe)));
            Recipes.recipes?.RemoveAll(recipe => ownedKeySet.Contains(BuildRecipeKey(recipe)));

            foreach (var key in ownedKeys)
            {
                RegisteredRecipeKeys.Remove(key);
                RecipeOwners.Remove(key);
                InjectedRecipeKeys.Remove(key);
                WarnedInvalidRecipeIngredientKeys.Remove(key);
            }

            result?.AddInfo("Cleared " + ownedKeys.Length + " recipes owned by '" + normalizedOwnerId + "'.");
        }

        /// <summary>
        /// Applies an edit to every vanilla recipe producing the given result item or liquid ID.
        /// The edit is queued automatically when called before the vanilla recipe list exists and is
        /// reapplied whenever the vanilla list is rebuilt. Library-registered recipes are never edited.
        /// </summary>
        /// <param name="resultId">Vanilla result ID, such as <c>flimsyknife</c>.</param>
        /// <param name="edit">Mutation to apply to each matching vanilla <see cref="Recipe"/>.</param>
        public static int EditVanillaRecipes(string resultId, Action<Recipe> edit)
        {
            return RecipeVanillaEditQueue.QueueVanillaRecipeEdit(resultId, edit);
        }

        /// <summary>
        /// Applies an edit to every vanilla recipe the predicate selects.
        /// The edit is queued automatically when called before the vanilla recipe list exists and is
        /// reapplied whenever the vanilla list is rebuilt. Library-registered recipes are never edited.
        /// Predicates run at apply time, so they must not capture disposable per-call state.
        /// </summary>
        /// <param name="match">Predicate selecting which vanilla <see cref="Recipe"/> entries to edit.</param>
        /// <param name="edit">Mutation to apply to each matching vanilla <see cref="Recipe"/>.</param>
        public static int EditVanillaRecipes(Func<Recipe, bool> match, Action<Recipe> edit)
        {
            return RecipeVanillaEditQueue.QueueVanillaRecipeEdit(match, edit);
        }

        internal static int ApplyVanillaRecipeEdits()
        {
            return RecipeVanillaEditQueue.ApplyVanillaRecipeEdits();
        }

        // Mirrors vanilla's SetUpRecipes normalization loop.
        internal static void NormalizeRecipeIngredients(Recipe recipe)
        {
            if (recipe == null) return;

            recipe.items = recipe.items ?? new List<RecipeItem>();

            if (recipe.result != null && !string.IsNullOrWhiteSpace(recipe.result.id))
                recipe.result.id = recipe.result.id.Trim();

            var ignoredId = recipe.isRepair || recipe.result == null ||
                            string.IsNullOrWhiteSpace(recipe.result.id)
                ? string.Empty
                : recipe.result.id;

            foreach (var item in recipe.items)
            {
                if (item == null) continue;

                if (!string.IsNullOrWhiteSpace(item.specificId))
                {
                    item.specificId = item.specificId.Trim();
                    item.specific = true;
                }

                item.ignoredId = ignoredId;
            }
        }

        private static void EnsureCurrentRecipeList()
        {
            if (ReferenceEquals(LastRecipeList, Recipes.recipes)) return;
            LastRecipeList = Recipes.recipes;
            InjectedRecipeKeys.Clear();
        }

        internal static bool IsKnownRecipeResult(RecipeResult result)
        {
            return result != null && TryResolveRecipeItemId(result.id, result.isLiquid, deferVanillaValidation: false);
        }

        private static bool ValidateRecipeReferences(Recipe recipe, bool deferVanillaValidation = true)
        {
            if (recipe?.result == null || string.IsNullOrWhiteSpace(recipe.result.id))
            {
                CUCoreLibPlugin.Log?.LogError("Recipe registration failed: Result ID is missing.");
                return false;
            }

            var recipeKey = BuildRecipeKey(recipe);
            var isValid = true;
            var resultId = recipe.result.id.Trim();

            if (!TryResolveRecipeItemId(resultId, recipe.result.isLiquid, deferVanillaValidation))
            {
                var warningKey = BuildInvalidIngredientWarningKey(recipeKey, -1, recipe.result.isLiquid, resultId);
                if (WarnedInvalidRecipeIngredientKeys.Add(warningKey))
                    CUCoreLibPlugin.Log?.LogError(
                        $"Recipe '{recipe.result.id}' was ignored because its result references unknown " +
                        $"{(recipe.result.isLiquid ? "liquid" : "item")} '{resultId}'.");
                isValid = false;
            }

            for (var i = 0; i < recipe.items.Count; i++)
            {
                var item = recipe.items[i];
                if (item == null)
                {
                    CUCoreLibPlugin.Log?.LogError($"Recipe '{recipe.result.id}' was ignored because ingredient {i} is null.");
                    isValid = false;
                    continue;
                }

                if (!item.specific)
                {
                    if (item.quality != null) continue;

                    CUCoreLibPlugin.Log?.LogError(
                        $"Recipe '{recipe.result.id}' was ignored because ingredient {i} has no item ID or quality.");
                    isValid = false;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(item.specificId))
                {
                    CUCoreLibPlugin.Log?.LogError(
                        $"Recipe '{recipe.result.id}' was ignored because specific ingredient {i} has no item ID.");
                    isValid = false;
                    continue;
                }

                var normalizedId = item.specificId.Trim();
                if (TryResolveRecipeItemId(normalizedId, item.isLiquid, deferVanillaValidation)) continue;

                isValid = false;
                var warningKey = BuildInvalidIngredientWarningKey(recipeKey, i, item.isLiquid, normalizedId);
                if (!WarnedInvalidRecipeIngredientKeys.Add(warningKey)) continue;

                CUCoreLibPlugin.Log?.LogError(
                    $"Recipe '{recipe.result.id}' was ignored because ingredient {i} references unknown " +
                    $"{(item.isLiquid ? "liquid" : "item")} '{normalizedId}'.");
            }

            return isValid;
        }

        private static bool TryResolveRecipeItemId(string id, bool isLiquid, bool deferVanillaValidation)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            if (isLiquid)
            {
                if (LiquidRegistry.TryGetCustomInfo(id, out _)) return true;
                // Defer, for race conditions.
                return (Liquids.Registry != null && Liquids.Registry.ContainsKey(id)) || deferVanillaValidation;
            }

            if (ItemRegistry.TryGetCustomInfo(id, out _)) return true;

            if (Item.GlobalItems == null)
                // Recipe registration commonly runs during plugin Awake, before vanilla item tables exist.
                // Defer vanilla-item validation until runtime instead of warning on valid base-game IDs.
                return deferVanillaValidation;

            return Item.GlobalItems.ContainsKey(id) || Resources.Load<GameObject>(id) != null;
        }

        private static string BuildInvalidIngredientWarningKey(string recipeKey, int index, bool isLiquid, string id)
        {
            return recipeKey + "|" + index + "|" + isLiquid + "|" + id;
        }

        private static string BuildIngredientKey(List<RecipeItem> items)
        {
            if (items == null || items.Count == 0) return string.Empty;

            var builder = new StringBuilder();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (i > 0) builder.Append(';');

                if (item == null)
                {
                    builder.Append("null");
                    continue;
                }

                builder.Append(item.minimumCondition.ToString(CultureInfo.InvariantCulture));
                builder.Append('|');
                builder.Append(item.isLiquid ? 'L' : 'I');
                builder.Append('|');
                builder.Append(item.specific ? 'S' : 'A');
                builder.Append('|');
                builder.Append(string.IsNullOrWhiteSpace(item.specificId) ? string.Empty : item.specificId.Trim());
                builder.Append('|');
                builder.Append(item.destroyItem ? 'D' : 'K');
                builder.Append('|');
                builder.Append(item.quality != null ? item.quality.id : string.Empty);
                builder.Append('|');
                builder.Append(item.quality != null
                    ? item.quality.amount.ToString(CultureInfo.InvariantCulture)
                    : string.Empty);
            }

            return builder.ToString();
        }

        // MP Sync for recipes
        internal static JObject SerializeRecipe(Recipe recipe)
        {
            if (recipe?.result == null || string.IsNullOrWhiteSpace(recipe.result.id)) return null;

            var items = new JArray();
            if (recipe.items != null)
                foreach (var item in recipe.items)
                {
                    if (item == null) continue;
                    items.Add(new JObject
                    {
                        ["specificId"] = item.specificId ?? string.Empty,
                        ["isLiquid"] = item.isLiquid,
                        ["minimumCondition"] = item.minimumCondition,
                        ["destroyItem"] = item.destroyItem,
                        ["quality"] = NetworkSnapshotSerialization.WriteCraftingQualities(
                            item.quality != null ? new[] { item.quality } : null)
                    });
                }

            return new JObject
            {
                ["INT"] = recipe.INT,
                ["specialKnown"] = recipe.specialKnown,
                ["category"] = (int)recipe.category,
                ["isRepair"] = recipe.isRepair,
                ["result"] = new JObject
                {
                    ["id"] = recipe.result.id,
                    ["isLiquid"] = recipe.result.isLiquid,
                    ["amount"] = recipe.result.amount,
                    ["resultCondition"] = recipe.result.resultCondition,
                    ["dontDrainResultLiquid"] = recipe.result.dontDrainResultLiquid
                },
                ["items"] = items
            };
        }

        internal static JObject CaptureNetworkSnapshot()
        {
            var recipes = new JArray();
            foreach (var recipe in RegisteredRecipes.ToArray())
            {
                try
                {
                    var serialized = SerializeRecipe(recipe);
                    if (serialized != null) recipes.Add(serialized);
                }
                catch
                {
                }
            }

            // Together sends recipe indices when crafting, so clients need the host's full order to translate theirs

            // TODO:
            // Clients with additional mods (adding recipes) may have more recipes than the host, which should be okay for everything but the random() seeding for blueprints
            // Probably worth fixing on krokmp's side instead
            var order = new JArray();
            if (Recipes.recipes != null)
                foreach (var recipe in Recipes.recipes)
                    order.Add(BuildRecipeKey(recipe));

            return new JObject { ["recipes"] = recipes, ["order"] = order };
        }

        internal static void ClearHostRecipeOrder()
        {
            HostRecipeIndices = null;
        }

        internal static bool TryGetHostRecipeIndex(int localIndex, out ushort hostIndex)
        {
            hostIndex = 0;
            var hostIndices = HostRecipeIndices;
            if (hostIndices == null || Recipes.recipes == null || localIndex < 0 ||
                localIndex >= Recipes.recipes.Count) return false;

            hostIndex = hostIndices.TryGetValue(BuildRecipeKey(Recipes.recipes[localIndex]), out var index)
                ? (ushort)index
                : ushort.MaxValue;
            return true;
        }

        internal static void ApplyNetworkSnapshot(JObject snapshot)
        {
            if (snapshot?["order"] is JArray order)
            {
                var hostIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < order.Count && i <= ushort.MaxValue; i++)
                {
                    var key = order[i]?.ToString();
                    if (!string.IsNullOrEmpty(key) && !hostIndices.ContainsKey(key)) hostIndices[key] = i;
                }

                HostRecipeIndices = hostIndices;
            }

            if (!(snapshot?["recipes"] is JArray recipes)) return;

            foreach (var token in recipes)
            {
                try
                {
                    if (!(token is JObject obj) || !(obj["result"] is JObject res)) continue;

                    var result = new RecipeResult
                    {
                        id = res.Value<string>("id"),
                        isLiquid = res.Value<bool?>("isLiquid") ?? false,
                        amount = res.Value<int?>("amount") ?? 1,
                        resultCondition = res.Value<float?>("resultCondition") ?? 1f,
                        dontDrainResultLiquid = res.Value<bool?>("dontDrainResultLiquid") ?? false
                    };
                    if (string.IsNullOrWhiteSpace(result.id)) continue;

                    var items = new List<RecipeItem>();
                    if (obj["items"] is JArray itemArray)
                        foreach (var it in itemArray.OfType<JObject>())
                        {
                            var qualities = NetworkSnapshotSerialization.ReadCraftingQualities(it["quality"]);
                            items.Add(new RecipeItem(it.Value<float?>("minimumCondition") ?? 0.9f)
                            {
                                specificId = it.Value<string>("specificId"),
                                isLiquid = it.Value<bool?>("isLiquid") ?? false,
                                destroyItem = it.Value<bool?>("destroyItem") ?? true,
                                quality = qualities.Count > 0 ? qualities[0] : null
                            });
                        }

                    var recipe = new Recipe
                    {
                        INT = obj.Value<int?>("INT") ?? 0,
                        specialKnown = obj.Value<bool?>("specialKnown") ?? false,
                        category = (Recipes.RecipeCategory)(obj.Value<int?>("category") ?? 0),
                        isRepair = obj.Value<bool?>("isRepair") ?? false,
                        result = result,
                        items = items
                    };

                    // Gotta normalize the recipe ingredients before checking for duplicates, since the network snapshot may have been serialized differently
                    NormalizeRecipeIngredients(recipe);
                    if (RegisteredRecipeKeys.Contains(BuildRecipeKey(recipe))) continue;

                    Register(recipe);
                }
                catch
                {
                }
            }
        }

    }
}
