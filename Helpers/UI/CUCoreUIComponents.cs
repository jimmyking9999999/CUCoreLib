using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    public sealed class CUCoreUIId : MonoBehaviour
    {
        public string id;
    }

    internal sealed class CUCoreUIScreenBehaviour : MonoBehaviour
    {
        internal CUCoreUIScreen Screen;

        private void Update()
        {
            if (Screen == null || !Screen.IsOpen || CUCoreUI.IsTyping) return;
            KeyCode key;
            try
            {
                key = KeyBinds.GetBind("pause");
            }
            catch (System.Exception)
            {
                key = KeyCode.Escape;
            }

            // Prevent pauses
            if (Input.GetKeyDown(key)) CUCoreUI.CloseTopForEscape();
        }

        private void OnDestroy()
        {
            Screen?.OnOwnerDestroyed();
        }
    }

    internal sealed class CUCoreUIDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        internal CUCoreUIScreen Screen;
        internal CUCoreUIItem Item;
        internal string TargetId;

        private RectTransform target;
        private Vector2 grabOffset;

        private RectTransform Target
        {
            get
            {
                if (target != null) return target;
                var go = Item?.GetObject(TargetId) ?? Screen?.GetObject(TargetId);
                target = go != null ? go.transform as RectTransform : transform as RectTransform;
                return target;
            }
        }

        private static Camera CameraFor(Component c)
        {
            var canvas = c.GetComponentInParent<Canvas>();
            canvas = canvas != null ? canvas.rootCanvas : null;
            return canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        }

        private bool ToParent(Vector2 screenPos, out Vector2 local)
        {
            local = Vector2.zero;
            var parent = Target != null ? Target.parent as RectTransform : null;
            return parent != null && RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screenPos, CameraFor(this), out local);
        }

        internal void BeginAt(Vector2 screenPos)
        {
            if (Target != null && ToParent(screenPos, out var local)) grabOffset = Target.anchoredPosition - local;
        }

        internal void DragTo(Vector2 screenPos)
        {
            if (Target != null && ToParent(screenPos, out var local)) Target.anchoredPosition = local + grabOffset;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            BeginAt(eventData.position);
        }

        public void OnDrag(PointerEventData eventData)
        {
            DragTo(eventData.position);
        }
    }
    internal sealed class CUCoreUIHandPointer : MonoBehaviour
    {
        internal CUCoreUIScreen Screen;

        private readonly List<RaycastResult> hits = new List<RaycastResult>();
        private GraphicRaycaster raycaster;
        private Slider capturedSlider;
        private CUCoreUIDragHandle capturedDrag;

        private void Awake()
        {
            raycaster = GetComponent<GraphicRaycaster>();
        }

        private Vector2 HandScreenPosition(Transform hand)
        {
            var canvas = GetComponentInParent<Canvas>();
            var root = canvas != null ? canvas.rootCanvas : null;
            var cam = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            return RectTransformUtility.WorldToScreenPoint(cam, hand.position);
        }

        private void Update()
        {
            var game = MinigameBase.main;
            if (game == null || game.currentMinigame == null || game.handTransform == null || raycaster == null || EventSystem.current == null)
                return;

            var pos = HandScreenPosition(game.handTransform);

            if (game.handStoppedClicking)
            {
                capturedSlider = null;
                capturedDrag = null;
            }

            if (game.handClicking)
            {
                if (capturedSlider != null) SetSlider(capturedSlider, pos);
                if (capturedDrag != null) capturedDrag.DragTo(pos);
            }

            var wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f) Scroll(pos, wheel);

            if (!game.handStartedClicking) return;
            foreach (var hit in Raycast(pos))
                if (Press(hit.gameObject.transform, pos)) break;
        }

        private List<RaycastResult> Raycast(Vector2 pos)
        {
            hits.Clear();
            // A disabled raycaster still raycasts when asked directly; it just isn't fed real mouse events.
            raycaster.Raycast(new PointerEventData(EventSystem.current) { position = pos }, hits);
            hits.Sort((a, b) => b.depth.CompareTo(a.depth));
            return hits;
        }

        private bool Press(Transform target, Vector2 pos)
        {
            var submit = new BaseEventData(EventSystem.current);
            for (var current = target; current != null && current.IsChildOf(transform); current = current.parent)
            {
                var go = current.gameObject;
                if (go.TryGetComponent(out Button button) && button.IsInteractable())
                {
                    button.OnSubmit(submit);
                    return true;
                }

                if (go.TryGetComponent(out Toggle toggle) && toggle.IsInteractable())
                {
                    toggle.OnSubmit(submit);
                    return true;
                }

                if (go.TryGetComponent(out TMP_Dropdown dropdown) && dropdown.IsInteractable())
                {
                    if (dropdown.options.Count > 0) dropdown.value = (dropdown.value + 1) % dropdown.options.Count;
                    return true;
                }

                if (go.TryGetComponent(out TMP_InputField input) && input.IsInteractable())
                {
                    input.ActivateInputField();
                    return true;
                }

                if (go.TryGetComponent(out Slider slider) && slider.IsInteractable())
                {
                    capturedSlider = slider;
                    SetSlider(slider, pos);
                    return true;
                }

                if (go.TryGetComponent(out CUCoreUIDragHandle drag))
                {
                    capturedDrag = drag;
                    drag.BeginAt(pos);
                    return true;
                }
            }

            return false;
        }

        private void Scroll(Vector2 pos, float wheel)
        {
            foreach (var hit in Raycast(pos))
            {
                var scroll = hit.gameObject.GetComponentInParent<ScrollRect>();
                if (scroll == null || !scroll.transform.IsChildOf(transform) || scroll.content == null || scroll.viewport == null) continue;
                var overflow = scroll.content.rect.height - scroll.viewport.rect.height;
                if (overflow <= 0f) return;
                scroll.verticalNormalizedPosition = Mathf.Clamp01(scroll.verticalNormalizedPosition + wheel * scroll.scrollSensitivity / overflow);
                return;
            }
        }

        private static void SetSlider(Slider slider, Vector2 pos)
        {
            var area = slider.handleRect != null ? slider.handleRect.parent as RectTransform : slider.transform as RectTransform;
            if (area == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(area, pos, null, out var local)) return;
            var t = Mathf.Clamp01((local.x - area.rect.xMin) / Mathf.Max(1f, area.rect.width));
            slider.value = Mathf.Lerp(slider.minValue, slider.maxValue, t);
        }
    }
}
