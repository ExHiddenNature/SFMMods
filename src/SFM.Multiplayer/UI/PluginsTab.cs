using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;
using Object = UnityEngine.Object;

namespace SFM.Multiplayer.UI;

public class PluginsTab
{
    private sealed class MountedEntry
    {
        public readonly PluginTabRegistry.Entry RegistryEntry;
        public readonly GameObject Container;
        public ButtonRef? TabButton;

        public MountedEntry(PluginTabRegistry.Entry registryEntry, GameObject container)
        {
            RegistryEntry = registryEntry;
            Container = container;
        }
    }

    public GameObject Root { get; }

    private readonly GameObject _emptyContainer;
    private readonly GameObject _subTabBar;
    private readonly GameObject _contentArea;

    private readonly Dictionary<string, MountedEntry> _mountedById = new(StringComparer.Ordinal);
    private readonly List<MountedEntry> _orderedMounted = new();
    private readonly List<ButtonRef> _subTabButtons = new();
    private readonly List<UnityAction> _subTabActions = new();

    private string? _selectedId;
    private bool _dirty = true;

    public PluginsTab(GameObject parent)
    {
        Root = UIFactory.CreateVerticalGroup(
            parent,
            "PluginsTab",
            true,
            false,
            true,
            true,
            6,
            new Vector4(6, 6, 6, 6),
            UIHelpers.PanelBgColor);
        UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

        // Placeholder when no sister plugins have registered a tab
        _emptyContainer = UIFactory.CreateVerticalGroup(
            Root,
            "PluginsEmptyBox",
            true,
            false,
            true,
            true,
            6,
            new Vector4(12, 24, 12, 24),
            UIHelpers.HeaderBgColor,
            TextAnchor.MiddleCenter);
        UIFactory.SetLayoutElement(_emptyContainer, flexibleWidth: 9999, flexibleHeight: 9999);

        var emptyTitle = UIFactory.CreateLabel(
            _emptyContainer,
            "PluginsEmptyTitle",
            "<b>No plugins installed.</b>",
            TextAnchor.MiddleCenter,
            Color.white,
            true,
            14);
        emptyTitle.raycastTarget = false;
        UIFactory.SetLayoutElement(emptyTitle.gameObject, minHeight: 24, preferredHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);

        var emptySubtitle = UIFactory.CreateLabel(
            _emptyContainer,
            "PluginsEmptySubtitle",
            "Multiplayer sister mods that register a menu tab will appear here.",
            TextAnchor.MiddleCenter,
            UIHelpers.TextMuted,
            true,
            12);
        emptySubtitle.raycastTarget = false;
        UIFactory.SetLayoutElement(emptySubtitle.gameObject, minHeight: 22, preferredHeight: 22, flexibleWidth: 9999, flexibleHeight: 0);

        // Sub-tab bar for installed plugins
        _subTabBar = UIFactory.CreateHorizontalGroup(
            Root,
            "PluginsSubTabBar",
            false,
            false,
            true,
            true,
            4,
            new Vector4(4, 4, 4, 4),
            UIHelpers.HeaderBgColor,
            TextAnchor.MiddleLeft);
        UIFactory.SetLayoutElement(_subTabBar, minHeight: 34, preferredHeight: 34, flexibleWidth: 9999, flexibleHeight: 0);

        // Shared container for mounted plugin views
        _contentArea = UIFactory.CreateUIObject("PluginsContentArea", Root);
        UIFactory.SetLayoutGroup<VerticalLayoutGroup>(_contentArea, true, true, true, true);
        UIFactory.SetLayoutElement(_contentArea, flexibleWidth: 9999, flexibleHeight: 9999);

        PluginTabRegistry.TabsChanged += () => _dirty = true;
        ReconcileRegisteredTabs();
    }

    public void Refresh()
    {
        if (_dirty)
            ReconcileRegisteredTabs();

        InvokeActiveRefresh();
    }

    public void Update()
    {
        if (_dirty)
        {
            ReconcileRegisteredTabs();
            InvokeActiveRefresh();
        }

        if (_selectedId != null && _mountedById.TryGetValue(_selectedId, out var active))
        {
            try
            {
                active.RegistryEntry.Registration.OnUpdate?.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[PluginsTab] Error in plugin tab '{_selectedId}' OnUpdate: {ex}");
            }
        }
    }

    private void ReconcileRegisteredTabs()
    {
        _dirty = false;
        var snapshot = PluginTabRegistry.GetSnapshot();

        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < snapshot.Count; i++)
            activeIds.Add(snapshot[i].Registration.Id);

        // Unmount removed tabs
        var toRemove = new List<string>();
        foreach (var existingId in _mountedById.Keys)
        {
            if (!activeIds.Contains(existingId))
                toRemove.Add(existingId);
        }

