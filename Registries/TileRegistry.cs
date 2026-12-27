using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CUCoreLib.ContentReload;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries.Infrastructure;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Tilemaps;
using Random = UnityEngine.Random;

namespace CUCoreLib.Registries
{
    public static class TileRegistry
    {
        private const string HitSoundTokenPrefix = "CUCoreLib.TileHitSound.";
        private const int CustomTileIndexCount = byte.MaxValue - FirstCustomTileIndex + 1;

        public const ushort FirstCustomTileIndex = 36;
        internal static ushort FirstRuntimeTileIndex => GameBuildInfo.IsFullGame ? (ushort)43 : FirstCustomTileIndex;

        private static readonly Dictionary<ushort, string> LegacyTileIds = new Dictionary<ushort, string>();

        private static readonly Dictionary<ushort, CustomTileDefinition> RegisteredDefinitions =
            new Dictionary<ushort, CustomTileDefinition>();

        private static readonly Dictionary<string, ushort> RegisteredDefinitionIds =
            new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);

        private static readonly RegistrationOwnershipIndex<ushort> DefinitionOwners =
            new RegistrationOwnershipIndex<ushort>();

        private static readonly Dictionary<ushort, AudioClip> ResolvedHitSounds =
            new Dictionary<ushort, AudioClip>();

        private static readonly HashSet<ushort> ResolvingHitSounds =
            new HashSet<ushort>();

        private static readonly Dictionary<ushort, TileBase> RegisteredTiles =
            new Dictionary<ushort, TileBase>();

        private static readonly Dictionary<ushort, TileBase> ReservedTiles =
            new Dictionary<ushort, TileBase>();

        private static readonly Dictionary<ushort, BlockInfo> CachedBlockInfos =
            new Dictionary<ushort, BlockInfo>();

        private static readonly FieldInfo WorldBlocksField =
            AccessTools.Field(typeof(WorldGeneration), "worldBlocks");

        private static readonly TileGenerationStyle[] AllGenerationStyles =
        {
            TileGenerationStyle.Vein,
            TileGenerationStyle.HeavyVeins,
            TileGenerationStyle.Singular,
            TileGenerationStyle.Stripe,
            TileGenerationStyle.Inner,
            TileGenerationStyle.Outskirt
            // Potentially add flags for location/specific. Eg. bottom/left side of the world, near buildingEntites, etc..
            // Custom Structures layer update when? ;)
        };

        public static int AllSpawnLayersMask => SpawnLayerMask.All;

        public static bool Register(ushort tileIndex, CustomTileDefinition definition)
        {
            ContentReloadSession.AssertNotActive("TileRegistry.Register()",
                "Tile registration is excluded from strict content reload.");

            if (tileIndex >= FirstCustomTileIndex && tileIndex < FirstRuntimeTileIndex)
            {
                if (LegacyTileIds.ContainsKey(tileIndex)) return false;
                var id = string.IsNullOrWhiteSpace(definition?.ID) ? "customtile" + tileIndex : definition.ID.Trim();
                if (!TryAllocateIndex(GetAvailableId(id), out var runtimeIndex)) return false;
                if (!RegisterAt(runtimeIndex, definition, id, false)) return false;

                LegacyTileIds[tileIndex] = definition.ID;
                MultiplayerSyncRegistry.QueueHostSnapshotBroadcast();
                return true;
            }

            return RegisterAt(tileIndex, definition, definition?.ID, true, true);
        }

        /// <summary>
        /// Registers a custom terrain tile under a stable ID and returns its effective ID.
        /// </summary>
        /// <remarks>
        /// CUCoreLib allocates the runtime block index. If another tile already uses <paramref name="id"/>,
        /// the returned value and <see cref="CustomTileDefinition.ID"/> become <c>id~1</c>, <c>id~2</c>, and so on.
        /// </remarks>
        public static string Register(string id, CustomTileDefinition definition)
        {
            ContentReloadSession.AssertNotActive("TileRegistry.Register()",
                "Tile registration is excluded from strict content reload.");

            if (string.IsNullOrWhiteSpace(id))
            {
                CUCoreLibPlugin.Log?.LogWarning("Tile registration ignored with no stable ID.");
                return null;
            }

            id = id.Trim();
            if (!id.All(char.IsLetterOrDigit))
            {
                CUCoreLibPlugin.Log?.LogWarning($"Tile registration ignored for invalid stable ID '{id}'. Stable IDs must be alphanumeric.");
                return null;
            }

            var effectiveId = GetAvailableId(id);
            if (!TryAllocateIndex(effectiveId, out var tileIndex))
            {
                CUCoreLibPlugin.Log?.LogWarning($"Tile registration '{id}' ignored: all {CustomTileIndexCount} custom tile slots are occupied :(");
                CUCoreLibPlugin.Log?.LogWarning($"If you get this warning, try to remove excess tiles or repurpose tile IDs");
                return null;
            }

            return RegisterAt(tileIndex, definition, id, true) ? definition.ID : null;
        }

