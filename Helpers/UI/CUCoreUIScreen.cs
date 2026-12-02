using System;
using System.Collections.Generic;
using CUCoreLib.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CUCoreLib.Helpers
{
    public sealed class CUCoreUIScreen
    {
        private readonly Dictionary<string, GameObject> objects = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<CUCoreUIItem>> spawned = new Dictionary<string, List<CUCoreUIItem>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> selectedTabs = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, ToggleGroup> toggleGroups = new Dictionary<string, ToggleGroup>(StringComparer.Ordinal);
        private bool closing;

        internal CUCoreUIScreen(CUCoreUIDocument document, GameObject root, GameObject owner, object host)
        {
            Document = document;
            Root = root;
            Owner = owner;
            Host = host;
        }

        internal CUCoreUIDocument Document { get; }

        internal Dictionary<string, CUCoreUIElement> Elements { get; } = new Dictionary<string, CUCoreUIElement>(StringComparer.Ordinal);

        internal GameObject Owner { get; }

        public string Name => Document.name;

        public GameObject Root { get; }

        public RectTransform Rect => Root != null ? Root.transform as RectTransform : null;

        public object Host { get; }

        public bool IsOpen => Root != null && !closing;

        public event Action Closed;


        public GameObject GetObject(string id)
        {
            return !string.IsNullOrEmpty(id) && objects.TryGetValue(id, out var go) && go != null ? go : null;
        }

        public T Get<T>(string id) where T : Component
        {
            TryGet(id, out T component);
            return component;
        }

        public bool TryGet<T>(string id, out T component) where T : Component
        {
            component = null;
            var go = GetObject(id);
            if (go == null) return false;
            component = go.GetComponent<T>() ?? go.GetComponentInChildren<T>(true);
            return component != null;
        }

        public void SetText(string id, string text)
        {
            CUCoreUIBuilder.SetText(GetObject(id), text);
        }

        public void SetSprite(string id, Sprite sprite)
        {
            CUCoreUIBuilder.SetSprite(GetObject(id), sprite);
        }

        public bool SetVisible(string id, bool visible)
        {
            var go = GetObject(id);
            if (go == null) return false;
            go.SetActive(visible);
            return true;
        }

        public void SetInteractable(string id, bool interactable)
        {
            if (TryGet(id, out Selectable selectable)) selectable.interactable = interactable;
        }

        // Tabs
        public string SelectedTab(string group)
        {
            return selectedTabs.TryGetValue(group ?? "", out var page) ? page : null;
        }

        public void SelectTab(string group, string pageId)
        {
            if (string.IsNullOrEmpty(group)) return;
            selectedTabs[group] = pageId;
            foreach (var element in Elements.Values)
            {
                if (element.type != "button" || element.tabGroup != group) continue;
                var selected = element.tabPage == pageId;
                if (!string.IsNullOrEmpty(element.tabPage)) SetVisible(element.tabPage, selected);
                var tab = GetObject(element.id);
                if (tab != null && tab.TryGetComponent(out Image image))
                {
                    var sprite = CUCoreUIAssets.Resolve(selected ? (string.IsNullOrEmpty(element.selectedSprite) ? "darkenedUiBlockNano" : element.selectedSprite) : element.sprite,
                        element.spriteBorder, element.spritePpu, Host?.GetType().Assembly);
                    if (sprite != null) image.sprite = sprite;
                }
            }
        }

        // Templates

        public CUCoreUIItem Spawn(string templateId)
        {
            var template = GetObject(templateId);
            if (template == null || !Elements.TryGetValue(templateId, out var element) || !element.template)
            {
                return null;
            }

            if (!spawned.TryGetValue(templateId, out var list)) spawned[templateId] = list = new List<CUCoreUIItem>();
            var clone = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
            clone.name = $"{template.name} ({list.Count + 1})";
            var last = list.Count > 0 && list[list.Count - 1].Root != null ? list[list.Count - 1].Root.transform : template.transform;
            clone.transform.SetSiblingIndex(last.GetSiblingIndex() + 1);
            var item = new CUCoreUIItem(this, templateId, clone, list.Count);
            list.Add(item);
            CUCoreUIBuilder.BindSpawned(this, item);
            clone.SetActive(true);
            return item;
        }

        public IReadOnlyList<CUCoreUIItem> GetSpawned(string templateId)
        {
            return spawned.TryGetValue(templateId, out var list) ? list : (IReadOnlyList<CUCoreUIItem>)Array.Empty<CUCoreUIItem>();
        }

        public void ClearSpawned(string templateId)
        {
            if (!spawned.TryGetValue(templateId, out var list)) return;
            foreach (var item in list)
                if (item.Root != null) UnityEngine.Object.Destroy(item.Root);
            list.Clear();
        }

        internal void Forget(CUCoreUIItem item)
        {
            if (!spawned.TryGetValue(item.TemplateId, out var list)) return;
            list.Remove(item);
            for (var i = 0; i < list.Count; i++) list[i].Index = i;
        }


        public void Close()
        {
            if (closing) return;
            closing = true;
            CUCoreUI.Unregister(this);
            try
            {
                Closed?.Invoke();
            }
            catch /*()*/
            {
            }

            if (Owner != null) UnityEngine.Object.Destroy(Owner);
        }

        // When destroyed externally, e.g. bug or other closure (like another mod)
        internal void OnOwnerDestroyed()
        {
            if (closing) return;
            closing = true;
            CUCoreUI.Unregister(this);
            try
            {
                Closed?.Invoke();
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log.LogError($"Closed handler of {Name} threw: {ex}");
            }
        }

        internal void Register(string id, GameObject go)
        {
            if (!string.IsNullOrEmpty(id) && go != null) objects[id] = go;
        }

        internal ToggleGroup ToggleGroupFor(string name)
        {
            if (toggleGroups.TryGetValue(name, out var group) && group != null) return group;
            var go = new GameObject($"ToggleGroup {name}", typeof(RectTransform));
            go.transform.SetParent(Root.transform, false);
            group = go.AddComponent<ToggleGroup>();
            group.allowSwitchOff = false;
            toggleGroups[name] = group;
            return group;
        }
    }

    public sealed class CUCoreUIItem
    {
        private readonly Dictionary<string, GameObject> objects = new Dictionary<string, GameObject>(StringComparer.Ordinal);

        internal CUCoreUIItem(CUCoreUIScreen screen, string templateId, GameObject root, int index)
        {
            Screen = screen;
            TemplateId = templateId;
            Root = root;
            Index = index;
            foreach (var marker in root.GetComponentsInChildren<CUCoreUIId>(true))
                if (!string.IsNullOrEmpty(marker.id) && !objects.ContainsKey(marker.id)) objects[marker.id] = marker.gameObject;
        }

        public CUCoreUIScreen Screen { get; }

        public string TemplateId { get; }

        public GameObject Root { get; }

        public int Index { get; internal set; }

        public object Tag { get; set; }

        public GameObject GetObject(string id)
        {
            return !string.IsNullOrEmpty(id) && objects.TryGetValue(id, out var go) && go != null ? go : null;
        }

        public T Get<T>(string id) where T : Component
        {
            var go = GetObject(id);
            return go == null ? null : go.GetComponent<T>() ?? go.GetComponentInChildren<T>(true);
        }

        public CUCoreUIItem SetText(string id, string text)
        {
            CUCoreUIBuilder.SetText(GetObject(id), text);
            return this;
        }

        public CUCoreUIItem SetSprite(string id, Sprite sprite)
        {
            CUCoreUIBuilder.SetSprite(GetObject(id), sprite);
            return this;
        }

        public CUCoreUIItem SetVisible(string id, bool visible)
        {
            GetObject(id)?.SetActive(visible);
            return this;
        }

        public CUCoreUIItem OnClick(string id, Action action)
        {
            var button = Get<Button>(id);
            if (button != null && action != null) button.onClick.AddListener(() => action());
            return this;
        }

        public void Destroy()
        {
            Screen.Forget(this);
            if (Root != null) UnityEngine.Object.Destroy(Root);
        }

        internal TMP_Text Text(string id)
        {
            return Get<TMP_Text>(id);
        }
    }
}
