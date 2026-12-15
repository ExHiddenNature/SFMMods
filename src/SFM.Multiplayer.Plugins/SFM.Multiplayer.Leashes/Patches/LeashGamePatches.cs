using System;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Portal;
using ExposureUnnoticed2.ObjectUI.FastTravelPanel;
using ExposureUnnoticed2.ObjectUI.InGameMenu;
using ExposureUnnoticed2.ObjectUI.SystemMenu;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Leashes.Core;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Patches
{
    [HarmonyPatch]
    internal static class LeashGamePatches
    {
        [HarmonyPatch(typeof(PlayerLocomotion), nameof(PlayerLocomotion.OnFixedUpdate))]
        [HarmonyPrefix]
        private static void PlayerLocomotion_OnFixedUpdate_Prefix(PlayerLocomotion __instance)
        {
            LeashLocomotionConstraint.OnFixedUpdatePrefix(__instance);
        }

        [HarmonyPatch(typeof(PlayerLocomotion), nameof(PlayerLocomotion.OnFixedUpdate))]
        [HarmonyPostfix]
        private static void PlayerLocomotion_OnFixedUpdate_Postfix(PlayerLocomotion __instance)
        {
            LeashLocomotionConstraint.OnFixedUpdatePostfix(__instance);
        }

        [HarmonyPatch(typeof(InGameMenuView), nameof(InGameMenuView.OnClickFastTravel))]
        [HarmonyPrefix]
        private static bool InGameMenuView_OnClickFastTravel_Prefix()
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return true;

            if (manager.IsLocalPlayerLeashed && !manager.IsExecutingHolderTeleport)
            {
                LeashManager.ShowToast("Cannot Fast Travel while leashed!");
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(FastTravelPanelView), nameof(FastTravelPanelView.OnClickFastTravel))]
        [HarmonyPrefix]
        private static bool FastTravelPanelView_OnClickFastTravel_Prefix()
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return true;

            if (manager.IsLocalPlayerLeashed && !manager.IsExecutingHolderTeleport)
            {
                LeashManager.ShowToast("Cannot Fast Travel while leashed!");
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(FastTravelPanelView), nameof(FastTravelPanelView._OnClickFastTravel_b__14_0))]
        [HarmonyPostfix]
        private static void FastTravelPanelView_SameStageWarp_Postfix()
        {
            var manager = LeashManager.Instance;
            var pc = PlayerController.Instance;
            if (manager == null || pc == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return;

            StageType stage = MultiplayerApi.Instance.LocalStage;
            if (stage != StageType.None)
                manager.OnLocalHolderArrivedOrWarped(stage, pc.transform.position, pc.transform.eulerAngles.y);
        }

        [HarmonyPatch(typeof(PortalController), nameof(PortalController.OnTriggerEnter))]
        [HarmonyPrefix]
        private static bool PortalController_OnTriggerEnter_Prefix(Collider collider)
        {
            var manager = LeashManager.Instance;
            var pc = PlayerController.Instance;
            if (manager == null || pc == null || collider == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return true;

            if (collider.gameObject != pc.gameObject)
                return true;

            if (manager.IsLocalPlayerLeashed && !manager.IsExecutingHolderTeleport)
            {
                manager.NotifyPortalBlocked();
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(StageTransController), nameof(StageTransController.TransStageIfInCondition))]
        [HarmonyPrefix]
        private static bool StageTransController_TransStageIfInCondition_Prefix()
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return true;

            if (manager.IsLocalPlayerLeashed && !manager.IsExecutingHolderTeleport)
            {
                manager.NotifyPortalBlocked();
                return false;
            }

            return true;
        }

        [HarmonyPatch(
            typeof(StageTransController),
            nameof(StageTransController.TransStage),
            new[]
            {
                typeof(StageType),
                typeof(StageType),
                typeof(Il2CppSystem.Action),
                typeof(float),
                typeof(Il2CppSystem.Action)
            })]
        [HarmonyPrefix]
        private static bool StageTransController_TransStage_Prefix(StageType to)
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return true;

            if (manager.IsLocalPlayerLeashed && !manager.IsExecutingHolderTeleport)
            {
                manager.NotifyPortalBlocked();
                return false;
            }

            if (!manager.IsExecutingHolderTeleport && to != StageType.None)
                manager.OnLocalHolderStageTransitionStarted(to);

            return true;
        }

        [HarmonyPatch(typeof(InGameEventListener), nameof(InGameEventListener.OnCompleteTransitionStageEvent))]
        [HarmonyPostfix]
        private static void InGameEventListener_OnCompleteTransitionStageEvent_Postfix()
        {
            var manager = LeashManager.Instance;
            var pc = PlayerController.Instance;
            if (manager == null || pc == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return;

            StageType stage = MultiplayerApi.Instance.LocalStage;
            if (stage != StageType.None && !manager.IsExecutingHolderTeleport)
                manager.OnLocalHolderArrivedOrWarped(stage, pc.transform.position, pc.transform.eulerAngles.y);
        }

        [HarmonyPatch(typeof(SystemMenuView), nameof(SystemMenuView._OnClickEmergencyEscape_b__15_3))]
        [HarmonyPrefix]
        private static void SystemMenuView_EmergencyEscapeConfirm_Prefix()
        {
            LeashManager.Instance?.OnEmergencyEscape();
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnEmergencyEscape))]
        [HarmonyPrefix]
        private static void PlayerController_OnEmergencyEscape_Prefix()
        {
            LeashManager.Instance?.OnEmergencyEscape();
        }

        [HarmonyPatch(typeof(GameOverController), nameof(GameOverController.OnGameOverEvent))]
        [HarmonyPrefix]
        private static void GameOverController_OnGameOverEvent_Prefix()
        {
            LeashManager.Instance?.OnLocalGameOver();
        }
    }
}
