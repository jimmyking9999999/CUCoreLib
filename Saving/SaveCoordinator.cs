using System;
using System.Collections.Generic;
using System.IO;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CUCoreLib.Saving
{
    internal sealed class SaveItemEntry
    {
        public Item Item;
        public string Key;
    }

    internal static class SaveCoordinator
    {
        // Seralization my beloathed
        private const string RootKey = "CUCoreLib";
        private const string VersionKey = "version";
        private const string PayloadKey = "payload";
        private const int SchemaVersion = 1;

        private static bool _warnedUnsupportedKrokMpScope;
        private static bool _inOuterMpLoad;
        private static bool _sharedRestoredThisLoad;

        internal sealed class LoadState
        {
            internal readonly KrokMpSaveScope Scope;
            internal readonly JObject Payload;
            internal readonly JObject SharedPayload;
            internal readonly Body Body;
            internal readonly PlayerCamera PlayerCamera;
            internal readonly WorldGeneration World;

            internal LoadState(KrokMpSaveScope scope, JObject payload, JObject sharedPayload, Body body,
                PlayerCamera playerCamera, WorldGeneration world)
            {
                Scope = scope;
                Payload = payload;
                SharedPayload = sharedPayload;
                Body = body;
                PlayerCamera = playerCamera;
                World = world;
            }
        }

        internal static void EmbedIntoSaveFile()
        {
            try
            {
                if (!TryGetSavePath(true, out var scope, out var path, out var sharedPath)) return;
                if (!File.Exists(path)) return;

                var playerCamera = PlayerCamera.main;
                var body = playerCamera != null ? playerCamera.body : null;
                var world = WorldGeneration.world;
                var cuRoot = CapturePayload(scope, body, playerCamera, world);

                var json = SaveSystem.Unzip(File.ReadAllBytes(path));
                var saveRoot = JObject.Parse(json);
                // Built savedRecipeData
                saveRoot[Patches.SaveSystemPatches.RecipeKeysSaveKey] = Patches.SaveSystemPatches.CaptureRecipeKeys();
                if (cuRoot != null && !IsEmptyPayload(cuRoot)) saveRoot[RootKey] = cuRoot;
                var updatedJson = JsonConvert.SerializeObject(saveRoot, Formatting.None);
                File.WriteAllBytes(path, SaveSystem.Zip(updatedJson));

                if (!string.IsNullOrEmpty(sharedPath))
                    WriteSharedSidecar(sharedPath, body, playerCamera, world);
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Failed to append CUCoreLib payload to save file.", ex);
            }
        }

        private static bool IsEmptyPayload(JObject root)
        {
            foreach (var property in root.Properties())
            {
                if (property.Value is JArray array)
                {
                    foreach (var token in array)
                        if (token.HasValues) return false;
                }
                else if (property.Value.HasValues)
                {
                    return false;
                }
            }

            return true;
        }

        internal static LoadState PrepareRestoreFromSaveFile()
        {
            try
            {
                if (!TryGetSavePath(false, out var scope, out var path, out var sharedPath))
                {
                    if (scope == KrokMpSaveScope.Skip)
                    {
                        _inOuterMpLoad = true;
                        _sharedRestoredThisLoad = false;
                    }

                    return null;
                }

                if (scope == KrokMpSaveScope.NotActive && (!SaveSystem.loadedRun || !SaveSystem.HasSave())) return null;
                if (!File.Exists(path)) return null;

                var json = SaveSystem.Unzip(File.ReadAllBytes(path));
                var saveRoot = JObject.Parse(json);
                var payload = saveRoot[RootKey] as JObject;
                JObject sharedPayload = null;

                if (scope != KrokMpSaveScope.Player)
                {
                    WorldSettingsRegistry.ReadValues(payload?["worldSettings"] as JObject);
                }
                else if (!string.IsNullOrEmpty(sharedPath) && ShouldRestoreSharedNow())
                {
                    _sharedRestoredThisLoad = true;
                    sharedPayload = ReadSharedPayload(sharedPath);
                    WorldSettingsRegistry.ReadValues(sharedPayload?["worldSettings"] as JObject);
                }

                if (payload == null && sharedPayload == null) return null;

                var playerCamera = PlayerCamera.main;
                return new LoadState(scope, payload, sharedPayload, playerCamera != null ? playerCamera.body : null,
                    playerCamera, WorldGeneration.world);
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Failed to read CUCoreLib payload from save file.", ex);
                return null;
            }
        }

        internal static void ApplyRestore(LoadState state)
        {
            if (state == null)
            {
                // Resets once (outer TryLoadGame return)
                if (!MultiplayerBridge.IsKrokMpInFileContext(false))
                    EndOuterMpLoad();
                return;
            }

            if ((state.Payload == null && state.SharedPayload == null) || !SaveSystem.loadedRun) return;

            try
            {
                var restoreContext = new SaveRestoreContext(state.Body, state.PlayerCamera, state.World);
                var sharedPayload = state.SharedPayload ?? (state.Scope != KrokMpSaveScope.Player ? state.Payload : null);

                if (sharedPayload != null)
                {
                    WarnUnknownProviders(sharedPayload["global"] as JObject, SaveRegistry.GlobalProviderKeys, "global");
                    WarnUnknownProviders(sharedPayload["world"] as JObject, SaveRegistry.WorldProviderKeys, "world");
                    ApplyGlobalProviders(sharedPayload["global"] as JObject, restoreContext);
                    ApplyWorldProviders(sharedPayload["world"] as JObject, restoreContext, state.Body, state.PlayerCamera,
                        state.World);
                }

                if (state.Scope != KrokMpSaveScope.Shared && state.Payload != null && state.Body != null)
                {
                    ApplyBodyState(state.Body, state.Payload, restoreContext);
                    ApplyItemProviders(state.Body, state.Payload["items"] as JObject, restoreContext);
                }

                restoreContext.ExecuteDeferred();
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Unexpected failure while restoring CUCoreLib save payload D:", ex);
            }
        }

        private static bool ShouldRestoreSharedNow()
        {
            return !_sharedRestoredThisLoad && (_inOuterMpLoad || MultiplayerBridge.IsKrokMpLoadPending());
        }

        private static void EndOuterMpLoad()
        {
            _inOuterMpLoad = false;
            _sharedRestoredThisLoad = false;
        }

        private static void WriteSharedSidecar(string sharedPath, Body body, PlayerCamera playerCamera,
            WorldGeneration world)
        {
            var root = new JObject
            {
                ["version"] = SchemaVersion
            };
            PopulateSharedPayload(root, body, playerCamera, world);

            if (IsEmptyPayload(root))
            {
                if (File.Exists(sharedPath)) File.Delete(sharedPath);
                return;
            }

            var directory = Path.GetDirectoryName(sharedPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(sharedPath, JsonConvert.SerializeObject(root, Formatting.None));
        }

        private static JObject ReadSharedPayload(string sharedPath)
        {
            if (string.IsNullOrEmpty(sharedPath) || !File.Exists(sharedPath)) return null;

            try
            {
                if (sharedPath.EndsWith(".sv", StringComparison.OrdinalIgnoreCase))
                {
                    var json = SaveSystem.Unzip(File.ReadAllBytes(sharedPath));
                    var root = JObject.Parse(json);
                    return root[RootKey] as JObject;
                }

                return JObject.Parse(File.ReadAllText(sharedPath));
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Failed to read CUCoreLib save from '" + sharedPath + "...", ex);
                return null;
            }
        }

        internal static JObject CaptureBodyState(Body body)
        {
            if (body == null) return null;

            return new JObject
            {
                ["version"] = SchemaVersion,
                ["body"] = CaptureBodyProviders(body),
                ["limbs"] = CaptureLimbProviders(body)
            };
        }

        internal static void RestoreBodyState(Body body, JObject payload)
        {
            if (body == null || payload == null) return;

            var context = new SaveRestoreContext(body, PlayerCamera.main, WorldGeneration.world);
            ApplyBodyState(body, payload, context);
            context.ExecuteDeferred();
        }

        private static void ApplyBodyState(Body body, JObject payload, SaveRestoreContext context)
        {
            WarnUnknownProviders(payload["body"] as JObject, SaveRegistry.BodyProviderKeys, "body");
            ApplyBodyProviders(body, payload["body"] as JObject, context);
            ApplyLimbProviders(body, payload["limbs"] as JArray, context);
        }

        private static JObject CapturePayload(KrokMpSaveScope scope, Body body, PlayerCamera playerCamera,
            WorldGeneration world)
        {
            if (scope != KrokMpSaveScope.Shared && body == null)
            {
                SaveLogger.Warn("Skipping custom save capture because the player body is not ready.");
                return null;
            }

            var root = new JObject
            {
                ["version"] = SchemaVersion
            };

            if (scope != KrokMpSaveScope.Player)
                PopulateSharedPayload(root, body, playerCamera, world);

            if (scope != KrokMpSaveScope.Shared)
            {
                root["body"] = CaptureBodyProviders(body) ?? new JObject();
                root["limbs"] = CaptureLimbProviders(body) ?? new JArray();
                root["items"] = CaptureItemProviders(body) ?? new JObject();
            }

            return root;
        }

        private static void PopulateSharedPayload(JObject root, Body body, PlayerCamera playerCamera,
            WorldGeneration world)
        {
            root["global"] = CaptureGlobalProviders() ?? new JObject();
            root["world"] = CaptureWorldProviders(body, playerCamera, world) ?? new JObject();
            var worldSettings = WorldSettingsRegistry.WriteValues();
            if (worldSettings.Count > 0) root["worldSettings"] = worldSettings;
        }

        private static JObject CaptureGlobalProviders()
        {
            var result = new JObject();

            foreach (var entry in SaveRegistry.GlobalProviders)
                CaptureProvider(entry.Key, entry.Value, result, () => entry.Value.Capture());

            return result;
        }

        private static JObject CaptureBodyProviders(Body body)
        {
            var result = new JObject();

            foreach (var entry in SaveRegistry.BodyProviders)
                CaptureProvider(entry.Key, entry.Value, result, () => entry.Value.Capture(body));

            return result;
        }

        private static JArray CaptureLimbProviders(Body body)
        {
            var result = new JArray();
            var limbs = body.limbs ?? Array.Empty<Limb>();
            for (var i = 0; i < limbs.Length; i++)
            {
                var limbObject = new JObject();
                var limb = limbs[i];

                foreach (var entry in SaveRegistry.LimbProviders)
                {
                    var limbIndex = i;
                    CaptureProvider(entry.Key, entry.Value, limbObject,
                        () => entry.Value.Capture(limb, limbIndex));
                }

                result.Add(limbObject);
            }

            return result;
        }

        private static JObject CaptureItemProviders(Body body)
        {
            var result = new JObject();
            foreach (var entry in BuildItemEntries(body))
            {
                var itemObject = new JObject();

                foreach (var providerEntry in SaveRegistry.ItemProviders)
                {
                    var itemKey = entry.Key;
                    var item = entry.Item;
                    CaptureProvider(providerEntry.Key, providerEntry.Value, itemObject,
                        () => providerEntry.Value.Capture(item, itemKey));
                }

                if (itemObject.HasValues) result[entry.Key] = itemObject;
            }

            return result;
        }

        private static JObject CaptureWorldProviders(Body body, PlayerCamera playerCamera, WorldGeneration world)
        {
            var result = new JObject();
            var context = new WorldSaveContext(body, playerCamera, world);

            foreach (var entry in SaveRegistry.WorldProviders)
                CaptureProvider(entry.Key, entry.Value, result, () => entry.Value.Capture(context));

            return result;
        }

        private static void CaptureProvider(string key, object provider, JObject destination, Func<JToken> capture)
        {
            try
            {
                var payload = capture();
                if (payload == null || payload.Type == JTokenType.Null) return;

                var version = GetProviderVersion(provider);
                destination[key] = WrapPayload(payload, version);
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Provider '" + key + "' failed during save capture.", ex);
            }
        }

        private static void ApplyGlobalProviders(JObject payloadRoot, SaveRestoreContext context)
        {
            if (payloadRoot == null) return;

            foreach (var property in payloadRoot.Properties())
            {
                if (!SaveRegistry.GlobalProviders.TryGetValue(property.Name, out var provider))
                {
                    SaveLogger.Warn("Skipping missing global save provider '" + property.Name + "'.");
                    continue;
                }

                RestoreProvider(property.Name, property.Value as JObject,
                    delegate(JToken payload, int version) { provider.Restore(payload, version, context); });
            }
        }

        private static void ApplyBodyProviders(Body body, JObject payloadRoot, SaveRestoreContext context)
        {
            if (payloadRoot == null) return;

            foreach (var property in payloadRoot.Properties())
            {
                if (!SaveRegistry.BodyProviders.TryGetValue(property.Name, out var provider))
                {
                    SaveLogger.Warn("Skipping missing body save provider '" + property.Name + "'.");
                    continue;
                }

                RestoreProvider(property.Name, property.Value as JObject,
                    delegate(JToken payload, int version) { provider.Restore(body, payload, version, context); });
            }
        }

        private static void ApplyLimbProviders(Body body, JArray payloadRoot, SaveRestoreContext context)
        {
            if (payloadRoot == null || body.limbs == null) return;

            for (var i = 0; i < payloadRoot.Count; i++)
            {
                if (i >= body.limbs.Length)
                {
                    SaveLogger.Warn(
                        "Skipping saved limb payload at index " + i + " because that limb no longer exists.");
                    continue;
                }

                var limbObject = payloadRoot[i] as JObject;
                if (limbObject == null) continue;

                WarnUnknownProviders(limbObject, SaveRegistry.LimbProviderKeys, "limb[" + i + "]");

                foreach (var property in limbObject.Properties())
                {
                    if (!SaveRegistry.LimbProviders.TryGetValue(property.Name, out var provider))
                    {
                        SaveLogger.Warn("Skipping missing limb save provider '" + property.Name + "' for limb index " +
                                        i + ".");
                        continue;
                    }

                    var limbIndex = i;
                    var limb = body.limbs[i];
                    RestoreProvider(property.Name, property.Value as JObject,
                        delegate(JToken payload, int version)
                        {
                            provider.Restore(limb, limbIndex, payload, version, context);
                        });
                }
            }
        }

        private static void ApplyItemProviders(Body body, JObject payloadRoot, SaveRestoreContext context)
        {
            if (payloadRoot == null) return;

            var itemLookup = new Dictionary<string, Item>(StringComparer.Ordinal);
            foreach (var entry in BuildItemEntries(body)) itemLookup[entry.Key] = entry.Item;

            foreach (var itemProperty in payloadRoot.Properties())
            {
                if (!itemLookup.TryGetValue(itemProperty.Name, out var item) || item == null)
                {
                    SaveLogger.Warn("Skipping saved item payload for missing item key '" + itemProperty.Name + "'.");
                    continue;
                }

                var itemObject = itemProperty.Value as JObject;
                if (itemObject == null) continue;

                WarnUnknownProviders(itemObject, SaveRegistry.ItemProviderKeys, "item[" + itemProperty.Name + "]");

                foreach (var providerProperty in itemObject.Properties())
                {
                    if (!SaveRegistry.ItemProviders.TryGetValue(providerProperty.Name, out var provider))
                    {
                        SaveLogger.Warn("Skipping missing item save provider '" + providerProperty.Name +
                                        "' for item key '" + itemProperty.Name + "'.");
                        continue;
                    }

                    var itemKey = itemProperty.Name;
                    RestoreProvider(providerProperty.Name, providerProperty.Value as JObject,
                        delegate(JToken payload, int version)
                        {
                            provider.Restore(item, itemKey, payload, version, context);
                        });
                }
            }
        }

        private static void ApplyWorldProviders(JObject payloadRoot, SaveRestoreContext context, Body body,
            PlayerCamera playerCamera, WorldGeneration world)
        {
            if (payloadRoot == null) return;

            var worldContext = new WorldSaveContext(body, playerCamera, world);

            foreach (var property in payloadRoot.Properties())
            {
                if (!SaveRegistry.WorldProviders.TryGetValue(property.Name, out var provider))
                {
                    SaveLogger.Warn("Skipping missing world save provider '" + property.Name + "'.");
                    continue;
                }

                RestoreProvider(property.Name, property.Value as JObject,
                    delegate(JToken payload, int version)
                    {
                        provider.Restore(worldContext, payload, version, context);
                    });
            }
        }

        private static void RestoreProvider(string key, JObject wrappedPayload, Action<JToken, int> restore)
        {
            if (wrappedPayload == null)
            {
                SaveLogger.Warn("Skipping malformed save payload for provider '" + key + "'.");
                return;
            }

            try
            {
                var version = wrappedPayload.Value<int?>(VersionKey) ?? 0;
                var payload = wrappedPayload[PayloadKey];
                restore(payload, version);
            }
            catch (Exception ex)
            {
                SaveLogger.Warn("Provider '" + key + "' failed during restore.", ex);
            }
        }

        private static JObject WrapPayload(JToken payload, int version)
        {
            return new JObject
            {
                [VersionKey] = version,
                [PayloadKey] = payload.DeepClone()
            };
        }

        private static int GetProviderVersion(object provider)
        {
            switch (provider)
            {
                case ICustomSaveProvider custom:
                    return Math.Max(0, custom.GetVersion());
                case IItemSaveProvider item:
                    return Math.Max(0, item.GetVersion());
                case IBodySaveProvider body:
                    return Math.Max(0, body.GetVersion());
                case ILimbSaveProvider limb:
                    return Math.Max(0, limb.GetVersion());
                case IWorldSaveProvider world:
                    return Math.Max(0, world.GetVersion());
                default:
                    return 0;
            }
        }

        private static List<SaveItemEntry> BuildItemEntries(Body body)
        {
            var entries = new List<SaveItemEntry>();
            if (body == null) return entries;

            // Item keys -> IDs for slot/wearables/containers/content.
            if (body.slots != null)
                for (var i = 0; i < body.slots.Length; i++)
                {
                    if (!body.HoldingItem(i)) continue;

                    var heldItem = body.GetItem(i);
                    if (heldItem == null) continue;

                    var key = "slot:" + i;
                    entries.Add(new SaveItemEntry { Key = key, Item = heldItem });
                    AppendContainerEntries(entries, heldItem, key);
                }

            foreach (var wearable in body.GetAllWearables())
            {
                if (wearable == null || wearable.Stats == null) continue;

                var wearSlot = string.IsNullOrWhiteSpace(wearable.Stats.wearSlotId)
                    ? "unknown"
                    : wearable.Stats.wearSlotId;
                var key = "wear:" + wearSlot;
                entries.Add(new SaveItemEntry { Key = key, Item = wearable });
                AppendContainerEntries(entries, wearable, key);
            }

            return entries;
        }

        private static void AppendContainerEntries(List<SaveItemEntry> entries, Item parentItem, string parentKey)
        {
            if (entries == null || parentItem == null || !parentItem.GetComponent<Container>()) return;

            // Nested container items must inherit the parent key
            var nestedIndex = 0;
            foreach (Transform child in parentItem.transform)
            {
                if (child == null || !child.TryGetComponent(out Item nestedItem)) continue;

                var key = parentKey + "/container:" + nestedIndex;
                entries.Add(new SaveItemEntry { Key = key, Item = nestedItem });
                nestedIndex++;
            }
        }

        private static void WarnUnknownProviders(JObject payloadRoot, IEnumerable<string> knownKeys, string scope)
        {
            if (payloadRoot == null) return;

            var known = new HashSet<string>(knownKeys, StringComparer.Ordinal);
            foreach (var property in payloadRoot.Properties())
                if (!known.Contains(property.Name))
                    SaveLogger.Warn("Skipping unknown " + scope + " save provider '" + property.Name + "'.");
        }

        private static string FindNewestSaveFile()
        {
            string newest = null;
            var newestTime = DateTime.MinValue;
            foreach (var file in Directory.GetFiles(Application.persistentDataPath, "*.sv"))
            {
                var time = File.GetLastWriteTimeUtc(file);
                if (newest != null && time <= newestTime) continue;

                newest = file;
                newestTime = time;
            }

            return newestTime >= DateTime.UtcNow.AddSeconds(-30) ? newest : null;
        }

        private static bool TryGetSavePath(bool afterSave, out KrokMpSaveScope scope, out string path, out string sharedPath)
        {
            scope = MultiplayerBridge.GetKrokMpSaveScope(afterSave, out var resolvedPath, out sharedPath);
            switch (scope)
            {
                case KrokMpSaveScope.NotActive:
                    path = afterSave ? FindNewestSaveFile() : SaveSystem.runToLoad;
                    return !string.IsNullOrEmpty(path);
                case KrokMpSaveScope.Shared:
                case KrokMpSaveScope.Player:
                case KrokMpSaveScope.SharedAndPlayer:
                    path = resolvedPath;
                    return !string.IsNullOrEmpty(path);
                case KrokMpSaveScope.Client:
                case KrokMpSaveScope.Skip:
                    path = null;
                    return false;
                default:
                    if (!_warnedUnsupportedKrokMpScope)
                    {
                        _warnedUnsupportedKrokMpScope = true;
                        SaveLogger.Warn("Skipping CUCoreLib save-provider persistence because KrokMP's active save " +
                                        "directory could not be resolved safely.");
                    }

                    path = null;
                    return false;
            }
        }
    }

    internal static class SaveLogger
    {
        internal static void Warn(string message)
        {
            CUCoreLibPlugin.Log?.LogWarning("" + message);
        }

        internal static void Warn(string message, Exception ex)
        {
            CUCoreLibPlugin.Log?.LogWarning("" + message + "\n" + ex);
        }
    }
}
