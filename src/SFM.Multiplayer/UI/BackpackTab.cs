using System;
using System.Collections.Generic;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;
using Object = UnityEngine.Object;

namespace SFM.Multiplayer.UI;

public class BackpackTab
{
    public GameObject Root { get; }

    private readonly Text _headerLabel;
    private readonly Text _emptyLabel;
    private readonly GameObject _listContent;

    private bool _dirty = true;
    private float _refreshTimer;

    public BackpackTab(GameObject parent)
    {
        Root = UIFactory.CreateVerticalGroup(
            parent,
            "BackpackTab",
            true,
            false,
            true,
            true,
            8,
            new Vector4(10, 10, 10, 10),
            UIHelpers.PanelBgColor);
        UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

        var headerRow = UIFactory.CreateHorizontalGroup(
            Root,
            "BackpackHeaderRow",
            false,
            false,
            true,
            true,
            6,
            Vector4.zero,
            Color.clear,
            TextAnchor.MiddleLeft);
        UIFactory.SetLayoutElement(headerRow, minHeight: 26, preferredHeight: 26, flexibleWidth: 9999, flexibleHeight: 0);

        _headerLabel = UIFactory.CreateLabel(
            headerRow,
            "BackpackHeader",
            "<b>Backpack (0)</b>",
            TextAnchor.MiddleLeft,
            Color.white,
            true,
            14);
        _headerLabel.raycastTarget = false;
        UIFactory.SetLayoutElement(_headerLabel.gameObject, minHeight: 24, flexibleWidth: 1, flexibleHeight: 0);

        var refreshBtn = UIFactory.CreateButton(headerRow, "RefreshBackpackBtn", "Refresh", UIHelpers.ButtonNormalColor);
        UIFactory.SetLayoutElement(refreshBtn.Component.gameObject, minWidth: 74, minHeight: 24, preferredHeight: 24);
        refreshBtn.ButtonText.raycastTarget = false;
        refreshBtn.Component.onClick.AddListener((Action)(() =>
        {
            _dirty = true;
            RebuildList();
        }));

        _emptyLabel = UIFactory.CreateLabel(
            Root,
            "BackpackEmpty",
            "No borrowed items.",
            TextAnchor.MiddleCenter,
            UIHelpers.TextMuted,
            false,
            12);
        _emptyLabel.raycastTarget = false;
        UIFactory.SetLayoutElement(_emptyLabel.gameObject, minHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

        var scrollObj = UIFactory.CreateScrollView(Root, "BackpackScroll", out GameObject content, out _, UIHelpers.ElementBgColor);
        UIFactory.SetLayoutElement(scrollObj, minHeight: 120, flexibleWidth: 9999, flexibleHeight: 9999);
        _listContent = content;

        BackpackManager.OnBackpackChanged += () => _dirty = true;
        RebuildList();
    }

    public void Refresh()
    {
        _dirty = true;
    }

    public void Update()
    {
        _refreshTimer += Time.unscaledDeltaTime;
        if (_dirty || _refreshTimer >= 0.5f)
        {
            _refreshTimer = 0f;
            if (_dirty)
            {
                _dirty = false;
                RebuildList();
            }
        }
    }

    private void RebuildList()
    {
        var entries = new List<BackpackManager.BackpackItemEntry>();
        foreach (var kv in BackpackManager.LocalWornWearables)
            entries.Add(kv.Value);

        var stored = BackpackManager.LocalBackpack;
        for (int i = 0; i < stored.Count; i++)
            entries.Add(stored[i]);

        _headerLabel.text = $"<b>Backpack ({entries.Count})</b>";

        for (int i = _listContent.transform.childCount - 1; i >= 0; i--)
            Object.Destroy(_listContent.transform.GetChild(i).gameObject);

        _emptyLabel.gameObject.SetActive(entries.Count == 0);

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var row = UIFactory.CreateHorizontalGroup(
                _listContent,
                $"BackpackRow_{i}",
                false,
                false,
                true,
                true,
                6,
                new Vector4(6, 4, 6, 4),
                new Color(0.14f, 0.15f, 0.19f, 1f),
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(row, minHeight: 32, preferredHeight: 32, flexibleWidth: 9999, flexibleHeight: 0);

            var nameLbl = UIFactory.CreateLabel(
                row,
                "ItemLabel",
                entry.GetDisplayName(),
                TextAnchor.MiddleLeft,
                Color.white,
                false,
                13);
            nameLbl.raycastTarget = false;
            UIFactory.SetLayoutElement(nameLbl.gameObject, minHeight: 24, flexibleWidth: 1, flexibleHeight: 0);

            bool canWear = entry.HoldMode == RemoteHoldMode.Stored
                && BackpackManager.IsWearableType(entry.OwnerItemType)
                && !BackpackManager.IsSlotOccupiedByLocalPlayer(entry.Slot);
            bool canUse = entry.HoldMode == RemoteHoldMode.Stored
                && (BackpackManager.IsToyType(entry.OwnerItemType) || BackpackManager.IsRemoteType(entry.OwnerItemType));

            if (canWear || canUse)
            {
                string actionText = canWear ? "Wear" : "Use";
                var captured = entry;
                ButtonRef actionBtn = UIFactory.CreateButton(row, "ActionBtn", actionText, UIHelpers.ButtonHighlightColor);
                UIFactory.SetLayoutElement(actionBtn.Component.gameObject, minWidth: 64, minHeight: 24, preferredHeight: 24);
                actionBtn.ButtonText.raycastTarget = false;
                actionBtn.Component.onClick.AddListener((Action)(() =>
                {
                    if (BackpackManager.IsToyType(captured.OwnerItemType))
                    {
                        if (BackpackManager.TryCanUseHand(true))
                            BackpackManager.BeginPlaceRemoteDildoViaChooser(captured.OwnerPeerId, captured.OwnerItemType);
                    }
                    else if (BackpackManager.IsRemoteType(captured.OwnerItemType))
                    {
                        BackpackManager.TriggerRemoteVibratorSwitch(captured.OwnerPeerId, RemoteDeviceKind.Vibrator);
                    }
                    else if (BackpackManager.IsWearableType(captured.OwnerItemType))
                    {
                        BackpackManager.BeginWearRemoteFromBackpack(captured);
                    }
                }));
            }

            var capturedDrop = entry;
            ButtonRef dropBtn = UIFactory.CreateButton(row, "DropBtn", "Drop", UIHelpers.ButtonNormalColor);
            UIFactory.SetLayoutElement(dropBtn.Component.gameObject, minWidth: 64, minHeight: 24, preferredHeight: 24);
            dropBtn.ButtonText.raycastTarget = false;
            dropBtn.Component.onClick.AddListener((Action)(() => BackpackManager.BeginDropRemoteItem(capturedDrop)));
        }
    }
}
