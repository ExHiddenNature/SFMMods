using System;
using ExposureUnnoticed2.Object3D.Environment.ChangingRoom;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.NPC.Script.State.Toilet;
using ExposureUnnoticed2.Object3D.NpcCar;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.ScenePlops.AutoDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.CommonDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.Conbini;
using ExposureUnnoticed2.Object3D.ScenePlops.Elevator;
using ExposureUnnoticed2.Object3D.ScenePlops.FashionShop;
using ExposureUnnoticed2.Object3D.ScenePlops.PinponDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.TalkPoint;
using ExposureUnnoticed2.Object3D.ScenePlops.Toilet;
using ExposureUnnoticed2.Object3D.ScenePlops.WasherMachine;
using ExposureUnnoticed2.ObjectUI.InGame.MessagePanel;
using ExposureUnnoticed2.Scripts.InGame.SceneProcessManager;
using ExposureUnnoticed2.Scripts.Sound;
using HarmonyLib;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

/// <summary>
/// Harmony patches for owner-authoritative ambient NPCs (cars, talking pairs, sitting, pinpon)
/// and deterministic scene facility interactions (doors, toilets, washers, conbini, elevator).
/// </summary>
[HarmonyPatch]
public static class AmbientSyncPatches
{
    // -------------------------------------------------------------------------
    // Ambient Spawners & State Transitions
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NpcCarManager), nameof(NpcCarManager.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcCarManager_OnUpdate_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(NpcCarController), nameof(NpcCarController.Update))]
    [HarmonyPrefix]
    public static bool NpcCarController_Update_Prefix(NpcCarController __instance)
    {
        return AmbientSyncManager.ShouldAllowCarUpdate(__instance);
    }

    [HarmonyPatch(typeof(NpcCarController), nameof(NpcCarController.Initialize))]
    [HarmonyPostfix]
    public static void NpcCarController_Initialize_Postfix(
        NpcCarController __instance,
        float destroyDistance,
        float speedKmPerHour,
        NpcController npc)
    {
        try
        {
            AmbientSyncManager.OnCarInitialized(__instance, npc, destroyDistance, speedKmPerHour);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[AmbientSyncPatches] Error in NpcCarController_Initialize_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(NpcCarController), nameof(NpcCarController.OnDestroy))]
    [HarmonyPrefix]
    public static void NpcCarController_OnDestroy_Prefix(NpcCarController __instance)
    {
        try
        {
            AmbientSyncManager.OnCarDestroying(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[AmbientSyncPatches] Error in NpcCarController_OnDestroy_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(NpcCarController), nameof(NpcCarController.ChangeState))]
    [HarmonyPostfix]
    public static void NpcCarController_ChangeState_Postfix(NpcCarController __instance, NpcCarController.State next)
    {
        try
        {
            AmbientSyncManager.OnCarStateChanged(__instance, next);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[AmbientSyncPatches] Error in NpcCarController_ChangeState_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(TalkNpcManager), nameof(TalkNpcManager.Spawn))]
    [HarmonyPrefix]
    public static bool TalkNpcManager_Spawn_Prefix()
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
    }

    [HarmonyPatch(typeof(TalkNpcManager), nameof(TalkNpcManager.Spawn))]
    [HarmonyPostfix]
    public static void TalkNpcManager_Spawn_Postfix(TalkNpcManager __instance)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance?.modelList == null)
            return;

        for (int i = 0; i < __instance.modelList.Count; i++)
        {
            var tm = __instance.modelList[i];
            if (tm?.Npc1 != null && tm.Npc2 != null)
            {
                if (tm.Npc1.Transform != null)
                    NpcSyncManager.OnNpcWarped(tm.Npc1, tm.Npc1.Transform.position, tm.Npc1.Transform.rotation);
                if (tm.Npc2.Transform != null)
                    NpcSyncManager.OnNpcWarped(tm.Npc2, tm.Npc2.Transform.position, tm.Npc2.Transform.rotation);
                AmbientSyncManager.OnTalkPairSpawned(__instance, i, tm.Npc1, tm.Npc2);
            }
        }
    }

    [HarmonyPatch(typeof(TalkNpcManager.TalkModel), nameof(TalkNpcManager.TalkModel.SwitchIfInCondition))]
    [HarmonyPrefix]
    public static bool TalkModel_Switch_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(TalkNpcManager.TalkModel), nameof(TalkNpcManager.TalkModel.SwitchIfInCondition))]
    [HarmonyPostfix]
    public static void TalkModel_Switch_Postfix(TalkNpcManager.TalkModel __instance)
    {
        if (__instance != null)
            AmbientSyncManager.OnTalkTurnSwitched(__instance, __instance.reverse);
    }

    [HarmonyPatch(typeof(SitNpcManager), nameof(SitNpcManager.Spawn))]
    [HarmonyPrefix]
    public static bool SitNpcManager_Spawn_Prefix()
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            if (NetworkManager.IsConnected && StageOwnershipManager.IsLocalStageOwner)
                NpcSyncManager.BeginDeferredFixedSpawn();
            return true;
        }

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
    }

    [HarmonyPatch(typeof(SitNpcManager), nameof(SitNpcManager.Spawn))]
    [HarmonyPostfix]
    public static void SitNpcManager_Spawn_Postfix()
    {
        NpcSyncManager.FlushDeferredFixedSitSpawns();
        AmbientSyncManager.SyncOccupiedChairsFromScene();
        NpcSyncManager.BroadcastSitPositions();
    }

    [HarmonyPatch(typeof(PinponNpcManager), nameof(PinponNpcManager.Spawn))]
    [HarmonyPrefix]
    public static bool PinponNpcManager_Spawn_Prefix()
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            if (NetworkManager.IsConnected)
                NpcSyncManager.BeginDeferredFixedSpawn();
            return true;
        }

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
    }

    [HarmonyPatch(typeof(PinponNpcManager), nameof(PinponNpcManager.Spawn))]
    [HarmonyPostfix]
    public static void PinponNpcManager_Spawn_Postfix()
    {
        if (NetworkManager.IsConnected && StageOwnershipManager.IsLocalStageOwner)
            NpcSyncManager.FlushDeferredFixedSitSpawns();
    }

    public struct PinponDoorUpdateSnapshot
    {
        public PinponDoorController.State State;
        public bool IsActive;
        public bool IsNoOne;
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.SpawnNpc))]
    [HarmonyPrefix]
    public static bool PinponDoorController_SpawnNpc_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.SpawnNpc))]
    [HarmonyPostfix]
    public static void PinponDoorController_SpawnNpc_Postfix(PinponDoorController __instance)
    {
        if (NetworkManager.IsConnected && StageOwnershipManager.IsLocalStageOwner && __instance != null)
        {
            if (__instance.npc != null)
                AmbientSyncManager.KeepPinponNpcPlaced(__instance, __instance.npc, snapRotation: true);
            AmbientSyncManager.BroadcastPinponDoorState(__instance, __instance.currentState);
        }
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController._Awake_b__24_0))]
    [HarmonyPrefix]
    public static void PinponDoorController_Interact_Prefix(PinponDoorController __instance, out bool __state)
    {
        __state = __instance != null && __instance.isJustInteract;
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController._Awake_b__24_0))]
    [HarmonyPostfix]
    public static void PinponDoorController_Interact_Postfix(PinponDoorController __instance, bool __state)
    {
        if (__instance == null || !NetworkManager.IsConnected || !StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;

        if (!__state && __instance.isJustInteract)
        {
            __instance.isJustInteract = false;
            AmbientSyncManager.BroadcastPinponDoorRing(__instance);
        }
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.SetNoOnePinpon))]
    [HarmonyPrefix]
    public static bool PinponDoorController_SetNoOnePinpon_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.SetNoOnePinpon))]
    [HarmonyPostfix]
    public static void PinponDoorController_SetNoOnePinpon_Postfix(PinponDoorController __instance)
    {
        if (NetworkManager.IsConnected && StageOwnershipManager.IsLocalStageOwner && __instance != null)
            AmbientSyncManager.BroadcastPinponDoorState(__instance, __instance.currentState);
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.Update))]
    [HarmonyPrefix]
    public static bool PinponDoorController_Update_Prefix(PinponDoorController __instance, out PinponDoorUpdateSnapshot __state)
    {
        if (__instance != null)
        {
            __state = new PinponDoorUpdateSnapshot
            {
                State = __instance.currentState,
                IsActive = __instance.isActive,
                IsNoOne = __instance.isNoOne,
            };

            if (!StageOwnershipManager.ShouldSuppressLocalSimulation && NetworkManager.IsConnected)
            {
                if (__instance.currentState == PinponDoorController.State.OpenDoor
                    && __instance.npc != null
                    && __instance.npc.IsAlive
                    && __instance.npc.Nca?.StateModel?.CurrentState == NpcStateModel.State.FoundStranger)
                {
                    __instance.isMaxStrangeness = true;
                }
                else if (__instance.currentState == PinponDoorController.State.Wait
                    && __instance.waitRemainTime <= Time.deltaTime + 0.05f)
                {
                    AmbientSyncManager.OnPinponDoorBeforeOpen(__instance);
                }
            }
        }
        else
        {
            __state = default;
        }

        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(PinponDoorController), nameof(PinponDoorController.Update))]
    [HarmonyPostfix]
    public static void PinponDoorController_Update_Postfix(PinponDoorController __instance, PinponDoorUpdateSnapshot __state)
    {
        if (__instance == null || !NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner)
            return;

        if (__state.State == PinponDoorController.State.Wait
            && __instance.currentState == PinponDoorController.State.OpenDoor)
        {
            AmbientSyncManager.OnPinponDoorOpened(__instance);
        }

        if (__state.State != PinponDoorController.State.NoActive
            && __instance.currentState == PinponDoorController.State.NoActive)
        {
            AmbientSyncManager.OnPinponDoorClosedToNoActive(__instance);
        }

        if (__instance.currentState != __state.State
            || __instance.isActive != __state.IsActive
            || __instance.isNoOne != __state.IsNoOne)
        {
            AmbientSyncManager.BroadcastPinponDoorState(__instance, __instance.currentState);
        }
    }

    // -------------------------------------------------------------------------
    // Shared Interactive Facilities (StagePlopRegistry)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController.OpenClose))]
    [HarmonyPrefix]
    public static void CommonDoorController_OpenClose_Prefix(CommonDoorController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastDoorOpenClose(__instance);
    }

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController.SetLocked))]
    [HarmonyPostfix]
    public static void CommonDoorController_SetLocked_Postfix(CommonDoorController __instance, bool isLocked)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastDoorSetLocked(__instance, isLocked);
    }

    private static bool CaptureDoorLockedState(CommonDoorController? door)
    {
        return door != null && door.IsLocked;
    }

    private static void BroadcastDoorLockIfChanged(CommonDoorController? door, bool wasLocked, bool requireStageOwner)
    {
        if (door == null)
            return;
        if (requireStageOwner && StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;
        if (door.IsLocked != wasLocked)
            AmbientSyncManager.BroadcastDoorSetLocked(door, door.IsLocked);
    }

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController._Awake_b__20_1))]
    [HarmonyPrefix]
    public static void CommonDoorController_MenuLock_Prefix(CommonDoorController __instance, out bool __state)
    {
        __state = CaptureDoorLockedState(__instance);
    }

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController._Awake_b__20_1))]
    [HarmonyPostfix]
    public static void CommonDoorController_MenuLock_Postfix(CommonDoorController __instance, bool __state)
    {
        BroadcastDoorLockIfChanged(__instance, __state, requireStageOwner: false);
    }

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController.OnInteract))]
    [HarmonyPrefix]
    public static void CommonDoorController_OnInteract_Prefix(CommonDoorController __instance, out bool __state)
    {
        __state = CaptureDoorLockedState(__instance);
    }

    [HarmonyPatch(typeof(CommonDoorController), nameof(CommonDoorController.OnInteract))]
    [HarmonyPostfix]
    public static void CommonDoorController_OnInteract_Postfix(CommonDoorController __instance, bool __state)
    {
        BroadcastDoorLockIfChanged(__instance, __state, requireStageOwner: false);
    }

    [HarmonyPatch(typeof(NpcToiletKoshitsuState), nameof(NpcToiletKoshitsuState.UpdateCloseDoor))]
    [HarmonyPrefix]
    public static void NpcToiletKoshitsuState_UpdateCloseDoor_Prefix(NpcToiletKoshitsuState __instance, out bool __state)
    {
        __state = CaptureDoorLockedState(__instance?.toiletController?.commonDoorController);
    }

    [HarmonyPatch(typeof(NpcToiletKoshitsuState), nameof(NpcToiletKoshitsuState.UpdateCloseDoor))]
    [HarmonyPostfix]
    public static void NpcToiletKoshitsuState_UpdateCloseDoor_Postfix(NpcToiletKoshitsuState __instance, bool __state)
    {
        BroadcastDoorLockIfChanged(__instance?.toiletController?.commonDoorController, __state, requireStageOwner: true);
    }

    [HarmonyPatch(typeof(NpcToiletKoshitsuState), nameof(NpcToiletKoshitsuState.UpdateOpenFromInside))]
    [HarmonyPrefix]
    public static void NpcToiletKoshitsuState_UpdateOpenFromInside_Prefix(NpcToiletKoshitsuState __instance, out bool __state)
    {
        __state = CaptureDoorLockedState(__instance?.toiletController?.commonDoorController);
    }

    [HarmonyPatch(typeof(NpcToiletKoshitsuState), nameof(NpcToiletKoshitsuState.UpdateOpenFromInside))]
    [HarmonyPostfix]
    public static void NpcToiletKoshitsuState_UpdateOpenFromInside_Postfix(NpcToiletKoshitsuState __instance, bool __state)
    {
        BroadcastDoorLockIfChanged(__instance?.toiletController?.commonDoorController, __state, requireStageOwner: true);
    }

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.OnChangeTime))]
    [HarmonyPrefix]
    public static void ToiletController_OnChangeTime_Prefix(ToiletController __instance, out bool __state)
    {
        __state = CaptureDoorLockedState(__instance?.commonDoorController);
    }

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.OnChangeTime))]
    [HarmonyPostfix]
    public static void ToiletController_OnChangeTime_Postfix(ToiletController __instance, bool __state)
    {
        BroadcastDoorLockIfChanged(__instance?.commonDoorController, __state, requireStageOwner: true);
    }

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.ActiveBlockPlayer))]
    [HarmonyPrefix]
    public static void ToiletController_ActiveBlockPlayer_Prefix(ToiletController __instance, out bool __state)
    {
        __state = __instance != null && __instance.playerBlocker != null && __instance.playerBlocker.activeInHierarchy;
    }

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.ActiveBlockPlayer))]
    [HarmonyPostfix]
    public static void ToiletController_ActiveBlockPlayer_Postfix(ToiletController __instance, bool __state)
    {
        if (__instance == null)
            return;

        bool nowBlocked = __instance.playerBlocker != null && __instance.playerBlocker.activeInHierarchy;
        if (nowBlocked != __state)
            AmbientSyncManager.BroadcastToiletPlayerBlock(__instance, nowBlocked);
    }

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.PlayFlash))]
    [HarmonyPostfix]
    public static void ToiletController_PlayFlash_Postfix(ToiletController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastToiletFlush(__instance);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.OnInteract))]
    [HarmonyPrefix]
    public static bool WasherMachineController_OnInteract_Prefix(WasherMachineController __instance)
    {
        if (__instance != null && AmbientSyncManager.IsWasherOccupiedByRemotePlayer(__instance))
        {
            MessagePanelView.AddMessage("Another player is using this washing machine.", MessagePanelView.MessageType.Caution);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.StartWash))]
    [HarmonyPrefix]
    public static bool WasherMachineController_StartWash_Prefix(WasherMachineController __instance, bool byNpc, out bool __state)
    {
        __state = __instance != null && __instance.IsUseByPlayer;

        if (__instance != null && !byNpc && !AmbientSyncManager.IsApplyingFacilitySync
            && AmbientSyncManager.IsWasherOccupiedByRemotePlayer(__instance))
        {
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.StartWash))]
    [HarmonyPostfix]
    public static void WasherMachineController_StartWash_Postfix(WasherMachineController __instance, int useTime, bool byNpc, bool __state)
    {
        if (__instance == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;

        if (byNpc)
        {
            if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
                AmbientSyncManager.BroadcastWasherStart(__instance, useTime, true);
            return;
        }

        if (!__state && __instance.IsUseByPlayer)
            AmbientSyncManager.BroadcastWasherStart(__instance, useTime, false);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.TakeClothes))]
    [HarmonyPrefix]
    public static bool WasherMachineController_TakeClothes_Prefix(WasherMachineController __instance, bool isByNpc)
    {
        if (__instance != null && !isByNpc && !AmbientSyncManager.IsApplyingFacilitySync
            && AmbientSyncManager.IsWasherOccupiedByRemotePlayer(__instance))
        {
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.TakeClothes))]
    [HarmonyPostfix]
    public static void WasherMachineController_TakeClothes_Postfix(WasherMachineController __instance, bool isByNpc)
    {
        if (__instance == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;

        if (!isByNpc || !StageOwnershipManager.ShouldSuppressLocalSimulation)
            AmbientSyncManager.BroadcastWasherTake(__instance, isByNpc);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.OnPlaySe))]
    [HarmonyPostfix]
    public static void WasherMachineController_OnPlaySe_Postfix(WasherMachineController __instance, InGameSoundManager.SeType type)
    {
        if (__instance != null && type == InGameSoundManager.SeType.WasherStart)
            AmbientSyncManager.ApplyPendingSnapshotWashTimeIfAny(__instance);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.OnAnimEndTake))]
    [HarmonyPostfix]
    public static void WasherMachineController_OnAnimEndTake_Postfix(WasherMachineController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.OnWasherCleared(__instance);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.OnChangeTime))]
    [HarmonyPostfix]
    public static void WasherMachineController_OnChangeTime_Postfix(WasherMachineController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.OnWasherCleared(__instance);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.ReleaseByNpc))]
    [HarmonyPostfix]
    public static void WasherMachineController_ReleaseByNpc_Postfix(WasherMachineController __instance)
    {
        if (__instance != null && !AmbientSyncManager.IsApplyingFacilitySync && !StageOwnershipManager.ShouldSuppressLocalSimulation)
            AmbientSyncManager.BroadcastWasherNpcReserve(__instance, false);
    }

    [HarmonyPatch(typeof(LaundryManager), nameof(LaundryManager.TryGetNpcToken))]
    [HarmonyPrefix]
    public static bool LaundryManager_TryGetNpcToken_Prefix(LaundryManager __instance, ref bool __result)
    {
        if (__instance == null || StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        var list = __instance.nonNpcTargetWasherList;
        if (list == null)
            return true;

        for (int i = 0; i < list.Count; i++)
        {
            var w = list[i];
            if (w != null && !w.IsUseByNpc && !w.IsUseByPlayer && !AmbientSyncManager.IsWasherOccupiedByRemotePlayer(w))
                return true;
        }

        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(LaundryManager), nameof(LaundryManager.PublishEmptyWasher))]
    [HarmonyPostfix]
    public static void LaundryManager_PublishEmptyWasher_Postfix(WasherMachineController __result)
    {
        if (__result != null && !AmbientSyncManager.IsApplyingFacilitySync && !StageOwnershipManager.ShouldSuppressLocalSimulation)
            AmbientSyncManager.BroadcastWasherNpcReserve(__result, true);
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController.Spawn))]
    [HarmonyPrefix]
    public static bool ConbiniController_Spawn_Prefix()
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController.PlayEnterSoundIfInCondition))]
    [HarmonyPostfix]
    public static void ConbiniController_EnterSound_Postfix(ConbiniController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastConbiniEvent(__instance, isRegiEnd: false);
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController.OnEndConbiniRegiScan))]
    [HarmonyPostfix]
    public static void ConbiniController_EndRegi_Postfix(ConbiniController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastConbiniEvent(__instance, isRegiEnd: true);
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController.OnChangeTime))]
    [HarmonyPostfix]
    public static void ConbiniController_OnChangeTime_Postfix(ConbiniController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.OnConbiniTimeChanged(__instance);
    }

    [HarmonyPatch(typeof(ConbiniCallRegiAreaController), nameof(ConbiniCallRegiAreaController.OnTriggerEnter))]
    [HarmonyPrefix]
    public static void ConbiniCallRegiAreaController_OnTriggerEnter_Prefix(ConbiniCallRegiAreaController __instance, out bool __state)
    {
        __state = __instance != null && __instance.isInArea;
    }

    [HarmonyPatch(typeof(ConbiniCallRegiAreaController), nameof(ConbiniCallRegiAreaController.OnTriggerEnter))]
    [HarmonyPostfix]
    public static void ConbiniCallRegiAreaController_OnTriggerEnter_Postfix(ConbiniCallRegiAreaController __instance, Collider collider, bool __state)
    {
        if (__instance == null)
            return;

        if (__instance.isInArea != __state || IsLocalPlayerAutoDoorCollider(collider, out _))
        {
            var conbini = ConbiniController.Instance;
            if (conbini != null && conbini.areaController != null && conbini.areaController.Pointer == __instance.Pointer)
                AmbientSyncManager.SyncLocalConbiniCustomerPresence(conbini);
        }
    }

    [HarmonyPatch(typeof(ConbiniCallRegiAreaController), nameof(ConbiniCallRegiAreaController.OnTriggerExit))]
    [HarmonyPrefix]
    public static void ConbiniCallRegiAreaController_OnTriggerExit_Prefix(ConbiniCallRegiAreaController __instance, out bool __state)
    {
        __state = __instance != null && __instance.isInArea;
    }

    [HarmonyPatch(typeof(ConbiniCallRegiAreaController), nameof(ConbiniCallRegiAreaController.OnTriggerExit))]
    [HarmonyPostfix]
    public static void ConbiniCallRegiAreaController_OnTriggerExit_Postfix(ConbiniCallRegiAreaController __instance, Collider collider, bool __state)
    {
        if (__instance == null)
            return;

        if (__instance.isInArea != __state || IsLocalPlayerAutoDoorCollider(collider, out _))
        {
            var conbini = ConbiniController.Instance;
            if (conbini != null && conbini.areaController != null && conbini.areaController.Pointer == __instance.Pointer)
                AmbientSyncManager.SyncLocalConbiniCustomerPresence(conbini);
        }
    }

    [HarmonyPatch(typeof(ConbiniCallRegiAreaController), nameof(ConbiniCallRegiAreaController.IsInAreaBringNpc))]
    [HarmonyPostfix]
    public static void ConbiniCallRegiAreaController_IsInAreaBringNpc_Postfix(ConbiniCallRegiAreaController __instance, ref bool __result)
    {
        if (__result || __instance == null || !NetworkManager.IsConnected)
            return;

        if (AmbientSyncManager.ShouldTreatConbiniRegiAsOccupied(__instance))
            __result = true;
    }

    [HarmonyPatch(typeof(ConbiniController.__c__DisplayClass26_0), nameof(ConbiniController.__c__DisplayClass26_0._Initialize_b__1))]
    [HarmonyPrefix]
    public static void ConbiniController_TakeGoods_Prefix(ConbiniController.__c__DisplayClass26_0 __instance, out int __state)
    {
        __state = __instance?.__4__this != null ? __instance.__4__this.playerBringGoodsNum : 0;
    }

    [HarmonyPatch(typeof(ConbiniController.__c__DisplayClass26_0), nameof(ConbiniController.__c__DisplayClass26_0._Initialize_b__1))]
    [HarmonyPostfix]
    public static void ConbiniController_TakeGoods_Postfix(ConbiniController.__c__DisplayClass26_0 __instance, int __state)
    {
        var conbini = __instance?.__4__this;
        if (conbini != null && conbini.playerBringGoodsNum != __state)
            AmbientSyncManager.SyncLocalConbiniCustomerPresence(conbini);
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController._Initialize_b__26_0))]
    [HarmonyPrefix]
    public static void ConbiniController_InteractRegi_Prefix(ConbiniController __instance, out int __state)
    {
        __state = __instance?.regiCustomerTokenPublisher != null ? __instance.regiCustomerTokenPublisher.remainTokenCount : 0;
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController._Initialize_b__26_0))]
    [HarmonyPostfix]
    public static void ConbiniController_InteractRegi_Postfix(ConbiniController __instance, int __state)
    {
        if (__instance == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;

        var pub = __instance.regiCustomerTokenPublisher;
        if (pub != null && pub.remainTokenCount < __state)
            AmbientSyncManager.BroadcastConbiniCheckoutStart(__instance);
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnAnimJustHandOver))]
    [HarmonyPostfix]
    public static void PlayerAnimationReceiver_OnAnimJustHandOver_Postfix(PlayerAnimationReceiver __instance)
    {
        if (__instance == null || __instance.pca != PlayerController.Instance?.Pca)
            return;

        var conbini = ConbiniController.Instance;
        if (conbini == null)
            return;

        AmbientSyncManager.SyncLocalConbiniCustomerPresence(conbini);
        AmbientSyncManager.BroadcastConbiniHandOver(conbini, conbini.PutGoodsNum, isForPlayer: true);
    }

    [HarmonyPatch(typeof(ConbiniController), nameof(ConbiniController.OnJustHandOver))]
    [HarmonyPostfix]
    public static void ConbiniController_OnJustHandOver_Postfix(ConbiniController __instance, NpcController? npc)
    {
        if (__instance == null || npc == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;
        if (StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;

        AmbientSyncManager.BroadcastConbiniHandOver(__instance, __instance.PutGoodsNum, isForPlayer: false);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressOpenClose))]
    [HarmonyPrefix]
    public static bool ElevatorController_OpenClose_Prefix(ElevatorController __instance, bool isOpen)
    {
        if (__instance != null && !AmbientSyncManager.IsApplyingFacilitySync && StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            AmbientSyncManager.RequestElevatorOpenClose(__instance, isOpen);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressOpenClose))]
    [HarmonyPostfix]
    public static void ElevatorController_OpenClose_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressFloor))]
    [HarmonyPrefix]
    public static bool ElevatorController_PressFloor_Prefix(ElevatorController __instance, int floor)
    {
        if (__instance != null && !AmbientSyncManager.IsApplyingFacilitySync && StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            AmbientSyncManager.RequestElevatorFloor(__instance, floor);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressFloor))]
    [HarmonyPostfix]
    public static void ElevatorController_PressFloor_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    private static bool HandleElevatorEntranceCallPrefix(ElevatorController.__c__DisplayClass49_0? closure, bool isUp)
    {
        var elevator = closure?.__4__this;
        if (elevator == null)
            return true;

        if (!AmbientSyncManager.IsApplyingFacilitySync && StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            AmbientSyncManager.RequestElevatorEntranceCall(elevator, closure!.i1, isUp);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(ElevatorController.__c__DisplayClass49_0), nameof(ElevatorController.__c__DisplayClass49_0._Awake_b__2))]
    [HarmonyPrefix]
    public static bool ElevatorController_CallUp_Prefix(ElevatorController.__c__DisplayClass49_0 __instance)
    {
        return HandleElevatorEntranceCallPrefix(__instance, isUp: true);
    }

    [HarmonyPatch(typeof(ElevatorController.__c__DisplayClass49_0), nameof(ElevatorController.__c__DisplayClass49_0._Awake_b__2))]
    [HarmonyPostfix]
    public static void ElevatorController_CallUp_Postfix(ElevatorController.__c__DisplayClass49_0 __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance?.__4__this);
    }

    [HarmonyPatch(typeof(ElevatorController.__c__DisplayClass49_0), nameof(ElevatorController.__c__DisplayClass49_0._Awake_b__3))]
    [HarmonyPrefix]
    public static bool ElevatorController_CallDown_Prefix(ElevatorController.__c__DisplayClass49_0 __instance)
    {
        return HandleElevatorEntranceCallPrefix(__instance, isUp: false);
    }

    [HarmonyPatch(typeof(ElevatorController.__c__DisplayClass49_0), nameof(ElevatorController.__c__DisplayClass49_0._Awake_b__3))]
    [HarmonyPostfix]
    public static void ElevatorController_CallDown_Postfix(ElevatorController.__c__DisplayClass49_0 __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance?.__4__this);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.PressEntranceByNpc))]
    [HarmonyPostfix]
    public static void ElevatorController_PressEntrance_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.Update))]
    [HarmonyPrefix]
    public static bool ElevatorController_Update_Prefix(ElevatorController __instance)
    {
        if (__instance != null && StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            __instance.soundController?.OnUpdate();
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.Update))]
    [HarmonyPostfix]
    public static void ElevatorController_Update_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.FixedUpdate))]
    [HarmonyPrefix]
    public static bool ElevatorController_FixedUpdate_Prefix(ElevatorController __instance)
    {
        if (__instance != null && StageOwnershipManager.ShouldSuppressLocalSimulation)
        {
            AmbientSyncManager.UpdateReplicaElevatorFixed(__instance);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.FixedUpdate))]
    [HarmonyPostfix]
    public static void ElevatorController_FixedUpdate_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.OnStageOwnerElevatorFixedTick(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController._Awake_b__49_0))]
    [HarmonyPrefix]
    public static bool ElevatorController_EndDoorOpening_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController._Awake_b__49_0))]
    [HarmonyPostfix]
    public static void ElevatorController_EndDoorOpening_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController._Awake_b__49_1))]
    [HarmonyPrefix]
    public static bool ElevatorController_EndDoorClosing_Prefix()
    {
        return !StageOwnershipManager.ShouldSuppressLocalSimulation;
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController._Awake_b__49_1))]
    [HarmonyPostfix]
    public static void ElevatorController_EndDoorClosing_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnChangeTime))]
    [HarmonyPostfix]
    public static void ElevatorController_OnChangeTime_Postfix(ElevatorController __instance)
    {
        AmbientSyncManager.SyncElevatorStateIfChanged(__instance);
    }

    private static bool IsLocalPlayerAutoDoorCollider(Collider? collider, out GameObject? localPlayerGo)
    {
        localPlayerGo = PlayerController.Instance?.Pca?.GameObject;
        return collider != null && localPlayerGo != null && collider.gameObject == localPlayerGo;
    }

    [HarmonyPatch(typeof(AutoDoorController), nameof(AutoDoorController.Update))]
    [HarmonyPrefix]
    public static void AutoDoorController_Update_Prefix(AutoDoorController __instance)
    {
        if (__instance != null && AmbientSyncManager.HasRemoteAutoDoorOccupant(__instance))
            __instance.closeStartRemainTime = 5.0f;
    }

    [HarmonyPatch(typeof(AutoDoorController), nameof(AutoDoorController.OnTriggerEnter))]
    [HarmonyPrefix]
    public static void AutoDoorController_OnTriggerEnter_Prefix(AutoDoorController __instance, Collider collider, out bool __state)
    {
        __state = __instance != null
            && IsLocalPlayerAutoDoorCollider(collider, out var localPlayerGo)
            && __instance.inAreaObjectSet != null
            && __instance.inAreaObjectSet.Contains(localPlayerGo);
    }

    [HarmonyPatch(typeof(AutoDoorController), nameof(AutoDoorController.OnTriggerEnter))]
    [HarmonyPostfix]
    public static void AutoDoorController_OnTriggerEnter_Postfix(AutoDoorController __instance, Collider collider, bool __state)
    {
        if (__instance == null || !IsLocalPlayerAutoDoorCollider(collider, out var localPlayerGo))
            return;

        bool isNowInSet = __instance.inAreaObjectSet != null && __instance.inAreaObjectSet.Contains(localPlayerGo);
        if (!__state && isNowInSet)
            AmbientSyncManager.BroadcastAutoDoorPresence(__instance, entered: true);
    }

    [HarmonyPatch(typeof(AutoDoorController), nameof(AutoDoorController.OnTriggerExit))]
    [HarmonyPrefix]
    public static void AutoDoorController_OnTriggerExit_Prefix(AutoDoorController __instance, Collider collider, out bool __state)
    {
        __state = __instance != null
            && IsLocalPlayerAutoDoorCollider(collider, out var localPlayerGo)
            && __instance.inAreaObjectSet != null
            && __instance.inAreaObjectSet.Contains(localPlayerGo);
    }

    [HarmonyPatch(typeof(AutoDoorController), nameof(AutoDoorController.OnTriggerExit))]
    [HarmonyPostfix]
    public static void AutoDoorController_OnTriggerExit_Postfix(AutoDoorController __instance, Collider collider, bool __state)
    {
        if (__instance == null || !IsLocalPlayerAutoDoorCollider(collider, out var localPlayerGo))
            return;

        bool isNowInSet = __instance.inAreaObjectSet != null && __instance.inAreaObjectSet.Contains(localPlayerGo);
        if (__state && !isNowInSet)
            AmbientSyncManager.BroadcastAutoDoorPresence(__instance, entered: false);
    }

    [HarmonyPatch(typeof(ChangingRoomCurtainController), nameof(ChangingRoomCurtainController._Awake_b__17_0))]
    [HarmonyPrefix]
    public static void ChangingRoomCurtainController_Interact_Prefix(ChangingRoomCurtainController __instance, out bool __state)
    {
        __state = __instance != null && __instance.IsOpen;
    }

    [HarmonyPatch(typeof(ChangingRoomCurtainController), nameof(ChangingRoomCurtainController._Awake_b__17_0))]
    [HarmonyPostfix]
    public static void ChangingRoomCurtainController_Interact_Postfix(ChangingRoomCurtainController __instance, bool __state)
    {
        if (__instance == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;

        if (__instance.IsOpen != __state)
            AmbientSyncManager.BroadcastChangingRoomCurtainState(__instance, __instance.IsOpen, isPlaySound: true);
    }

    [HarmonyPatch(typeof(ChangingRoomCurtainController), nameof(ChangingRoomCurtainController.SetOpen))]
    [HarmonyPrefix]
    public static void ChangingRoomCurtainController_SetOpen_Prefix(ChangingRoomCurtainController __instance, out bool __state)
    {
        __state = __instance != null && __instance.IsOpen;
    }

    [HarmonyPatch(typeof(ChangingRoomCurtainController), nameof(ChangingRoomCurtainController.SetOpen))]
    [HarmonyPostfix]
    public static void ChangingRoomCurtainController_SetOpen_Postfix(ChangingRoomCurtainController __instance, bool isPlaySound, bool __state)
    {
        if (__instance == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;

        if (__instance.IsOpen != __state)
            AmbientSyncManager.BroadcastChangingRoomCurtainState(__instance, __instance.IsOpen, isPlaySound);
    }

    [HarmonyPatch(typeof(ChangingRoomManager), nameof(ChangingRoomManager.Reset))]
    [HarmonyPrefix]
    public static void ChangingRoomManager_Reset_Prefix(ChangingRoomManager __instance, out bool[]? __state)
    {
        var curtains = __instance?.changingRoomCurtainController;
        if (curtains == null)
        {
            __state = null;
            return;
        }

        __state = new bool[curtains.Length];
        for (int i = 0; i < curtains.Length; i++)
        {
            var c = curtains[i];
            __state[i] = c != null && c.IsOpen;
        }
    }

    [HarmonyPatch(typeof(ChangingRoomManager), nameof(ChangingRoomManager.Reset))]
    [HarmonyPostfix]
    public static void ChangingRoomManager_Reset_Postfix(ChangingRoomManager __instance, bool[]? __state)
    {
        if (__instance == null || __state == null || AmbientSyncManager.IsApplyingFacilitySync)
            return;
        if (StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;

        var curtains = __instance.changingRoomCurtainController;
        if (curtains == null)
            return;

        int count = Math.Min(curtains.Length, __state.Length);
        for (int i = 0; i < count; i++)
        {
            var c = curtains[i];
            if (c != null && c.IsOpen != __state[i])
                AmbientSyncManager.BroadcastChangingRoomCurtainState(c, c.IsOpen, isPlaySound: false);
        }
    }
}
