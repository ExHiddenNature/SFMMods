using System;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.NPC.Script.State;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.MissionFailedPanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;
using UnityEngine.AI;

namespace SFM.Multiplayer.Patches;

/// <summary>
/// Harmony patches synchronizing NPC lifecycle, appearance injection, locomotion suppression,
/// distributed detection reactions, and isolated per-player GameOver recovery.
/// </summary>
[HarmonyPatch]
public static class NpcSyncPatches
{
    private static Vector3 _pendingLocalBumpDir = Vector3.forward;

    // -------------------------------------------------------------------------
    // Spawning & Periodic Spawner Suppression on Non-Owners
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NpcManager), nameof(NpcManager.OnUpdate))]
    [HarmonyPrefix]
    public static void NpcManager_OnUpdate_Prefix(NpcManager __instance)
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation || __instance == null)
            return;

        if (__instance.spawnNum > 0)
            NpcSyncManager.SuppressedInitialStageSpawn = true;
        __instance.spawnNum = 0;
    }

    [HarmonyPatch(typeof(NpcSpawnInterval), nameof(NpcSpawnInterval.IsSpawn))]
    [HarmonyPrefix]
    public static bool NpcSpawnInterval_IsSpawn_Prefix(ref bool __result)
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(NpcManager), nameof(NpcManager.InstantiateNpc))]
    [HarmonyPrefix]
    public static bool NpcManager_InstantiateNpc_Prefix(ref NpcController? __result)
    {
        if (!NetworkManager.IsConnected || NpcSyncManager.IsApplyingRemoteSpawn || !StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        __result = null;
        return false;
    }

    [HarmonyPatch(typeof(NpcManager), nameof(NpcManager.CreateFixedNpc))]
    [HarmonyPrefix]
    public static bool NpcManager_CreateFixedNpc_Prefix(ref NpcController? __result)
    {
        if (!NetworkManager.IsConnected || NpcSyncManager.IsApplyingRemoteSpawn || !StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        __result = null;
        return false;
    }

    // -------------------------------------------------------------------------
    // Exact Avatar Prefab & Mesh Injection
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NpcAvatarSelector), nameof(NpcAvatarSelector.CreateAvatar))]
    [HarmonyPrefix]
    public static bool NpcAvatarSelector_CreateAvatar_Prefix(NpcAvatarSelector __instance, NpcComponentAccessor nca)
    {
        if (!NetworkManager.IsConnected || !NpcSyncManager.IsApplyingRemoteSpawn || !NpcSyncManager.ForcedSpawnData.HasValue)
            return true;

        var data = NpcSyncManager.ForcedSpawnData.Value;
        var nc = nca?.NpcComponent;
        var sm = nca?.StateModel;
        if (nc == null || sm == null)
            return true;

        GameObject? prefab = ResolvePrefabForAvatar(nc, data.AvatarType, data.PrefabIndex);
        if (prefab == null)
            return true;

        __instance.nca = nca;
        sm.AvatarType = data.AvatarType;

        var instance = UnityEngine.Object.Instantiate(prefab, nc.AvatarParent);
        nc.AvaterObject = instance;
        var avComp = instance.GetComponent<NpcAvatarComponent>();
        nca!._AvatarComponent_k__BackingField = avComp;
        return false;
    }

    [HarmonyPatch(typeof(NpcAvatarComponent), nameof(NpcAvatarComponent.InitializeNewYoung))]
    [HarmonyPrefix]
    public static bool NpcAvatarComponent_InitializeNewYoung_Prefix(NpcAvatarComponent __instance)
    {
        if (!NetworkManager.IsConnected || !NpcSyncManager.IsApplyingRemoteSpawn || !NpcSyncManager.ForcedSpawnData.HasValue)
            return true;

        ApplyForcedAvatarParts(__instance, NpcSyncManager.ForcedSpawnData.Value, isPrevious: false);
        return false;
    }

    [HarmonyPatch(typeof(NpcAvatarComponent), nameof(NpcAvatarComponent.InitializePrevious))]
    [HarmonyPrefix]
    public static bool NpcAvatarComponent_InitializePrevious_Prefix(NpcAvatarComponent __instance)
    {
        if (!NetworkManager.IsConnected || !NpcSyncManager.IsApplyingRemoteSpawn || !NpcSyncManager.ForcedSpawnData.HasValue)
            return true;

        ApplyForcedAvatarParts(__instance, NpcSyncManager.ForcedSpawnData.Value, isPrevious: true);
        return false;
    }

    [HarmonyPatch(typeof(NpcAvatarComponent), nameof(NpcAvatarComponent.Initialize))]
    [HarmonyPostfix]
    public static void NpcAvatarComponent_Initialize_Postfix(NpcAvatarComponent __instance, NpcComponentAccessor nca)
    {
        if (!NetworkManager.IsConnected || !NpcSyncManager.IsApplyingRemoteSpawn || !NpcSyncManager.ForcedSpawnData.HasValue)
            return;

        var data = NpcSyncManager.ForcedSpawnData.Value;
        var sm = nca?.StateModel;
        if (sm != null)
        {
            sm.AvatarSizeScale = data.AvatarSizeScale;
            sm.IsHeadSet = data.IsHeadSet && data.FixedType == NpcStateModel.FixedType.None;
            sm.IsGlassees = data.IsGlasses;
        }

        if (__instance != null)
        {
            __instance.transform.localScale = Vector3.one * data.AvatarSizeScale;
            if (__instance.Headset != null)
                __instance.Headset.gameObject.SetActive(data.IsHeadSet && data.FixedType == NpcStateModel.FixedType.None);
            if (__instance.MeshGlasses != null)
                __instance.MeshGlasses.gameObject.SetActive(data.IsGlasses);
        }
    }

    // -------------------------------------------------------------------------
    // NpcController Lifecycle & State Machine Sync
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NpcController), nameof(NpcController.Initialize))]
    [HarmonyPostfix]
    public static void NpcController_Initialize_Postfix(NpcController __instance)
    {
        try
        {
            NpcSyncManager.OnNpcInitialized(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcSyncPatches] Error in NpcController_Initialize_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(NpcController), nameof(NpcController.Destroy))]
    [HarmonyPrefix]
    public static void NpcController_Destroy_Prefix(NpcController __instance)
    {
        try
        {
            NpcDetectionSyncManager.UnmarkLocalFoundStranger(__instance);
            NpcSyncManager.OnNpcDestroying(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcSyncPatches] Error in NpcController_Destroy_Prefix: {ex}");
        }
    }

    [HarmonyPatch(typeof(NpcController), nameof(NpcController.ChangeState))]
    [HarmonyPrefix]
    public static bool NpcController_ChangeState_Prefix(NpcController __instance, NpcStateModel.State nextState)
    {
        if (!NetworkManager.IsConnected)
            return true;

        if (NpcSyncManager.IsApplyingRemoteState || NpcDetectionSyncManager.IsSuppressingLocalCatch)
        {
            if (nextState == NpcStateModel.State.FoundStranger
                && !NpcDetectionSyncManager.HasPendingLocalCatch(__instance))
            {
                NpcDetectionSyncManager.UnmarkLocalFoundStranger(__instance);
            }
            return true;
        }

        if (StageOwnershipManager.IsLocalStageOwner)
        {
            if (nextState == NpcStateModel.State.FoundStranger)
                NpcDetectionSyncManager.MarkLocalFoundStranger(__instance);
            else
                NpcDetectionSyncManager.UnmarkLocalFoundStranger(__instance);
            return true;
        }

        // Non-owner local reactions forward edge requests to Stage Owner:
        if (nextState == NpcStateModel.State.FoundStranger)
        {
            // Local player got spotted -> authorize only this client's NPC pointer & forward to Stage Owner
            NpcDetectionSyncManager.MarkLocalFoundStranger(__instance);
            NpcDetectionSyncManager.SendFoundStrangerRequest(__instance);
            return true;
        }

        NpcDetectionSyncManager.UnmarkLocalFoundStranger(__instance);

        if (nextState == NpcStateModel.State.TurnAround)
        {
            NpcDetectionSyncManager.SendTurnAroundRequest(__instance);
            return false;
        }

        if (nextState == NpcStateModel.State.Stagger)
        {
            var str = __instance.Nca?.StrangenessManager?.Strangeness;
            if (str != null)
                str.val = Mathf.Clamp01(Mathf.Max(str.val, 0.5f));
            NpcDetectionSyncManager.SendBumpStaggerRequest(__instance, _pendingLocalBumpDir);
            return false;
        }

        return false;
    }

    [HarmonyPatch(typeof(NpcController), nameof(NpcController.ChangeState))]
    [HarmonyPostfix]
    public static void NpcController_ChangeState_Postfix(NpcController __instance, NpcStateModel.State nextState)
    {
        if (__instance == null)
            return;

        try
        {
            if (NetworkManager.IsConnected
                && StageOwnershipManager.IsLocalStageOwner
                && nextState == NpcStateModel.State.Idle)
            {
                var sm = __instance.Nca?.StateModel;
                if (sm != null && sm.CurrentFixedType == NpcStateModel.FixedType.Pinpon)
                    sm.IsAlreadyFoundStranger = false;
            }

            NpcSyncManager.OnNpcStateChanged(__instance, nextState);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcSyncPatches] Error in NpcController_ChangeState_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(NpcController), nameof(NpcController.Warp))]
    [HarmonyPostfix]
    public static void NpcController_Warp_Postfix(NpcController __instance, Vector3 position, Quaternion rotation)
    {
        try
        {
            NpcSyncManager.OnNpcWarped(__instance, position, rotation);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcSyncPatches] Error in NpcController_Warp_Postfix: {ex}");
        }
    }

    // -------------------------------------------------------------------------
    // Locomotion & AI State Suppression on Non-Owners
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NpcLocomotion), nameof(NpcLocomotion.SetActiveNavAgent))]
    [HarmonyPrefix]
    public static bool NpcLocomotion_SetActiveNavAgent_Prefix(NpcLocomotion __instance, bool isActiveNavAgent)
    {
        var nca = __instance?.nca;
        var navAgent = nca?.NavAgent;
        if (navAgent == null)
            return false;

        if (NetworkManager.IsConnected && !StageOwnershipManager.IsLocalStageOwner)
        {
            NpcSyncManager.DisableNavAgentSafely(navAgent);
            return false;
        }

        var sm = nca?.StateModel;
        if (sm != null
            && sm.CurrentFixedType != NpcStateModel.FixedType.None
            && sm.CurrentFixedType != NpcStateModel.FixedType.Conbini)
        {
            NpcSyncManager.DisableNavAgentSafely(navAgent);
            return false;
        }

        if (!NpcSyncManager.TryEnsureNavAgentOnNavMesh(navAgent, nca?.NpcController?.Transform, enableIfDisabled: isActiveNavAgent))
        {
            if (!isActiveNavAgent)
                NpcSyncManager.DisableNavAgentSafely(navAgent);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(NpcLocomotion), nameof(NpcLocomotion.OnEnter))]
    [HarmonyPrefix]
    public static bool NpcLocomotion_OnEnter_Prefix()
    {
        return !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;
    }

    [HarmonyPatch(typeof(NpcLocomotion), nameof(NpcLocomotion.OnFixedUpdate))]
    [HarmonyPrefix]
    public static bool NpcLocomotion_OnFixedUpdate_Prefix()
    {
        return !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;
    }

    [HarmonyPatch(typeof(NpcLocomotion), nameof(NpcLocomotion.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcLocomotion_OnUpdate_Prefix()
    {
        return !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;
    }

    [HarmonyPatch(typeof(NpcLocomotion), nameof(NpcLocomotion.SimpleUpdateFromOtherState))]
    [HarmonyPrefix]
    public static bool NpcLocomotion_SimpleUpdate_Prefix()
    {
        return !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;
    }

    private static bool ShouldRunLocalNpcAi()
        => !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;

    [HarmonyPatch(typeof(NpcInteractState), nameof(NpcInteractState.OnEnter))]
    [HarmonyPrefix]
    public static bool NpcInteractState_OnEnter_Prefix(NpcInteractState __instance)
    {
        if (ShouldRunLocalNpcAi())
            return true;

        NpcSyncManager.DisableNavAgentSafely(__instance?.nca?.NavAgent);
        return false;
    }

    [HarmonyPatch(typeof(NpcInteractState), nameof(NpcInteractState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcInteractState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcInteractState), nameof(NpcInteractState.OnExit))]
    [HarmonyPrefix]
    public static bool NpcInteractState_OnExit_Prefix(NpcInteractState __instance)
    {
        if (ShouldRunLocalNpcAi())
            return true;

        NpcSyncManager.DisableNavAgentSafely(__instance?.nca?.NavAgent);
        return false;
    }

    [HarmonyPatch(typeof(NpcChairSubState), nameof(NpcChairSubState.OnEnter))]
    [HarmonyPostfix]
    public static void NpcChairSubState_OnEnter_Postfix(NpcChairSubState __instance)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        NpcSyncManager.OnNpcChairSitDown(__instance);
    }

    [HarmonyPatch(typeof(NpcChairSubState), "UpdateSitDown")]
    [HarmonyPrefix]
    public static void NpcChairSubState_UpdateSitDown_Prefix(NpcChairSubState __instance, out NpcChairSubState.ChairState __state)
    {
        __state = __instance != null ? __instance.currentChairState : NpcChairSubState.ChairState.SitDown;
    }

    [HarmonyPatch(typeof(NpcChairSubState), "UpdateSitDown")]
    [HarmonyPostfix]
    public static void NpcChairSubState_UpdateSitDown_Postfix(NpcChairSubState __instance, NpcChairSubState.ChairState __state)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        if (__state == NpcChairSubState.ChairState.SitDown && __instance.currentChairState == NpcChairSubState.ChairState.Action)
            NpcSyncManager.OnNpcChairAction(__instance.nca?.NpcController);
    }

    [HarmonyPatch(typeof(NpcChairSubState), "UpdateAction")]
    [HarmonyPrefix]
    public static void NpcChairSubState_UpdateAction_Prefix(NpcChairSubState __instance, out NpcChairSubState.ChairState __state)
    {
        __state = __instance != null ? __instance.currentChairState : NpcChairSubState.ChairState.Action;
    }

    [HarmonyPatch(typeof(NpcChairSubState), "UpdateAction")]
    [HarmonyPostfix]
    public static void NpcChairSubState_UpdateAction_Postfix(NpcChairSubState __instance, NpcChairSubState.ChairState __state)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        if (__state == NpcChairSubState.ChairState.Action && __instance.currentChairState == NpcChairSubState.ChairState.StandUp)
            NpcSyncManager.OnNpcChairStandUp(__instance.nca?.NpcController);
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateMoveToChair")]
    [HarmonyPrefix]
    public static void NpcLaundrySubState_UpdateMoveToChair_Prefix(NpcLaundrySubState __instance, out NpcLaundrySubState.State __state)
    {
        __state = __instance != null ? __instance.currentState : NpcLaundrySubState.State.MoveToChair;
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateMoveToChair")]
    [HarmonyPostfix]
    public static void NpcLaundrySubState_UpdateMoveToChair_Postfix(NpcLaundrySubState __instance, NpcLaundrySubState.State __state)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        if (__state == NpcLaundrySubState.State.MoveToChair && __instance.currentState == NpcLaundrySubState.State.SitDown)
            NpcSyncManager.OnNpcLaundrySitDown(__instance);
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateSitDown")]
    [HarmonyPrefix]
    public static void NpcLaundrySubState_UpdateSitDown_Prefix(NpcLaundrySubState __instance, out NpcLaundrySubState.State __state)
    {
        __state = __instance != null ? __instance.currentState : NpcLaundrySubState.State.SitDown;
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateSitDown")]
    [HarmonyPostfix]
    public static void NpcLaundrySubState_UpdateSitDown_Postfix(NpcLaundrySubState __instance, NpcLaundrySubState.State __state)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        if (__state == NpcLaundrySubState.State.SitDown && __instance.currentState == NpcLaundrySubState.State.Sit)
            NpcSyncManager.OnNpcChairAction(__instance.nca?.NpcController);
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateSit")]
    [HarmonyPrefix]
    public static void NpcLaundrySubState_UpdateSit_Prefix(NpcLaundrySubState __instance, out NpcLaundrySubState.State __state)
    {
        __state = __instance != null ? __instance.currentState : NpcLaundrySubState.State.Sit;
    }

    [HarmonyPatch(typeof(NpcLaundrySubState), "UpdateSit")]
    [HarmonyPostfix]
    public static void NpcLaundrySubState_UpdateSit_Postfix(NpcLaundrySubState __instance, NpcLaundrySubState.State __state)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || __instance == null)
            return;

        if (__state == NpcLaundrySubState.State.Sit && __instance.currentState == NpcLaundrySubState.State.StandUp)
            NpcSyncManager.OnNpcChairStandUp(__instance.nca?.NpcController);
    }

    [HarmonyPatch(typeof(NpcWaitTokenState), nameof(NpcWaitTokenState.OnEnter))]
    [HarmonyPrefix]
    public static bool NpcWaitTokenState_OnEnter_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcWaitTokenState), nameof(NpcWaitTokenState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcWaitTokenState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcFadeOutState), nameof(NpcFadeOutState.OnEnter))]
    [HarmonyPrefix]
    public static bool NpcFadeOutState_OnEnter_Prefix(NpcFadeOutState __instance)
    {
        if (ShouldRunLocalNpcAi())
            return true;

        if (__instance != null)
        {
            __instance.enterTime = Time.time;
            if (__instance.fade != null)
            {
                __instance.fade.Current = 0f;
                __instance.fade.Target = -1f;
            }
            NpcSyncManager.DisableNavAgentSafely(__instance.nca?.NavAgent);
        }
        return false;
    }

    [HarmonyPatch(typeof(NpcFadeOutState), nameof(NpcFadeOutState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcFadeOutState_OnUpdate_Prefix(NpcFadeOutState __instance)
    {
        if (ShouldRunLocalNpcAi())
            return true;

        // Play the dissolve fade visually for 1s, then hold until the Stage Owner sends PacketNpcDespawn
        return __instance != null && (Time.time - __instance.enterTime) <= 1.0f;
    }

    [HarmonyPatch(typeof(NpcTraceSexPlayerState), nameof(NpcTraceSexPlayerState.OnEnter))]
    [HarmonyPrefix]
    public static bool NpcTraceSexPlayerState_OnEnter_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcTraceSexPlayerState), nameof(NpcTraceSexPlayerState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcTraceSexPlayerState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcTraceSexPlayerState), nameof(NpcTraceSexPlayerState.OnExit))]
    [HarmonyPrefix]
    public static bool NpcTraceSexPlayerState_OnExit_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcForeignObjectLooker), nameof(NpcForeignObjectLooker.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcForeignObjectLooker_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcSleepFixState), nameof(NpcSleepFixState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcSleepFixState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcFashionClerkSubState), nameof(NpcFashionClerkSubState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcFashionClerkSubState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcConbiniState), nameof(NpcConbiniState.UpdateShinadashi))]
    [HarmonyPrefix]
    public static bool NpcConbiniState_UpdateShinadashi_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcConbiniState), nameof(NpcConbiniState.UpdateRegiMove))]
    [HarmonyPrefix]
    public static bool NpcConbiniState_UpdateRegiMove_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcConbiniState), nameof(NpcConbiniState.UpdateRegiWait))]
    [HarmonyPrefix]
    public static bool NpcConbiniState_UpdateRegiWait_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcConbiniState), nameof(NpcConbiniState.UpdateRegiScan))]
    [HarmonyPrefix]
    public static bool NpcConbiniState_UpdateRegiScan_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcTurnAroundState), nameof(NpcTurnAroundState.OnEnter))]
    [HarmonyPostfix]
    public static void NpcTurnAroundState_OnEnter_Postfix(NpcTurnAroundState __instance)
    {
        if (NpcDetectionSyncManager.ForcedTurnAroundTargetPos.HasValue && __instance != null)
            __instance.playerPositionOnEnter = NpcDetectionSyncManager.ForcedTurnAroundTargetPos.Value;
    }

    [HarmonyPatch(typeof(NpcTurnAroundState), nameof(NpcTurnAroundState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcTurnAroundState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcStaggerState), nameof(NpcStaggerState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcStaggerState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcFoundStrangerState), nameof(NpcFoundStrangerState.OnEnter))]
    [HarmonyPrefix]
    public static void NpcFoundStrangerState_OnEnter_Prefix(NpcFoundStrangerState __instance)
    {
        if (__instance != null)
            __instance.stateTime = 0f;
    }

    [HarmonyPatch(typeof(NpcFoundStrangerState), nameof(NpcFoundStrangerState.OnUpdate))]
    [HarmonyPrefix]
    public static bool NpcFoundStrangerState_OnUpdate_Prefix()
    {
        return ShouldRunLocalNpcAi();
    }

    [HarmonyPatch(typeof(NpcAnimationManager), nameof(NpcAnimationManager.SetStagger))]
    [HarmonyPrefix]
    public static bool NpcAnimationManager_SetStagger_Prefix(Vector3 direct)
    {
        if (!NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner || NpcSyncManager.IsApplyingRemoteState)
            return true;

        _pendingLocalBumpDir = direct;
        return false;
    }

    [HarmonyPatch(typeof(NpcAnimationManager), nameof(NpcAnimationManager.SetStagger))]
    [HarmonyPostfix]
    public static void NpcAnimationManager_SetStagger_Postfix(NpcAnimationManager __instance, Vector3 direct)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || NpcSyncManager.IsApplyingRemoteState)
            return;

        var npc = __instance?.nca?.NpcController;
        if (npc != null)
            NpcSyncManager.OnNpcStaggerTriggered(npc, direct);
    }

    [HarmonyPatch(typeof(LookAtController), nameof(LookAtController.EnableLookAt))]
    [HarmonyPrefix]
    public static bool LookAtController_EnableLookAt_Prefix(LookAtController __instance, LookAtController.LookAtLayer layer)
    {
        if (!NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner || NpcDetectionSyncManager.IsApplyingRemoteLookAt)
            return true;

        if (__instance == null || __instance.isPlayer)
            return true;

        // Prevent non-owner local NpcMiscController from fighting Stage Owner's arbitrated LookAt target
        return layer != LookAtController.LookAtLayer.NpcLookPlayer && layer != LookAtController.LookAtLayer.FoundStranger;
    }

    [HarmonyPatch(typeof(LookAtController), nameof(LookAtController.DisableLookAt))]
    [HarmonyPrefix]
    public static bool LookAtController_DisableLookAt_Prefix(LookAtController __instance, LookAtController.LookAtLayer layer)
    {
        if (!NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner || NpcDetectionSyncManager.IsApplyingRemoteLookAt)
            return true;

        if (__instance == null || __instance.isPlayer)
            return true;

        return layer != LookAtController.LookAtLayer.NpcLookPlayer && layer != LookAtController.LookAtLayer.FoundStranger;
    }

    // -------------------------------------------------------------------------
    // Isolated Per-Player Caught & GameOver Flow
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnFoundStrangerEvent))]
    [HarmonyPrefix]
    public static bool PlayerController_OnFoundStrangerEvent_Prefix(NpcController foundNpc)
    {
        if (!NetworkManager.IsConnected)
            return true;

        // Only allow the 0.6s-delayed FoundStrangerEvent to catch the local player if this
        // client initiated FoundStranger locally on that NPC (not via remote reaction sync).
        return NpcDetectionSyncManager.ConsumeLocalFoundStranger(foundNpc);
    }

    [HarmonyPatch(typeof(NpcManager), nameof(NpcManager.OnGameOverEvent))]
    [HarmonyPrefix]
    public static bool NpcManager_OnGameOverEvent_Prefix()
    {
        // In multiplayer, never freeze all NPC animators on GameOver
        return !NetworkManager.IsConnected;
    }

    [HarmonyPatch(typeof(GameOverController), nameof(GameOverController.OnGameOverEvent))]
    [HarmonyPrefix]
    public static void GameOverController_OnGameOverEvent_Prefix()
    {
        if (NetworkManager.IsConnected)
            NpcDetectionSyncManager.OnLocalGameOver();
    }

    [HarmonyPatch(typeof(MissionFailedPanelView), nameof(MissionFailedPanelView.OnClickLoad))]
    [HarmonyPrefix]
    public static bool MissionFailedPanelView_OnClickLoad_Prefix()
    {
        if (NetworkManager.IsConnected)
            NpcDetectionSyncManager.PrepareForReturnHome();

        // Let vanilla MissionFailedPanelView.OnClickLoad run (ExitInGameEvent -> SpringboardLoadEmpty)
        // so GameOverController, camera culling mask, and player locomotion reset cleanly via scene reload.
        return true;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static GameObject? ResolvePrefabForAvatar(NpcComponent nc, NpcAvatarComponent.AvatarType avatarType, byte prefabIndex)
    {
        return avatarType switch
        {
            NpcAvatarComponent.AvatarType.NewFemale => nc.PrefabFemale,
            NpcAvatarComponent.AvatarType.NewMale => nc.PrefabMale,
            NpcAvatarComponent.AvatarType.NewOji => SelectIndexedPrefab(nc.PrefabOjis, prefabIndex),
            NpcAvatarComponent.AvatarType.NewOba => SelectIndexedPrefab(nc.PrefabObas, prefabIndex),
            NpcAvatarComponent.AvatarType.PreviousFemale => nc.PrefabPreviousFemale,
            NpcAvatarComponent.AvatarType.PreviousMale => nc.PrefabPreviousMale,
            _ => nc.PrefabFemale,
        };
    }

    private static GameObject? SelectIndexedPrefab(Il2CppReferenceArray<GameObject>? prefabs, byte index)
    {
        if (prefabs == null || prefabs.Length == 0)
            return null;
        int idx = Mathf.Clamp(index, 0, prefabs.Length - 1);
        return prefabs[idx];
    }

    private static void ApplyForcedAvatarParts(NpcAvatarComponent av, NpcSpawnData data, bool isPrevious)
    {
        var sm = av.nca?.StateModel;

        int bodyIdx = SelectMeshPart(av.MeshBodys, data.BodyIndex, out var chosenBody);
        int hairIdx = SelectMeshPart(av.MeshHairs, data.HairIndex, out var chosenHair);
        int faceIdx = SelectMeshPart(av.MeshFaces, data.FaceIndex, out var chosenFace);

        av.bodyIndex = bodyIdx;
        av.hairIndex = hairIdx;
        av.faceIndex = faceIdx;

        if (chosenBody != null) av.BodyRenderer = chosenBody;
        if (chosenHair != null) av.HairRenderer = chosenHair;
        if (chosenFace != null) av.FaceRenderer = chosenFace;

        if (isPrevious && av.HairTransformParents != null)
        {
            for (int i = 0; i < av.HairTransformParents.Length; i++)
            {
                var hp = av.HairTransformParents[i];
                if (hp != null && i != hairIdx)
                    UnityEngine.Object.Destroy(hp);
            }
        }

        bool isPolice = !isPrevious && data.AvatarType == NpcAvatarComponent.AvatarType.NewMale && bodyIdx == 10;
        if (sm != null)
        {
            sm.IsPolice = isPolice;
            sm.IsGlassees = data.IsGlasses;
        }

        if (av.policeCap != null)
            av.policeCap.SetActive(isPolice);
        if (av.PoliceBody != null && isPolice)
        {
            if (chosenBody != null && av.PoliceBody.Pointer != chosenBody.Pointer)
                UnityEngine.Object.Destroy(chosenBody.gameObject);
            av.BodyRenderer = av.PoliceBody;
            av.PoliceBody.gameObject.SetActive(true);
        }
        else if (av.PoliceBody != null)
        {
            UnityEngine.Object.Destroy(av.PoliceBody.gameObject);
        }

        if (av.ConbiniBody != null)
        {
            if (data.IsConbiniClerk)
            {
                if (av.BodyRenderer != null && av.BodyRenderer.Pointer != av.ConbiniBody.Pointer)
                    UnityEngine.Object.Destroy(av.BodyRenderer.gameObject);
                av.BodyRenderer = av.ConbiniBody;
                av.ConbiniBody.gameObject.SetActive(true);
            }
            else
            {
                UnityEngine.Object.Destroy(av.ConbiniBody.gameObject);
            }
        }

        if (av.MeshGlasses != null)
            av.MeshGlasses.gameObject.SetActive(data.IsGlasses);
    }

    private static int SelectMeshPart(Il2CppReferenceArray<Renderer>? array, byte desiredIndex, out Renderer? chosen)
    {
        chosen = null;
        if (array == null || array.Length == 0)
            return 0;

        int chosenIndex = Mathf.Clamp(desiredIndex, 0, array.Length - 1);
        for (int i = 0; i < array.Length; i++)
        {
            var r = array[i];
            if (r == null)
                continue;

            if (i == chosenIndex)
            {
                r.gameObject.SetActive(true);
                chosen = r;
            }
            else
            {
                UnityEngine.Object.Destroy(r.gameObject);
            }
        }

        return chosenIndex;
    }
}
