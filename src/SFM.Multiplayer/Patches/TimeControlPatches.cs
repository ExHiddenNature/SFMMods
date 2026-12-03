using System;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Skill;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.ChooseHandcuffsPanel;
using ExposureUnnoticed2.ObjectUI.InGame.MessagePanel;
using ExposureUnnoticed2.ObjectUI.InGameMenu;
using ExposureUnnoticed2.ObjectUI.SleepBlackPanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.Sound;
using HarmonyLib;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

/// <summary>
/// Prevents time pausing, slow-motion (manual hotkey and auto-skills), time stop,
/// and client-side day/night changes during multiplayer sessions, displaying
/// "Disabled in Multiplayer" via vanilla Caution notifications on user-initiated actions.
/// </summary>
[HarmonyPatch]
public static class TimeControlPatches
{
    private const string DisabledMessage = "Disabled in Multiplayer";
    private const string AllPlayersAtHomeMessage = "All players must be at home to switch Day/Night";
    private const float CautionCooldownSeconds = 1.0f;
    private static float _nextCautionAllowedTime;

    public static void ShowDisabledInMultiplayerCaution()
        => ShowCautionMessage(DisabledMessage);

    private static void ShowCautionMessage(string message)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        float now = Time.unscaledTime;
        if (now < _nextCautionAllowedTime)
            return;
        _nextCautionAllowedTime = now + CautionCooldownSeconds;

        if (MessagePanelView.Instance == null || UiSoundPlayer.Instance == null || GameState.OptionData == null)
            return;

