using System;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.Sound;
using HadakaCoat.Objects3D.Dildo;
using HarmonyLib;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using SFM.Multiplayer.Testing;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class PlacedObjectPatches
{
    [HarmonyPatch(typeof(DroppedItemManager), nameof(DroppedItemManager.Drop), [typeof(Vector3), typeof(Quaternion), typeof(DroppedItemManager.DropItemType)])]
    [HarmonyPostfix]
    public static void Drop_Postfix(Vector3 position, Quaternion rotation, DroppedItemManager.DropItemType type)
    {
        try
        {
            if ((int)type < 0)
                return;

            if (PlacedObjectSyncManager.IsHandlingSitDildoPut || BackpackManager.SuppressNextLocalDropSync)
                return;

            PlacedObjectSyncManager.SendDrop(position, rotation, type);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in Drop_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(DroppedItemManager), nameof(DroppedItemManager.Collect), [typeof(DroppedItemManager.DropItemType)])]
    [HarmonyPrefix]
    public static void Collect_Prefix(DroppedItemManager.DropItemType type, out bool __state)
    {
        __state = false;
        try
        {
            if ((int)type < 0)
                return;

            var dropDict = GameState.GameStateData?.DropDataDict;
            __state = dropDict != null && dropDict.ContainsKey(type) && dropDict[type] != null && dropDict[type].IsDropped;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in Collect_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(DroppedItemManager), nameof(DroppedItemManager.Collect), [typeof(DroppedItemManager.DropItemType)])]
    [HarmonyPostfix]
    public static void Collect_Postfix(DroppedItemManager.DropItemType type, bool __state)
    {
        try
        {
            if (!__state || (int)type < 0)
                return;

            PlacedObjectSyncManager.SendCollect(type);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in Collect_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(DroppedItemManager), nameof(DroppedItemManager.SendToHome), [typeof(DroppedItemManager.DropItemType)])]
    [HarmonyPostfix]
    public static void SendToHome_Postfix(DroppedItemManager.DropItemType type)
    {
        try
        {
            if ((int)type < 0)
                return;

            PlacedObjectSyncManager.SendMovedToHome(type);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in SendToHome_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(StageController), nameof(StageController._Start_b__32_0))]
    [HarmonyPostfix]
    public static void StageController_StartInit_Postfix()
    {
        try
        {
            StageOwnershipManager.ApplyPendingWorldTimeIfAny();
            StagePlopRegistry.RebuildForCurrentStage();
            StageOwnershipManager.OnLocalStageReady(NetworkManager.LocalStage);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in StageController_StartInit_Postfix (ownership/plops): {ex}");
        }

        try
        {
            NetworkManager.NotifyLocalStageChanged(NetworkManager.LocalStage);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in StageController_StartInit_Postfix (NotifyLocalStageChanged): {ex}");
        }

        try
        {
            RemotePlayerManager.OnStageReady();
            PlacedObjectSyncManager.RefreshStageVisuals();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in StageController_StartInit_Postfix (visuals): {ex}");
        }
    }

    [HarmonyPatch(typeof(StageController), nameof(StageController.OnDestroy))]
    [HarmonyPrefix]
    public static void StageController_OnDestroy_Prefix(StageController __instance)
    {
        try
        {
            var current = InGameManager.Instance?.CurrentStageController;
            if (current != null && current != __instance)
                return;

            // Flush any debounced body edits and clear local stage state before broadcasting stage exit
            // so Host promotions on the departing stage do not demote NPCs about to be destroyed.
            PlayerSyncManager.FlushPendingCustomization();
            RemotePlayerManager.OnStageUnloading();
            PlacedObjectSyncManager.ClearVisuals();
            DummyPlayerManager.ClearSceneDummies();
            NpcSyncManager.ClearStageState();
            AmbientSyncManager.ClearStageState();
            StagePlopRegistry.Clear();
            NetworkManager.NotifyLocalStageChanged(StageType.None);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in StageController_OnDestroy_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(InGameManager), nameof(InGameManager.OnDestroy))]
    [HarmonyPostfix]
    public static void InGameManager_OnDestroy_Postfix()
    {
        try
        {
            RemotePlayerManager.ClearSceneInstances();
            DummyPlayerManager.ClearSceneDummies();
            NpcSyncManager.ClearStageState();
            AmbientSyncManager.ClearStageState();
            StagePlopRegistry.Clear();
            NetworkManager.NotifyLocalStageChanged(StageType.None);
            StageOwnershipManager.ClientOnLocalStageLeft(StageType.None);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in InGameManager_OnDestroy_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnSitDildoAction))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_OnSitDildoAction_Prefix(PlayerAnimationReceiver __instance, out ActionType __state)
    {
        __state = default;
        try
        {
            var ps = __instance?.pca?.PlayerState;
            var action = ps?.CurrentAction;
            if (action == null)
                return true;

            __state = action.type;
            var chair = ps?.LastChairSitController;

            if (__state == ActionType.SitDildoPut)
            {
                var pending = BackpackManager.PendingDildoSource;
                if (pending != null && !pending.IsLocal && chair != null)
                {
                    BackpackManager.PendingDildoSource = null;
                    BackpackManager.RemoveLocalItem(pending.OwnerPeerId, pending.OwnerItemType, syncToPeers: true);

                    int chairIndex = StagePlopRegistry.GetIndex(chair);
                    var refTransform = chair.DildoParent != null ? chair.DildoParent : chair.transform;

                    __instance?.pca?.PlayerSoundManager?.PlaySe(InGameSoundManager.SeType.PutDildo);
                    PlacedObjectSyncManager.SendDropRemoteObject(
                        pending.OwnerPeerId,
                        pending.OwnerItemType,
                        refTransform.position,
                        refTransform.rotation,
                        isOnBench: chairIndex >= 0,
                        benchChairIndex: chairIndex,
                        benchDildoState: ChairSitController.DildoState.PutPussy);

                    if (chair.dildoPositionBlend != null)
                    {
                        chair.dildoPositionBlend.Current = 0f;
                        chair.dildoPositionBlend.Target = 0f;
                    }
                    chair.CurrentDildoState = ChairSitController.DildoState.PutPussy;
                    if (chair.DildoController != null)
                        chair.DildoController.SetTarget(DildoController.DildoTarget.Pussy);

                    return false;
                }

                PlacedObjectSyncManager.IsHandlingSitDildoPut = true;
            }
            else if (__state == ActionType.SitDildoPick && chair?.DildoController != null)
            {
                var marker = chair.DildoController.GetComponentInParent<RemotePlacedItemMarker>();
                if (marker != null && marker.OwnerPeerId != NetworkManager.LocalPeerId)
                {
                    BackpackManager.AddOrUpdateStoredItem(
                        marker.OwnerPeerId,
                        marker.OwnerItemType,
                        WearableSlot.None);

                    chair.DildoController = null;
                    chair.CurrentDildoState = ChairSitController.DildoState.NoDildo;
                    __instance?.pca?.PlayerSoundManager?.PlaySe(InGameSoundManager.SeType.PutDildo);
                    PlacedObjectSyncManager.SendPickupClaim(
                        marker.OwnerPeerId,
                        marker.OwnerItemType,
                        RemoteHoldMode.Stored);
                    PlacedObjectSyncManager.ReleaseActiveObjectLock();
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in PlayerAnimationReceiver_OnSitDildoAction_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnSitDildoAction))]
    [HarmonyPostfix]
    public static void PlayerAnimationReceiver_OnSitDildoAction_Postfix(PlayerAnimationReceiver __instance, ActionType __state)
    {
        try
        {
            var chair = __instance?.pca?.PlayerState?.LastChairSitController;
            if (__state == ActionType.SitDildoPut && PlacedObjectSyncManager.IsHandlingSitDildoPut)
            {
                PlacedObjectSyncManager.SendBenchDildoSpawn(chair);
            }
            else if (__state == ActionType.SitDildoMoveAnal || __state == ActionType.SitDildoMovePussy)
            {
                var marker = chair?.DildoController?.GetComponentInParent<RemotePlacedItemMarker>();
                if (marker != null)
                {
                    PlacedObjectSyncManager.SendRemoteBenchDildoMove(marker.OwnerPeerId, marker.OwnerItemType, chair);
                }
                else
                {
                    PlacedObjectSyncManager.SendBenchDildoMove(chair);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in PlayerAnimationReceiver_OnSitDildoAction_Postfix: {ex}");
        }
        finally
        {
            if (__state == ActionType.SitDildoPut)
                PlacedObjectSyncManager.IsHandlingSitDildoPut = false;
        }
    }

    [HarmonyPatch(typeof(ChairSitController), nameof(ChairSitController.OnChangeTimeB))]
    [HarmonyPrefix]
    public static void ChairSitController_OnChangeTimeB_Prefix(ChairSitController __instance)
    {
        try
        {
            PlacedObjectSyncManager.OnLocalChairTimeChanged(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in ChairSitController_OnChangeTimeB_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(DildoController), nameof(DildoController.LateUpdate))]
    [HarmonyPrefix]
    public static bool DildoController_LateUpdate_Prefix(DildoController __instance)
    {
        try
        {
            var marker = __instance.GetComponentInParent<RemotePlacedItemMarker>();
            if (marker != null)
            {
                // Let RemotePlacedDildoController aim/scale whenever we are NOT actively using it.
                return PlacedObjectSyncManager.GetActiveUser(marker.OwnerPeerId, marker.OwnerItemType) == NetworkManager.LocalPeerId;
            }

            if (PlacedObjectSyncManager.IsObjectOccupiedByOther(NetworkManager.LocalPeerId, __instance.DildoId, out ulong remoteUserId) &&
                RemotePlayerManager.Instances.TryGetValue(remoteUserId, out var remote) &&
                remote != null &&
                remote.IsAlive &&
                remote.Avatar != null)
            {
                var chair = __instance.GetComponentInParent<ChairSitController>();
                var benchState = chair != null ? chair.CurrentDildoState : ChairSitController.DildoState.NoDildo;
                RemotePlacedDildoController.DriveScalesAndAiming(
                    __instance.transform,
                    remote.Avatar,
                    __instance.isWall,
                    __instance.IsSit,
                    benchState,
                    remote.Avatar.HeightScale,
                    remote.Avatar.CustomizeHeight,
                    __instance.directBone,
                    __instance.meshParent,
                    __instance.heelScaleTarget,
                    __instance.initMeshY,
                    __instance.initLookAtRotation,
                    __instance.initHeelScaleTargetScale);
                return false;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in DildoController_LateUpdate_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.PickDildo))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_PickDildo_Prefix(PlayerAnimationReceiver __instance)
    {
        try
        {
            var ps = __instance?.pca?.PlayerState;
            var dildo = ps?.LastPickupDildoWall ?? ps?.LastInteractModel?.Controller?.GetComponentInParent<DildoController>();
            var marker = dildo != null ? dildo.GetComponentInParent<RemotePlacedItemMarker>() : null;
            if (marker == null)
                return true;

            if (marker.OwnerPeerId != NetworkManager.LocalPeerId)
            {
                BackpackManager.AddOrUpdateStoredItem(
                    marker.OwnerPeerId,
                    marker.OwnerItemType,
                    WearableSlot.None);
                PlacedObjectSyncManager.SendPickupClaim(
                    marker.OwnerPeerId,
                    marker.OwnerItemType,
                    RemoteHoldMode.Stored);
                PlacedObjectSyncManager.ReleaseActiveObjectLock();
                __instance?.pca?.PlayerSoundManager?.PlaySe(InGameSoundManager.SeType.PutDildo);
                return false;
            }

            // Own returned remote visual picked back up cleanly
            PlacedObjectSyncManager.SendPickupClaim(
                marker.OwnerPeerId,
                marker.OwnerItemType,
                RemoteHoldMode.ReturnedToOwner);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in PlayerAnimationReceiver_PickDildo_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(ChairSitController), nameof(ChairSitController._Awake_b__33_1))]
    [HarmonyPrefix]
    public static bool ChairSitController_OnInteractSit_Prefix(ChairSitController __instance)
    {
        try
        {
            int chairIndex = StagePlopRegistry.GetIndex(__instance);
            if (chairIndex < 0)
                return true;

            if (PlacedObjectSyncManager.IsBenchOccupiedByOther(chairIndex, out ulong occupant))
            {
                BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(occupant)} is using this bench");
                return false;
            }

            if (__instance.DildoController != null)
            {
                var marker = __instance.DildoController.GetComponentInParent<RemotePlacedItemMarker>();
                ulong owner = marker != null ? marker.OwnerPeerId : NetworkManager.LocalPeerId;
                var type = marker != null ? marker.OwnerItemType : __instance.DildoController.DildoId;
                if (PlacedObjectSyncManager.IsObjectOccupiedByOther(owner, type, out ulong dildoUser))
                {
                    BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(dildoUser)} is using this");
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in ChairSitController_OnInteractSit_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(ChairSitController), nameof(ChairSitController._Awake_b__33_1))]
    [HarmonyPostfix]
    public static void ChairSitController_OnInteractSit_Postfix(ChairSitController __instance)
    {
        try
        {
            var ps = PlayerController.Instance?.Pca?.PlayerState;
            if (ps == null || ps.LastChairSitController != __instance || ps.TransAction != ActionType.SitDown)
                return;

            int chairIndex = StagePlopRegistry.GetIndex(__instance);
            if (chairIndex >= 0)
                PlacedObjectSyncManager.TryAcquireBenchLock(chairIndex);

            if (__instance.DildoController != null)
            {
                var marker = __instance.DildoController.GetComponentInParent<RemotePlacedItemMarker>();
                ulong owner = marker != null ? marker.OwnerPeerId : NetworkManager.LocalPeerId;
                var type = marker != null ? marker.OwnerItemType : __instance.DildoController.DildoId;
                PlacedObjectSyncManager.TryAcquireObjectLock(owner, type);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in ChairSitController_OnInteractSit_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(ChairSitController), nameof(ChairSitController._Awake_b__33_2))]
    [HarmonyPrefix]
    public static bool ChairSitController_OnInteractRide_Prefix(ChairSitController __instance)
        => ChairSitController_OnInteractSit_Prefix(__instance);

    [HarmonyPatch(typeof(ChairSitController), nameof(ChairSitController._Awake_b__33_2))]
    [HarmonyPostfix]
    public static void ChairSitController_OnInteractRide_Postfix(ChairSitController __instance)
    {
        try
        {
            int chairIndex = StagePlopRegistry.GetIndex(__instance);
            if (chairIndex >= 0)
                PlacedObjectSyncManager.TryAcquireBenchLock(chairIndex);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in ChairSitController_OnInteractRide_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAction), nameof(PlayerAction.ChangeAction))]
    [HarmonyPrefix]
    public static bool PlayerAction_ChangeAction_Prefix(PlayerAction __instance, ActionType next, out ActionType __state)
    {
        __state = ActionType.None;
        try
        {
            var ps = PlayerController.Instance?.Pca?.PlayerState;
            if (ps == null)
                return true;

            if (ps.CurrentAction != null)
                __state = ps.CurrentAction.type;

            if (IsObjectUseOrPickAction(next))
            {
                var dildo = ps.LastPickupDildoWall ?? ps.LastInteractModel?.Controller?.GetComponentInParent<DildoController>();
                if (dildo != null)
                {
                    var marker = dildo.GetComponentInParent<RemotePlacedItemMarker>();
                    ulong owner = marker != null ? marker.OwnerPeerId : NetworkManager.LocalPeerId;
                    var type = marker != null ? marker.OwnerItemType : dildo.DildoId;
                    if (!PlacedObjectSyncManager.TryAcquireObjectLock(owner, type))
                        return false;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in PlayerAction_ChangeAction_Prefix: {ex}");
        }

        return true;
    }

    [HarmonyPatch(typeof(PlayerAction), nameof(PlayerAction.ChangeAction))]
    [HarmonyPostfix]
    public static void PlayerAction_ChangeAction_Postfix(ActionType next, ActionType __state)
    {
        try
        {
            if (IsObjectUseOrPickAction(__state) && !IsObjectUseOrPickAction(next))
                PlacedObjectSyncManager.ReleaseActiveObjectLock();

            if (IsChairAction(__state) && !IsChairAction(next))
            {
                PlacedObjectSyncManager.ReleaseActiveBenchLock();
                PlacedObjectSyncManager.ReleaseActiveObjectLock();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectPatches] Error in PlayerAction_ChangeAction_Postfix: {ex}");
        }
    }

    private static bool IsObjectUseOrPickAction(ActionType type)
    {
        int id = (int)type;
        return id >= 10030 && id <= 10106;
    }

    private static bool IsChairAction(ActionType type)
        => type == ActionType.SitDown
        || type == ActionType.SitDildoPut
        || type == ActionType.SitDildoPick
        || type == ActionType.SitDildoMoveAnal
        || type == ActionType.SitDildoMovePussy;
}