        private static bool RegisterAt(ushort tileIndex, CustomTileDefinition definition, string requestedId,
            bool queueNetworkSnapshot, bool allowLegacyRelocation = false)
        {

            if (!IsSupportedCustomIndex(tileIndex)) return false;

            if (definition == null)
            {
                CUCoreLibPlugin.Log?.LogWarning($"Tile registration ignored for index {tileIndex} with no definition.");
                return false;
            }

            if (definition.Sprite == null)
            {
                CUCoreLibPlugin.Log?.LogWarning($"Tile registration ignored for index {tileIndex} with no sprite.");
                return false;
            }

            if (allowLegacyRelocation && RegisteredDefinitions.TryGetValue(tileIndex, out var existing) &&
                LegacyTileIds.Values.Contains(existing.ID, StringComparer.OrdinalIgnoreCase) &&
                !TryRelocateLegacyTile(tileIndex, existing)) return false;

            if (RegisteredDefinitions.ContainsKey(tileIndex))
            {
                CUCoreLibPlugin.Log?.LogWarning(
                    $"Tile index {tileIndex} is already registered, potentially from another mod.");
                return false;
            }

            definition.ID = string.IsNullOrWhiteSpace(requestedId)
                ? "customtile" + tileIndex
                : requestedId.Trim();
            definition.ID = GetAvailableId(definition.ID);

            RegisteredDefinitions.Add(tileIndex, definition);
            RegisteredDefinitionIds[definition.ID] = tileIndex;
            CachedBlockInfos.Remove(tileIndex);
            DefinitionOwners.Assign(tileIndex, ContentReloadSession.ResolveAmbientOwnerId());
            RegisteredTiles.Add(tileIndex, CreateTile(definition));

            if (!string.IsNullOrEmpty(definition.Name))
                LocaleRegistry.Register("title", definition.ID, definition.Name);

            if (!string.IsNullOrEmpty(definition.Description))
                LocaleRegistry.Register("title", definition.ID + "dsc", definition.Description);

            InjectRegisteredTiles(WorldGeneration.world);
            if (queueNetworkSnapshot) MultiplayerSyncRegistry.QueueHostSnapshotBroadcast();
            return true;
        }

        private static bool TryRelocateLegacyTile(ushort oldIndex, CustomTileDefinition definition)
        {
            // Allocation, can't be overriding stuff
            if (!TryAllocateIndex(definition.ID, out var newIndex))
            {
                CUCoreLibPlugin.Log?.LogWarning(
                    $"Tile index {oldIndex} cannot be claimed: no free slot to relocate legacy tile '{definition.ID}'.");
                return false;
            }

            var tile = RegisteredTiles[oldIndex];
            DefinitionOwners.TryGetOwner(oldIndex, out var owner);
            var hasHitSound = ResolvedHitSounds.TryGetValue(oldIndex, out var hitSound);
            RemoveRegistration(oldIndex);

            RegisteredDefinitions.Add(newIndex, definition);
            RegisteredDefinitionIds[definition.ID] = newIndex;
            RegisteredTiles.Add(newIndex, tile);
            using (DefinitionOwners.BeginScope(owner))
            {
                DefinitionOwners.Assign(newIndex, null);
            }
            if (hasHitSound) ResolvedHitSounds[newIndex] = hitSound;

            RemapRuntimeIndices(new Dictionary<ushort, ushort> { [oldIndex] = newIndex });
            return true;
        }

        private static void RemapRuntimeIndices(IReadOnlyDictionary<ushort, ushort> mapping)
        {
            if (mapping.Count == 0) return;
            StructureRegistry.RemapTileIndices(mapping);

            var world = WorldGeneration.world;
            if (world == null) return;

            InjectRegisteredTiles(world);
            var worldBlocks = WorldBlocksField?.GetValue(world) as ushort[,];
            if (worldBlocks == null) return;

            
            for (var x = 0; x < worldBlocks.GetLength(0); x++)
            for (var y = 0; y < worldBlocks.GetLength(1); y++)
                if (mapping.TryGetValue(worldBlocks[x, y], out var newIndex)) worldBlocks[x, y] = newIndex;
        }

        private static bool IsSupportedCustomIndex(ushort tileIndex)
        {
            if (tileIndex >= FirstRuntimeTileIndex && tileIndex <= byte.MaxValue) return true;
            CUCoreLibPlugin.Log?.LogWarning($"Tile index {tileIndex} ignored, runtime custom tile indices must be between {FirstRuntimeTileIndex}-255");
            return false;
        }

        private static bool TryAllocateIndex(string id, out ushort tileIndex)
        {
            var index = (int)(GetStableHash(id) % CustomTileIndexCount);
            for (var offset = 0; offset < CustomTileIndexCount; offset++)
            {
                var candidate = (ushort)(FirstCustomTileIndex + (index + offset) % CustomTileIndexCount);
                if (candidate >= FirstRuntimeTileIndex && !RegisteredDefinitions.ContainsKey(candidate))
                {
                    tileIndex = candidate;
                    return true;
                }
            }

            tileIndex = 0;
            return false;
        }

