using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Item;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.ChooseDildoPanelView;
using ExposureUnnoticed2.ObjectUI.InteractMenuPanel;
using ExposureUnnoticed2.ObjectUI.InventoryPanel;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.Sound;
using HarmonyLib;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class RemoteDeviceAndKeyPatches
{
    private readonly struct SelectableItemChoice
    {
        public readonly bool IsLocal;
        public readonly ulong OwnerPeerId;
        public readonly string Label;
        public readonly BackpackManager.BackpackItemEntry? Entry;

        public SelectableItemChoice(bool isLocal, ulong ownerPeerId, string label, BackpackManager.BackpackItemEntry? entry)
        {
            IsLocal = isLocal;
            OwnerPeerId = ownerPeerId;
            Label = label;
            Entry = entry;
        }
    }

    [HarmonyPatch(typeof(PlayerAction), nameof(PlayerAction.OnUpdate))]
    [HarmonyPrefix]
    public static void PlayerAction_OnUpdate_Prefix(PlayerAction __instance, InputData inputData)
    {
        try
        {
            if (inputData == null || !NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
                return;

            var pca = PlayerController.Instance?.Pca;
            var ps = pca?.PlayerState;

            if (inputData.JustSwitchVibrator)
            {
                var choices = CollectDeviceChoices(RemoteDeviceKind.Vibrator);
                if (choices.Count > 0 && HasBorrowedDevice(choices))
                {
                    inputData.JustSwitchVibrator = false;
                    if (ps?.CurrentAction?.type != ActionType.SwitchVibrator &&
                        BackpackManager.TryCanUseHand(sendMessage: true))
                    {
                        HandleDeviceSwitchChoices(__instance, RemoteDeviceKind.Vibrator, choices);
                    }
                }
            }

            if (inputData.JustSwitchPistonMachine)
            {
                var choices = CollectDeviceChoices(RemoteDeviceKind.Piston);
                if (choices.Count > 0 && HasBorrowedDevice(choices))
                {
                    inputData.JustSwitchPistonMachine = false;
                    if (ps?.CurrentAction?.type != ActionType.SwitchPistonMachine &&
                        BackpackManager.TryCanUseHand(sendMessage: true))
                    {
                        HandleDeviceSwitchChoices(__instance, RemoteDeviceKind.Piston, choices);
                    }
                }
            }

            if (inputData.JustDropHandcuffKey)
            {
                // Bypass vanilla's "must be wearing KeyHandcuffs" check whenever connected so keys can always be dropped.
                inputData.JustDropHandcuffKey = false;
                if (ps == null || !ps.IsPlayingAction)
                    HandleDropKeyRequest(__instance);
            }

            if (inputData.JustRingDildo)
            {
                int total = BackpackManager.GetTotalAvailableDildoCount();
                int own = BackpackManager.GetLocalOwnItemCount(ItemType.Dildo);
                if (total > own)
                {
                    inputData.JustRingDildo = false;
                    if (BackpackManager.TryCanUseHand(sendMessage: true))
                        HandleUseDildoRequest();
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in PlayerAction_OnUpdate_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.ChangeVibrator))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_ChangeVibrator_Prefix()
    {
        return !TrySendPendingDeviceToggle(RemoteDeviceKind.Vibrator);
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnChangePistonMachine))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_OnChangePistonMachine_Prefix()
    {
        return !TrySendPendingDeviceToggle(RemoteDeviceKind.Piston);
    }

    [HarmonyPatch(typeof(MItem), nameof(MItem.UseItemProcess))]
    [HarmonyPrefix]
    public static bool MItem_UseItemProcess_Prefix(MItemRecord record)
    {
        try
        {
            if (record == null || !NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
                return true;

            if (record.Type != ItemType.Dildo || BackpackManager.PendingDildoSource != null)
                return true;

            int total = BackpackManager.GetTotalAvailableDildoCount();
            int own = BackpackManager.GetLocalOwnItemCount(ItemType.Dildo);
            if (total <= own)
                return true;

            HandleUseDildoRequest();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in MItem_UseItemProcess_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(InventoryItemView), nameof(InventoryItemView.OnClickDrop))]
    [HarmonyPrefix]
    public static bool InventoryItemView_OnClickDrop_Prefix(InventoryItemView __instance)
    {
        try
        {
            var inv = InventoryPanelView.Instance;
            if (InventoryBackpackPatches.IsBackpackCategory(inv))
                return true;

            if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
                return true;

            if (__instance.master?.Type != ItemType.HandcuffKey)
                return true;

            inv?.OnClickBack();
            HandleDropKeyRequest(PlayerController.Instance?.Pca?.PlayerAction);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in InventoryItemView_OnClickDrop_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(InventoryItemView), nameof(InventoryItemView.OnClickUse))]
    [HarmonyPrefix]
    public static bool InventoryItemView_OnClickUse_Prefix(InventoryItemView __instance)
    {
        try
        {
            var inv = InventoryPanelView.Instance;
            if (InventoryBackpackPatches.IsBackpackCategory(inv))
                return true;

            if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
                return true;

            if (__instance.master?.Type != ItemType.Dildo)
                return true;

            int total = BackpackManager.GetTotalAvailableDildoCount();
            int own = BackpackManager.GetLocalOwnItemCount(ItemType.Dildo);
            if (total <= own)
                return true;

            inv?.OnClickBack();
            HandleUseDildoRequest();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in InventoryItemView_OnClickUse_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(ChooseDildoPanelView), nameof(ChooseDildoPanelView.OnClickPutFloor))]
    [HarmonyPrefix]
    public static bool ChooseDildoPanelView_OnClickPutFloor_Prefix(ChooseDildoPanelView __instance)
    {
        try
        {
            var pending = BackpackManager.PendingDildoSource;
            if (pending == null || pending.IsLocal)
                return true;

            BackpackManager.PendingDildoSource = null;
            BackpackManager.PendingDrop = new BackpackManager.PendingDropRequest
            {
                OwnerPeerId = pending.OwnerPeerId,
                OwnerItemType = pending.OwnerItemType,
                RemoveFromBackpack = true,
            };

            if (InventoryPanelView.Instance != null && InventoryPanelView.Instance.gameObject.activeInHierarchy)
                InventoryPanelView.Instance.RefreshItemCategory();

            var ps = PlayerController.Instance?.Pca?.PlayerState;
            if (ps != null)
            {
                ps.LastDropItemType = DroppedItemManager.DropItemType.DildoFloor;
                ps.TransAction = (ActionType)10028;
            }

            __instance.Close();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in ChooseDildoPanelView_OnClickPutFloor_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(ChooseDildoPanelView), nameof(ChooseDildoPanelView.OnClickPutWall))]
    [HarmonyPrefix]
    public static bool ChooseDildoPanelView_OnClickPutWall_Prefix(ChooseDildoPanelView __instance)
    {
        try
        {
            var pending = BackpackManager.PendingDildoSource;
            if (pending == null || pending.IsLocal)
                return true;

            var pca = PlayerController.Instance?.Pca;
            var checker = pca?.PlayerAvatarObjectReferencer?.HandcuffsMapChecker;
            if (checker != null && !checker.IsInArea)
            {
                // Let vanilla display its normal "must be near a wall" notice.
                return true;
            }

            BackpackManager.PendingDildoSource = null;
            BackpackManager.PendingDrop = new BackpackManager.PendingDropRequest
            {
                OwnerPeerId = pending.OwnerPeerId,
                OwnerItemType = pending.OwnerItemType,
                RemoveFromBackpack = true,
            };

            var ps = pca?.PlayerState;
            if (ps != null)
            {
                ps.LastDropItemType = DroppedItemManager.DropItemType.DildoWall;
                ps.TransAction = (ActionType)10029;
            }

            __instance.Close();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in ChooseDildoPanelView_OnClickPutWall_Prefix: {ex}");
            return true;
        }
    }

    [HarmonyPatch(typeof(ChooseDildoPanelView), nameof(ChooseDildoPanelView.OnClickCancel))]
    [HarmonyPostfix]
    public static void ChooseDildoPanelView_OnClickCancel_Postfix()
    {
        BackpackManager.PendingDildoSource = null;
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnAnimDrop))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_OnAnimDrop_Prefix(PlayerAnimationReceiver __instance)
    {
        try
        {
            var pending = BackpackManager.PendingDrop;
            if (pending == null)
                return true;

            BackpackManager.PendingDrop = null;

            var t = __instance?.pca?.Transform;
            Vector3 pos = t != null ? t.position : Vector3.zero;
            Quaternion rot = t != null ? t.rotation : Quaternion.identity;

            if (pending.RemoveFromBackpack || pending.UnequipWornSlot)
                BackpackManager.RemoveLocalItem(pending.OwnerPeerId, pending.OwnerItemType, syncToPeers: true);

            PlacedObjectSyncManager.SendDropRemoteObject(
                pending.OwnerPeerId,
                pending.OwnerItemType,
                pos,
                rot);

            if (BackpackManager.IsToyType(pending.OwnerItemType))
                __instance?.pca?.PlayerSoundManager?.PlaySe(InGameSoundManager.SeType.PutDildo);

            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RemoteDeviceAndKeyPatches] Error in PlayerAnimationReceiver_OnAnimDrop_Prefix: {ex}");
            return true;
        }
    }

    public static void HandleDropKeyRequest(PlayerAction? playerAction)
    {
        var choices = new List<SelectableItemChoice>();
        if (BackpackManager.GetLocalOwnItemCount(ItemType.HandcuffKey) > 0)
            choices.Add(new SelectableItemChoice(true, NetworkManager.LocalPeerId, "Yourself", null));

        var backpack = BackpackManager.LocalBackpack;
        for (int i = 0; i < backpack.Count; i++)
        {
            var e = backpack[i];
            if (BackpackManager.IsKeyType(e.OwnerItemType))
                choices.Add(new SelectableItemChoice(false, e.OwnerPeerId, e.OwnerName, e));
        }

        if (choices.Count == 0)
        {
            BackpackManager.ShowLogToast("No handcuff key to drop");
            return;
        }

        var facade = PlayerFacade.Instance;
        if (facade != null && !facade.CanUseHand(true, true, false, false, false))
            return;

        if (choices.Count == 1)
        {
            ExecuteKeyDropChoice(playerAction, choices[0]);
            return;
        }

        var models = new InteractMenuItemModel[choices.Count];
        for (int i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            models[i] = new InteractMenuItemModel
            {
                NameKey = choice.Label,
                OnClick = (Action)(() => ExecuteKeyDropChoice(PlayerController.Instance?.Pca?.PlayerAction, choice)),
            };
        }

        BackpackManager.OpenInteractSelector(models);
    }

    private static void ExecuteKeyDropChoice(PlayerAction? playerAction, SelectableItemChoice choice)
    {
        if (choice.IsLocal)
        {
            var ps = PlayerController.Instance?.Pca?.PlayerState;
            if (ps == null || playerAction == null)
                return;

            BackpackManager.PendingDrop = null;
            ps.LastDropItemType = DroppedItemManager.DropItemType.HandcuffKey;
            playerAction.ChangeAction(ActionType.Drop);
        }
        else if (choice.Entry != null)
        {
            BackpackManager.BeginDropRemoteItem(choice.Entry);
        }
    }

    private static List<SelectableItemChoice> CollectDeviceChoices(RemoteDeviceKind kind)
    {
        var choices = new List<SelectableItemChoice>();

        if (kind == RemoteDeviceKind.Vibrator && BackpackManager.HasLocalUsableOwnVibratorRemote())
            choices.Add(new SelectableItemChoice(true, NetworkManager.LocalPeerId, "Yourself", null));
        else if (kind == RemoteDeviceKind.Piston && BackpackManager.HasLocalUsableOwnPistonRemote())
            choices.Add(new SelectableItemChoice(true, NetworkManager.LocalPeerId, "Yourself", null));

        var backpack = BackpackManager.LocalBackpack;
        for (int i = 0; i < backpack.Count; i++)
        {
            var e = backpack[i];
            if (kind == RemoteDeviceKind.Vibrator && BackpackManager.IsRemoteType(e.OwnerItemType))
                choices.Add(new SelectableItemChoice(false, e.OwnerPeerId, e.OwnerName, e));
        }

        return choices;
    }

    private static bool HasBorrowedDevice(List<SelectableItemChoice> choices)
    {
        for (int i = 0; i < choices.Count; i++)
        {
            if (!choices[i].IsLocal)
                return true;
        }
        return false;
    }

    private static void HandleDeviceSwitchChoices(
        PlayerAction playerAction,
        RemoteDeviceKind kind,
        List<SelectableItemChoice> choices)
    {
        if (choices.Count == 1)
        {
            ExecuteDeviceSwitchChoice(playerAction, kind, choices[0]);
            return;
        }

        var models = new InteractMenuItemModel[choices.Count];
        for (int i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            models[i] = new InteractMenuItemModel
            {
                NameKey = choice.Label,
                OnClick = (Action)(() => ExecuteDeviceSwitchChoice(PlayerController.Instance?.Pca?.PlayerAction, kind, choice)),
            };
        }

        BackpackManager.OpenInteractSelector(models);
    }

    private static void ExecuteDeviceSwitchChoice(PlayerAction? playerAction, RemoteDeviceKind kind, SelectableItemChoice choice)
    {
        if (playerAction == null)
            return;

        if (choice.IsLocal)
        {
            BackpackManager.PendingDeviceToggle = null;
            playerAction.ChangeAction(kind == RemoteDeviceKind.Piston
                ? ActionType.SwitchPistonMachine
                : ActionType.SwitchVibrator);
        }
        else
        {
            BackpackManager.TriggerRemoteVibratorSwitch(choice.OwnerPeerId, kind);
        }
    }

    private static bool TrySendPendingDeviceToggle(RemoteDeviceKind expectedKind)
    {
        var pending = BackpackManager.PendingDeviceToggle;
        if (pending == null || pending.DeviceKind != expectedKind)
            return false;

        BackpackManager.PendingDeviceToggle = null;

        var targetStage = NetworkManager.Peers.TryGetValue(pending.TargetPeerId, out var targetPeer)
            ? targetPeer.CurrentStage
            : StageType.None;
        if (targetStage == StageType.None)
            targetStage = NetworkManager.LocalStage;

        new PacketRemoteDeviceToggle
        {
            SenderPeerId = NetworkManager.LocalPeerId,
            TargetPeerId = pending.TargetPeerId,
            Stage = targetStage,
            DeviceKind = pending.DeviceKind,
            IsResult = false,
            ResultMode = 0,
            StatusText = string.Empty,
        }.Send();

        return true;
    }

    private static void HandleUseDildoRequest()
    {
        var choices = new List<SelectableItemChoice>();
        if (BackpackManager.GetLocalOwnItemCount(ItemType.Dildo) > 0)
            choices.Add(new SelectableItemChoice(true, NetworkManager.LocalPeerId, "Yourself", null));

        var backpack = BackpackManager.LocalBackpack;
        for (int i = 0; i < backpack.Count; i++)
        {
            var e = backpack[i];
            if (BackpackManager.IsToyType(e.OwnerItemType))
                choices.Add(new SelectableItemChoice(false, e.OwnerPeerId, e.OwnerName, e));
        }

        if (choices.Count == 0)
            return;

        if (choices.Count == 1)
        {
            ExecuteDildoUseChoice(choices[0]);
            return;
        }

        var models = new InteractMenuItemModel[choices.Count];
        for (int i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            models[i] = new InteractMenuItemModel
            {
                NameKey = choice.Label,
                OnClick = (Action)(() => ExecuteDildoUseChoice(choice)),
            };
        }

        BackpackManager.OpenInteractSelector(models);
    }

    private static void ExecuteDildoUseChoice(SelectableItemChoice choice)
    {
        if (choice.IsLocal)
        {
            BackpackManager.PendingDildoSource = new BackpackManager.DildoSourceSelection
            {
                IsLocal = true,
                OwnerPeerId = NetworkManager.LocalPeerId,
                OwnerItemType = DroppedItemManager.DropItemType.DildoFloor,
            };
            BackpackManager.OpenChooseDildoPanel();
        }
        else if (choice.Entry != null)
        {
            BackpackManager.BeginPlaceRemoteDildoViaChooser(choice.Entry.OwnerPeerId, choice.Entry.OwnerItemType);
        }
    }
}
