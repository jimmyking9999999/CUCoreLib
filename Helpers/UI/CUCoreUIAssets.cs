using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    internal static class CUCoreUIAssets
    {
        // Vanilla UI prefabs
        private static readonly string[] UiPrefabs =
        {
            "special/SettingsMenu", "special/GameSettingFloat", "special/GameSettingDropdown", "special/TraderItemPanel",
            "special/RecipeBox", "special/VolumeWarning", "special/GlobalDark"
        };

        private static readonly Dictionary<string, Sprite> GameSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> CustomSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly HashSet<string> Missing = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, TMP_FontAsset> Fonts = new Dictionary<string, TMP_FontAsset>(StringComparer.Ordinal);
        private static bool prefabsLoaded;
        private static int indexedFrame = -1;

        public static Sprite GameSprite(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (GameSprites.TryGetValue(name, out var cached) && cached != null) return cached;

            IndexLoadedSprites();
            if (GameSprites.TryGetValue(name, out cached) && cached != null) return cached;

            if (!prefabsLoaded)
            {
                prefabsLoaded = true;
                foreach (var path in UiPrefabs) Resources.Load<GameObject>(path);
                indexedFrame = -1;
                IndexLoadedSprites();
                if (GameSprites.TryGetValue(name, out cached) && cached != null) return cached;
            }

            if (Missing.Add(name))
                CUCoreLibPlugin.Log.LogWarning($"UI Game sprite '{name}' is not loaded! Use embed:/file: for mod images.");
            return null;
        }

        private static void IndexLoadedSprites()
        {
            if (indexedFrame == Time.frameCount) return;
            indexedFrame = Time.frameCount;
            foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (sprite == null || sprite.texture == null || string.IsNullOrEmpty(sprite.name)) continue;
                if (!GameSprites.TryGetValue(sprite.name, out var existing) || existing == null)
                    GameSprites[sprite.name] = sprite;
            }
        }

        public static Sprite Resolve(string spec, float[] border, float ppu, Assembly modAssembly)
        {
            if (string.IsNullOrEmpty(spec)) return null;

            if (spec.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                spec.StartsWith("embed:", StringComparison.OrdinalIgnoreCase) ||
                spec.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                var key = (modAssembly?.FullName ?? "") + "|" + Hash(spec) + "|" + string.Join(",", border ?? new float[0]) + "|" + ppu;
                if (CustomSprites.TryGetValue(key, out var cached) && cached != null) return cached;
                var texture = LoadCustomTexture(spec, modAssembly);
                if (texture == null) return null;
                var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f),
                    Mathf.Max(1f, ppu), 0, SpriteMeshType.FullRect, Border(border));
                sprite.name = "CUCoreUI." + Path.GetFileNameWithoutExtension(spec.Length > 64 ? "image" : spec);
                CustomSprites[key] = sprite;
                return sprite;
            }

            if (spec.StartsWith("res:", StringComparison.OrdinalIgnoreCase))
            {
                var sprite = Resources.Load<Sprite>(spec.Substring(4));
                if (sprite == null && Missing.Add(spec))
                    CUCoreLibPlugin.Log.LogWarning($"Resources sprite '{spec.Substring(4)}' not found.");
                return sprite;
            }

            return GameSprite(spec.StartsWith("game:", StringComparison.OrdinalIgnoreCase) ? spec.Substring(5) : spec);
        }

        private static Texture2D LoadCustomTexture(string spec, Assembly modAssembly)
        {
            byte[] bytes = null;
            try
            {
                if (spec.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    var comma = spec.IndexOf(',');
                    bytes = Convert.FromBase64String(comma >= 0 ? spec.Substring(comma + 1) : spec);
                }
                else if (spec.StartsWith("embed:", StringComparison.OrdinalIgnoreCase))
                {
                    using (var stream = AssetLoader.LoadEmbeddedStream(spec.Substring(6), modAssembly, "sprite"))
                    {
                        if (stream == null) return null;
                        using (var memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            bytes = memory.ToArray();
                        }
                    }
                }
                else
                {
                    var relative = spec.Substring(5);
                    var folder = modAssembly != null ? Path.GetDirectoryName(modAssembly.Location) : null;
                    var path = Path.IsPathRooted(relative) || string.IsNullOrEmpty(folder) ? relative : Path.Combine(folder, relative);
                    if (!File.Exists(path))
                    {
                        CUCoreLibPlugin.Log.LogWarning($"UI Image file not found: {path}");
                        return null;
                    }
                    bytes = File.ReadAllBytes(path);
                }
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log.LogWarning($"UI Could not read image '{Shorten(spec)}': {ex.Message}");
                return null;
            }

            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            if (bytes != null && ImageConversion.LoadImage(texture, bytes)) return texture;
            CUCoreLibPlugin.Log.LogWarning($"'{Shorten(spec)}' is not a PNG/JPG image.");
            return null;
        }

        private static Vector4 Border(float[] b)
        {
            return b != null && b.Length >= 4 ? new Vector4(b[0], b[1], b[2], b[3]) : Vector4.zero;
        }

        private static string Hash(string value)
        {
            return value.Length <= 128 ? value : value.Length + ":" + value.GetHashCode().ToString("X8") + value.Substring(value.Length - 32);
        }

        private static string Shorten(string value)
        {
            return value.Length > 48 ? value.Substring(0, 48) + "..." : value;
        }

        // TODO maybe add epda, or dune/milky/expy if feeling spicy
        public static TMP_FontAsset Font(string id)
        {
            var name = id == "sdf" ? "Retro Gaming SDF" : id == "liberation" ? "LiberationSans SDF" : "Retro GamingPix";
            if (Fonts.TryGetValue(name, out var cached) && cached != null) return cached;
            foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (font != null && font.name == name)
                {
                    Fonts[name] = font;
                    return font;
                }
            }

            return TMP_Settings.defaultFontAsset;
        }

        public static Color Color(string html, Color fallback)
        {
            return !string.IsNullOrEmpty(html) && ColorUtility.TryParseHtmlString(html, out var color) ? color : fallback;
        }

        public static Image.Type ImageType(string type)
        {
            switch (type)
            {
                case "sliced": return Image.Type.Sliced;
                case "tiled": return Image.Type.Tiled;
                case "filled": return Image.Type.Filled;
                default: return Image.Type.Simple;
            }
        }

        public static TextAlignmentOptions Alignment(string align)
        {
            switch (align)
            {
                case "TopLeft": return TextAlignmentOptions.TopLeft;
                case "Top": return TextAlignmentOptions.Top;
                case "TopRight": return TextAlignmentOptions.TopRight;
                case "Left": return TextAlignmentOptions.Left;
                case "Right": return TextAlignmentOptions.Right;
                case "BottomLeft": return TextAlignmentOptions.BottomLeft;
                case "Bottom": return TextAlignmentOptions.Bottom;
                case "BottomRight": return TextAlignmentOptions.BottomRight;
                default: return TextAlignmentOptions.Center;
            }
        }

        public static TextAnchor Anchor(string align)
        {
            switch (align)
            {
                case "TopLeft": return TextAnchor.UpperLeft;
                case "Top": return TextAnchor.UpperCenter;
                case "TopRight": return TextAnchor.UpperRight;
                case "Left": return TextAnchor.MiddleLeft;
                case "Right": return TextAnchor.MiddleRight;
                case "BottomLeft": return TextAnchor.LowerLeft;
                case "Bottom": return TextAnchor.LowerCenter;
                case "BottomRight": return TextAnchor.LowerRight;
                default: return TextAnchor.MiddleCenter;
            }
        }
    }
}