        private static uint GetStableHash(string id)
        {
            var hash = 2166136261u;
            foreach (var character in id)
            {
                hash ^= char.ToUpperInvariant(character);
                hash *= 16777619u;
            }

            return hash;
        }

        private static string GetAvailableId(string requestedId)
        {
            if (!RegisteredDefinitionIds.ContainsKey(requestedId)) return requestedId;

            for (var suffix = 1;; suffix++)
            {
                var candidate = requestedId + "~" + suffix;
                if (!RegisteredDefinitionIds.ContainsKey(candidate)) return candidate;
            }
        }

        private static ushort ResolveLegacyIndex(ushort tileIndex)
        {
            return LegacyTileIds.TryGetValue(tileIndex, out var id) && TryGetIndex(id, out var runtimeIndex)
                ? runtimeIndex : tileIndex;
        }

        public static bool TryGetDefinition(ushort tileIndex, out CustomTileDefinition definition)
        {
            return RegisteredDefinitions.TryGetValue(tileIndex, out definition);
        }

        public static bool TryGetOwnerModGuid(ushort tileIndex, out string modGuid)
        {
            modGuid = null;
            return DefinitionOwners.TryGetOwner(tileIndex, out modGuid) && !string.IsNullOrWhiteSpace(modGuid);
        }

        public static bool TryGetOwnerModGuid(string id, out string modGuid)
        {
            modGuid = null;
            return TryGetIndex(id, out var tileIndex) && TryGetOwnerModGuid(tileIndex, out modGuid);
        }

        public static bool TryGetDefinition(string id, out CustomTileDefinition definition)
        {
            definition = null;
            return TryGetIndex(id, out var tileIndex) && TryGetDefinition(tileIndex, out definition);
        }

        public static bool TryGetTile(ushort tileIndex, out TileBase tile)
        {
            return RegisteredTiles.TryGetValue(tileIndex, out tile);
        }

        public static bool TryGetTile(string id, out TileBase tile)
        {
            tile = null;
            return TryGetIndex(id, out var tileIndex) && TryGetTile(tileIndex, out tile);
        }

        public static bool TryGetIndex(string id, out ushort tileIndex)
        {
            tileIndex = 0;
            return !string.IsNullOrWhiteSpace(id) && RegisteredDefinitionIds.TryGetValue(id.Trim(), out tileIndex);
        }

        public static IEnumerable<ushort> GetRegisteredIndices()
        {
            return RegisteredDefinitions.Keys.OrderBy(index => index).ToArray();
        }

