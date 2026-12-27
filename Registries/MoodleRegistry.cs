using System;
using System.Collections.Generic;
using CUCoreLib.ContentReload;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CUCoreLib.Registries
{
    public static class MoodleRegistry
    {
        private const float DefaultHoldSeconds = 0.5f;
        private const float VanillaMoodlePixelsPerUnit = 33.33f;
        private static readonly List<IBodyMoodleContributor> BodyContributors = new List<IBodyMoodleContributor>();
        private static readonly List<ILimbMoodleContributor> LimbContributors = new List<ILimbMoodleContributor>();
        private static readonly List<StatusMoodleDefinition> DeferredSideMoodles = new List<StatusMoodleDefinition>();

        private static readonly Dictionary<string, QueuedMoodle> QueuedMoodles =
            new Dictionary<string, QueuedMoodle>(StringComparer.Ordinal);

        private static readonly Dictionary<int, Sprite> UiSpriteCache = new Dictionary<int, Sprite>();

        private static readonly Dictionary<string, string> ActiveAnimationIdsByIconKey =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static readonly HashSet<string> WarnedInvalidIconIds = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> IconSpritesByName = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedInvalidIntensities = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedMissingSpriteMoodles = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedMissingAnimatedMoodles =
            new HashSet<string>(StringComparer.Ordinal);

        public static void RegisterBody<TStatus>(Func<Body, TStatus, StatusMoodleDefinition> buildMoodle)
            where TStatus : BodyStatus, new()
        {
            ContentReloadSession.AssertNotActive("MoodleRegistry.RegisterBody()",
                "Status and moodle registration are excluded from strict content reload.");

            if (buildMoodle == null)
            {
                CUCoreLibPlugin.Log?.LogWarning("Ignored body moodle registration because the contributor was null.");
                return;
            }

            BodyContributors.Add(new BodyMoodleContributor<TStatus>(buildMoodle));
        }

        public static void RegisterLimb<TStatus>(Func<Limb, TStatus, StatusMoodleDefinition> buildMoodle)
            where TStatus : LimbStatus, new()
        {
            ContentReloadSession.AssertNotActive("MoodleRegistry.RegisterLimb()",
                "Status and moodle registration are excluded from strict content reload.");

            if (buildMoodle == null)
            {
                CUCoreLibPlugin.Log?.LogWarning("Ignored limb moodle registration because the contributor was null.");
                return;
            }

            LimbContributors.Add(new LimbMoodleContributor<TStatus>(buildMoodle));
        }

        /// <summary>
        /// Queues a custom moodle using a direct sprite icon.
        /// Call this during your normal update logic while the condition is active.
        /// </summary>
        /// <param name="intensity">The vanilla moodle background tier to use.</param>
        /// <param name="icon">The sprite icon to show for the moodle.</param>
        /// <param name="name">The player-facing moodle title.</param>
        /// <param name="description">The player-facing moodle description.</param>
        /// <param name="critical">Whether to show the vanilla critical glow overlay.</param>
        /// <param name="chippedOnly">Whether to use the vanilla chipped-only display behavior.</param>
        /// <param name="important">Whether the moodle belongs in the main row instead of the side row.</param>
        /// <param name="key">
        /// Optional stable queue key.
        /// Supply this when one logical moodle changes severity over time and should replace its previous queued entry.
        /// </param>
        /// <param name="holdSeconds">
        /// How long the queued moodle remains active without being refreshed.
        /// Defaults to <c>0.5f</c>, matching vanilla's UI refresh interval.
        /// </param>
        public static void AddMoodle(int intensity, Sprite icon, string name, string description, bool critical = false,
            bool chippedOnly = false, bool important = true, string key = null, float holdSeconds = DefaultHoldSeconds)
        {
            if (icon == null)
            {
                WarnMissingSpriteMoodle(name, key);
                return;
            }

            QueueMoodle(
                key,
                new StatusMoodleDefinition
                {
                    Intensity = intensity,
                    Name = name,
                    Description = description,
                    Critical = critical,
                    ChippedOnly = chippedOnly,
                    Important = important
                },
                icon,
                null,
                holdSeconds
            );
        }

        /// <summary>
        /// Queues a custom moodle using an existing icon ID already recognized by the vanilla moodle system.
        /// Call this during your normal update logic while the condition is active.
        /// </summary>
        /// <param name="intensity">The vanilla moodle background tier to use.</param>
        /// <param name="iconId">The icon ID that should be resolved from <c>MoodleManager.icons</c>.</param>
        /// <param name="name">The player-facing moodle title.</param>
        /// <param name="description">The player-facing moodle description.</param>
        /// <param name="critical">Whether to show the vanilla critical glow overlay.</param>
        /// <param name="chippedOnly">Whether to use the vanilla chipped-only display behavior.</param>
        /// <param name="important">Whether the moodle belongs in the main row instead of the side row.</param>
        /// <param name="key">
        /// Optional stable queue key.
        /// Supply this when one logical moodle changes severity over time and should replace its previous queued entry.
        /// </param>
        /// <param name="holdSeconds">
        /// How long the queued moodle remains active without being refreshed.
        /// Defaults to <c>0.5f</c>, matching vanilla's UI refresh interval.
        /// </param>
        public static void AddMoodle(int intensity, string iconId, string name, string description,
            bool critical = false, bool chippedOnly = false, bool important = true, string key = null,
            float holdSeconds = DefaultHoldSeconds)
        {
            QueueMoodle(
                key,
                new StatusMoodleDefinition
                {
                    Intensity = intensity,
                    Icon = iconId,
                    Name = name,
                    Description = description,
                    Critical = critical,
                    ChippedOnly = chippedOnly,
                    Important = important
                },
                null,
                iconId,
                holdSeconds
            );
        }

        /// <summary>
        /// Queues a custom moodle whose icon is driven by a cached sprite animation.
        /// The first animation frame is used as the initial icon, then the moodle patch applies the animation at runtime.
        /// </summary>
        /// <param name="intensity">The vanilla moodle background tier to use.</param>
        /// <param name="animationId">The cached animation ID previously registered with <see cref="AssetLoader"/>.</param>
        /// <param name="name">The player-facing moodle title.</param>
        /// <param name="description">The player-facing moodle description.</param>
        /// <param name="critical">Whether to show the vanilla critical glow overlay.</param>
        /// <param name="chippedOnly">Whether to use the vanilla chipped-only display behavior.</param>
        /// <param name="important">Whether the moodle belongs in the main row instead of the side row.</param>
        /// <param name="key">
        /// Optional stable queue key.
        /// Supply this when one logical moodle changes severity over time and should replace its previous queued entry.
        /// </param>
        /// <param name="holdSeconds">
        /// How long the queued moodle remains active without being refreshed.
        /// Defaults to <c>0.5f</c>, matching vanilla's UI refresh interval.
        /// </param>
        public static void AddAnimatedMoodle(int intensity, string animationId, string name, string description,
            bool critical = false, bool chippedOnly = false, bool important = true, string key = null,
            float holdSeconds = DefaultHoldSeconds)
        {
            var animation = AssetLoader.GetCachedSpriteAnimation(animationId);
            if (animation == null || animation.Frames == null || animation.Frames.Length == 0 ||
                animation.Frames[0] == null)
            {
                WarnMissingAnimatedMoodle(name, animationId, key);
                return;
            }

            QueueMoodle(
                key,
                new StatusMoodleDefinition
                {
                    Intensity = intensity,
                    Name = name,
                    Description = description,
                    Critical = critical,
                    ChippedOnly = chippedOnly,
                    Important = important
                },
                animation.Frames[0],
                null,
                holdSeconds,
                animationId
            );
        }

        internal static void BeginMoodleRefresh()
        {
            DeferredSideMoodles.Clear();
        }

        internal static void AddBodyMoodlesAndBufferSide(MoodleManager manager, Body body)
        {
            if (manager == null || body == null) return;

            for (var i = 0; i < BodyContributors.Count; i++)
            {
                var moodle = BodyContributors[i].Build(body);
                if (moodle == null) continue;
                if (moodle.Important) AddMoodle(manager, moodle, true);
                else DeferredSideMoodles.Add(moodle);
            }
        }

        internal static void AddLimbMoodlesAndBufferSide(MoodleManager manager, Limb limb)
        {
            if (manager == null || limb == null) return;

            for (var i = 0; i < LimbContributors.Count; i++)
            {
                var moodle = LimbContributors[i].Build(limb);
                if (moodle == null) continue;
                if (moodle.Important) AddMoodle(manager, moodle, true);
                else DeferredSideMoodles.Add(moodle);
            }
        }

        internal static void FlushDeferredSideMoodles(MoodleManager manager)
        {
            if (manager == null || DeferredSideMoodles.Count == 0) return;

            for (var i = 0; i < DeferredSideMoodles.Count; i++)
                AddMoodle(manager, DeferredSideMoodles[i], false);

            DeferredSideMoodles.Clear();
        }

        internal static void AddBodyMoodles(MoodleManager manager, Body body, bool important)
        {
            if (manager == null || body == null) return;

            foreach (var contributor in BodyContributors) AddMoodle(manager, contributor.Build(body), important);
        }

        internal static void AddLimbMoodles(MoodleManager manager, Limb limb, bool important)
        {
            if (manager == null || limb == null) return;

            foreach (var contributor in LimbContributors) AddMoodle(manager, contributor.Build(limb), important);
        }

        internal static void AddQueuedMoodles(MoodleManager manager, bool important)
        {
            if (manager == null) return;

            List<string> expiredKeys = null;
            foreach (var entry in QueuedMoodles)
            {
                if (entry.Value.ExpiresAt <= Time.unscaledTime)
                {
                    if (expiredKeys == null) expiredKeys = new List<string>();

                    expiredKeys.Add(entry.Key);
                    continue;
                }

                var moodle = entry.Value.Definition;
                if (moodle == null || moodle.Important != important) continue;

                if (entry.Value.IconSprite != null)
                {
                    var iconKey = "cucorelib.dynamic." + entry.Key;
                    manager.icons[iconKey] = entry.Value.IconSprite;
                    if (string.IsNullOrWhiteSpace(entry.Value.AnimationId))
                        ActiveAnimationIdsByIconKey.Remove(iconKey);
                    else
                        ActiveAnimationIdsByIconKey[iconKey] = entry.Value.AnimationId;
                    moodle.Icon = iconKey;
                }
                else
                {
                    ActiveAnimationIdsByIconKey.Remove(entry.Value.IconId ?? string.Empty);
                    moodle.Icon = entry.Value.IconId;
                }

                AddMoodle(manager, moodle, important);
            }

            if (expiredKeys == null) return;

            foreach (var key in expiredKeys) QueuedMoodles.Remove(key);
        }

        internal static JObject CaptureNetworkSnapshot()
        {
            var root = new JObject();
            var queued = new JArray();

            foreach (var entry in QueuedMoodles)
            {
                var moodle = entry.Value;
                if (moodle?.Definition == null) continue;

                queued.Add(new JObject
                {
                    ["key"] = entry.Key,
                    ["intensity"] = moodle.Definition.Intensity,
                    ["name"] = moodle.Definition.Name ?? string.Empty,
                    ["description"] = moodle.Definition.Description ?? string.Empty,
                    ["critical"] = moodle.Definition.Critical,
                    ["chippedOnly"] = moodle.Definition.ChippedOnly,
                    ["important"] = moodle.Definition.Important,
                    ["iconId"] = moodle.IconSprite != null ? moodle.IconSprite.name : moodle.IconId ?? string.Empty,
                    ["iconIsSprite"] = moodle.IconSprite != null,
                    ["animationId"] = moodle.AnimationId ?? string.Empty,
                    ["holdSeconds"] = Mathf.Max(0.05f, moodle.ExpiresAt - Time.unscaledTime)
                });
            }

            root["queued"] = queued;
            return root;
        }

        internal static void ApplyNetworkSnapshot(JObject snapshot)
        {
            if (snapshot == null) return;

            var queued = snapshot["queued"] as JArray;
            if (queued == null) return;

            var previous = new Dictionary<string, QueuedMoodle>(QueuedMoodles, StringComparer.Ordinal);
            QueuedMoodles.Clear();
            foreach (var token in queued)
            {
                var obj = token as JObject;
                if (obj == null) continue;

                var key = obj.Value<string>("key");
                var iconId = obj.Value<string>("iconId");
                var name = obj.Value<string>("name");
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(iconId) ||
                    string.IsNullOrWhiteSpace(name)) continue;

                previous.TryGetValue(key, out var localMoodle);
                var iconSprite = localMoodle?.IconSprite;
                if (iconSprite == null && (obj.Value<bool?>("iconIsSprite") ?? false))
                {
                    iconSprite = ResolveIconSpriteByName(iconId);
                    if (iconSprite == null) continue;
                }
                QueueMoodle(
                    key,
                    new StatusMoodleDefinition
                    {
                        Intensity = obj.Value<int?>("intensity") ?? 0,
                        Name = name,
                        Description = obj.Value<string>("description") ?? string.Empty,
                        Critical = obj.Value<bool?>("critical") ?? false,
                        ChippedOnly = obj.Value<bool?>("chippedOnly") ?? false,
                        Important = obj.Value<bool?>("important") ?? true
                    },
                    iconSprite,
                    iconId,
                    obj.Value<float?>("holdSeconds") ?? DefaultHoldSeconds,
                    obj.Value<string>("animationId"));
            }
        }

        internal static bool TryGetAnimationId(string iconKey, out string animationId)
        {
            return ActiveAnimationIdsByIconKey.TryGetValue(iconKey ?? string.Empty, out animationId);
        }

        private static void QueueMoodle(string key, StatusMoodleDefinition definition, Sprite iconSprite, string iconId,
            float holdSeconds, string animationId = null)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.Name)) return;

            if (iconSprite == null && string.IsNullOrWhiteSpace(iconId)) return;

            if (iconSprite != null) IconSpritesByName[iconSprite.name] = iconSprite;

            var resolvedKey = string.IsNullOrWhiteSpace(key)
                ? BuildQueueKey(definition, iconSprite, iconId)
                : key.Trim();

            QueuedMoodles[resolvedKey] = new QueuedMoodle
            {
                Definition = definition,
                IconSprite = NormalizeIconSprite(iconSprite),
                IconId = iconId,
                ExpiresAt = Time.unscaledTime + Mathf.Max(holdSeconds, 0.05f),
                AnimationId = animationId
            };
        }

        private static Sprite ResolveIconSpriteByName(string spriteName)
        {
            // 1 scene-wide scan / unknown name
            // On snapshot apply
            if (IconSpritesByName.TryGetValue(spriteName, out var cached) && cached != null) return cached;

            Sprite found = null;
            foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
                if (sprite != null && sprite.name == spriteName)
                {
                    found = sprite;
                    break;
                }

            if (found != null) IconSpritesByName[spriteName] = found;
            return found;
        }

        private static string BuildQueueKey(StatusMoodleDefinition definition, Sprite iconSprite, string iconId)
        {
            var iconKey = iconSprite != null ? iconSprite.name : iconId ?? "icon";
            // A multi-stage moodle replaces its own queued entry, surely no one's using two of the same names with different intensities :clueless:
            return iconKey + "|" + definition.Name;
        }

        private static void AddMoodle(MoodleManager manager, StatusMoodleDefinition moodle, bool important)
        {
            if (manager == null || moodle == null || string.IsNullOrWhiteSpace(moodle.Name)) return;
            if (moodle.Important != important) return;

            if (moodle.IconSprite != null)
            {
                var iconKey = "cucorelib.status." + BuildQueueKey(moodle, moodle.IconSprite, null);
                manager.icons[iconKey] = NormalizeIconSprite(moodle.IconSprite);
                ActiveAnimationIdsByIconKey.Remove(iconKey);
                moodle.Icon = iconKey;
            }

            if (string.IsNullOrWhiteSpace(moodle.Icon)) return;

            if (!manager.icons.ContainsKey(moodle.Icon))
            {
                if (WarnedInvalidIconIds.Add(moodle.Icon))
                    CUCoreLibPlugin.Log?.LogWarning("CUCoreLib Moodles: Skipping moodle '" + moodle.Name +
                                                    "' because icon '" + moodle.Icon +
                                                    "' is not registered in MoodleManager.icons.");

                return;
            }

            // Fix intensity
            var backgrounds = manager.backgroundIcons;
            if (backgrounds == null || moodle.Intensity < 0 || moodle.Intensity >= backgrounds.Length)
            {
                if (WarnedInvalidIntensities.Add(moodle.Name + "|" + moodle.Intensity))
                    CUCoreLibPlugin.Log?.LogWarning("CUCoreLib Moodles: Skipping moodle '" + moodle.Name +
                                                    "' because intensity " + moodle.Intensity +
                                                    " is outside the vanilla background icon range.");

                return;
            }

            var originalSideMoodles = manager.sideMoodles;
            manager.sideMoodles = !important;
            try
            {
                manager.AddMoodle(
                    moodle.Intensity,
                    moodle.Icon,
                    moodle.Name,
                    moodle.Description ?? string.Empty,
                    moodle.Critical,
                    moodle.ChippedOnly
                );
            }
            finally
            {
                manager.sideMoodles = originalSideMoodles;
            }
        }

        internal static Sprite NormalizeIconSprite(Sprite iconSprite)
        {
            if (iconSprite == null) return null;

            if (Mathf.Approximately(iconSprite.pixelsPerUnit, VanillaMoodlePixelsPerUnit)) return iconSprite;

            // Preserve intentionally custom PPU choices made by the caller.
            if (!Mathf.Approximately(iconSprite.pixelsPerUnit, AssetLoader.PPU_WORLD) &&
                !Mathf.Approximately(iconSprite.pixelsPerUnit, AssetLoader.PPU_UI)) return iconSprite;

            var instanceId = iconSprite.GetInstanceID();
            if (UiSpriteCache.TryGetValue(instanceId, out var cachedSprite) && cachedSprite != null)
                return cachedSprite;

            var normalizedSprite = Sprite.Create(
                iconSprite.texture,
                iconSprite.rect,
                iconSprite.pivot / iconSprite.rect.size,
                VanillaMoodlePixelsPerUnit,
                0,
                SpriteMeshType.FullRect,
                iconSprite.border);

            normalizedSprite.name = iconSprite.name;
            UiSpriteCache[instanceId] = normalizedSprite;
            return normalizedSprite;
        }

        private static void WarnMissingSpriteMoodle(string moodleName, string key)
        {
            var warningKey = BuildMissingAssetWarningKey(moodleName, key);
            if (!WarnedMissingSpriteMoodles.Add(warningKey)) return;

            CUCoreLibPlugin.Log?.LogWarning("CUCoreLib Moodles: Skipping moodle '" +
                                            (string.IsNullOrWhiteSpace(moodleName) ? "(unnamed moodle)" : moodleName) +
                                            "' because its sprite was null. This usually means the moodle sprite failed to load or does not exist.");
        }

        private static void WarnMissingAnimatedMoodle(string moodleName, string animationId, string key)
        {
            var warningKey = (animationId ?? string.Empty) + "|" + BuildMissingAssetWarningKey(moodleName, key);
            if (!WarnedMissingAnimatedMoodles.Add(warningKey)) return;

            CUCoreLibPlugin.Log?.LogWarning("CUCoreLib Moodles: Skipping moodle '" +
                                            (string.IsNullOrWhiteSpace(moodleName) ? "(unnamed moodle)" : moodleName) +
                                            "' because animation '" + (animationId ?? string.Empty) +
                                            "' was missing or had no valid first frame.");
        }

        private static string BuildMissingAssetWarningKey(string moodleName, string key)
        {
            return (key ?? string.Empty) + "|" + (moodleName ?? string.Empty);
        }

        private interface IBodyMoodleContributor
        {
            StatusMoodleDefinition Build(Body body);
        }

        private interface ILimbMoodleContributor
        {
            StatusMoodleDefinition Build(Limb limb);
        }

        private sealed class BodyMoodleContributor<TStatus> : IBodyMoodleContributor
            where TStatus : BodyStatus, new()
        {
            private readonly Func<Body, TStatus, StatusMoodleDefinition> _buildMoodle;

            public BodyMoodleContributor(Func<Body, TStatus, StatusMoodleDefinition> buildMoodle)
            {
                _buildMoodle = buildMoodle;
            }

            public StatusMoodleDefinition Build(Body body)
            {
                return _buildMoodle(body, body.GetStatus<TStatus>());
            }
        }

        private sealed class LimbMoodleContributor<TStatus> : ILimbMoodleContributor
            where TStatus : LimbStatus, new()
        {
            private readonly Func<Limb, TStatus, StatusMoodleDefinition> _buildMoodle;

            public LimbMoodleContributor(Func<Limb, TStatus, StatusMoodleDefinition> buildMoodle)
            {
                _buildMoodle = buildMoodle;
            }

            public StatusMoodleDefinition Build(Limb limb)
            {
                return _buildMoodle(limb, limb.GetStatus<TStatus>());
            }
        }

        private sealed class QueuedMoodle
        {
            public string AnimationId;
            public StatusMoodleDefinition Definition;
            public float ExpiresAt;
            public string IconId;
            public Sprite IconSprite;
        }
    }
}
