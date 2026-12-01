using System;
using UnityEngine;

namespace CUCoreLib.Data
{
    public enum LiquidTileVisualMode
    {
        ExistingLiquidPlusTint = 0,
        Material = 1,
        Sprite = 2,
        HighResImageGenerated = 3
    }

    public sealed class LiquidTileTouchContext
    {
        public Vector2Int BlockPosition;
        public Vector2 WorldPosition;
        public byte WorldByte;
        public float DeltaTime;
        public bool Entered;
        public bool Exited;
        public bool InWater;
    }

    public readonly struct LiquidTileTexture
    {
        public readonly string Path;
        public readonly Texture2D Image;

        private LiquidTileTexture(string path, Texture2D image)
        {
            Path = path;
            Image = image;
        }

        public static implicit operator LiquidTileTexture(string path) => new LiquidTileTexture(path, null);
        public static implicit operator LiquidTileTexture(Texture2D image) => new LiquidTileTexture(null, image);
        public static implicit operator LiquidTileTexture(Sprite sprite) => new LiquidTileTexture(null, sprite != null ? sprite.texture : null);

        public override string ToString() => Image != null ? Image.name : Path;
    }

    public class CustomLiquidTileInfo
    {
        public string LiquidId;
        public float Buoyancy = 0.6f;
        public float Drag = 0.915f;
        public bool PushBodies = true;
        public float WetnessPerSecond = 20f;
        public float TemperaturePerSecond;
        public float SicknessPerSecond;
        public float DirtynessPerSecond;
        public float DisinfectPerSecond;
        public float SlipPerSecond;
        public float RagdollBarDrainPerSecond;
        public LiquidTileVisualMode VisualMode = LiquidTileVisualMode.ExistingLiquidPlusTint;
        public byte ExistingVisualLiquidByte = 1;
        public Color Tint = Color.white;
        public LiquidTileTexture Texture;
        public float Opacity = 0.7f;
        public Material VisualMaterial;
        public Sprite VisualSprite;
        public Texture2D HighResImage;
        internal Texture2D SurfaceTexture;
        internal Material SurfaceMaterial;
        internal bool SurfaceMaterialAttempted;
        internal string LoadedTexturePath;
        internal System.Reflection.Assembly TextureAssembly;
        public float SpawnAmount;
        public int SpawnLayers = -1;
        public int MaxFloodFill = 128;
        public bool ConsumeOnDrink = true;
        public bool ConsumeOnFill = true;
        public string FillLiquidId;
        public LiquidType.OnDrink OnDrinkOverride;
        public Action<Body, LiquidTileTouchContext> OnTouch;
        public Action<Body, LiquidTileTouchContext> OnEnter;
        public Action<Body, LiquidTileTouchContext> OnExit;
    }
}
