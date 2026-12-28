using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using CUCoreLib.ContentReload;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    /// <summary>
    /// Builds in-game-looking menus from CUCoreUI layout JSON (made in the CUCoreLib UI Builder).
    /// <code>
    /// screen = CUCoreUI.Open(CUCoreUI.LoadEmbedded("MyMenu.cclui.json"), this);
    /// </code>
    /// </summary>
    public static class CUCoreUI
    {
        private static readonly List<CUCoreUIScreen> Screens = new List<CUCoreUIScreen>();
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            NullValueHandling = NullValueHandling.Ignore
        };

        public static IReadOnlyList<CUCoreUIScreen> OpenScreens => Screens;

        public static bool IsTyping
        {
            get
            {
                var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                if (selected == null || !selected.TryGetComponent(out TMP_InputField input) || !input.isFocused) return false;
                return selected.GetComponentInParent<CUCoreUIScreenBehaviour>() != null;
            }
        }

        public static CUCoreUIDocument Parse(string json)
        {
            var document = ParseDocument(json);
            if (document != null) RegisterLocales(document, ResolveOwnerId(null));
            return document;
        }

        private static CUCoreUIDocument ParseDocument(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var document = JsonConvert.DeserializeObject<CUCoreUIDocument>(json, JsonSettings);
                if (document == null || document.elements == null)
                {
                    CUCoreLibPlugin.Log.LogWarning("UI Layout JSON has no elements. Invalid or malformed json?");
                    return null;
                }

                //if (document.version != 2)
                    //CUCoreLibPlugin.Log.LogWarning($"CUCoreUI has got a version change, you may want to update via the webapp.");
                return document;
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log.LogWarning($"CUCoreUI Could not parse layout JSON: {ex.Message}");
                return null;
            }
        }

        internal static void RegisterPluginLayoutLocales(string ownerId = null)
        {
            foreach (var pluginInfo in Chainloader.PluginInfos.Values)
            {
                var guid = pluginInfo?.Metadata?.GUID;
                if (string.IsNullOrWhiteSpace(guid)) continue;
                if (!string.IsNullOrWhiteSpace(ownerId) &&
                    !string.Equals(guid, ownerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var assembly = pluginInfo.Instance?.GetType().Assembly;
                if (assembly != null && assembly != typeof(CUCoreLibPlugin).Assembly)
                    RegisterAssemblyLayoutLocales(assembly, guid);

                if (!string.IsNullOrWhiteSpace(pluginInfo.Location))
                    RegisterFolderLayoutLocales(Path.GetDirectoryName(pluginInfo.Location), guid);
            }
        }

        internal static void RegisterLocales(CUCoreUIDocument document, string ownerId = null)
        {
            if (document?.elements == null) return;
            using (string.IsNullOrWhiteSpace(ownerId) ? null : LocaleRegistry.BeginOwnerRegistration(ownerId))
                RegisterElementLocales(document.elements);
        }

        internal static string ResolveOwnerId(object host)
        {
            var ambient = ContentReloadSession.ResolveAmbientOwnerId();
            if (!string.IsNullOrWhiteSpace(ambient)) return ambient;

            var assembly = host?.GetType().Assembly;
            if (assembly == null || assembly == typeof(CUCoreLibPlugin).Assembly) return null;

            try
            {
                var location = assembly.Location;
                if (string.IsNullOrWhiteSpace(location)) return null;
                foreach (var pluginInfo in Chainloader.PluginInfos.Values)
                    if (pluginInfo?.Metadata != null &&
                        string.Equals(pluginInfo.Location, location, StringComparison.OrdinalIgnoreCase))
                        return pluginInfo.Metadata.GUID;
            }
            catch
            {
                // ignored
            }

            return null;
        }

        private static void RegisterAssemblyLayoutLocales(Assembly assembly, string ownerId)
        {
            string[] names;
            try
            {
                names = assembly.GetManifestResourceNames();
            }
            catch (Exception)
            {
                return;
            }

            foreach (var name in names)
            {
                if (!name.EndsWith(".cclui.json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using (var stream = assembly.GetManifestResourceStream(name))
                    {
                        if (stream == null) continue;
                        using (var reader = new StreamReader(stream))
                            RegisterLocales(ParseDocument(reader.ReadToEnd()), ownerId);
                    }
                }
                catch (Exception ex)
                {
                    CUCoreLibPlugin.Log.LogWarning($"CUCoreUI could not scan embedded layout '{name}' for locales: {ex.Message}");
                }
            }
        }

        private static void RegisterFolderLayoutLocales(string directory, string ownerId)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
            try
            {
                var isPluginRoot = string.Equals(
                    Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(Paths.PluginPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
                var searchOption = isPluginRoot ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;

                foreach (var file in Directory.EnumerateFiles(directory, "*.cclui.json", searchOption))
                {
                    try
                    {
                        RegisterLocales(ParseDocument(File.ReadAllText(file)), ownerId);
                    }
                    catch (Exception ex)
                    {
                        CUCoreLibPlugin.Log.LogWarning($"CUCoreUI could not scan layout '{file}' for locales: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log.LogWarning($"CUCoreUI could not scan '{directory}' for layout locales: {ex.Message}");
            }
        }

        private static void RegisterElementLocales(List<CUCoreUIElement> elements)
        {
            if (elements == null) return;
            foreach (var el in elements)
            {
                if (el == null) continue;
                RegisterLocaleIfMissing(el.localeKey, el.text);
                if (el.tooltip != null)
                {
                    RegisterLocaleIfMissing(el.tooltip.titleLocaleKey, el.tooltip.title);
                    RegisterLocaleIfMissing(el.tooltip.descLocaleKey, el.tooltip.desc);
                }

                RegisterElementLocales(el.children);
            }
        }

        private static void RegisterLocaleIfMissing(string key, string fallback)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var normalizedKey = key.Trim();
            if (LocaleRegistry.CustomLocales.TryGetValue((int)LocaleRegistry.LocaleCategory.Other, out var other) &&
                other.TryGetValue(normalizedKey, out var existing) &&
                !string.IsNullOrWhiteSpace(existing))
                return;

            LocaleRegistry.Register(LocaleRegistry.LocaleCategory.Other, normalizedKey, fallback);
        }

        /// <summary>
        /// Open a layout as its own screen-space overlay canvas
        /// </summary>
        public static CUCoreUIScreen Open(string json, object host = null)
        {
            var document = Parse(json);
            return document == null ? null : Open(document, host);
        }

        public static CUCoreUIScreen Open(CUCoreUIDocument document, object host = null)
        {
            if (document == null) return null;
            var canvasGo = new GameObject($"CUCoreUI {document.name}", typeof(RectTransform));
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = document.sortingOrder;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(document.width > 0 ? document.width : 1920f, document.height > 0 ? document.height : 1080f);
            // Shrink keeps the whole reference area on screen at any aspect (narrow screens no longer clip the sides).
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Shrink;
            scaler.referencePixelsPerUnit = 100f;
            canvasGo.AddComponent<GraphicRaycaster>();

            var screen = CUCoreUIBuilder.Build(document, canvasGo.transform, canvasGo, host, false);
            if (screen == null)
            {
                UnityEngine.Object.Destroy(canvasGo);
                return null;
            }

            Register(screen);
            return screen;
        }

        /// <summary>Build a layout under any RectTransform, w/stretch </summary>
        public static CUCoreUIScreen Build(string json, Transform parent, object host = null)
        {
            var document = Parse(json);
            if (document == null || parent == null) return null;
            var screen = CUCoreUIBuilder.Build(document, parent, null, host, false);
            if (screen != null) Register(screen);
            return screen;
        }

        internal static CUCoreUIScreen BuildForHand(CUCoreUIDocument document, Transform parent, object host)
        {
            var screen = CUCoreUIBuilder.Build(document, parent, null, host, true);
            if (screen != null) Register(screen);
            return screen;
        }

        public static string LoadEmbedded(string resourcePath, Assembly sourceAssembly = null)
        {
            return AssetLoader.LoadEmbeddedText(resourcePath, sourceAssembly ?? CallerAssembly());
        }

        public static string LoadPluginFile(BaseUnityPlugin plugin, string relativePath)
        {
            if (plugin == null || string.IsNullOrWhiteSpace(relativePath)) return null;
            var folder = ContentReloadSession.GetPluginDirectoryOverride() ?? Path.GetDirectoryName(plugin.Info.Location);
            if (string.IsNullOrEmpty(folder)) return null;
            var path = Path.Combine(folder, relativePath);
            if (File.Exists(path)) return File.ReadAllText(path);
            CUCoreLibPlugin.Log.LogWarning($"Layout file not found: {path}");
            return null;
        }

        public static Sprite GameSprite(string name)
        {
            return CUCoreUIAssets.GameSprite(name);
        }

        public static void CloseAll()
        {
            for (var i = Screens.Count - 1; i >= 0; i--) Screens[i].Close();
        }

        internal static bool CloseTopForEscape()
        {
            if (lastEscapeFrame == Time.frameCount) return true;
            for (var i = Screens.Count - 1; i >= 0; i--)
            {
                var screen = Screens[i];
                if (!screen.IsOpen || !screen.Document.closeOnEscape || screen.Document.target == "minigame") continue;
                if (screen.Root == null || !screen.Root.activeInHierarchy) continue;
                lastEscapeFrame = Time.frameCount;
                screen.Close();
                return true;
            }

            return false;
        }

        private static int lastEscapeFrame = -1;

        internal static bool EscapeConsumedThisFrame => lastEscapeFrame == Time.frameCount;

        internal static void Register(CUCoreUIScreen screen)
        {
            if (!Screens.Contains(screen)) Screens.Add(screen);
        }

        internal static void Unregister(CUCoreUIScreen screen)
        {
            Screens.Remove(screen);
        }

        private static Assembly CallerAssembly()
        {
            var own = typeof(CUCoreUI).Assembly;
            var trace = new StackTrace();
            for (var i = 0; i < trace.FrameCount; i++)
            {
                var assembly = trace.GetFrame(i).GetMethod()?.DeclaringType?.Assembly;
                if (assembly != null && assembly != own) return assembly;
            }

            return ContentReloadSession.GetSourceAssemblyOverride();
        }
    }
}
