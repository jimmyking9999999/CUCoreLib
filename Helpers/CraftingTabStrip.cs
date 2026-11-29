using System;
using System.Collections.Generic;
using CUCoreLib.Registries;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    /// <summary>
    /// Turns the crafting menu's category row into a horizontal scroller and appends the
    /// <see cref="CraftingTabRegistry"/> tabs
    /// </summary>
    internal sealed class CraftingTabStrip : MonoBehaviour
    {
        private const string ContentName = "CUCoreLibTabContent";
        private const string TabNamePrefix = "CUCoreLibCraftTab_";
        private const float EaseTime = 0.12f;
        private const string ViewportName = "CUCoreLibTabViewport";
        private const string SearchBarName = "SearchBar";
        private const float BarHeightScale = 1.05f;
        private const float ArrowWidth = 28f;
        private const float ArrowInset = 4f;
        private const int ArrowPixelScale = 3;
        private const float MaxIconSize = 30f;
        // Was easier then fiddling with images
        private static readonly string[] ArrowPattern =
        {
            "...#.#",
            "..##.#",
            ".###.#",
            "####.#",
            ".###.#",
            "..##.#",
            "...#.#"
        };

        private static Sprite leftArrowSprite;
        private static Sprite rightArrowSprite;

        private readonly Dictionary<string, GameObject> builtTabs =
            new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        private PlayerCamera cam;
        private RectTransform viewport;
        private RectTransform content;
        private Canvas canvas;
        private GameObject leftArrow;
        private GameObject rightArrow;
        private float tabWidth;
        private int vanillaTabCount;
        private float target;
        private float velocity;
        private float lastSetOffset;
        private bool easing;

        internal static void RefreshLive()
        {
            if (PlayerCamera.main != null) EnsureBuilt(PlayerCamera.main);
        }

        internal static void EnsureBuilt(PlayerCamera camera)
        {
            if (camera == null || CraftingTabRegistry.Tabs.Count == 0 || !GameBuildInfo.IsFullGame) return;

            var images = camera.recipeCategorySelectImages;
            if (images == null || images.Length < 2 || images[0] == null) return;

            var strip = images[0].GetComponentInParent<CraftingTabStrip>();
            if (strip == null)
            {
                var row = images[0].transform.parent as RectTransform;
                if (row == null) return;

                strip = row.gameObject.AddComponent<CraftingTabStrip>();
                if (!strip.Build(camera, row))
                {
                    Destroy(strip);
                    return;
                }
            }

            strip.SyncTabs();
        }

        private bool Build(PlayerCamera camera, RectTransform row)
        {
            cam = camera;
            canvas = row.GetComponentInParent<Canvas>();

            var images = cam.recipeCategorySelectImages;
            vanillaTabCount = images.Length;
            for (var i = 0; i < vanillaTabCount; i++)
                if (images[i] == null || images[i].transform.parent != row)
                {
                    return false;
                }

            var searchBar = row.parent.Find(SearchBarName)?.GetComponent<Image>();
            if (searchBar == null || searchBar.sprite == null)
            {
                return false;
            }

            tabWidth = ((RectTransform)images[0].transform).rect.width;

            viewport = NewRect(ViewportName, row);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = Vector2.zero;
            viewport.gameObject.AddComponent<RectMask2D>();

            content = NewRect(ContentName, viewport);
            content.anchorMin = new Vector2(0f, 0f);
            content.anchorMax = new Vector2(0f, 1f);
            content.pivot = new Vector2(0f, 0.5f);
            content.sizeDelta = new Vector2(tabWidth * vanillaTabCount, 0f);
            content.anchoredPosition = Vector2.zero;

            for (var i = 0; i < vanillaTabCount; i++)
                PlaceTab((RectTransform)images[i].transform, i);

            var scroll = row.gameObject.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.viewport = viewport;
            scroll.horizontal = true;
            scroll.vertical = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = 0f;
            var searchCorners = new Vector3[4];
            ((RectTransform)searchBar.transform).GetWorldCorners(searchCorners);
            var gap = row.InverseTransformPoint(searchCorners[0]).y - row.rect.yMax;

            scroll.horizontalScrollbar = BuildScrollbar(row, gap);
            scroll.horizontalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

            leftArrow = BuildArrow(row, -1);
            rightArrow = BuildArrow(row, 1);

            var border = searchBar.sprite.border.x / (searchBar.pixelsPerUnit * searchBar.pixelsPerUnitMultiplier);
            BuildSideBorder(row, 0f, border, gap);
            BuildSideBorder(row, 1f, border, gap);
            return true;
        }

        private void PlaceTab(RectTransform tab, int slot)
        {
            var y = tab.anchoredPosition.y;
            tab.SetParent(content, false);
            tab.anchorMin = new Vector2(0f, 0.5f);
            tab.anchorMax = new Vector2(0f, 0.5f);
            tab.anchoredPosition = new Vector2(tabWidth * (slot + 0.5f), y);
        }

        private void SyncTabs()
        {
            var tabs = CraftingTabRegistry.Tabs;
            var images = cam.recipeCategorySelectImages;
            var template = images[Mathf.Min(1, vanillaTabCount - 1)].gameObject;

            for (var k = 0; k < tabs.Count; k++)
            {
                var tab = tabs[k];
                var slot = vanillaTabCount + k;

                if (!builtTabs.TryGetValue(tab.Id, out var go) || go == null)
                {
                    go = Instantiate(template, content, false);
                    go.name = TabNamePrefix + tab.Id;
                    PlaceTab((RectTransform)go.transform, slot);

                    var button = go.GetComponent<Button>();
                    if (button != null)
                    {
                        button.onClick = new Button.ButtonClickedEvent();
                        var index = slot;
                        button.onClick.AddListener(() => cam.SetRecipeCategory(index));
                    }

                    var image = go.GetComponent<Image>();
                    image.sprite = cam.uiNano;
                    if (images.Length <= slot) Array.Resize(ref images, slot + 1);
                    images[slot] = image;

                    builtTabs[tab.Id] = go;
                }

                ApplyTabVisuals(go, tab);
            }

            cam.recipeCategorySelectImages = images;
            content.sizeDelta = new Vector2(tabWidth * (vanillaTabCount + tabs.Count), 0f);
        }

        private static void ApplyTabVisuals(GameObject go, CraftingTabRegistry.CraftingTab tab)
        {
            var iconTransform = go.transform.Find("Icon") ?? (go.transform.childCount > 0 ? go.transform.GetChild(0) : null);
            var icon = iconTransform != null ? iconTransform.GetComponent<Image>() : null;
            if (icon != null && tab.Icon != null)
            {
                icon.sprite = tab.Icon;
                icon.color = Color.white;
                icon.preserveAspect = true;

                // Matching vanilla
                var size = tab.Icon.rect.size;
                var scale = Mathf.Min(ArrowPixelScale, MaxIconSize / Mathf.Max(size.x, size.y, 1f));
                if (scale >= 1f) scale = Mathf.Floor(scale);
                ((RectTransform)iconTransform).sizeDelta = size * scale;
            }

            var tooltip = go.GetComponent<UITooltip>() ?? go.AddComponent<UITooltip>();
            tooltip.skipLocale = true;
            tooltip.tipName = tab.DisplayName;
            tooltip.tipDesc = tab.Description;
        }

        // Very sleek, very nice
        private static Scrollbar BuildScrollbar(RectTransform row, float gap)
        {
            var root = NewRect("CUCoreLibTabScrollbar", row);
            root.anchorMin = new Vector2(0f, 1f);
            root.anchorMax = new Vector2(1f, 1f);
            root.pivot = new Vector2(0.5f, 1f);
            root.sizeDelta = new Vector2(0f, gap * BarHeightScale);
            root.anchoredPosition = new Vector2(0f, gap);
            root.gameObject.AddComponent<Image>().color = Color.black;

            var area = NewRect("Sliding Area", root);
            Stretch(area);

            var handle = NewRect("Handle", area);
            Stretch(handle);
            var handleImage = handle.gameObject.AddComponent<Image>();
            handleImage.color = Color.white;

            var scrollbar = root.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.LeftToRight;
            scrollbar.transition = Selectable.Transition.None;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            return scrollbar;
        }

        private GameObject BuildArrow(RectTransform row, int direction)
        {
            var rect = NewRect(direction < 0 ? "CUCoreLibTabArrowLeft" : "CUCoreLibTabArrowRight", row);
            var side = direction < 0 ? 0f : 1f;
            rect.anchorMin = new Vector2(side, 0f);
            rect.anchorMax = new Vector2(side, 1f);
            rect.pivot = new Vector2(side, 0.5f);
            rect.sizeDelta = new Vector2(ArrowWidth, -ArrowInset * 2f);
            rect.anchoredPosition = new Vector2(direction < 0 ? ArrowInset : -ArrowInset, 0f);
            rect.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.85f);

            var glyph = NewRect("Glyph", rect);
            var glyphImage = glyph.gameObject.AddComponent<Image>();
            glyphImage.sprite = GetArrowSprite(direction);
            glyphImage.raycastTarget = false;
            glyph.sizeDelta = new Vector2(ArrowPattern[0].Length, ArrowPattern.Length) * ArrowPixelScale;

            var arrow = rect.gameObject.AddComponent<CraftingTabArrow>();
            arrow.strip = this;
            arrow.direction = direction;
            return rect.gameObject;
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static void BuildSideBorder(RectTransform row, float side, float width, float gap)
        {
            var rect = NewRect(side < 0.5f ? "CUCoreLibTabBorderLeft" : "CUCoreLibTabBorderRight", row);
            rect.anchorMin = new Vector2(side, 0f);
            rect.anchorMax = new Vector2(side, 1f);
            rect.pivot = new Vector2(side, 0f);
            rect.offsetMin = new Vector2(side < 0.5f ? 0f : -width, 0f);
            rect.offsetMax = new Vector2(side < 0.5f ? width : 0f, gap);

            var image = rect.gameObject.AddComponent<Image>();
            image.color = Color.white;
            image.raycastTarget = false;
        }

        private static Sprite GetArrowSprite(int direction)
        {
            if (direction < 0 && leftArrowSprite != null) return leftArrowSprite;
            if (direction > 0 && rightArrowSprite != null) return rightArrowSprite;

            var width = ArrowPattern[0].Length;
            var height = ArrowPattern.Length;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var px = direction < 0 ? x : width - 1 - x;
                var lit = ArrowPattern[height - 1 - y][px] == '#';
                texture.SetPixel(x, y, lit ? Color.white : Color.clear);
            }

            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 100f);
            if (direction < 0) leftArrowSprite = sprite;
            else rightArrowSprite = sprite;
            return sprite;
        }

        private float Range => content != null && viewport != null
            ? Mathf.Max(0f, content.rect.width - viewport.rect.width)
            : 0f;

        private float Offset
        {
            get => -content.anchoredPosition.x;
            set
            {
                lastSetOffset = Mathf.Clamp(value, 0f, Range);
                content.anchoredPosition = new Vector2(-lastSetOffset, content.anchoredPosition.y);
            }
        }

        internal void Step(float tabs)
        {
            if (content == null) return;

            var from = easing ? target : Offset;
            target = Mathf.Clamp(from + tabs * tabWidth, 0f, Range);
            easing = true;
        }

        internal void Nudge(float pixels)
        {
            if (content == null) return;

            easing = false;
            Offset += pixels;
        }

        internal void PlayClick()
        {
            if (cam != null) cam.PlayUISound(PlayerCamera.UISoundType.MiniClick);
        }

        private void Update()
        {
            if (content == null || viewport == null) return;

            // A drag (content or scrollbar) took over
            if (easing && Mathf.Abs(Offset - lastSetOffset) > 0.5f) easing = false;

            var wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f && IsMouseOver()) Step(-wheel);

            if (easing)
            {
                var next = Mathf.SmoothDamp(Offset, target, ref velocity, EaseTime, Mathf.Infinity,
                    Time.unscaledDeltaTime);
                if (Mathf.Abs(next - target) < 0.5f)
                {
                    next = target;
                    easing = false;
                    velocity = 0f;
                }

                Offset = next;
            }

            var range = Range;
            var offset = Offset;
            SetActive(leftArrow, range > 0.5f && offset > 0.5f);
            SetActive(rightArrow, range > 0.5f && offset < range - 0.5f);
        }

        private bool IsMouseOver()
        {
            var eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;
            return RectTransformUtility.RectangleContainsScreenPoint(viewport, Input.mousePosition, eventCamera);
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active) go.SetActive(active);
        }
    }

    internal sealed class CraftingTabArrow : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
        IPointerExitHandler
    {
        private const float HoldDelay = 0.3f;
        private const float HoldSpeed = 600f;

        internal CraftingTabStrip strip;
        internal int direction;
        private float heldSince = -1f;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || strip == null) return;

            strip.Step(direction);
            strip.PlayClick();
            heldSince = Time.unscaledTime;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            heldSince = -1f;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            heldSince = -1f;
        }

        private void OnDisable()
        {
            heldSince = -1f;
        }

        private void Update()
        {
            if (heldSince < 0f || strip == null || Time.unscaledTime - heldSince < HoldDelay) return;

            strip.Nudge(direction * HoldSpeed * Time.unscaledDeltaTime);
        }
    }
}
