using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.InteractMenuPanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HadakaCoat.Objects3D.Dildo;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;
using UnityEngine.UI;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class InteractAndWearablePatches
{
    [HarmonyPatch(typeof(InteractMenuPanelView), nameof(InteractMenuPanelView.Initialize), [typeof(Il2CppReferenceArray<InteractMenuItemModel>)])]
    [HarmonyPrefix]
    public static void InteractMenuPanelView_Initialize_Prefix(
        InteractMenuPanelView __instance,
        Il2CppReferenceArray<InteractMenuItemModel> models)
    {
        try
        {
            if (models == null || __instance.buttons == null || __instance.buttons.Length == 0)
                return;

            int needed = models.Length;
            int existing = __instance.buttons.Length;
            bool didClone = false;

            if (needed > existing)
            {
                var template = __instance.buttons[0];
                var parent = template != null ? template.transform.parent : null;
                if (template != null && parent != null)
                {
                    var expanded = new Il2CppReferenceArray<InteractMenuItemView>(needed);
                    for (int i = 0; i < existing; i++)
                        expanded[i] = __instance.buttons[i];

                    for (int i = existing; i < needed; i++)
                    {
                        var cloneGo = UnityEngine.Object.Instantiate(template.gameObject, parent);
                        cloneGo.name = $"ItemButton_Dynamic_{i}";
                        cloneGo.transform.SetSiblingIndex(template.transform.GetSiblingIndex() + i);
                        var itemView = cloneGo.GetComponent<InteractMenuItemView>();
                        expanded[i] = itemView;
                        didClone = true;
                    }

                    __instance.buttons = expanded;
                }
            }

            if (didClone)
            {
                for (int i = existing; i < __instance.buttons.Length; i++)
                {
                    var itemView = __instance.buttons[i];
                    if (itemView == null)
                        continue;

                    var btn = itemView.GetComponentInChildren<Button>(true);
                    if (btn == null)
                        continue;

                    int capturedIndex = i;
                    var capturedPanel = __instance;
                    btn.onClick = new Button.ButtonClickedEvent();
                    btn.onClick.AddListener((Action)(() => capturedPanel.OnClick(capturedIndex)));
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in InteractMenuPanelView_Initialize_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(InteractMenuPanelView), nameof(InteractMenuPanelView.OnClick))]
    [HarmonyPrefix]
    public static bool InteractMenuPanelView_OnClick_Prefix(InteractMenuPanelView __instance, int index)
    {
        try
        {
            bool hasVanillaEntry = false;
            var currentController = InteractManager.CurrentInteractModel?.Controller;
            if (currentController?.MenuAction != null && currentController.MenuAction.ContainsKey(index))
                hasVanillaEntry = true;

            if (hasVanillaEntry && !BackpackManager.IsCustomInteractMenuOpen)
                return true;

            if (__instance.isClosed || __instance.itemModels == null)
                return false;

            if (index < 0 || index >= __instance.itemModels.Length)
                return false;

            var model = __instance.itemModels[index];
            var callback = model?.OnClick;
            BackpackManager.IsCustomInteractMenuOpen = false;

            Scheduler.DelayFlame((Action)(() =>
            {
                try
                {
                    callback?.Invoke();
                }
                catch (Exception cbEx)
                {
                    Plugin.Log.LogError($"[InteractAndWearablePatches] Custom menu callback error: {cbEx}");
                }
            }), 2);

            __instance.Close();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in InteractMenuPanelView_OnClick_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(InteractMenuPanelView), nameof(InteractMenuPanelView.OnDestroy))]
    [HarmonyPostfix]
    public static void InteractMenuPanelView_OnDestroy_Postfix()
    {
        BackpackManager.IsCustomInteractMenuOpen = false;
    }

    [HarmonyPatch(typeof(InteractAreaController), nameof(InteractAreaController.OnInteract))]
    [HarmonyPrefix]
    public static bool InteractAreaController_OnInteract_Prefix(InteractAreaController __instance, InteractEvent evt)
    {
        try
        {
            if (evt?.Model?.Controller == null || evt.Model.Controller != __instance)
                return true;

            var puppetInteract = __instance.GetComponent<PuppetInteractMarker>();
            if (puppetInteract != null)
            {
                PlayerInteractionManager.HandlePlayerInteract(puppetInteract.PeerId);
                return false;
            }

            var marker = __instance.GetComponentInParent<RemotePlacedItemMarker>();
            if (marker == null)
            {
                // Still guard our own local dildo against concurrent remote use.
                var localDildo = __instance.GetComponentInParent<DildoController>();
                if (localDildo != null &&
                    PlacedObjectSyncManager.IsObjectOccupiedByOther(NetworkManager.LocalPeerId, localDildo.DildoId, out ulong localDildoUser))
                {
                    BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(localDildoUser)} is using this");
                    return false;
                }

                return true;
            }

            if (PlacedObjectSyncManager.IsObjectOccupiedByOther(marker.OwnerPeerId, marker.OwnerItemType, out ulong user))
            {
                BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(user)} is using this");
                return false;
            }

            // Toys (Floor / Wall Dildo) use the native Use / PickUp menu and animations;
            // PickDildo and PlayerAction.ChangeAction handle Backpack storage & lock sync.
            if (BackpackManager.IsToyType(marker.OwnerItemType) || marker.InteractType == InteractType.UseDildo)
                return true;

            // Wearables: prompt "Wear" (only when slot is free) / "Store".
            if (BackpackManager.IsWearableType(marker.OwnerItemType, marker.InteractType))
            {
                var options = new List<InteractMenuItemModel>(2);

                if (!BackpackManager.IsSlotOccupiedByLocalPlayer(marker.WearableSlot))
                {
                    var wearModel = new InteractMenuItemModel
                    {
                        NameKey = "Wear",
                        OnClick = (Action)(() =>
                        {
                            if (!BackpackManager.TryCanUseHand(sendMessage: true))
                                return;

                            BackpackManager.StartWearRemoteAnimation(
                                marker.OwnerPeerId,
                                marker.OwnerItemType,
                                marker.WearableSlot,
                                marker.CustomWearableId);
                        }),
                    };
                    options.Add(wearModel);
                }

                var storeModel = new InteractMenuItemModel
                {
                    NameKey = "Store",
                    OnClick = (Action)(() =>
                    {
                        if (!BackpackManager.TryCanUseHand(sendMessage: true))
                            return;

                        BackpackManager.StartStoreRemoteAnimation(
                            marker.OwnerPeerId,
                            marker.OwnerItemType,
                            marker.WearableSlot,
                            marker.CustomWearableId);
                    }),
                };
                options.Add(storeModel);

                BackpackManager.OpenInteractSelector(options.ToArray());
                return false;
            }

            // Keys and Remotes: go straight into Backpack with regular pickup animation.
            if (BackpackManager.IsKeyType(marker.OwnerItemType) ||
                BackpackManager.IsRemoteType(marker.OwnerItemType) ||
                marker.InteractType == InteractType.HandcuffKey ||
                marker.InteractType == InteractType.VibeRemocon)
            {
                if (!BackpackManager.TryCanUseHand(sendMessage: true))
                    return false;

                BackpackManager.StartStoreRemoteAnimation(
                    marker.OwnerPeerId,
                    marker.OwnerItemType,
                    WearableSlot.None,
                    marker.CustomWearableId);
                return false;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in InteractAreaController_OnInteract_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(DroppedItemManager), nameof(DroppedItemManager.Collect))]
    [HarmonyPrefix]
    public static bool DroppedItemManager_Collect_Prefix()
    {
        return !BackpackManager.SuppressNextCollect;
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnAnimEndPickUpItem))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_OnAnimEndPickUpItem_Prefix(PlayerAnimationReceiver __instance)
    {
        try
        {
            var pending = BackpackManager.PendingPickup;
            if (pending == null)
                return true;

            if (pending.HoldMode == RemoteHoldMode.Worn &&
                (pending.OwnerItemType == DroppedItemManager.DropItemType.Coat ||
                 pending.OwnerItemType == DroppedItemManager.DropItemType.Hoodie ||
                 pending.OwnerItemType == DroppedItemManager.DropItemType.Pants ||
                 pending.OwnerItemType == DroppedItemManager.DropItemType.Bra))
            {
                // Handled by PickClothes / ChangeVisiblePants / ChangeVisibleBra.
                return true;
            }

            CompletePendingPickup(pending);
            __instance?.pca?.PlayerAction?.ChangeAction(ActionType.None);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in PlayerAnimationReceiver_OnAnimEndPickUpItem_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.PickClothes))]
    [HarmonyPrefix]
    public static void PlayerClothes_PickClothes_Prefix(out bool __state)
    {
        __state = false;
        try
        {
            var pending = BackpackManager.PendingPickup;
            if (pending != null &&
                pending.HoldMode == RemoteHoldMode.Worn &&
                (pending.OwnerItemType == DroppedItemManager.DropItemType.Coat ||
                 pending.OwnerItemType == DroppedItemManager.DropItemType.Hoodie))
            {
                BackpackManager.SuppressNextCollect = true;
                __state = true;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in PlayerClothes_PickClothes_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.PickClothes))]
    [HarmonyPostfix]
    public static void PlayerClothes_PickClothes_Postfix(bool __state)
    {
        if (!__state)
            return;

        try
        {
            BackpackManager.SuppressNextCollect = false;
            var pending = BackpackManager.PendingPickup;
            if (pending != null)
                CompletePendingPickup(pending);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in PlayerClothes_PickClothes_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.ChangeVisiblePants))]
    [HarmonyPostfix]
    public static void PlayerAnimationReceiver_ChangeVisiblePants_Postfix(int isVisible)
    {
        if (isVisible != 1)
            return;

        try
        {
            var pending = BackpackManager.PendingPickup;
            if (pending != null &&
                pending.HoldMode == RemoteHoldMode.Worn &&
                pending.OwnerItemType == DroppedItemManager.DropItemType.Pants)
            {
                CompletePendingPickup(pending);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in ChangeVisiblePants_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.ChangeVisibleBra))]
    [HarmonyPostfix]
    public static void PlayerAnimationReceiver_ChangeVisibleBra_Postfix(int isVisible)
    {
        if (isVisible != 1)
            return;

        try
        {
            var pending = BackpackManager.PendingPickup;
            if (pending != null &&
                pending.HoldMode == RemoteHoldMode.Worn &&
                pending.OwnerItemType == DroppedItemManager.DropItemType.Bra)
            {
                CompletePendingPickup(pending);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in ChangeVisibleBra_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.DropClothes))]
    [HarmonyPrefix]
    public static void PlayerClothes_DropClothes_Prefix(PlayerClothes __instance, Transform point)
    {
        try
        {
            var ps = __instance?.pca?.PlayerState;
            if (ps == null || ps.SkipDropClothes)
                return;

            if (!BackpackManager.TryGetWornRemoteWearable(WearableSlot.Outer, out var wornOuter) || wornOuter == null)
                return;

            Transform? refTransform = point != null ? point : __instance?.pca?.Transform;
            Vector3 pos = refTransform != null ? refTransform.position : Vector3.zero;
            Quaternion rot = refTransform != null ? refTransform.rotation : Quaternion.identity;

            BackpackManager.RemoveLocalItem(wornOuter.OwnerPeerId, wornOuter.OwnerItemType, syncToPeers: true);
            PlacedObjectSyncManager.SendDropRemoteObject(wornOuter.OwnerPeerId, wornOuter.OwnerItemType, pos, rot);
            ps.SkipDropClothes = true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in PlayerClothes_DropClothes_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.DropPants))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_DropPants_Prefix(PlayerAnimationReceiver __instance)
    {
        try
        {
            if (!BackpackManager.TryGetWornRemoteWearable(WearableSlot.Bottom, out var wornBottom) || wornBottom == null)
                return true;

            var t = __instance?.pca?.Transform;
            Vector3 pos = t != null ? t.position : Vector3.zero;
            Quaternion rot = t != null ? t.rotation : Quaternion.identity;

            BackpackManager.RemoveLocalItem(wornBottom.OwnerPeerId, wornBottom.OwnerItemType, syncToPeers: true);
            PlacedObjectSyncManager.SendDropRemoteObject(wornBottom.OwnerPeerId, wornBottom.OwnerItemType, pos, rot);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in DropPants_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.DropBra))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_DropBra_Prefix(PlayerAnimationReceiver __instance)
    {
        try
        {
            if (!BackpackManager.TryGetWornRemoteWearable(WearableSlot.Top, out var wornTop) || wornTop == null)
                return true;

            var t = __instance?.pca?.Transform;
            Vector3 pos = t != null ? t.position : Vector3.zero;
            Quaternion rot = t != null ? t.rotation : Quaternion.identity;

            BackpackManager.RemoveLocalItem(wornTop.OwnerPeerId, wornTop.OwnerItemType, syncToPeers: true);
            PlacedObjectSyncManager.SendDropRemoteObject(wornTop.OwnerPeerId, wornTop.OwnerItemType, pos, rot);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[InteractAndWearablePatches] Error in DropBra_Prefix: {ex}");
            return true;
        }
    }

    private static void CompletePendingPickup(BackpackManager.PendingPickupRequest pending)
    {
        BackpackManager.PendingPickup = null;

        if (pending.IsOwnReturnedItem)
        {
            if (pending.HoldMode == RemoteHoldMode.Stored)
            {
                if (pending.OwnerItemType == DroppedItemManager.DropItemType.HandcuffKey)
                    GameStateFacade.ChangeItemNum(ExposureUnnoticed2.Master.Item.ItemType.HandcuffKey, 1);
                else if (pending.OwnerItemType == DroppedItemManager.DropItemType.VibeRemocon)
                    GameStateFacade.ChangeItemNum(ExposureUnnoticed2.Master.Item.ItemType.VibeRemocon, 1);
            }

            PlacedObjectSyncManager.SendPickupClaim(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                RemoteHoldMode.ReturnedToOwner,
                pending.Slot,
                pending.CustomWearableId);
            return;
        }

        if (pending.HoldMode == RemoteHoldMode.Worn)
        {
            BackpackManager.SetWornRemoteWearable(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                pending.Slot,
                pending.CustomWearableId);
            PlacedObjectSyncManager.SendPickupClaim(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                RemoteHoldMode.Worn,
                pending.Slot,
                pending.CustomWearableId);
            PlayerSyncManager.FlushPendingCustomization();
        }
        else
        {
            BackpackManager.AddOrUpdateStoredItem(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                pending.Slot,
                pending.CustomWearableId);
            PlacedObjectSyncManager.SendPickupClaim(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                RemoteHoldMode.Stored,
                pending.Slot,
                pending.CustomWearableId);
        }
    }
}
