using System;
using System.Collections.Generic;
using Common.CommonUI;
using ExposureUnnoticed2.Master.Item;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.CommonUI.CommonTab;
using ExposureUnnoticed2.ObjectUI.InventoryPanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HadakaCoat.ObjectsUi.Common.Button;
using HarmonyLib;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class InventoryBackpackPatches
{
    public static int RuntimeBackpackTabIndex { get; private set; } = -1;

    private static bool _subscribed;
    private static bool _loggedLayout;

    public static bool IsBackpackCategory(InventoryPanelView? inv)
        => inv != null && RuntimeBackpackTabIndex >= 0 && (int)inv.currentCategory == RuntimeBackpackTabIndex;

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.Initialize))]
    [HarmonyPrefix]
    public static void InventoryPanelView_Initialize_Prefix(InventoryPanelView __instance)
    {
        try
        {
            EnsureBackpackTabButton(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InventoryBackpackPatches] Error in InventoryPanelView_Initialize_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.Initialize))]
    [HarmonyPostfix]
    public static void InventoryPanelView_Initialize_Postfix(InventoryPanelView __instance)
    {
        try
        {
            BindBackpackTabButton(__instance);

            if (!_subscribed)
            {
                BackpackManager.OnBackpackChanged += OnBackpackChangedHandler;
                _subscribed = true;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InventoryBackpackPatches] Error in InventoryPanelView_Initialize_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.OnDestroy))]
    [HarmonyPostfix]
    public static void InventoryPanelView_OnDestroy_Postfix()
    {
        if (_subscribed)
        {
            BackpackManager.OnBackpackChanged -= OnBackpackChangedHandler;
            _subscribed = false;
        }
    }

    [HarmonyPatch(typeof(CommonTabView), nameof(CommonTabView.Initialize))]
    [HarmonyPostfix]
    public static void CommonTabView_Initialize_Postfix(CommonTabView __instance)
    {
        try
        {
            var inv = InventoryPanelView.Instance;
            if (inv == null || inv.tabView != __instance || __instance.buttonList == null)
                return;

            var parent = __instance.itemParent;
            var tabTf = parent != null ? parent.Find("BackpackTab") : null;
            var backpackBv = tabTf != null ? tabTf.GetComponent<ButtonView>() : null;
            if (backpackBv != null)
            {
                for (int i = 0; i < __instance.buttonList.Count; i++)
                {
                    if (__instance.buttonList[i] == backpackBv)
                    {
                        RuntimeBackpackTabIndex = i;
                        break;
                    }
                }
            }

            // Keep Q/E cycling strictly aligned with the actual ButtonView list bounds
            // so CommonTabView.OnClickTab cannot index past buttonGroupManager.buttons.
            __instance.buttonNum = __instance.buttonList.Count;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InventoryBackpackPatches] Error in CommonTabView_Initialize_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.OnClickCategory))]
    [HarmonyPrefix]
    public static bool InventoryPanelView_OnClickCategory_Prefix(InventoryPanelView __instance, int index)
    {
        try
        {
            if (RuntimeBackpackTabIndex < 0 || index != RuntimeBackpackTabIndex)
                return true;

            __instance.currentCategory = (ItemCategory)RuntimeBackpackTabIndex;
            __instance.currentSelectIndex = 0;

            __instance.equipmentObject?.SetActive(false);
            __instance.adultGoodsObject?.SetActive(false);
            __instance.effectPanelView?.gameObject?.SetActive(false);
            __instance.cosplayView?.Hide();
            __instance.loadoutView?.Hide();
            __instance.equipCountText?.gameObject?.SetActive(false);

            __instance.itemObject?.SetActive(true);
            PopulateBackpackCategory(__instance);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InventoryBackpackPatches] Error in InventoryPanelView_OnClickCategory_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.RefreshItemCategory))]
    [HarmonyPrefix]
    public static bool InventoryPanelView_RefreshItemCategory_Prefix(InventoryPanelView __instance)
    {
        try
        {
            if (!IsBackpackCategory(__instance))
                return true;

            PopulateBackpackCategory(__instance);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InventoryBackpackPatches] Error in InventoryPanelView_RefreshItemCategory_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.ToPadModeIfNeed))]
    [HarmonyPrefix]
    public static void InventoryPanelView_ToPadModeIfNeed_Prefix(InventoryPanelView __instance, out int __state)
    {
        __state = -1;
        if (IsBackpackCategory(__instance))
        {
            __state = RuntimeBackpackTabIndex;
            __instance.currentCategory = ItemCategory.Item;
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.ToPadModeIfNeed))]
    [HarmonyPostfix]
    public static void InventoryPanelView_ToPadModeIfNeed_Postfix(InventoryPanelView __instance, int __state)
    {
        if (__state >= 0)
            __instance.currentCategory = (ItemCategory)__state;
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.LateUpdate))]
    [HarmonyPrefix]
    public static void InventoryPanelView_LateUpdate_Prefix(InventoryPanelView __instance, out int __state)
    {
        __state = -1;
        if (IsBackpackCategory(__instance))
        {
            __state = RuntimeBackpackTabIndex;
            __instance.currentCategory = ItemCategory.Item;
        }
    }

    [HarmonyPatch(typeof(InventoryPanelView), nameof(InventoryPanelView.LateUpdate))]
    [HarmonyPostfix]
    public static void InventoryPanelView_LateUpdate_Postfix(InventoryPanelView __instance, int __state)
    {
        if (__state >= 0)
            __instance.currentCategory = (ItemCategory)__state;
    }

    private static void EnsureBackpackTabButton(InventoryPanelView inv)
    {
        var tabView = inv?.tabView;
        var parent = tabView?.itemParent;
        if (tabView == null || parent == null || parent.childCount == 0)
            return;

        Transform? lastActiveTab = null;
        int activeTabCount = 0;

        for (int i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child == null || child.name == "BackpackTab")
                continue;

            var bvChild = child.GetComponent<ButtonView>();
            if (bvChild != null && child.gameObject.activeInHierarchy)
            {
                lastActiveTab = child;
                activeTabCount++;
            }
        }

        if (!_loggedLayout)
        {
            _loggedLayout = true;
            var names = new List<string>(parent.childCount);
            for (int i = 0; i < parent.childCount; i++)
            {
                var c = parent.GetChild(i);
                bool hasBv = c.GetComponent<ButtonView>() != null;
                names.Add($"{c.name}(active={c.gameObject.activeInHierarchy},bv={hasBv})");
            }
            Plugin.Log.LogInfo($"[InventoryBackpackPatches] tabView.itemParent children: [{string.Join(", ", names)}]");
        }

        var existing = parent.Find("BackpackTab");
        if (existing != null)
        {
            if (lastActiveTab != null)
                existing.SetSiblingIndex(lastActiveTab.GetSiblingIndex() + 1);
            RuntimeBackpackTabIndex = activeTabCount;
            return;
        }

        if (lastActiveTab == null)
            return;

        RuntimeBackpackTabIndex = activeTabCount;

        var clone = UnityEngine.Object.Instantiate(lastActiveTab.gameObject, parent);
        clone.name = "BackpackTab";
        clone.transform.SetSiblingIndex(lastActiveTab.GetSiblingIndex() + 1);
        clone.SetActive(true);

        foreach (var textView in clone.GetComponentsInChildren<CommonTextView>(true))
            UnityEngine.Object.DestroyImmediate(textView);

        var bv = clone.GetComponent<ButtonView>();
        bv?.SetText("Backpack");
        foreach (var tmp in clone.GetComponentsInChildren<TextMeshProUGUI>(true))
            tmp.text = "Backpack";

        tabView.buttonGroupManager?.ReSearchButton(true, false);
    }

    private static void BindBackpackTabButton(InventoryPanelView inv)
    {
        var tabView = inv?.tabView;
        var parent = tabView?.itemParent;
        if (tabView == null || parent == null)
            return;

        var tabTf = parent.Find("BackpackTab");
        if (tabTf == null)
            return;

        foreach (var textView in tabTf.GetComponentsInChildren<CommonTextView>(true))
            UnityEngine.Object.DestroyImmediate(textView);

        var bv = tabTf.GetComponent<ButtonView>();
        bv?.SetText("Backpack");
        foreach (var tmp in tabTf.GetComponentsInChildren<TextMeshProUGUI>(true))
            tmp.text = "Backpack";

        var btn = tabTf.GetComponentInChildren<Button>(true);
        if (btn != null)
        {
            btn.onClick = new Button.ButtonClickedEvent();
            if (bv != null)
            {
                bv.isInitialized = false;
                bv.Initialize();
            }

            var capturedTabView = tabView;
            btn.onClick.AddListener((Action)(() =>
            {
                int idx = RuntimeBackpackTabIndex;
                if (idx >= 0)
                    capturedTabView.OnClickTab(idx);
            }));
        }

        tabView.buttonGroupManager?.ReSearchButton(true, false);
    }

    private static void OnBackpackChangedHandler()
    {
        var inv = InventoryPanelView.Instance;
        if (inv != null &&
            inv.gameObject.activeInHierarchy &&
            IsBackpackCategory(inv))
        {
            PopulateBackpackCategory(inv);
        }
    }

    public static void PopulateBackpackCategory(InventoryPanelView inv)
    {
        if (inv.itemItemParent == null || inv.itemItemPrefab == null)
            return;

        ExternalMethodManager.DestroyChildren(inv.itemItemParent);
        inv.itemViewList?.Clear();

        var dummyMaster = MItem.Get(ItemType.HandcuffKey) ?? MItem.Get(ItemType.Dildo);
        var entries = CollectAllEntries();

        if (entries.Count == 0)
        {
            var emptyGo = UnityEngine.Object.Instantiate(inv.itemItemPrefab, inv.itemItemParent);
            emptyGo.SetActive(true);
            var emptyView = emptyGo.GetComponent<InventoryItemView>();
            if (emptyView != null)
            {
                if (dummyMaster != null)
                    emptyView.Initialize(dummyMaster, 0, (Action<MItemRecord>)(_ => { }), (Action<MItemRecord>)(_ => { }));

                if (emptyView.name != null)
                    emptyView.name.text = "Backpack is empty";
                if (emptyView.num != null)
                    emptyView.num.text = string.Empty;
                if (emptyView.description != null)
                    emptyView.description.text = "Items picked up from other players appear here.";

                emptyView.infoIconObject?.SetActive(false);
                emptyView.useButtonObject?.SetActive(false);
                emptyView.dropButtonObject?.SetActive(false);
                inv.itemViewList?.Add(emptyView);
            }

            inv.itemButtonGroupManager?.ReSearchButton(true, true);
            return;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var rowGo = UnityEngine.Object.Instantiate(inv.itemItemPrefab, inv.itemItemParent);
            rowGo.SetActive(true);

            var itemView = rowGo.GetComponent<InventoryItemView>();
            if (itemView == null)
                continue;

            bool canWear = entry.HoldMode == RemoteHoldMode.Stored
                && BackpackManager.IsWearableType(entry.OwnerItemType)
                && !BackpackManager.IsSlotOccupiedByLocalPlayer(entry.Slot);
            bool canUse = entry.HoldMode == RemoteHoldMode.Stored
                && (BackpackManager.IsToyType(entry.OwnerItemType) || BackpackManager.IsRemoteType(entry.OwnerItemType));

            var capturedEntry = entry;
            var capturedInv = inv;

            Action<MItemRecord> onUseAction = (Action<MItemRecord>)(_ =>
            {
                capturedInv.OnClickBack();
                ExecuteBackpackUseAction(capturedEntry);
            });

            Action<MItemRecord> onDropAction = (Action<MItemRecord>)(_ =>
            {
                capturedInv.OnClickBack();
                BackpackManager.BeginDropRemoteItem(capturedEntry);
            });

            if (dummyMaster != null)
                itemView.Initialize(dummyMaster, 1, onUseAction, onDropAction);

            if (itemView.name != null)
                itemView.name.text = entry.GetDisplayName();
            if (itemView.num != null)
                itemView.num.text = entry.HoldMode == RemoteHoldMode.Worn ? "Worn" : "1";
            if (itemView.description != null)
            {
                itemView.description.text = entry.HoldMode == RemoteHoldMode.Worn
                    ? $"Worn from {entry.OwnerName}"
                    : $"Borrowed from {entry.OwnerName}";
            }

            itemView.infoIconObject?.SetActive(false);

            if (itemView.useButtonObject != null)
            {
                itemView.useButtonObject.SetActive(canWear || canUse);
                if (canWear)
                {
                    var label = itemView.useButtonObject.GetComponentInChildren<TextMeshProUGUI>(true);
                    if (label != null)
                        label.text = "Wear";
                }
            }

            if (itemView.dropButtonObject != null)
                itemView.dropButtonObject.SetActive(true);

            inv.itemViewList?.Add(itemView);
        }

        inv.itemButtonGroupManager?.ReSearchButton(true, true);
    }

    private static List<BackpackManager.BackpackItemEntry> CollectAllEntries()
    {
        var result = new List<BackpackManager.BackpackItemEntry>();

        foreach (var kv in BackpackManager.LocalWornWearables)
            result.Add(kv.Value);

        var stored = BackpackManager.LocalBackpack;
        for (int i = 0; i < stored.Count; i++)
            result.Add(stored[i]);

        return result;
    }

    private static void ExecuteBackpackUseAction(BackpackManager.BackpackItemEntry entry)
    {
        if (BackpackManager.IsToyType(entry.OwnerItemType))
        {
            if (BackpackManager.TryCanUseHand(sendMessage: true))
                BackpackManager.BeginPlaceRemoteDildoViaChooser(entry.OwnerPeerId, entry.OwnerItemType);
            return;
        }

        if (BackpackManager.IsRemoteType(entry.OwnerItemType))
        {
            BackpackManager.TriggerRemoteVibratorSwitch(entry.OwnerPeerId, RemoteDeviceKind.Vibrator);
            return;
        }

        if (BackpackManager.IsWearableType(entry.OwnerItemType))
            BackpackManager.BeginWearRemoteFromBackpack(entry);
    }
}