        for (int i = 0; i < toRemove.Count; i++)
        {
            string id = toRemove[i];
            if (_mountedById.TryGetValue(id, out var removed))
            {
                _mountedById.Remove(id);
                if (removed.Container != null)
                {
                    removed.Container.transform.SetParent(null, false);
                    Object.Destroy(removed.Container);
                }
            }
        }

        // Mount newly registered tabs and rebuild ordered list
        _orderedMounted.Clear();
        for (int i = 0; i < snapshot.Count; i++)
        {
            var entry = snapshot[i];
            string id = entry.Registration.Id;

            if (!_mountedById.TryGetValue(id, out var mounted))
            {
                var container = UIFactory.CreateVerticalGroup(
                    _contentArea,
                    $"PluginContainer_{id}",
                    true,
                    false,
                    true,
                    true,
                    0,
                    Vector4.zero,
                    Color.clear);
                UIFactory.SetLayoutElement(container, flexibleWidth: 9999, flexibleHeight: 9999);

                try
                {
                    entry.Registration.OnBuildUi(container);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"[PluginsTab] Error building UI for plugin '{id}': {ex}");
                    var errLabel = UIFactory.CreateLabel(
                        container,
                        "BuildErrorLabel",
                        $"Failed to build UI for {entry.Registration.Title}. See log for details.",
                        TextAnchor.MiddleCenter,
                        UIHelpers.DangerRed,
                        true,
                        12);
                    errLabel.raycastTarget = false;
                    UIFactory.SetLayoutElement(errLabel.gameObject, flexibleWidth: 9999, flexibleHeight: 9999);
                }

                mounted = new MountedEntry(entry, container);
                _mountedById[id] = mounted;
            }

            _orderedMounted.Add(mounted);
        }

        // Rebuild sub-tab bar buttons
        _subTabButtons.Clear();
        _subTabActions.Clear();
        for (int i = _subTabBar.transform.childCount - 1; i >= 0; i--)
        {
            var child = _subTabBar.transform.GetChild(i);
            child.SetParent(null, false);
            Object.Destroy(child.gameObject);
        }

        for (int i = 0; i < _orderedMounted.Count; i++)
        {
            var mounted = _orderedMounted[i];
            string id = mounted.RegistryEntry.Registration.Id;
            string title = mounted.RegistryEntry.Registration.Title;

            var btn = UIFactory.CreateButton(_subTabBar, $"SubTab_{id}", title, UIHelpers.ButtonNormalColor);
            UIFactory.SetLayoutElement(btn.Component.gameObject, minWidth: 72, minHeight: 26, preferredHeight: 26, flexibleWidth: 1, flexibleHeight: 0);
            btn.Component.interactable = true;
            if (btn.Component.targetGraphic != null)
                btn.Component.targetGraphic.raycastTarget = true;
            if (btn.ButtonText != null)
            {
                btn.ButtonText.fontSize = 12;
                btn.ButtonText.raycastTarget = false;
            }

            UnityAction action = (Action)(() => SelectSubTab(id));
            btn.Component.onClick.AddListener(action);
            _subTabButtons.Add(btn);
            _subTabActions.Add(action);
            mounted.TabButton = btn;
        }

        bool hasPlugins = _orderedMounted.Count > 0;
        _emptyContainer.SetActive(!hasPlugins);
        _subTabBar.SetActive(hasPlugins);
        _contentArea.SetActive(hasPlugins);

        if (!hasPlugins)
        {
            _selectedId = null;
        }
        else if (_selectedId == null || !_mountedById.ContainsKey(_selectedId))
        {
            _selectedId = _orderedMounted[0].RegistryEntry.Registration.Id;
        }

        ApplySelectionVisuals();

        var rootRect = Root.GetComponent<RectTransform>();
        if (rootRect != null)
            LayoutRebuilder.ForceRebuildLayoutImmediate(rootRect);
    }

    private void SelectSubTab(string id)
    {
        if (!_mountedById.ContainsKey(id))
            return;

        _selectedId = id;
        ApplySelectionVisuals();
        InvokeActiveRefresh();
    }

    private void ApplySelectionVisuals()
    {
        for (int i = 0; i < _orderedMounted.Count; i++)
        {
            var mounted = _orderedMounted[i];
            bool isSelected = string.Equals(mounted.RegistryEntry.Registration.Id, _selectedId, StringComparison.Ordinal);
            if (mounted.Container != null && mounted.Container.activeSelf != isSelected)
                mounted.Container.SetActive(isSelected);
            if (mounted.TabButton != null)
                UIHelpers.SetButtonState(mounted.TabButton, isSelected);
        }
    }

    private void InvokeActiveRefresh()
    {
        if (_selectedId == null || !_mountedById.TryGetValue(_selectedId, out var active))
            return;

        try
        {
            active.RegistryEntry.Registration.OnRefresh?.Invoke();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PluginsTab] Error refreshing plugin tab '{_selectedId}': {ex}");
        }
    }
}
