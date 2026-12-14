using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace CUCoreLib.Data
{
    /// <summary>
    /// Extends the vanilla item definition with CUCoreLib-specific fields for custom items.
    /// </summary>
    public class CustomItemInfo : LiquidItemInfo
    {
        private readonly HashSet<CustomItemExplicitField> explicitlySetFields =
            new HashSet<CustomItemExplicitField>();

        /// <summary>
        /// Optional bandage behavior added to the spawned item.
        /// </summary>
        public BandageProperties Bandage;

        /// <summary>
        /// Optional battery behavior added to the spawned item.
        /// </summary>
        public BatteryProperties Battery;

        /// <summary>
        /// Optional container behavior added to the spawned item.
        /// </summary>
        public ContainerProperties Container;

        /// <summary>
        /// Registration-time metadata for mod-defined item behavior.
        /// </summary>
        public Dictionary<string, object> CustomData = new Dictionary<string, object>();

        /// <summary>
        /// Weight at zero condition when <see cref="ItemInfo.scaleWeightWithCondition"/> is enabled. Defaults to <c>0f</c>,
        /// except for liquid containers (capacity or default contents set), which fall back to vanilla's <c>0.1f</c>
        /// empty-container weight. Set a non-zero value to override for any item.
        /// </summary>
        public float scaleConditionToward;

        /// <summary>
        /// Local position offset applied only while the item is held in an inventory hand slot.
        /// </summary>
        public Vector2 VisualOffset;

        /// <summary>
        /// Legacy alias for <see cref="VisualOffset"/>.
        /// </summary>
        public Vector2 HeldSpriteOffset;

        /// <summary>
        /// Inventory/world icon sprite used for the item.
        /// </summary>
        public Sprite Icon;

        /// <summary>
        /// Additional multiplier applied only to inventory icon rendering.
        /// </summary>
        public float InventoryIconScale = 1.0f;

        /// <summary>
        /// Optional registered sprite animation id applied to <see cref="Icon"/>.
        /// </summary>
        public string IconAnimationId;

        /// <summary>
        /// Stable id. Not usually needed, as ItemRegistry.Register already asks for and generates the ID.
        /// </summary>
        public string ID;

        /// <summary>
        /// Optional fixed loot-source overrides. Leave null to use category fallback only.
        /// </summary>
        public DropPool? DropPool;

        /// <summary>
        /// Whether a metamorphic crystal can drop this item. Leave null to default to true, except for items
        /// whose <see cref="ItemInfo.category"/> is "unobtainable", which default to false. Setting
        /// <see cref="DropPool"/> with <see cref="Data.DropPool.MetamorphicCrystal"/> (or <see cref="Data.DropPool.All"/>)
        /// forces the item to drop regardless of this value.
        /// </summary>
        public bool? MetamorphicDrop;

        /// <summary>
        /// Optional loose worldgen spawns per chunk.
        /// </summary>
        public float? WorldSpawnPerChunk;

        /// <summary>
        /// Optional light behavior added to the spawned item.
        /// </summary>
        public LightProperties Light;

        /// <summary>
        /// Optional mask sprite used to render contained liquids on the item sprite.
        /// </summary>
        public Sprite LiquidMask;

        /// <summary>
        /// Optional registered sprite animation id applied to the contained-liquid mask. Its first frame is used as
        /// the normal <see cref="LiquidMask"/> fallback when the animation is unavailable.
        /// </summary>
        public string LiquidMaskAnimationId;

        /// <summary>
        /// Component type names resolved and attached when the item spawns.
        /// </summary>
        public List<string> SpawnComponents = new List<string>();

        /// <summary>
        /// Integer pool-entry weight. Use <see cref="FractionalSpawnFrequency"/> for fractional entries per generation.
        /// </summary>
        public int SpawnFrequency = 1;

        /// <summary>
        /// Fractional pool-entry weight (e.g. 0.2f), rounded once per pool each world generation. Overrides <see cref="SpawnFrequency"/> when set.
        /// </summary>
        public float? FractionalSpawnFrequency;

        /// <summary>
        /// Legacy sprite scale multiplier applied to the held/inventory visuals. Don't use this, use <see cref="SpriteScaleDimensions"/> instead.
        /// </summary>
        public float SpriteScale = 1.0f;

        /// <summary>
        /// Target-dimension scaling helper for the item sprite.
        /// </summary>
        public SpriteScaleDimensions SpriteScaleDimensions;

        /// <summary>
        /// Optional syringe behavior added to the spawned item.
        /// </summary>
        public SyringeProperties Syringe;

        /// <summary>
        /// Optional melee/tool behavior added to the spawned item.
        /// </summary>
        public ToolProperties Tool;

        /// <summary>
        /// Optional vanilla-compatible firearm behavior added to the spawned item.
        /// </summary>
        public GunProperties Gun;

        /// <summary>
        /// Optional extra worn sprites keyed by vanilla limb name. These are spawned as additive wearable visuals while the item is worn.
        /// </summary>
        public Dictionary<string, Sprite> MultiWornSprites = new Dictionary<string, Sprite>();

        /// <summary>
        /// Optional per-limb local offsets for <see cref="MultiWornSprites"/>.
        /// </summary>
        public Dictionary<string, Vector2> MultiWornSpriteOffsets = new Dictionary<string, Vector2>();

        /// <summary>
        /// Sprite shown when the item is worn on a body. Spawns at the desiredWearLimb position initally with <see cref="WornSpriteOffset"/> applied.
        /// </summary>
        public Sprite WornSprite;

        /// <summary>
        /// Optional worn-sprite sorting-order override applied to the primary and secondary worn sprite renderers. Higher values draw on top of lower values.
        /// </summary>
        public int? WearableSortingOrder;

        /// <summary>
        /// Optional registered sprite animation id applied to <see cref="WornSprite"/>.
        /// </summary>
        public string WornSpriteAnimationId;

        /// <summary>
        /// Local position offset applied to the worn sprite.
        /// </summary>
        public Vector2 WornSpriteOffset;

        /// <summary>
        /// Sets the local offset for a multi-worn sprite by limb name.
        /// </summary>
        public CustomItemInfo SetMultiWornSpriteOffset(string desiredWearLimb, Vector2 offset)
        {
            if (string.IsNullOrWhiteSpace(desiredWearLimb)) return this;

            MultiWornSpriteOffsets[desiredWearLimb] = offset;
            return this;
        }

        /// <summary>
        /// Sets the local offset for a uniquely-mapped multi-worn sprite.
        /// </summary>
        public CustomItemInfo SetMultiWornSpriteOffset(Vector2 offset, Sprite wornSprite)
        {
            if (wornSprite == null)
            {
                CUCoreLib.CUCoreLibPlugin.Log?.LogWarning(
                    "SetMultiWornSpriteOffset skipped because no worn sprite was provided. Use the limb-key overload or pass a sprite from MultiWornSprites.");
                return this;
            }

            var matches = MultiWornSprites
                .Where(entry => entry.Value == wornSprite && !string.IsNullOrWhiteSpace(entry.Key))
                .Select(entry => entry.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (matches.Length != 1)
            {
                CUCoreLib.CUCoreLibPlugin.Log?.LogWarning(
                    "SetMultiWornSpriteOffset could not resolve a unique limb for multi-worn sprite '" +
                    wornSprite.name + "'. Configure the offset by limb key instead.");
                return this;
            }

            MultiWornSpriteOffsets[matches[0]] = offset;
            return this;
        }

        /// <summary>
        /// Adds a spawn-time MonoBehaviour attachment using the runtime type of <typeparamref name="T"/>.
        /// </summary>
        public CustomItemInfo AddSpawnComponent<T>() where T : MonoBehaviour
        {
            return AddSpawnComponent(typeof(T));
        }

        /// <summary>
        /// Adds a spawn-time MonoBehaviour attachment using a runtime-resolvable assembly-qualified type name.
        /// </summary>
        public CustomItemInfo AddSpawnComponent(Type componentType)
        {
            if (componentType == null)
            {
                CUCoreLib.CUCoreLibPlugin.Log?.LogWarning(
                    "AddSpawnComponent skipped because no component type was provided.");
                return this;
            }

            if (!typeof(MonoBehaviour).IsAssignableFrom(componentType))
            {
                CUCoreLib.CUCoreLibPlugin.Log?.LogWarning(
                    "AddSpawnComponent skipped because type '" + componentType.FullName +
                    "' is not a MonoBehaviour.");
                return this;
            }

            var assemblyQualifiedName = componentType.AssemblyQualifiedName;
            if (string.IsNullOrWhiteSpace(assemblyQualifiedName))
            {
                CUCoreLib.CUCoreLibPlugin.Log?.LogWarning(
                    "AddSpawnComponent skipped because type '" + componentType.FullName +
                    "' does not have an assembly-qualified name.");
                return this;
            }

            if (!SpawnComponents.Contains(assemblyQualifiedName, StringComparer.Ordinal))
                SpawnComponents.Add(assemblyQualifiedName);

            return this;
        }

        /// <summary>
        /// Adds multiple spawn-time MonoBehaviour attachments using runtime-resolvable assembly-qualified type names.
        /// </summary>
        public CustomItemInfo AddSpawnComponents(params Type[] componentTypes)
        {
            if (componentTypes == null || componentTypes.Length == 0) return this;

            foreach (var componentType in componentTypes)
                AddSpawnComponent(componentType);

            return this;
        }

        /// <summary>
        /// Tracks an explicit assignment to the vanilla usable flag so later defaulting logic does not overwrite it.
        /// </summary>
        public new bool usable
        {
            get => base.usable;
            set
            {
                base.usable = value;
                explicitlySetFields.Add(CustomItemExplicitField.Usable);
            }
        }
        /// <summary>
        /// Tracks an explicit assignment to the vanilla limb-usable flag so later defaulting logic does not overwrite it.
        /// </summary>
        public new bool usableOnLimb
        {
            get => base.usableOnLimb;
            set
            {
                base.usableOnLimb = value;
                explicitlySetFields.Add(CustomItemExplicitField.UsableOnLimb);
            }
        }
        /// <summary>
        /// Tracks an explicit assignment to the vanilla left-click usable flag so later defaulting logic does not overwrite it.
        /// </summary>
        public new bool usableWithLMB
        {
            get => base.usableWithLMB;
            set
            {
                base.usableWithLMB = value;
                explicitlySetFields.Add(CustomItemExplicitField.UsableWithLmb);
            }
        }
        /// <summary>
        /// Tracks an explicit assignment to the vanilla zero-condition destruction flag so later defaulting logic does not overwrite it.
        /// </summary>
        public new bool destroyAtZeroCondition
        {
            get => base.destroyAtZeroCondition;
            set
            {
                base.destroyAtZeroCondition = value;
                explicitlySetFields.Add(CustomItemExplicitField.DestroyAtZeroCondition);
            }
        }

        /// <summary>
        /// Tracks an explicit assignment to the vanilla wearable flag so later defaulting logic does not overwrite it.
        /// </summary>
        public new bool wearable
        {
            get => base.wearable;
            set
            {
                base.wearable = value;
                explicitlySetFields.Add(CustomItemExplicitField.Wearable);
            }
        }

        internal bool WasExplicitlySet(CustomItemExplicitField field)
        {
            return explicitlySetFields.Contains(field);
        }

        internal void SetDefault(CustomItemExplicitField field, bool value)
        {
            switch (field)
            {
                case CustomItemExplicitField.Usable:
                    base.usable = value;
                    break;
                case CustomItemExplicitField.UsableOnLimb:
                    base.usableOnLimb = value;
                    break;
                case CustomItemExplicitField.UsableWithLmb:
                    base.usableWithLMB = value;
                    break;
                case CustomItemExplicitField.DestroyAtZeroCondition:
                    base.destroyAtZeroCondition = value;
                    break;
                case CustomItemExplicitField.Wearable:
                    base.wearable = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(field), field, null);
            }
        }
    }

    internal enum CustomItemExplicitField
    {
        Usable,
        UsableOnLimb,
        UsableWithLmb,
        DestroyAtZeroCondition,
        Wearable
    }

    /// <summary>
    /// Target sprite dimensions used to resize the item's sprite.
    /// </summary>
    [Serializable]
    public struct SpriteScaleDimensions
    {
        /// <summary>
        /// Desired sprite width in pixels.
        /// </summary>
        public float Width;

        /// <summary>
        /// Desired sprite height in pixels.
        /// </summary>
        public float Height;

        /// <summary>
        /// When true, scale up until the first width or height target is met instead of requiring both.
        /// </summary>
        public bool ExpandToFirstMetCondition;

        /// <summary>
        /// Creates a dimension-based scaling rule for the item sprite.
        /// </summary>
        public SpriteScaleDimensions(float width, float height, bool expandToFirstMetCondition = false)
        {
            Width = width;
            Height = height;
            ExpandToFirstMetCondition = expandToFirstMetCondition;
        }

        /// <summary>
        /// Returns true when both width and height have positive configured values.
        /// </summary>
        public bool IsConfigured => Width > 0f && Height > 0f;

        /// <summary>
        /// Creates a configured scale target from a width and height tuple.
        /// </summary>
        public static implicit operator SpriteScaleDimensions((float width, float height) value)
        {
            return new SpriteScaleDimensions(value.width, value.height);
        }

        /// <summary>
        /// Creates a configured scale target from a width, height, and expansion-mode tuple.
        /// </summary>
        public static implicit operator SpriteScaleDimensions(
            (float width, float height, bool expandToFirstMetCondition) value)
        {
            return new SpriteScaleDimensions(value.width, value.height, value.expandToFirstMetCondition);
        }
    }

    /// <summary>
    /// Container capacity and encumbrance behavior applied to an item.
    /// </summary>
    [Serializable]
    public class ContainerProperties
    {
        /// <summary>
        /// Maximum total stored weight of container.
        /// </summary>
        public float Capacity = 10f;

        /// <summary>
        /// Maximum weight allowed for a single item.
        /// </summary>
        public float MaxWeightPerItem = 5f;

        /// <summary>
        /// Encumbrance multiplier applied to contained items. 1.0 = normal, 0.5 = half, 2.0 = double.
        /// </summary>
        public float EncumbranceReduction = 1.0f;

        /// <summary>
        /// Whether contained items remain visually visible while inside the container.
        /// </summary>
        public bool ItemsVisible = false;

        /// <summary>
        /// Optional item-tag restriction list for what the container accepts.
        /// </summary>
        public string[] TagRestriction = new string[0];
    }

    /// <summary>
    /// Battery defaults applied to battery-backed items.
    /// </summary>
    [Serializable]
    public class BatteryProperties
    {
        /// <summary>
        /// Legacy compatibility field kept so older mods do not break. Ignored at runtime; battery capacity is now derived from <see cref="Preset"/>.
        /// </summary>
        public float MaxCharge = 100f;

        /// <summary>
        /// Initial battery charge when the item spawns. Values from 0 to 1 are treated as a percentage of the preset max charge; higher values are treated as absolute charge. Leave below zero to use the preset's full default charge.
        /// </summary>
        public float StartCharge = -1f;

        /// <summary>
        /// Battery preset used to configure the item.
        /// </summary>
        public BatteryItem.BatteryPreset Preset = BatteryItem.BatteryPreset.Medium;

        /// <summary>
        /// Legacy compatibility field kept so older mods do not break. Ignored at runtime; the inserted battery type is now derived from <see cref="Preset"/>.
        /// </summary>
        public string BatteryType = "mediumbattery";

        /// <summary>
        /// Whether the item should spawn with a battery inserted.
        /// </summary>
        public bool SpawnWithBattery = true;
    }

    /// <summary>
    /// Light component settings applied to custom light-emitting items.
    /// </summary>
    [Serializable]
    public class LightProperties
    {
        /// <summary>
        /// Light intensity.
        /// </summary>
        /// <remarks>
        /// Flashlight: 1f
        /// </remarks>
        public float Intensity = 0.75f;

        /// <summary>
        /// Light color tint.
        /// </summary>
        public Color Color = Color.white;

        /// <summary>
        /// Controls radial falloff for the light, including point/cone lights. 0 is sharp and 1 is soft.
        /// For cone-edge softness, set PointLightInnerAngle below PointLightOuterAngle.
        /// </summary>
        /// <remarks>
        /// Area lights: 0.8-0.95f<br/>
        /// Flashlight: 0.5f
        /// </remarks>
        public float FalloffIntensity = 0.5f;

        /// <summary>
        /// How much the light simulates passing through air, null disables volumetric lighting.
        /// </summary>
        /// <remarks>
        /// Area lights: null<br/>
        /// Flashlights: 0.03f
        /// </remarks>
        public float? VolumeIntensity = null;

        /// <summary>
        /// Outer radius for point/2D light falloff.
        /// </summary>
        /// <remarks>
        /// Flashlight: 50f
        /// </remarks>
        public float PointLightOuterRadius = 7.5f;

        /// <summary>
        /// Inner radius for point/2D light falloff.
        /// </summary>
        /// <remarks>
        /// Flashlight: 0f
        /// </remarks>
        public float PointLightInnerRadius;

        /// <summary>
        /// Outer cone angle for point lights.
        /// </summary>
        /// <remarks>
        /// Flashlight: 107.41065f
        /// </remarks>
        public float PointLightOuterAngle = 360f;

        /// <summary>
        /// Inner cone angle for point lights.
        /// </summary>
        /// <remarks>
        /// Flashlight: 43.101143f
        /// </remarks>
        public float PointLightInnerAngle = 360f;

        /// <summary>
        /// Underlying Unity light shape used for the spawned light.
        /// </summary>
        public CustomLightType LightType = CustomLightType.Point;

        /// <summary>
        /// Local Z-axis rotation, in degrees, applied to the spawned light.
        /// </summary>
        public float Rotation;

        /// <summary>
        /// Local offset applied to the spawned light.
        /// </summary>
        public Vector2 Offset = Vector2.zero;

        /// <summary>
        /// Whether or not the item starts lit.
        /// </summary>
        public bool Enabled = true;

        /// <summary>
        /// Whether a light item helper component should be added automatically.
        /// </summary>
        /// <remarks>
        /// <![CDATA[
        /// Reaching the Light2D on a registered item:
        ///
        ///   Always works:
        ///     item.GetComponentsInChildren<Light2D>()
        ///
        ///   Only when AddLightItem is true:
        ///     item.GetComponent<LightItem>().light
        ///
        ///   Only when CUCoreLib created the light itself (see Enabled):
        ///     item.transform.Find("CustomLight").GetComponent<Light2D>()
        ///
        ///   Unsafe, template dependent:
        ///     item.transform.GetChild(0).GetComponent<Light2D>()
        /// ]]>
        /// </remarks>
        public bool AddLightItem = true;
    }

    /// <summary>
    /// Supported Unity 2D light shapes for <see cref="LightProperties"/>.
    /// </summary>
    public enum CustomLightType
    {
        /// <summary>
        /// Uses a parametric 2D light shape.
        /// </summary>
        Parametric = 0,
        /// <summary>
        /// Uses a freeform 2D light shape.
        /// </summary>
        Freeform = 1,
        /// <summary>
        /// Uses a sprite-shaped 2D light.
        /// </summary>
        Sprite = 2,
        /// <summary>
        /// Uses a point light.
        /// </summary>
        Point = 3,
        /// <summary>
        /// Uses a global light.
        /// </summary>
        Global = 4
    }

    /// <summary>
    /// Melee/tool behavior applied to a custom item.
    /// </summary>
    [Serializable]
    public class ToolProperties
    {
        /// <summary>
        /// Damage dealt to enemies and traders.
        /// </summary>
        public float Damage = 25f;

        /// <summary>
        /// Damage dealt to structures and tiles.
        /// </summary>
        public float StructuralDamage = 25f;

        /// <summary>
        /// Multiplier applied to the vanilla attack cooldown.
        /// </summary>
        public float AttackCooldownMultiplier = 0.66f;

        /// <summary>
        /// Maximum hit distance.
        /// </summary>
        public float Distance = 2.5f;

        /// <summary>
        /// Knockback force applied on hit.
        /// </summary>
        public float KnockBack = 270f;

        /// <summary>
        /// Base cooldown between uses.
        /// </summary>
        public float Cooldown = 0.35f;

        /// <summary>
        /// Animator trigger or state name used for attacks. Not recommended to change unless you know what you're doing.
        /// </summary>
        public string AttackAnimation = "SwingAnim";

        /// <summary>
        /// Stamina consumed per attack.
        /// </summary>
        public float StaminaUse = 0.5f;

        /// <summary>
        /// Enables piercing hits.
        /// </summary>
        public bool Piercing;

        /// <summary>
        /// Swing sounds randomly used when attacking.
        /// </summary>
        public string[] SwingSounds = { "BSSwing1", "BSSwing2", "BSSwing3", "BSSwing4" };

        /// <summary>
        /// Playback volume for swing sounds.
        /// </summary>
        public float Volume = 0.5f;

        /// <summary>
        /// Visual swing rotation amount.
        /// </summary>
        public float RotateAmount = 15.5f;

        /// <summary>
        /// Enables physical swing hit logic. (Set false for drills and other non-physical swinging tools).
        /// </summary>
        public bool PhysicalSwing = true;

        /// <summary>
        /// Plays the attack animation when attacking.
        /// </summary>
        public bool DoAttackAnimation = true;

        /// <summary>
        /// Enables the vanilla extra-damage-vs-metal behavior.
        /// </summary>
        public bool MetalMoreDamage;

        /// <summary>
        /// Tool condition/battery lost per successful hit.
        /// </summary>
        public float ConditionLossOnHit = 0.02f;

        /// <param name = "PassState">
        /// A object reference(T**) to send to a AfterAttackDele delegate.
        /// </param>
        /// <param name = "attackinfo">
        /// The AttackInfo class that Tool uses, this resets.
        /// </param>
        /// <param name = "body">
        /// The player that the item belongs to.
        /// </param>
        /// <param name = "item">
        /// The item that Tool belongs to.
        /// </param>
        /// <returns>
        /// Boolean that determines if the rest of `Tool::useAction` runs.
        /// </returns>
        public delegate bool BeforeAttackDele(ref object PassState, AttackInfo attackinfo, Body body, Item item);
        /// <param name = "PassState">
        /// A object reference(T**) from a BeforeAttackDele delegate.
        /// </param>
        // Warns about undocumented args.
        #pragma warning disable CS1573
        public delegate void AfterAttackDele(ref object PassState, AttackInfo attackinfo, Body body, Item item);
        #pragma warning restore CS1573

        /// <summary>
        /// A boolean function that is called before the attack happens.
        /// </summary>
        /// <remarks>
        /// Exists because some people would rather write a harmony prefix to change the damage of the attack rather than use `ItemInfo::useAction` directly with `Body::Attack` in a if statement,<br/>
        /// if you are reading this, you now know there is a better way of doing this and may now instead use that instead of making two plus one functions to do the same thing.
        /// </remarks>
        [JsonIgnore]
        public BeforeAttackDele BeforeAttack = null;

        /// <summary>
        /// A void function that is called after the attack happens.
        /// </summary>
        [JsonIgnore]
        public AfterAttackDele AfterAttack = null;
    }

    /// <summary>
    /// Vanilla GunScript configuration applied to a pistol-based custom firearm. Nullable fields keep
    /// the pistol's defaults when an author does not override a value.
    /// </summary>
    [Serializable]
    public class GunProperties
    {
        public GunScript.AmmoType? AmmoType;
        public GunScript.FiringMode? FiringMode;
        public GunScript.FeedType? FeedType;
        public int? MagCapacity;
        public float? KnockBack;
        public float? StructureDamage;
        public float? AnimalDamage;
        public float? Loudness;
        public float? DesiredGasTime;
        public int? ShotsPerFire;
        public float? VerticalSpread;
        public float? ConditionLossPerShot;

        /// <summary>
        /// Optional custom firing audio. Null keeps the vanilla pistol clip.
        /// </summary>
        public AudioClip FireSound;

        /// <summary>
        /// Optional custom rack audio. Null keeps the vanilla pistol clip.
        /// </summary>
        public AudioClip CustomRack;

        /// <summary>
        /// Optional custom unrack audio. Null keeps the vanilla pistol clip.
        /// </summary>
        public AudioClip CustomUnrack;

        /// <summary>
        /// Optional normal-state sprite. When omitted, the item icon is used.
        /// </summary>
        public Sprite NormalSprite;

        /// <summary>
        /// Optional racked-state sprite. When omitted, the icon is used when available.
        /// </summary>
        public Sprite RackedSprite;

        /// <summary>
        /// Optional normal-state sprite used without a magazine. When omitted, the icon is used when available.
        /// </summary>
        public Sprite NormalSpriteNoMag;

        /// <summary>
        /// Optional racked-state sprite used without a magazine. When omitted, the icon is used when available.
        /// </summary>
        public Sprite RackedSpriteNoMag;

        /// <summary>
        /// Local offset for the vanilla barrel transform.
        /// </summary>
        public Vector2? BarrelOffset;

        /// <summary>
        /// Local offset for the vanilla muzzle-particle transform.
        /// </summary>
        public Vector2? MuzzleOffset;

        /// <summary>
        /// Whether the pistol template's laser sight is shown. False to remove.
        /// </summary>
        public bool? LaserSight;

        /// <summary>
        /// Optional laser sight (or any child) sprite.
        /// </summary>
        public Sprite LaserSprite;

        /// <summary>
        /// Optional laser sight tint. Null for vanilla.
        /// </summary>
        public Color? LaserColor;

        /// <summary>
        /// Local offset for the laser sight transform.
        /// </summary>
        public Vector2? LaserOffset;

        /// <summary>
        /// Whether firing emits the muzzle flash particle. False to remove.
        /// </summary>
        public bool? MuzzleFlash;

        /// <summary>
        /// Optional muzzle flash colour.
        /// </summary>
        public Color? MuzzleFlashColor;

        /// <summary>
        /// Optional muzzle flash particle size.
        /// </summary>
        public float? MuzzleFlashSize;

        /// <summary>
        /// Optional muzzle flash lifetime in seconds. Vanilla pistol is 0.08.
        /// </summary>
        public float? MuzzleFlashLifetime;

        /// <summary>
        /// Multiplier on the vanilla jam chance (which scales with condition and wetness).
        /// </summary>
        public float? JamChanceMultiplier;

        /// <summary>
        /// Fixed jam chance (0-1) that replaces the vanilla condition/wetness formula. Applied before
        /// <see cref="JamChanceMultiplier"/>.
        /// </summary>
        public float? JamChanceOverride;

        /// <param name = "info">
        /// The shot about to be traced. Edit it in place (pos, dir, damage, forceHead, ...).
        /// </param>
        /// <param name = "gun">
        /// The GunScript firing the shot.
        /// </param>
        /// <param name = "body">
        /// The player holding the gun.
        /// </param>
        /// <param name = "shotIndex">
        /// Index of this pellet within the current trigger pull (0 to ShotsPerFire - 1).
        /// </param>
        public delegate void ModifyShotDele(FireInfo info, GunScript gun, Body body, int shotIndex);

        /// <summary>
        /// Called for every pellet the gun fires, before it is traced, to edit its FireInfo.
        /// </summary>
        [JsonIgnore]
        public ModifyShotDele ModifyShot = null;

        /// <param name = "PassState">
        /// A object reference(T**) to send to a AfterAttackDele delegate.
        /// </param>
        /// <param name = "guninfo">
        /// The GunScript that Gun uses, this doesn't reset.
        /// </param>
        /// <param name = "body">
        /// The player that the item belongs to.
        /// </param>
        /// <param name = "item">
        /// The item that Gun belongs to.
        /// </param>
        /// <returns>
        /// Boolean that determines if the rest of `Gun::useAction` runs.
        /// </returns>
        public delegate bool BeforeAttackDele(ref object PassState, GunScript guninfo, Body body, Item item);
        /// <param name = "PassState">
        /// A object reference(T**) from a BeforeAttackDele delegate.
        /// </param>
        // Warns about undocumented args.
        #pragma warning disable CS1573
        public delegate void AfterAttackDele(ref object PassState, GunScript guninfo, Body body, Item item);
        #pragma warning restore CS1573

        /// <summary>
        /// A boolean function that is called before the gunshot happens.
        /// </summary>
        [JsonIgnore]
        public BeforeAttackDele BeforeAttack = null;

        /// <summary>
        /// A void function that is called after the gunshot happens.
        /// </summary>
        [JsonIgnore]
        public AfterAttackDele AfterAttack = null;
    }

    /// <summary>
    /// Bandage minigame behavior applied to a custom item.
    /// </summary>
    [Serializable]
    public class BandageProperties
    {
        /// <summary>
        /// Overall effectiveness score used by bandage logic. Higher = more healing with less rotation needed. Vanilla bandages go up to 12f.
        /// </summary>
        public float Effectiveness = 8f;

        /// <summary>
        /// Skin healing applied by the bandage. Flat.
        /// </summary>
        public float SkinHealAmount = 8f;

        /// <summary>
        /// Bleed amount healing applied by the bandage, over a few seconds. Flat.
        /// </summary>
        public float BandageSlowAmount = 18f;

        /// <summary>
        /// Pain reduction applied by the bandage.
        /// </summary>
        public float PainReduction = 40f;

        /// <summary>
        /// Fracture timer reduction applied by the bandage. Flat.
        /// </summary>
        public float BoneHealTimerReduction = 5f;

        /// <summary>
        /// Dislocation timer reduction applied by the bandage. Flat.
        /// </summary>
        public float DislocationTimerReduction = 5f;

        /// <summary>
        /// Muscle healing applied by the bandage, at 1 muscle health per second (like the vanilla bruise kit, which uses 140). Flat. 0 = no muscle healing.
        /// </summary>
        public float MuscleHealAmount = 0f;

        /// <summary>
        /// Minigame color used by the bandaging UI's bandage.
        /// </summary>
        public Color MinigameColor = new Color(0.9f, 0.9f, 0.9f);

        /// <summary>
        /// Whether to auto-create the wrapped bandage sprite variant.
        /// </summary>
        public bool CreateWrapSprite = true;

        /// <summary>
        /// Resource path for the wrap sprite. If just changing a color, use <see cref="WrapSpriteColor"/> instead of creating/using a new sprite.
        /// </summary>
        public string WrapSpritePath = "Special/bandageWrap";

        /// <summary>
        /// Tint applied to the wrap sprite.
        /// </summary>
        public Color WrapSpriteColor = Color.white;
    }

    /// <summary>
    /// Syringe and liquid-container behavior applied to a custom item.
    /// </summary>
    [Serializable]
    public class SyringeProperties
    {
        /// <summary>
        /// Maximum amount of liquid the container can hold.
        /// </summary>
        public float Capacity = 100f;

        /// <summary>
        /// Automatically fills the syringe from the environment when supported.
        /// </summary>
        public bool AutoFill;

        /// <summary>
        /// Amount consumed by a full use.
        /// </summary>
        public float AmountPerFullUse = 100f;

        /// <summary>
        /// Uses the average contained liquid color for syringe visuals.
        /// </summary>
        public bool UseAverageColor = true;

        /// <summary>
        /// Color used by syringe minigame UI for the liquid in the syringe.
        /// </summary>
        public Color MinigameColor = Color.white;

        /// <summary>
        /// Starting liquid contents added when the item spawns.
        /// </summary>
        public List<LiquidStack> DefaultContents = new List<LiquidStack>();
    }
}
