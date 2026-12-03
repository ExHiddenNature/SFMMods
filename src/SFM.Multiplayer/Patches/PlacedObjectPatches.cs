using System;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using SFM.Multiplayer.Networking;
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
}
