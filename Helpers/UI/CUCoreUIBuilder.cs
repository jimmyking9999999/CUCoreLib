using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using CUCoreLib.Data;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    /// <summary>
    /// Turns a CUCoreUI document into uGUI objects.
    /// </summary>
    internal static class CUCoreUIBuilder
    {
        private sealed class Context
        {
            public CUCoreUIScreen Screen;
            public Assembly ModAssembly;
            public readonly List<GameObject> Templates = new List<GameObject>();
            public readonly List<KeyValuePair<GameObject, CUCoreUIElement>> Bindable = new List<KeyValuePair<GameObject, CUCoreUIElement>>();
        }

        // Build!

        public static CUCoreUIScreen Build(CUCoreUIDocument document, Transform parent, GameObject owner, object host, bool handMode)
        {
            if (document == null || parent == null) return null;

            var root = new GameObject(string.IsNullOrEmpty(document.name) ? "CUCoreUI" : document.name, typeof(RectTransform));
            root.transform.SetParent(parent, false);
            var rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            rootRect.localScale = Vector3.one;

            if (handMode)
            {
                root.AddComponent<Canvas>();

                root.AddComponent<GraphicRaycaster>().enabled = false;
            }

            var screen = new CUCoreUIScreen(document, root, owner ?? root, host);
            var ctx = new Context { Screen = screen, ModAssembly = host?.GetType().Assembly };
            CUCoreUI.RegisterLocales(document, CUCoreUI.ResolveOwnerId(host));

            try
            {
                foreach (var element in document.elements)
                    BuildElement(element, rootRect, ctx, false);
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log.LogError($"We failed to build {document.name} :(. {ex}");
                UnityEngine.Object.Destroy(root);
                return null;
            }

            foreach (var pair in ctx.Bindable) Bind(pair.Key, pair.Value, screen, null);

            var initialTabs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var element in screen.Elements.Values)
            {
                if (element.type != "button" || string.IsNullOrEmpty(element.tabGroup)) continue;
                if (element.tabSelected || !initialTabs.ContainsKey(element.tabGroup)) initialTabs[element.tabGroup] = element.tabPage;
            }
            foreach (var element in screen.Elements.Values)
                if (element.type == "button" && element.tabSelected && !string.IsNullOrEmpty(element.tabGroup))
                    initialTabs[element.tabGroup] = element.tabPage;
            foreach (var pair in initialTabs) screen.SelectTab(pair.Key, pair.Value);

            foreach (var template in ctx.Templates) template.SetActive(false);

            // Vanilla PlayerCamera skips attacks/world clicks only when the pointer is over a "UI"-layer raycast hit.
            if (!handMode)
            {
                var uiLayer = LayerMask.NameToLayer("UI");
                if (uiLayer >= 0)
                    foreach (var t in (owner ?? root).GetComponentsInChildren<Transform>(true)) t.gameObject.layer = uiLayer;
            }

            var behaviour = (owner ?? root).AddComponent<CUCoreUIScreenBehaviour>();
            behaviour.Screen = screen;
            if (handMode) root.AddComponent<CUCoreUIHandPointer>().Screen = screen;
            return screen;
        }

        private static void BuildElement(CUCoreUIElement el, RectTransform parent, Context ctx, bool parentHasLayout)
        {
            if (el == null) return;
            var go = new GameObject(string.IsNullOrEmpty(el.name) ? el.id ?? el.type : el.name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            ApplyRect(rect, el);
            go.AddComponent<CUCoreUIId>().id = el.id;
            if (!string.IsNullOrEmpty(el.id))
            {
                if (ctx.Screen.Elements.ContainsKey(el.id))
                    CUCoreLibPlugin.Log.LogWarning($"Duplicate ui lookup! '{el.id}' in {ctx.Screen.Name}");
                else
                {
                    ctx.Screen.Elements[el.id] = el;
                    ctx.Screen.Register(el.id, go);
                }
            }

            var childParent = rect;
            Graphic raycastGraphic = null;
            switch (el.type)
            {
                case "group":
                    break;
                case "panel":
                case "image":
                    raycastGraphic = AddImage(go, el.sprite, el, el.color, true, ctx);
                    break;
                case "text":
                    raycastGraphic = ConfigureText(go.AddComponent<TextMeshProUGUI>(), el, LocalizedText(el), el.textColor, el.textPadding);
                    raycastGraphic.raycastTarget = el.raycast;
                    break;
                case "button":
                    raycastGraphic = BuildButton(go, el, ctx);
                    break;
                case "toggle":
                    raycastGraphic = BuildToggle(go, el, ctx);
                    break;
                case "slider":
                    raycastGraphic = BuildSlider(go, el, ctx);
                    break;
                case "dropdown":
                    raycastGraphic = BuildDropdown(go, el, ctx);
                    break;
                case "input":
                    raycastGraphic = BuildInput(go, el, ctx);
                    break;
                case "scroll":
                    childParent = BuildScroll(go, el, ctx, out raycastGraphic);
                    break;
                default:
                    CUCoreLibPlugin.Log.LogWarning($"Unknown UI element type '{el.type}' ({el.id}).");
                    break;
            }

            ApplyLayoutGroup(childParent.gameObject, el);
            if (el.type != "scroll" && (el.fitWidth == "preferred" || el.fitHeight == "preferred") && HasLayout(el))
            {
                var fitter = go.AddComponent<ContentSizeFitter>();
                fitter.horizontalFit = el.fitWidth == "preferred" ? ContentSizeFitter.FitMode.PreferredSize : ContentSizeFitter.FitMode.Unconstrained;
                fitter.verticalFit = el.fitHeight == "preferred" ? ContentSizeFitter.FitMode.PreferredSize : ContentSizeFitter.FitMode.Unconstrained;
            }

            if (parentHasLayout) AddLayoutElement(go, el);
            if (el.clip && el.type != "scroll") go.AddComponent<RectMask2D>();

            var hasTooltip = !string.IsNullOrEmpty(el.tooltip?.title) || !string.IsNullOrEmpty(el.tooltip?.titleLocaleKey);
            var needsHitArea = hasTooltip || !string.IsNullOrEmpty(el.drag);
            if (needsHitArea && raycastGraphic == null)
            {
                // invis quad workaround, guh
                var hit = go.AddComponent<Image>();
                hit.color = Color.clear;
                raycastGraphic = hit;
            }

            if (hasTooltip)
            {
                var tip = go.AddComponent<UITooltip>();
                tip.skipLocale = true;
                tip.localeName = el.tooltip.titleLocaleKey ?? "";
                tip.localeDesc = el.tooltip.descLocaleKey ?? "";
                tip.tipName = LocalizedText(el.tooltip.titleLocaleKey, el.tooltip.title ?? "");
                tip.tipDesc = LocalizedText(el.tooltip.descLocaleKey, el.tooltip.desc ?? "");
            }

            if (!string.IsNullOrEmpty(el.drag)) go.AddComponent<CUCoreUIDragHandle>();

            ctx.Bindable.Add(new KeyValuePair<GameObject, CUCoreUIElement>(go, el));

            if (el.children != null)
            {
                var hasLayout = HasLayout(el);
                foreach (var child in el.children) BuildElement(child, childParent, ctx, hasLayout);
            }

            if (el.template)
            {
                ctx.Templates.Add(go);
                ctx.Bindable.RemoveAll(pair => pair.Key.transform.IsChildOf(go.transform));
            }

            if (!el.active) go.SetActive(false);
        }

        private static void ApplyRect(RectTransform rect, CUCoreUIElement el)
        {
            rect.anchorMin = Vec(el.anchorMin, 0.5f, 0.5f);
            rect.anchorMax = Vec(el.anchorMax, 0.5f, 0.5f);
            rect.pivot = Vec(el.pivot, 0.5f, 0.5f);
            rect.anchoredPosition = Vec(el.pos, 0f, 0f);
            rect.sizeDelta = Vec(el.size, 100f, 100f);
            var scale = Vec(el.scale, 1f, 1f);
            rect.localScale = new Vector3(scale.x, scale.y, 1f);
            rect.localRotation = Quaternion.Euler(0f, 0f, el.rotation);
            if (el.opacity < 1f) rect.gameObject.AddComponent<CanvasGroup>().alpha = Mathf.Clamp01(el.opacity);
        }

        // Graphics!

        private static Image AddImage(GameObject go, string spec, CUCoreUIElement el, string color, bool elementSettings, Context ctx)
        {
            var image = go.AddComponent<Image>();
            image.sprite = CUCoreUIAssets.Resolve(spec, el.spriteBorder, el.spritePpu, ctx.ModAssembly);
            image.color = CUCoreUIAssets.Color(color, Color.white);
            // Sprite "None" hides the graphic, whereas 0 alpha is a transparent graphic
            if (string.IsNullOrEmpty(spec))
            {
                image.color = new Color(image.color.r, image.color.g, image.color.b, 0f);
            }

            image.raycastTarget = el.raycast;
            if (elementSettings)
            {
                image.type = CUCoreUIAssets.ImageType(el.imageType);
                image.pixelsPerUnitMultiplier = Mathf.Max(0.01f, el.ppuMultiplier);
                image.preserveAspect = el.preserveAspect;
                if (image.type == Image.Type.Filled)
                {
                    image.fillMethod = el.fillMethod == "vertical" ? Image.FillMethod.Vertical : Image.FillMethod.Horizontal;
                    image.fillOrigin = 0;
                    image.fillAmount = Mathf.Clamp01(el.fillAmount);
                }
            }
            else
            {
                image.type = SlicedOrSimple(image.sprite);
            }

            return image;
        }

        private static Image ChildImage(Transform parent, string name, string spec, string color, Context ctx, bool raycast = true)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.sprite = CUCoreUIAssets.Resolve(spec, null, 100f, ctx.ModAssembly);
            image.type = SlicedOrSimple(image.sprite);
            image.color = CUCoreUIAssets.Color(color, Color.white);
            image.raycastTarget = raycast;
            return image;
        }

        private static Image.Type SlicedOrSimple(Sprite sprite)
        {
            return sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        }

        private static TextMeshProUGUI ConfigureText(TextMeshProUGUI tmp, CUCoreUIElement el, string text, string color, float[] padding)
        {
            var font = CUCoreUIAssets.Font(el.font);
            if (font != null) tmp.font = font;
            tmp.richText = true;
            tmp.fontSize = el.autoSize ? el.maxFontSize : el.fontSize;
            tmp.enableAutoSizing = el.autoSize;
            tmp.fontSizeMin = el.minFontSize;
            tmp.fontSizeMax = el.maxFontSize;
            tmp.color = CUCoreUIAssets.Color(color, Color.white);
            tmp.alignment = CUCoreUIAssets.Alignment(el.align);
            tmp.enableWordWrapping = el.wrap;
            tmp.overflowMode = el.overflow == "ellipsis" ? TextOverflowModes.Ellipsis
                : el.overflow == "truncate" ? TextOverflowModes.Truncate : TextOverflowModes.Overflow;
            tmp.lineSpacing = el.lineSpacing;
            // I am very smart
            // TMP is left > top > right > bottom
            // I go   left > right > top > bottom

            // Hopefully this doesn't cause future issues ;)
            if (padding != null && padding.Length >= 4) tmp.margin = new Vector4(padding[0], padding[2], padding[1], padding[3]);
            tmp.raycastTarget = false;
            tmp.text = text ?? "";
            return tmp;
        }

        private static TextMeshProUGUI Label(Transform parent, CUCoreUIElement el, string text, string color, float[] padding, string name = "Label")
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            Stretch((RectTransform)go.transform);
            return ConfigureText(go.AddComponent<TextMeshProUGUI>(), el, text, color, padding);
        }

        private static string LocalizedText(CUCoreUIElement el)
        {
            return LocalizedText(el.localeKey, el.text);
        }

        private static string LocalizedText(string key, string fallback)
        {
            if (string.IsNullOrEmpty(key)) return fallback;
            try
            {
                var localized = Locale.GetOther(key);
                return string.IsNullOrEmpty(localized) ? fallback : localized;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static ColorBlock Colors(CUCoreUITint tint)
        {
            var colors = ColorBlock.defaultColorBlock;
            tint = tint ?? new CUCoreUITint();
            colors.normalColor = CUCoreUIAssets.Color(tint.normal, Color.white);
            colors.highlightedColor = CUCoreUIAssets.Color(tint.highlighted, new Color(0.7f, 0.7f, 0.7f));
            colors.pressedColor = CUCoreUIAssets.Color(tint.pressed, new Color(0.42f, 0.42f, 0.42f));
            colors.disabledColor = CUCoreUIAssets.Color(tint.disabled, new Color(0.78f, 0.78f, 0.78f, 0.5f));
            colors.selectedColor = colors.normalColor;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.1f;
            return colors;
        }

        private static void Selectable(Selectable selectable, CUCoreUIElement el, Graphic target)
        {
            selectable.targetGraphic = target;
            selectable.transition = UnityEngine.UI.Selectable.Transition.ColorTint;
            selectable.colors = Colors(el.tint);
            selectable.interactable = el.interactable;
            selectable.navigation = new Navigation { mode = Navigation.Mode.None };
        }

        // Controls

        private static Graphic BuildButton(GameObject go, CUCoreUIElement el, Context ctx)
        {
            var image = AddImage(go, el.sprite, el, el.color, true, ctx);
            if (!string.IsNullOrEmpty(el.icon))
            {
                var icon = ChildImage(go.transform, "Icon", el.icon, el.iconColor, ctx, false);
                icon.type = Image.Type.Simple;
                icon.preserveAspect = true;
                var r = icon.rectTransform;
                r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f);
                r.sizeDelta = Vec(el.iconSize, 60f, 60f);
            }

            if (!string.IsNullOrEmpty(el.text) || !string.IsNullOrEmpty(el.localeKey))
                Label(go.transform, el, LocalizedText(el), el.textColor, el.textPadding);
            Selectable(go.AddComponent<Button>(), el, image);
            return image;
        }

        private static Graphic BuildToggle(GameObject go, CUCoreUIElement el, Context ctx)
        {
            Graphic row = null;
            if (!string.IsNullOrEmpty(el.sprite)) row = AddImage(go, el.sprite, el, el.color, true, ctx);
            else
            {
                var hit = go.AddComponent<Image>();
                hit.color = Color.clear;
                row = hit;
            }

            const float inset = 26.5f - 32.8f / 2f;
            var box = ChildImage(go.transform, "Box", el.boxSprite, el.boxColor, ctx);
            var br = box.rectTransform;
            var right = el.boxSide != "left";
            br.anchorMin = br.anchorMax = new Vector2(right ? 1f : 0f, 0.5f);
            br.pivot = new Vector2(right ? 1f : 0f, 0.5f);
            br.anchoredPosition = new Vector2(right ? -inset : inset, 0f);
            br.sizeDelta = new Vector2(el.boxSize, el.boxSize);

            var check = ChildImage(box.transform, "Checkmark", el.checkSprite, el.checkColor, ctx, false);
            check.rectTransform.anchorMin = check.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            check.rectTransform.sizeDelta = new Vector2(el.checkSize, el.checkSize);

            if (!string.IsNullOrEmpty(el.text) || !string.IsNullOrEmpty(el.localeKey))
                Label(go.transform, el, LocalizedText(el), el.textColor, el.textPadding);

            var toggle = go.AddComponent<Toggle>();
            Selectable(toggle, el, box);
            toggle.graphic = check;
            toggle.toggleTransition = Toggle.ToggleTransition.None;
            if (!string.IsNullOrEmpty(el.toggleGroup)) toggle.group = ctx.Screen.ToggleGroupFor(el.toggleGroup);
            toggle.SetIsOnWithoutNotify(el.isOn);
            check.canvasRenderer.SetAlpha(el.isOn ? 1f : 0f);
            return row;
        }

        private static Graphic BuildSlider(GameObject go, CUCoreUIElement el, Context ctx)
        {
            var track = ChildImage(go.transform, "Background", el.trackSprite, el.trackColor, ctx);
            SetRect(track.rectTransform, new Vector2(0f, 0.25f), new Vector2(1f, 0.75f), Vector2.zero, new Vector2(0f, 10f));

            var fillArea = NewRect(go.transform, "Fill Area");
            SetRect(fillArea, new Vector2(0f, 0.25f), new Vector2(1f, 0.75f), new Vector2(-5f, 0f), new Vector2(-20f, 10f));
            var fill = ChildImage(fillArea, "Fill", el.fillSprite, el.fillColor, ctx, false);
            fill.rectTransform.sizeDelta = new Vector2(10f, 0f);

            var handleArea = NewRect(go.transform, "Handle Slide Area");
            SetRect(handleArea, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-20f, 0f));
            var handle = ChildImage(handleArea, "Handle", el.handleSprite, el.handleColor, ctx);
            handle.rectTransform.sizeDelta = new Vector2(el.handleWidth, 0f);

            var slider = go.AddComponent<Slider>();
            Selectable(slider, el, handle);
            slider.fillRect = fill.rectTransform;
            slider.handleRect = handle.rectTransform;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = el.min;
            slider.maxValue = el.max;
            slider.wholeNumbers = el.wholeNumbers;
            slider.SetValueWithoutNotify(el.value);
            return track;
        }

        private static Graphic BuildDropdown(GameObject go, CUCoreUIElement el, Context ctx)
        {
            var image = AddImage(go, el.sprite, el, el.color, true, ctx);
            var caption = Label(go.transform, el, "", el.textColor, el.textPadding);

            if (!string.IsNullOrEmpty(el.arrowSprite))
            {
                var arrow = ChildImage(go.transform, "Arrow", el.arrowSprite, "#FFFFFFFF", ctx, false);
                SetRect(arrow.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-21.9f, 0f), new Vector2(20f, 20f));
            }

            var template = ChildImage(go.transform, "Template", "uiBlockNano", el.listColor, ctx);
            var tr = template.rectTransform;
            tr.anchorMin = new Vector2(0f, 1f);
            tr.anchorMax = new Vector2(1f, 1f);
            tr.pivot = new Vector2(0.5f, 1f);
            tr.anchoredPosition = new Vector2(0f, -(Vec(el.size, 0f, 48f).y - 2f));
            tr.sizeDelta = new Vector2(0f, el.listHeight);
            var scroll = template.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = el.scrollSensitivity;

            var viewport = NewRect(template.transform, "Viewport");
            Stretch(viewport);
            viewport.pivot = new Vector2(0f, 1f);
            viewport.gameObject.AddComponent<RectMask2D>();

            var content = NewRect(viewport, "Content");
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = new Vector2(0f, el.itemHeight);

            var item = NewRect(content, "Item");
            item.anchorMin = new Vector2(0f, 0.5f);
            item.anchorMax = new Vector2(1f, 0.5f);
            item.sizeDelta = new Vector2(0f, el.itemHeight);
            var itemBack = ChildImage(item, "Item Background", "uiBlockNano", el.itemColor, ctx);
            Stretch(itemBack.rectTransform);
            var itemLabel = Label(item, el, "Option", el.textColor, new[] { 4f, 4f, 2.7f, 2.7f }, "Item Label");
            itemLabel.alignment = TextAlignmentOptions.Center;
            itemLabel.enableAutoSizing = true;
            itemLabel.fontSizeMin = 10f;
            itemLabel.fontSizeMax = 24f;
            var itemToggle = item.gameObject.AddComponent<Toggle>();
            Selectable(itemToggle, el, itemBack);

            scroll.content = content;
            scroll.viewport = viewport;
            template.gameObject.SetActive(false);

            var dropdown = go.AddComponent<TMP_Dropdown>();
            Selectable(dropdown, el, image);
            dropdown.template = tr;
            dropdown.captionText = caption;
            dropdown.itemText = itemLabel;
            dropdown.options = new List<TMP_Dropdown.OptionData>();
            foreach (var option in el.options ?? new string[0]) dropdown.options.Add(new TMP_Dropdown.OptionData(option));
            dropdown.SetValueWithoutNotify(Mathf.Clamp(el.optionIndex, 0, Math.Max(0, dropdown.options.Count - 1)));
            dropdown.RefreshShownValue();
            return image;
        }

        private static Graphic BuildInput(GameObject go, CUCoreUIElement el, Context ctx)
        {
            var image = AddImage(go, el.sprite, el, el.color, true, ctx);
            var area = NewRect(go.transform, "Text Area");
            var pad = el.textPadding ?? new float[4];
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = new Vector2(pad[0], pad[3]);
            area.offsetMax = new Vector2(-pad[1], -pad[2]);
            area.gameObject.AddComponent<RectMask2D>();

            var noPad = new[] { 0f, 0f, 0f, 0f };
            var placeholder = Label(area, el, el.placeholder, el.placeholderColor, noPad, "Placeholder");
            placeholder.enableWordWrapping = false;
            placeholder.enableAutoSizing = false;
            placeholder.fontSize = el.fontSize;
            var text = Label(area, el, "", el.textColor, noPad, "Text");
            text.enableWordWrapping = false;
            text.enableAutoSizing = false;
            text.fontSize = el.fontSize;

            var input = go.AddComponent<TMP_InputField>();
            Selectable(input, el, image);
            input.textViewport = area;
            input.textComponent = text;
            input.placeholder = placeholder;
            if (text.font != null) input.fontAsset = text.font;
            input.pointSize = el.fontSize;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterLimit = Math.Max(0, el.characterLimit);
            input.contentType = el.contentType == "integer" ? TMP_InputField.ContentType.IntegerNumber
                : el.contentType == "decimal" ? TMP_InputField.ContentType.DecimalNumber
                : el.contentType == "alphanumeric" ? TMP_InputField.ContentType.Alphanumeric
                : el.contentType == "password" ? TMP_InputField.ContentType.Password
                : TMP_InputField.ContentType.Standard;
            input.customCaretColor = true;
            input.caretColor = new Color(1f, 1f, 1f, 0.9f);
            input.caretWidth = 2;
            input.selectionColor = new Color(0.94f, 0.85f, 0.55f, 0.35f);
            input.SetTextWithoutNotify(el.text ?? "");
            // Not sure why this fixes it, but carets don't work without setting this..?
            input.enabled = false;
            input.enabled = true;
            return image;
        }

        private static RectTransform BuildScroll(GameObject go, CUCoreUIElement el, Context ctx, out Graphic graphic)
        {
            graphic = AddImage(go, el.sprite, el, el.color, true, ctx);
            var pad = el.viewportPadding ?? new float[4];
            var viewport = NewRect(go.transform, "Viewport");
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.pivot = new Vector2(0f, 1f);
            viewport.offsetMin = new Vector2(pad[0], pad[3]);
            viewport.offsetMax = new Vector2(-pad[1], -pad[2]);
            viewport.gameObject.AddComponent<RectMask2D>();

            var content = NewRect(viewport, "Content");
            var fit = el.fitHeight == "preferred" && HasLayout(el);
            if (fit)
            {
                content.anchorMin = new Vector2(0f, 1f);
                content.anchorMax = new Vector2(1f, 1f);
                content.pivot = new Vector2(0.5f, 1f);
                content.sizeDelta = Vector2.zero;
                var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
                fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            }
            else
            {
                Stretch(content);
                content.pivot = new Vector2(0.5f, 1f);
                if (el.layoutElement != null && el.layoutElement.preferredHeight >= 0f)
                {
                    content.anchorMin = new Vector2(0f, 1f);
                    content.anchorMax = new Vector2(1f, 1f);
                    content.sizeDelta = new Vector2(0f, el.layoutElement.preferredHeight);
                }
            }

            var scroll = go.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.viewport = viewport;
            scroll.horizontal = el.horizontal;
            scroll.vertical = el.vertical;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = el.scrollSensitivity;

            if (el.scrollbar && el.vertical)
            {
                // SettingsMenu "Scrollbar Vertical": 20 wide on the right, sliding area inset 10, 20px handle.
                var bar = ChildImage(go.transform, "Scrollbar Vertical", "uiBlockNano", el.scrollbarColor, ctx);
                var barRect = bar.rectTransform;
                barRect.anchorMin = new Vector2(1f, 0f);
                barRect.anchorMax = new Vector2(1f, 1f);
                barRect.pivot = new Vector2(1f, 1f);
                barRect.anchoredPosition = Vector2.zero;
                barRect.sizeDelta = new Vector2(el.scrollbarWidth, 0f);
                var area = NewRect(bar.transform, "Sliding Area");
                SetRect(area, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-el.scrollbarWidth, -20f));
                var handle = ChildImage(area, "Handle", "uiBlockNano", el.scrollHandleColor, ctx);
                handle.rectTransform.sizeDelta = new Vector2(el.scrollbarWidth, 20f);
                var scrollbar = bar.gameObject.AddComponent<Scrollbar>();
                Selectable(scrollbar, el, handle);
                scrollbar.handleRect = handle.rectTransform;
                scrollbar.direction = Scrollbar.Direction.BottomToTop;
                scroll.verticalScrollbar = scrollbar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }

            return content;
        }

        // Layout

        private static bool HasLayout(CUCoreUIElement el)
        {
            return el.layout != null && !string.IsNullOrEmpty(el.layout.type) && el.layout.type != "none";
        }

        private static void ApplyLayoutGroup(GameObject go, CUCoreUIElement el)
        {
            if (!HasLayout(el)) return;
            var g = el.layout;
            var p = g.padding ?? new float[4];
            var padding = new RectOffset(Mathf.RoundToInt(p[0]), Mathf.RoundToInt(p[1]), Mathf.RoundToInt(p[2]), Mathf.RoundToInt(p[3]));
            if (g.type == "grid")
            {
                var grid = go.AddComponent<GridLayoutGroup>();
                grid.padding = padding;
                grid.cellSize = Vec(g.cellSize, 100f, 100f);
                grid.spacing = Vec(g.gridSpacing, 0f, 0f);
                grid.childAlignment = CUCoreUIAssets.Anchor(g.childAlign);
                grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
                grid.startAxis = GridLayoutGroup.Axis.Horizontal;
                grid.constraint = g.columns > 0 ? GridLayoutGroup.Constraint.FixedColumnCount : GridLayoutGroup.Constraint.Flexible;
                grid.constraintCount = Math.Max(1, g.columns);
                return;
            }

            HorizontalOrVerticalLayoutGroup group = g.type == "horizontal"
                ? go.AddComponent<HorizontalLayoutGroup>()
                : (HorizontalOrVerticalLayoutGroup)go.AddComponent<VerticalLayoutGroup>();
            group.padding = padding;
            group.spacing = g.spacing;
            group.childAlignment = CUCoreUIAssets.Anchor(g.childAlign);
            group.childControlWidth = g.controlWidth;
            group.childControlHeight = g.controlHeight;
            group.childForceExpandWidth = g.expandWidth;
            group.childForceExpandHeight = g.expandHeight;
        }

        // Children of layout groups prefer their designed size
        private static void AddLayoutElement(GameObject go, CUCoreUIElement el)
        {
            var le = el.layoutElement ?? new CUCoreUILayoutElement();
            var layout = go.AddComponent<LayoutElement>();
            layout.ignoreLayout = le.ignore;
            var sizeFromRect = el.type != "text" && !HasLayout(el);
            var size = Vec(el.size, 0f, 0f);
            layout.preferredWidth = le.preferredWidth >= 0f ? le.preferredWidth : sizeFromRect ? size.x : -1f;
            layout.preferredHeight = le.preferredHeight >= 0f ? le.preferredHeight : sizeFromRect ? size.y : -1f;
            layout.flexibleWidth = le.flexibleWidth >= 0f ? le.flexibleWidth : -1f;
            layout.flexibleHeight = le.flexibleHeight >= 0f ? le.flexibleHeight : -1f;
        }


        internal static void BindSpawned(CUCoreUIScreen screen, CUCoreUIItem item)
        {
            foreach (var marker in item.Root.GetComponentsInChildren<CUCoreUIId>(true))
            {
                if (string.IsNullOrEmpty(marker.id) || !screen.Elements.TryGetValue(marker.id, out var element)) continue;
                Bind(marker.gameObject, element, screen, item);
            }
        }

        private static void Bind(GameObject go, CUCoreUIElement el, CUCoreUIScreen screen, CUCoreUIItem item)
        {
            var host = screen.Host;
            switch (el.type)
            {
                case "button":
                    if (go.TryGetComponent(out Button button))
                    {
                        var callback = Callback.Find(host, el.onClick, null);
                        button.onClick.AddListener(() =>
                        {
                            if (!string.IsNullOrEmpty(el.tabGroup)) screen.SelectTab(el.tabGroup, el.tabPage);
                            callback?.Invoke(null, item);
                            RunAction(el, screen, item);
                        });
                    }
                    break;
                case "toggle":
                    if (go.TryGetComponent(out Toggle toggle))
                    {
                        var callback = Callback.Find(host, el.onValueChanged, typeof(bool));
                        if (callback != null) toggle.onValueChanged.AddListener(v => callback.Invoke(v, item));
                    }
                    break;
                case "slider":
                    if (go.TryGetComponent(out Slider slider))
                    {
                        var callback = Callback.Find(host, el.onValueChanged, typeof(float));
                        UnityAction<float> sync = v =>
                        {
                            if (string.IsNullOrEmpty(el.valueLabel)) return;
                            var label = item?.GetObject(el.valueLabel) ?? screen.GetObject(el.valueLabel);
                            SetText(label, FormatValue(v, el.valueFormat));
                        };
                        slider.onValueChanged.AddListener(sync);
                        if (callback != null) slider.onValueChanged.AddListener(v => callback.Invoke(v, item));
                        sync(slider.value);
                    }
                    break;
                case "dropdown":
                    if (go.TryGetComponent(out TMP_Dropdown dropdown))
                    {
                        var callback = Callback.Find(host, el.onValueChanged, typeof(int));
                        if (callback != null) dropdown.onValueChanged.AddListener(v => callback.Invoke(v, item));
                    }
                    break;
                case "input":
                    if (go.TryGetComponent(out TMP_InputField input))
                    {
                        var changed = Callback.Find(host, el.onValueChanged, typeof(string));
                        var submit = Callback.Find(host, el.onSubmit, typeof(string));
                        if (changed != null) input.onValueChanged.AddListener(v => changed.Invoke(v, item));
                        if (submit != null) input.onEndEdit.AddListener(v => submit.Invoke(v, item));
                    }
                    break;
            }

            if (go.TryGetComponent(out CUCoreUIDragHandle drag))
            {
                drag.Screen = screen;
                drag.Item = item;
                drag.TargetId = el.drag == "self" ? el.id : el.drag;
            }
        }

        private static void RunAction(CUCoreUIElement el, CUCoreUIScreen screen, CUCoreUIItem item)
        {
            if (string.IsNullOrEmpty(el.action)) return;
            var colon = el.action.IndexOf(':');
            var verb = colon < 0 ? el.action : el.action.Substring(0, colon);
            var arg = colon < 0 ? "" : el.action.Substring(colon + 1);
            switch (verb)
            {
                case "close":
                    screen.Close();
                    return;
                case "url":
                    if (arg.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                        Application.OpenURL(arg);
                    return;
            }

            var target = item?.GetObject(arg) ?? screen.GetObject(arg);
            if (target == null)
            {
                CUCoreLibPlugin.Log.LogWarning($"Action '{el.action}' on '{el.id}': no element '{arg}'.");
                return;
            }

            if (verb == "show") target.SetActive(true);
            else if (verb == "hide") target.SetActive(false);
            else if (verb == "toggle") target.SetActive(!target.activeSelf);
            else CUCoreLibPlugin.Log.LogWarning($"Unknown action '{el.action}' on '{el.id}'.");
        }

        // Helpers/utils
        internal static void SetText(GameObject go, string text)
        {
            if (go == null) return;
            if (go.TryGetComponent(out TMP_InputField input))
            {
                input.text = text ?? "";
                return;
            }

            var tmp = go.GetComponent<TMP_Text>();
            if (tmp == null)
            {
                var label = go.transform.Find("Label");
                tmp = label != null ? label.GetComponent<TMP_Text>() : go.GetComponentInChildren<TMP_Text>(true);
            }

            if (tmp != null) tmp.text = text ?? "";
        }

        internal static void SetSprite(GameObject go, Sprite sprite)
        {
            if (go == null) return;
            var icon = go.transform.Find("Icon");
            var image = icon != null ? icon.GetComponent<Image>() : go.GetComponent<Image>();
            if (image == null) return;
            if (image.sprite == null && sprite != null && image.color.a == 0f)
            {
                image.color = new Color(image.color.r, image.color.g, image.color.b, 1f);
            }

            image.sprite = sprite;
        }

        internal static string FormatValue(float value, string format)
        {
            try
            {
                return value.ToString(string.IsNullOrEmpty(format) ? "0.##" : format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return value.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }

        private static RectTransform NewRect(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static void SetRect(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 pos, Vector2 sizeDelta)
        {
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.anchoredPosition = pos;
            rect.sizeDelta = sizeDelta;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static Vector2 Vec(float[] values, float x, float y)
        {
            return values != null && values.Length >= 2 ? new Vector2(values[0], values[1]) : new Vector2(x, y);
        }


        private sealed class Callback
        {
            private static readonly Dictionary<string, Callback> Cache = new Dictionary<string, Callback>(StringComparer.Ordinal);
            private readonly object host;
            private readonly MethodInfo method;
            private readonly bool takesValue;
            private readonly bool takesItem;
            private readonly string name;

            private Callback(object host, MethodInfo method, bool takesValue, bool takesItem)
            {
                this.host = host;
                this.method = method;
                this.takesValue = takesValue;
                this.takesItem = takesItem;
                name = $"{host.GetType().Name}.{method.Name}";
            }

            public static Callback Find(object host, string methodName, Type valueType)
            {
                if (host == null || string.IsNullOrEmpty(methodName)) return null;
                var key = $"{host.GetType().AssemblyQualifiedName}|{methodName}|{valueType?.Name}";
                if (Cache.TryGetValue(key, out var cached)) return cached == null ? null : new Callback(host, cached.method, cached.takesValue, cached.takesItem);

                MethodInfo best = null;
                var bestScore = -1;
                var bestValue = false;
                var bestItem = false;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                for (var type = host.GetType(); type != null; type = type.BaseType)
                {
                    foreach (var method in type.GetMethods(flags | BindingFlags.DeclaredOnly))
                    {
                        if (method.Name != methodName || method.IsGenericMethod) continue;
                        var ps = method.GetParameters();
                        int score;
                        bool v = false, i = false;
                        if (ps.Length == 0) score = 0;
                        else if (ps.Length == 1 && ps[0].ParameterType == typeof(CUCoreUIItem)) { score = 1; i = true; }
                        else if (ps.Length == 1 && valueType != null && ps[0].ParameterType == valueType) { score = 2; v = true; }
                        else if (ps.Length == 2 && valueType != null && ps[0].ParameterType == valueType && ps[1].ParameterType == typeof(CUCoreUIItem)) { score = 3; v = true; i = true; }
                        else continue;
                        if (score <= bestScore) continue;
                        best = method;
                        bestScore = score;
                        bestValue = v;
                        bestItem = i;
                    }
                }

                if (best == null)
                {
                    CUCoreLibPlugin.Log.LogWarning($"UI Callback '{methodName}' not found on {host.GetType().Name} " +
                                                   $"(expected void {methodName}({(valueType != null ? valueType.Name + " value" : "")})).");
                    Cache[key] = null;
                    return null;
                }

                var callback = new Callback(host, best, bestValue, bestItem);
                Cache[key] = callback;
                return callback;
            }

            public void Invoke(object value, CUCoreUIItem item)
            {
                object[] args;
                if (takesValue && takesItem) args = new[] { value, item };
                else if (takesValue) args = new[] { value };
                else if (takesItem) args = new object[] { item };
                else args = null;
                try
                {
                    method.Invoke(method.IsStatic ? null : host, args);
                }
                catch (TargetInvocationException ex)
                {
                    CUCoreLibPlugin.Log.LogError($"CUCoreUI's {name} threw: {ex.InnerException ?? ex}");
                }
            }
        }
    }
}
