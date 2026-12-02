using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx;
using CUCoreLib.ContentReload;
using CUCoreLib.Data;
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
