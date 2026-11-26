using System;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.NpcCar;
using ExposureUnnoticed2.Object3D.ScenePlops.CommonDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.Conbini;
using ExposureUnnoticed2.Object3D.ScenePlops.Elevator;
using ExposureUnnoticed2.Object3D.ScenePlops.PinponDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.TalkPoint;
using ExposureUnnoticed2.Object3D.ScenePlops.Toilet;
using ExposureUnnoticed2.Object3D.ScenePlops.WasherMachine;
using HarmonyLib;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Sync;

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
            return true;

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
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
            AmbientSyncManager.BroadcastPinponDoorState(__instance, __instance.currentState);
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

    [HarmonyPatch(typeof(ToiletController), nameof(ToiletController.PlayFlash))]
    [HarmonyPostfix]
    public static void ToiletController_PlayFlash_Postfix(ToiletController __instance)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastToiletFlush(__instance);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.StartWash))]
    [HarmonyPostfix]
    public static void WasherMachineController_StartWash_Postfix(WasherMachineController __instance, int useTime, bool byNpc)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastWasherStart(__instance, useTime, byNpc);
    }

    [HarmonyPatch(typeof(WasherMachineController), nameof(WasherMachineController.TakeClothes))]
    [HarmonyPostfix]
    public static void WasherMachineController_TakeClothes_Postfix(WasherMachineController __instance, bool isByNpc)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastWasherTake(__instance, isByNpc);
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

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressOpenClose))]
    [HarmonyPostfix]
    public static void ElevatorController_OpenClose_Postfix(ElevatorController __instance, bool isOpen)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastElevatorOpenClose(__instance, isOpen);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.OnPressFloor))]
    [HarmonyPostfix]
    public static void ElevatorController_PressFloor_Postfix(ElevatorController __instance, int floor)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastElevatorPressFloor(__instance, floor);
    }

    [HarmonyPatch(typeof(ElevatorController), nameof(ElevatorController.PressEntranceByNpc))]
    [HarmonyPostfix]
    public static void ElevatorController_PressEntrance_Postfix(ElevatorController __instance, int floor, bool isUp)
    {
        if (__instance != null)
            AmbientSyncManager.BroadcastElevatorPressByNpc(__instance, floor, isUp);
    }
}