        try
        {
            MessagePanelView.AddMessage(message, MessagePanelView.MessageType.Caution);
        }
        catch
        {
            // Ignore transient UI state during scene transitions
        }
    }

    private static bool AreAllPlayersInApart()
    {
        if (NetworkManager.LocalStage != StageType.Apart)
            return false;

        foreach (var peer in NetworkManager.Peers.Values)
        {
            if (peer.CurrentStage != StageType.Apart)
                return false;
        }

        return true;
    }

    // -------------------------------------------------------------------------
    // Never Pause (ESC Menu / Tutorial / TimeScaleManager)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(TimeScaleManager), nameof(TimeScaleManager.SwitchMode))]
    [HarmonyPrefix]
    public static void TimeScaleManager_SwitchMode_Prefix(TimeScaleManager __instance, ref bool isActive)
    {
        if (!NetworkManager.IsConnected)
            return;

        isActive = false;
    }

    [HarmonyPatch(typeof(TimeScaleManager), nameof(TimeScaleManager.RequestTimeScale))]
    [HarmonyPrefix]
    public static void TimeScaleManager_RequestTimeScale_Prefix(ref float timeScale)
    {
        if (!NetworkManager.IsConnected)
            return;

        timeScale = 1.0f;
    }

    [HarmonyPatch(typeof(TimeScaleManager), nameof(TimeScaleManager.OnUpdate))]
    [HarmonyPrefix]
    public static void TimeScaleManager_OnUpdate_Prefix(TimeScaleManager __instance)
    {
        if (!NetworkManager.IsConnected || __instance == null)
            return;

        __instance.currentTimeScale = 1.0f;
        var list = __instance.modeActivationStateList;
        if (list != null)
        {
            for (int i = 0; i < list.Count; i++)
                list[i] = false;
        }
    }

    [HarmonyPatch(typeof(TimeScaleManager), nameof(TimeScaleManager.OnUpdate))]
    [HarmonyPostfix]
    public static void TimeScaleManager_OnUpdate_Postfix()
    {
        if (!NetworkManager.IsConnected)
            return;

        Time.timeScale = 1.0f;
        Time.fixedDeltaTime = 0.02f;
    }

    // -------------------------------------------------------------------------
    // Never Slow Down (Manual hotkey + AutoSlow + AutoBaretaSlow)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(SlowAssistManager), nameof(SlowAssistManager.NormalUpdate))]
    [HarmonyPrefix]
    public static bool SlowAssistManager_NormalUpdate_Prefix(SlowAssistManager __instance)
    {
        if (!NetworkManager.IsConnected)
            return true;

        if (__instance != null)
        {
            __instance.inSlowByAutoSkill = false;
            __instance.inSlowByAutoBaretaSkill = false;
            __instance._currentState_k__BackingField = SlowAssistManager.State.Normal;
        }

        // Only notify when user explicitly presses the manual Slow key outside menus
        var menuState = InGameMenuView.Instance != null ? InGameMenuView.Instance.currentState : InGameMenuView.State.Hidden;
        bool inGameOver = InGameManager.Instance?.TempInGameState?.IsGameOver ?? false;
        if (!inGameOver
            && menuState == InGameMenuView.State.Hidden
            && InputManager.IsDownFrame(InputManager.InputType.SlowSkill)
            && GameStateFacade.IsActivePassiveSkill(SkillType.Slow))
        {
            ShowDisabledInMultiplayerCaution();
        }

        return false;
    }

    [HarmonyPatch(typeof(SlowAssistManager), nameof(SlowAssistManager.SlowUpdate))]
    [HarmonyPrefix]
    public static bool SlowAssistManager_SlowUpdate_Prefix(SlowAssistManager __instance)
    {
        if (!NetworkManager.IsConnected)
            return true;

        ResetSlowAssist(__instance);
        return false;
    }

    [HarmonyPatch(typeof(SlowAssistManager), nameof(SlowAssistManager.OnUpdate))]
    [HarmonyPrefix]
    public static void SlowAssistManager_OnUpdate_Prefix(SlowAssistManager __instance)
    {
        if (!NetworkManager.IsConnected || __instance == null)
            return;

        if (__instance.currentState == SlowAssistManager.State.Slow
            || __instance.inSlowByAutoSkill
            || __instance.inSlowByAutoBaretaSkill)
        {
            ResetSlowAssist(__instance);
        }
    }

    private static void ResetSlowAssist(SlowAssistManager? instance)
    {
        if (instance == null)
            return;

        instance._currentState_k__BackingField = SlowAssistManager.State.Normal;
        instance.inSlowByAutoSkill = false;
        instance.inSlowByAutoBaretaSkill = false;
        if (instance.currentTimeScale != null)
            instance.currentTimeScale.SetSecond(0f);
        if (instance.currentGogogoVolume != null)
            instance.currentGogogoVolume.SetSecond(0f);
    }

    // -------------------------------------------------------------------------
    // No Time Stop (Shortcut / RingMenu / AnimationReceiver)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerAction), nameof(PlayerAction.OnUpdate))]
    [HarmonyPrefix]
    public static void PlayerAction_OnUpdate_Prefix(InputData inputData)
    {
        if (!NetworkManager.IsConnected || inputData == null)
            return;

        if (inputData.JustTimeStop)
        {
            inputData.JustTimeStop = false;
            if (GameStateFacade.IsActivePassiveSkill(SkillType.TimeStop))
                ShowDisabledInMultiplayerCaution();
        }
    }

    [HarmonyPatch(typeof(PlayerAction), nameof(PlayerAction.ChangeAction))]
    [HarmonyPrefix]
    public static bool PlayerAction_ChangeAction_Prefix(ActionType next)
    {
        if (!NetworkManager.IsConnected || next != ActionType.SwitchTimeStop)
            return true;

        ShowDisabledInMultiplayerCaution();
        return false;
    }

    [HarmonyPatch(typeof(PlayerAnimationReceiver), nameof(PlayerAnimationReceiver.OnChangeTimeStop))]
    [HarmonyPrefix]
    public static bool PlayerAnimationReceiver_OnChangeTimeStop_Prefix()
    {
        if (!NetworkManager.IsConnected)
            return true;

        var temp = InGameManager.Instance?.TempInGameState;
        if (temp != null)
            temp.IsTimeStop = false;
        return false;
    }

    // -------------------------------------------------------------------------
    // Host-Only Kill Time & World Time Sync
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(InGameMenuView), nameof(InGameMenuView.OnClickKillTime))]
    [HarmonyPrefix]
    public static bool InGameMenuView_OnClickKillTime_Prefix()
    {
        if (!NetworkManager.IsConnected)
            return true;

        if (!NetworkManager.IsHost)
        {
            ShowDisabledInMultiplayerCaution();
            return false;
        }

        if (!AreAllPlayersInApart())
        {
            ShowCautionMessage(AllPlayersAtHomeMessage);
            return false;
        }

        return true;
    }

    [HarmonyPatch(typeof(SleepSelectPanelView), nameof(SleepSelectPanelView.OnClickSleep))]
    [HarmonyPrefix]
    public static bool SleepSelectPanelView_OnClickSleep_Prefix(SleepSelectPanelView __instance)
    {
        if (!NetworkManager.IsConnected)
            return true;

        var gameData = GameState.GameStateData;
        if (gameData == null || __instance == null)
            return true;

        bool is24h = __instance.currentUntil == SleepSelectPanelView.UntilType.Morning
            ? gameData.IsDaytime
            : !gameData.IsDaytime;

        if (!is24h)
        {
            if (!NetworkManager.IsHost)
            {
                ShowDisabledInMultiplayerCaution();
                return false;
            }

            if (!AreAllPlayersInApart())
            {
                ShowCautionMessage(AllPlayersAtHomeMessage);
                return false;
            }
        }

        return true;
    }

    [HarmonyPatch(typeof(SleepBlackPanelView), nameof(SleepBlackPanelView.OnEnterPureBlack))]
    [HarmonyPostfix]
    public static void SleepBlackPanelView_OnEnterPureBlack_Postfix()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHost)
            return;

        if (GameState.GameStateData != null)
            StageOwnershipManager.HostBroadcastWorldTime(GameState.GameStateData.IsDaytime, NetworkManager.LocalPeerId);
    }

    [HarmonyPatch(typeof(NpcManager), nameof(NpcManager.RepopNpc))]
    [HarmonyPrefix]
    public static bool NpcManager_RepopNpc_Prefix(NpcManager __instance)
    {
        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        // Perform the non-spawning stage reset of RepopNpc so previous-stage NPCs and
        // PlayerState references never leak across transitions when local spawning is suppressed,
        // without wiping active replicas already populated from an early PacketNpcSnapshot.
        if (!NpcSyncManager.HasActiveReplicasForCurrentStage())
            NpcSyncManager.ResetNpcManagerForStageTransition(__instance);

        var igm = InGameManager.Instance;
        var stageType = igm?.CurrentStageController != null
            ? igm.CurrentStageController.StageType
            : StageOwnershipManager.CurrentStage;
        if (stageType != StageType.None)
        {
            var stageRecord = MStage.Get(stageType);
            __instance.rCurrentStage = stageRecord;
            if (__instance.npcSpawnInterval != null)
            {
                __instance.npcSpawnInterval.rCurrentStage = stageRecord;
                if (stageRecord != null)
                    __instance.npcSpawnInterval.firstSpawn = !stageRecord.NpcNumRandomInitExist;
            }
        }

        NpcSyncManager.SuppressedInitialStageSpawn = true;
        return false;
    }
}