        public static IEnumerable<string> GetRegisteredIds()
        {
            return RegisteredDefinitionIds.Keys.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static int LayerToMask(int layerNumber)
        {
            return SpawnLayerMask.FromLayerNumber(layerNumber);
        }

        public static int LayersToMask(int layerNumber)
        {
            return SpawnLayerMask.FromLayerNumber(layerNumber);
        }

        public static int LayersToMask(params int[] layerNumbers)
        {
            return SpawnLayerMask.Combine(layerNumbers);
        }

        public static int AllLayersExcept(int excludedLayerNumber)
        {
            return SpawnLayerMask.Excluding(new[] { excludedLayerNumber });
        }

        public static int AllLayersExcept(params int[] excludedLayerNumbers)
        {
            return SpawnLayerMask.Excluding(excludedLayerNumbers);
        }

        internal static JObject CaptureNetworkSnapshot()
        {
            var root = new JObject();
            foreach (var entry in RegisteredDefinitions)
            {
                var definition = entry.Value;
                if (definition == null) continue;

                root[entry.Key.ToString()] = new JObject
                {
                    ["id"] = definition.ID ?? string.Empty,
                    ["legacyIndex"] = LegacyTileIds.FirstOrDefault(alias => alias.Value == definition.ID).Key,
                    ["name"] = definition.Name ?? string.Empty,
                    ["description"] = definition.Description ?? string.Empty,
                    ["sprite"] = NetworkSnapshotSerialization.WriteSprite(definition.Sprite),
                    ["tileName"] = definition.TileName ?? string.Empty,
                    ["color"] = NetworkSnapshotSerialization.WriteColor(definition.Color),
                    ["colliderType"] = (int)definition.ColliderType,
                    ["health"] = definition.Health,
                    ["hitSound"] = definition.HitSound ?? string.Empty,
                    ["stepSound"] = definition.StepSound ?? string.Empty,
                    ["sleepQuality"] = (int)definition.SleepQuality,
                    ["noVariation"] = definition.NoVariation,
                    ["metallic"] = definition.Metallic,
                    ["toxicity"] = definition.Toxicity,
                    ["slippery"] = definition.Slippery,
                    ["spawnAmount"] = definition.SpawnAmount,
                    ["spawnLayers"] = definition.SpawnLayers,
                    ["generationStyle"] = (byte)definition.GenerationStyle,
                    ["drops"] = definition.Drops != null ? JArray.FromObject(definition.Drops) : new JArray(),
                    ["customData"] = definition.CustomData != null
                        ? JObject.FromObject(definition.CustomData)
                        : new JObject()
                };
            }

            return root;
        }

        internal static void ApplyNetworkSnapshot(JObject snapshot)
        {
            if (snapshot == null) return;

            var localIndices = new Dictionary<string, ushort>(RegisteredDefinitionIds, StringComparer.OrdinalIgnoreCase);
            var localHitSounds = RegisteredDefinitions.Values
                .Where(definition => definition != null && !string.IsNullOrWhiteSpace(definition.ID))
                .GroupBy(definition => definition.ID, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().HitSoundClip, StringComparer.OrdinalIgnoreCase);
            var localOwners = RegisteredDefinitions
                .Where(entry => entry.Value != null && !string.IsNullOrWhiteSpace(entry.Value.ID))
                .GroupBy(entry => entry.Value.ID, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key,
                    group => DefinitionOwners.TryGetOwner(group.First().Key, out var owner) ? owner : null,
                    StringComparer.OrdinalIgnoreCase);
            var entries = snapshot.Properties()
                .Select(property =>
                {
                    ushort tileIndex;
                    return new
                    {
                        HasIndex = ushort.TryParse(property.Name, out tileIndex),
                        TileIndex = tileIndex,
                        Definition = property.Value as JObject
                    };
                })
                .Where(entry => entry.HasIndex && entry.Definition != null && IsSupportedCustomIndex(entry.TileIndex))
                .OrderBy(entry => entry.TileIndex)
                .ToArray();

            // A client can have registered the same stable IDs in a different plugin order. The host's snapshot is
            // authoritative for both sides of that mapping, so remove all affected local entries before replaying it.
            foreach (var entry in entries) RemoveRegistration(entry.TileIndex);
            foreach (var entry in entries)
            {
                var id = entry.Definition.Value<string>("id");
                if (TryGetIndex(id, out var localTileIndex)) RemoveRegistration(localTileIndex);
            }

            foreach (var entry in entries)
            {
                var obj = entry.Definition;
                localHitSounds.TryGetValue(obj.Value<string>("id") ?? string.Empty, out var localHitSound);

                var definition = new CustomTileDefinition
                {
                    ID = obj.Value<string>("id"),
                    Name = obj.Value<string>("name"),
                    Description = obj.Value<string>("description"),
                    Sprite = NetworkSnapshotSerialization.ReadSprite(obj["sprite"]),
                    TileName = obj.Value<string>("tileName"),
                    Color = NetworkSnapshotSerialization.ReadColor(obj["color"], Color.white),
                    ColliderType = (Tile.ColliderType)(obj.Value<int?>("colliderType") ?? 1),
                    Health = obj.Value<float?>("health") ?? 100f,
                    HitSound = obj.Value<string>("hitSound"),
                    StepSound = obj.Value<string>("stepSound"),
                    SleepQuality = (Body.SleepQuality)(obj.Value<int?>("sleepQuality") ?? 0),
                    NoVariation = obj.Value<bool?>("noVariation") ?? false,
                    Metallic = obj.Value<bool?>("metallic") ?? false,
                    Toxicity = obj.Value<float?>("toxicity") ?? 0f,
                    Slippery = obj.Value<bool?>("slippery") ?? false,
                    SpawnAmount = obj.Value<float?>("spawnAmount") ?? 0f,
                    SpawnLayers = obj.Value<int?>("spawnLayers") ?? AllSpawnLayersMask,
                    GenerationStyle =
                        (TileGenerationStyle)(obj.Value<byte?>("generationStyle") ?? (byte)TileGenerationStyle.Vein),
                    HitSoundClip = localHitSound
                };

                if (obj["drops"] is JArray drops) definition.Drops = drops.ToObject<ItemDrop[]>();
                if (obj["customData"] is JObject customData)
                    definition.CustomData = customData.ToObject<Dictionary<string, object>>() ??
                                            new Dictionary<string, object>();

                localOwners.TryGetValue(definition.ID ?? string.Empty, out var localOwner);
                using (DefinitionOwners.BeginScope(localOwner))
                {
                    if (!RegisterAt(entry.TileIndex, definition, definition.ID, false)) continue;
                    var legacyIndex = obj.Value<int?>("legacyIndex") ?? 0;
                    if (legacyIndex >= FirstCustomTileIndex && legacyIndex < FirstRuntimeTileIndex)
                        LegacyTileIds[(ushort)legacyIndex] = definition.ID;
                }
            }

            var remappedIndices = new Dictionary<ushort, ushort>();
            foreach (var entry in localIndices)
                if (TryGetIndex(entry.Key, out var runtimeIndex) && runtimeIndex != entry.Value)
                    remappedIndices[entry.Value] = runtimeIndex;
            RemapRuntimeIndices(remappedIndices);
        }

        public static bool TryGetCustomData<T>(ushort tileIndex, string key, out T value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (!TryGetDefinition(tileIndex, out var definition)) return false;
            if (definition.CustomData == null || !definition.CustomData.TryGetValue(key, out var rawValue))
                return false;
            if (!(rawValue is T typedValue)) return false;

            value = typedValue;
            return true;
        }

        public static bool TryGetCustomData<T>(string id, string key, out T value)
        {
            value = default;
            return TryGetIndex(id, out var tileIndex) && TryGetCustomData(tileIndex, key, out value);
        }

        internal static bool WillBreak(WorldGeneration world, Vector2Int position, float damage, bool bonusMetal)
        {
            if (world == null) return false;

            var tileIndex = world.GetBlock(position);
            if (!RegisteredDefinitions.TryGetValue(tileIndex, out var definition)) return false;

            var existingDamage = world.GetBlockDamage(position);
            var appliedDamage = damage * (bonusMetal && definition.Metallic ? 10f : 1f);
            return (existingDamage?.damage ?? 0f) + appliedDamage >= definition.Health;
        }

        internal static void SpawnDrops(WorldGeneration world, Vector2Int position, ushort tileIndex)
        {
            if (world == null) return;
            if (!RegisteredDefinitions.TryGetValue(tileIndex, out var definition)) return;
            if (definition.Drops == null || definition.Drops.Length == 0) return;

            Vector3 worldPosition = world.BlockToWorldPos(position);
            foreach (var drop in definition.Drops)
            {
                if (drop == null || string.IsNullOrWhiteSpace(drop.id)) continue;
                if (Random.Range(0f, 1f) >= drop.chance) continue;

                var spawned = CustomInstantiate.InstantiateReturn(
                    drop.id,
                    worldPosition,
                    Quaternion.identity,
                    Random.Range(drop.conditionMin, drop.conditionMax));

                if (spawned == null)
                    CUCoreLibPlugin.Log?.LogWarning(
                        "Custom tile '" + definition.ID + "' failed to spawn drop '" + drop.id + "'.");
            }
        }

        internal static void GenerateWorldTiles(WorldGeneration world)
        {
            if (world == null || RegisteredDefinitions.Count == 0) return;

            var worldBlocks = WorldBlocksField?.GetValue(world) as ushort[,];
            if (worldBlocks == null) return;

            foreach (var entry in RegisteredDefinitions
                         .Where(entry => entry.Value != null && !(entry.Value.SpawnAmount <= 0))
                         .Where(entry => CanSpawnInLayer(entry.Value, world.biomeDepth)))
            {
                GenerateWorldTile(entry.Value, world, worldBlocks, entry.Key);
            }
        }

        public static bool SetBlock(WorldGeneration world, Vector2Int position, ushort tileIndex)
        {
            tileIndex = ResolveLegacyIndex(tileIndex);
            if (world == null || !RegisteredDefinitions.ContainsKey(tileIndex)) return false;

            InjectRegisteredTiles(world);
            world.SetBlock(position, tileIndex);
            return true;
        }

        public static bool SetBlock(WorldGeneration world, Vector2Int position, string id)
        {
            return TryGetIndex(id, out var tileIndex) && SetBlock(world, position, tileIndex);
        }

        public static bool SetBlockNoUpdate(WorldGeneration world, Vector2Int position, ushort tileIndex)
        {
            tileIndex = ResolveLegacyIndex(tileIndex);
            if (world == null || !RegisteredDefinitions.ContainsKey(tileIndex)) return false;

            InjectRegisteredTiles(world);
            world.SetBlockNoUpdate(position, tileIndex);
            return true;
        }

        public static bool SetBlockNoUpdate(WorldGeneration world, Vector2Int position, string id)
        {
            return TryGetIndex(id, out var tileIndex) && SetBlockNoUpdate(world, position, tileIndex);
        }

        
        public static BlockBatch BeginBatch(WorldGeneration world)
        {
            return new BlockBatch(world);
        }

        public sealed class BlockBatch : IDisposable
        {
            private readonly WorldGeneration world;
            private readonly HashSet<Vector2Int> dirtyChunks = new HashSet<Vector2Int>();
            private bool injected;

            internal BlockBatch(WorldGeneration world)
            {
                this.world = world;
            }

            public void Set(Vector2Int position, ushort tileIndex)
            {
                if (world == null) return;
                tileIndex = ResolveLegacyIndex(tileIndex);
                if (!injected && RegisteredDefinitions.ContainsKey(tileIndex))
                {
                    InjectRegisteredTiles(world);
                    injected = true;
                }

                if (position.x < 0 || position.y < 0 || position.x >= world.width - 1 || position.y >= world.height - 1)
                {
                    world.SetBlock(position, tileIndex);
                    return;
                }

                world.SetBlockNoUpdate(position, tileIndex);
                dirtyChunks.Add(new Vector2Int(position.x / WorldGeneration.CHUNKSIZE, position.y / WorldGeneration.CHUNKSIZE));
            }

            public bool Set(Vector2Int position, string id)
            {
                if (!TryGetIndex(id, out var tileIndex)) return false;
                Set(position, tileIndex);
                return true;
            }

            public void Flush()
            {
                if (world == null) return;
                foreach (var chunk in dirtyChunks) world.UpdateChunk(chunk);
                dirtyChunks.Clear();
            }

            public void Dispose()
            {
                Flush();
            }
        }

        private static void RemoveRegistration(ushort tileIndex)
        {
            if (!RegisteredDefinitions.TryGetValue(tileIndex, out var definition)) return;

            RegisteredDefinitions.Remove(tileIndex);
            DefinitionOwners.Remove(tileIndex);
            RegisteredTiles.Remove(tileIndex);
            ResolvedHitSounds.Remove(tileIndex);
            CachedBlockInfos.Remove(tileIndex);
            if (definition != null && !string.IsNullOrWhiteSpace(definition.ID))
                RegisteredDefinitionIds.Remove(definition.ID);

            var world = WorldGeneration.world;
            if (world?.tiles != null && tileIndex < world.tiles.Length)
                world.tiles[tileIndex] = GetReservedTile(tileIndex);
        }

        internal static void InjectRegisteredTiles(WorldGeneration world)
        {
            if (world == null || RegisteredTiles.Count == 0) return;

            var requiredLength = RegisteredTiles.Keys.Max(index => (int)index) + 1;
            if (world.tiles == null)
                world.tiles = new TileBase[requiredLength];
            else if (world.tiles.Length < requiredLength) Array.Resize(ref world.tiles, requiredLength);

            foreach (var entry in RegisteredTiles) world.tiles[entry.Key] = entry.Value;

            for (int i = FirstRuntimeTileIndex; i < requiredLength; i++)
                if (world.tiles[i] == null)
                    world.tiles[i] = GetReservedTile((ushort)i);
        }

        internal static void ClearBlockInfoCache()
        {
            CachedBlockInfos.Clear();
        }

        internal static BlockInfo CreateBlockInfo(ushort tileIndex, CustomTileDefinition definition)
        {
            if (CachedBlockInfos.TryGetValue(tileIndex, out var cached)) return cached;

            var info = new BlockInfo
            {
                name = Locale.GetOther(definition.ID),
                health = definition.Health,
                hitsound = GetHitSoundToken(tileIndex),
                stepsound = definition.StepSound,
                sleep = definition.SleepQuality,
                noVariation = definition.NoVariation,
                metallic = definition.Metallic,
                toxicity = definition.Toxicity,
                slippery = definition.Slippery
            };
            CachedBlockInfos[tileIndex] = info;
            return info;
        }

        private static TileBase CreateTile(CustomTileDefinition definition)
        {
            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.sprite = definition.Sprite;
            tile.color = definition.Color;
            tile.name = string.IsNullOrWhiteSpace(definition.TileName) ? definition.ID : definition.TileName.Trim();
            tile.colliderType = definition.ColliderType;
            return tile;
        }

        internal static string GetHitSoundToken(ushort tileIndex)
        {
            return HitSoundTokenPrefix + tileIndex;
        }

        internal static bool TryPlayHitSoundToken(string token, Vector2 pos, bool twoDimensional, bool pitchShift,
            Transform follow, float volume, float pitch, bool noReverb, bool ignoreMixer, out AudioSource audioSource)
        {
            audioSource = null;
            if (!TryGetTokenTileIndex(token, out var tileIndex)) return false;

            var clip = ResolveHitSound(tileIndex);
            if (clip == null) return false;

            audioSource = Sound.Play(clip, pos, twoDimensional, pitchShift, follow, volume, pitch, noReverb,
                ignoreMixer);
            return audioSource != null;
        }

        private static bool TryGetTokenTileIndex(string token, out ushort tileIndex)
        {
            tileIndex = 0;
            if (string.IsNullOrWhiteSpace(token) ||
                !token.StartsWith(HitSoundTokenPrefix, StringComparison.Ordinal)) return false;

            return ushort.TryParse(token.Substring(HitSoundTokenPrefix.Length), out tileIndex);
        }

        private static AudioClip ResolveHitSound(ushort tileIndex)
        {
            if (ResolvedHitSounds.TryGetValue(tileIndex, out var cached) && cached != null) return cached;

            if (!RegisteredDefinitions.TryGetValue(tileIndex, out var definition) || definition == null) return null;

            if (!ResolvingHitSounds.Add(tileIndex)) return null;

            try
            {
                var clip = definition.HitSoundClip;
                if (clip == null) TryResolveTileHitSoundReference(definition.HitSound, out clip);

                if (clip != null) ResolvedHitSounds[tileIndex] = clip;

                return clip;
            }
            finally
            {
                ResolvingHitSounds.Remove(tileIndex);
            }
        }

        private static bool TryResolveTileHitSoundReference(string reference, out AudioClip resolved)
        {
            resolved = null;
            if (string.IsNullOrWhiteSpace(reference)) return false;

            var normalized = reference.Trim();
            switch (normalized.ToLowerInvariant())
            {
                case "metal":
                    normalized = "turret";
                    break;
                case "rubber":
                    normalized = "glowplant";
                    break;
                case "rustle":
                    normalized = "geotree";
                    break;
                case "crystal":
                    normalized = "BloodCrystal";
                    break;
                case "flesh":
                    normalized = "shadecrawler";
                    break;
                case "pop":
                    normalized = "pop";
                    break;
                case "ice":
                case "glass":
                    normalized = "icestalagmite";
                    break;
                case "stone":
                case "rock":
                    normalized = "stoneplant";
                    break;
                case "chain":
                    normalized = "barbedwirefence";
                    break;
            }

            if (RegisteredDefinitionIds.TryGetValue(normalized, out var targetTileIndex))
            {
                resolved = ResolveHitSound(targetTileIndex);
                return resolved != null;
            }

            var clip = AssetLoader.GetCachedAudioClip(normalized) ?? Resources.Load<AudioClip>("Sounds/" + normalized);
            if (clip != null)
            {
                AssetLoader.CacheAudioClip(normalized, clip);
                resolved = clip;
                return true;
            }

            var buildingReference = Resources.Load<GameObject>(normalized);
            if (buildingReference == null || !buildingReference.TryGetComponent(out BuildingEntity building) ||
                building.hitSound == null) return false;
            resolved = building.hitSound;
            if (!string.IsNullOrWhiteSpace(resolved.name)) AssetLoader.CacheAudioClip(resolved.name, resolved);
            return true;
        }

        private static TileBase GetReservedTile(ushort index)
        {
            if (ReservedTiles.TryGetValue(index, out var reservedTile)) return reservedTile;

            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.name = "CUCoreLibReservedTile" + index;
            tile.colliderType = Tile.ColliderType.None;
            ReservedTiles[index] = tile;
            return tile;
        }

        private static bool CanSpawnInLayer(CustomTileDefinition definition, int biomeDepth)
        {
            if (definition == null) return false;

            var spawnLayers = definition.SpawnLayers;
            if (spawnLayers == 0) return false;

            if (spawnLayers == AllSpawnLayersMask) return true;

            var layerNumber = biomeDepth + 1;
            var layerMask = LayerToMask(layerNumber);
            return layerMask != 0 && (spawnLayers & layerMask) != 0;
        }

        private static void GenerateWorldTile(CustomTileDefinition definition, WorldGeneration world,
            ushort[,] worldBlocks, ushort tileIndex)
        {
            var styleMask = GetGenerationStyles(definition);
            var styleCount = CountGenerationStyles(styleMask);
            if (styleCount <= 0) return;

            var normalizedSpawnAmount = Mathf.Max(0f, definition.SpawnAmount) / styleCount;
            if (normalizedSpawnAmount <= 0f) return;

            foreach (var style in AllGenerationStyles)
            {
                if ((styleMask & style) == 0) continue;

                GenerateWorldTileStyle(world, worldBlocks, tileIndex, normalizedSpawnAmount, style);
            }
        }

        private static TileGenerationStyle GetGenerationStyles(CustomTileDefinition definition)
        {
            if (definition == null || definition.GenerationStyle == TileGenerationStyle.None)
                return TileGenerationStyle.Vein;

            return definition.GenerationStyle;
        }

        private static int CountGenerationStyles(TileGenerationStyle styleMask)
        {
            return AllGenerationStyles.Count(style => (styleMask & style) != 0);
        }

        private static void GenerateWorldTileStyle(
            WorldGeneration world,
            ushort[,] worldBlocks,
            ushort tileIndex,
            float spawnAmount,
            TileGenerationStyle style)
        {
            switch (style)
            {
                case TileGenerationStyle.HeavyVeins:
                    GenerateOreVeins(world, worldBlocks, tileIndex, spawnAmount, 2f, 18, 42);
                    break;
                case TileGenerationStyle.Singular:
                    GenerateSingular(world, worldBlocks, tileIndex, spawnAmount);
                    break;
                case TileGenerationStyle.Stripe:
                    GenerateStripes(world, worldBlocks, tileIndex, spawnAmount);
                    break;
                case TileGenerationStyle.Inner:
                    GenerateClusteredCircles(world, tileIndex, spawnAmount, true);
                    break;
                case TileGenerationStyle.Outskirt:
                    GenerateClusteredCircles(world, tileIndex, spawnAmount, false);
                    break;
                case TileGenerationStyle.Vein:
                case TileGenerationStyle.None:
                default:
                    GenerateOreVeins(world, worldBlocks, tileIndex, spawnAmount, 1f, 1, 25);
                    break;
            }
        }

        private static void GenerateOreVeins(
            WorldGeneration world,
            ushort[,] worldBlocks,
            ushort tileIndex,
            float spawnAmount,
            float attemptMultiplier,
            int minSteps,
            int maxStepsExclusive)
        {
            var attempts = GetCopperStyleAttempts(world, spawnAmount * Mathf.Max(0f, attemptMultiplier));

            for (var attempt = attempts; attempt > 0; attempt--)
            {
                var position = new Vector2Int(
                    Mathf.FloorToInt(Random.Range(0f, world.width)),
                    Mathf.FloorToInt(Random.Range(0f, world.height)));

                for (var steps = Random.Range(minSteps, maxStepsExclusive); steps > 0; steps--)
                {
                    if (position.x > 0
                        && position.x < world.width - 1
                        && position.y > 0
                        && position.y < world.height - 1
                        && worldBlocks[position.x, position.y] > 0)
                        worldBlocks[position.x, position.y] = tileIndex;

                    position += new Vector2Int(
                        Random.value > 0.5f ? Random.value > 0.5f ? 1 : -1 : 0,
                        Random.value > 0.5f ? Random.value > 0.5f ? 1 : -1 : 0);
                }
            }
        }

        private static void GenerateSingular(WorldGeneration world, ushort[,] worldBlocks, ushort tileIndex,
            float spawnAmount)
        {
            var attempts = GetCopperStyleAttempts(world, spawnAmount);
            for (var attempt = attempts; attempt > 0; attempt--)
            {
                var position = new Vector2Int(
                    Mathf.FloorToInt(Random.Range(0f, world.width)),
                    Mathf.FloorToInt(Random.Range(0f, world.height)));

                if (position.x <= 0
                    || position.x >= world.width - 1
                    || position.y <= 0
                    || position.y >= world.height - 1)
                    continue;

                if (worldBlocks[position.x, position.y] > 0) worldBlocks[position.x, position.y] = tileIndex;
            }
        }

        private static void GenerateStripes(WorldGeneration world, ushort[,] worldBlocks, ushort tileIndex,
            float spawnAmount)
        {
            var stripeCount = Mathf.Max(1, Mathf.RoundToInt(GetCopperStyleAttempts(world, spawnAmount) / 12f));
            for (var stripe = 0; stripe < stripeCount; stripe++)
            {
                var horizontal = Random.value > 0.5f;
                var stripeWidth = Random.Range(2, 6);
                var stripeLength = Random.Range(18, 56);
                var origin = new Vector2Int(
                    Mathf.FloorToInt(Random.Range(0f, world.width)),
                    Mathf.FloorToInt(Random.Range(0f, world.height)));

                for (var step = 0; step < stripeLength; step++)
                for (var widthOffset = -stripeWidth; widthOffset <= stripeWidth; widthOffset++)
                {
                    var x = horizontal ? origin.x + step : origin.x + widthOffset;
                    var y = horizontal ? origin.y + widthOffset : origin.y + step;
                    TrySetGeneratedBlock(world, worldBlocks, x, y, tileIndex);
                }
            }
        }

        private static void GenerateClusteredCircles(WorldGeneration world, ushort tileIndex, float spawnAmount,
            bool innerBias)
        {
            var clusterCount = Mathf.Max(1, Mathf.RoundToInt(GetCopperStyleAttempts(world, spawnAmount) / 18f));
            var horizontalRadius = world.width * (innerBias ? 0.18f : 0.42f);
            var verticalRadius = world.height * (innerBias ? 0.18f : 0.42f);
            var center = new Vector2(world.halfWidth, world.halfHeight);

            for (var cluster = 0; cluster < clusterCount; cluster++)
            {
                var position = center + SampleEllipseOffset(horizontalRadius, verticalRadius, innerBias);
                var size = Random.Range(innerBias ? 4 : 3, innerBias ? 9 : 7);
                var chance = innerBias ? 0.95f : 0.9f;
                var chanceEnd = innerBias ? 0.45f : 0.15f;
                world.GenerateBlockCircle(position, size, tileIndex, chance, chanceEnd);
            }
        }

        private static Vector2 SampleEllipseOffset(float horizontalRadius, float verticalRadius, bool innerBias)
        {
            var radius = innerBias
                ? Mathf.Sqrt(Random.value) * 0.7f
                : Mathf.Lerp(0.72f, 1f, Mathf.Sqrt(Random.value));

            var angle = Random.Range(0f, Mathf.PI * 2f);
            return new Vector2(
                Mathf.Cos(angle) * horizontalRadius * radius,
                Mathf.Sin(angle) * verticalRadius * radius);
        }

        private static int GetCopperStyleAttempts(WorldGeneration world, float spawnAmount)
        {
            var oreAmount = WorldGeneration.GetRunSettingFloat("oreamount");
            // Scores may be lost
            return Mathf.RoundToInt((int)(world.chunkWidth * world.chunkHeight) / 2 * oreAmount *
                                    Mathf.Max(0f, spawnAmount));
        }

        private static void TrySetGeneratedBlock(WorldGeneration world, ushort[,] worldBlocks, int x, int y,
            ushort tileIndex)
        {
            if (x <= 0 || x >= world.width - 1 || y <= 0 || y >= world.height - 1) return;

            if (worldBlocks[x, y] > 0) worldBlocks[x, y] = tileIndex;
        }
    }
}
