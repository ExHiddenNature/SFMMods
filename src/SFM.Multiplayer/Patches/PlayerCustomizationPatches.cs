using System;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using ExposureUnnoticed2.ObjectUI.InventoryPanel.PartsOptionSetupPanel;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class PlayerCustomizationPatches
{
    [HarmonyPatch(typeof(PlayerBodyCustomizeAdjuster), nameof(PlayerBodyCustomizeAdjuster.OnChangeBody))]
    [HarmonyPostfix]
    public static void OnChangeBody_Postfix(PlayerBodyCustomizeAdjuster __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerBodyCustomizeAdjuster != __instance)
                return;

            PlayerSyncManager.SendLocalCustomization();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in OnChangeBody_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerHairController), nameof(PlayerHairController.ChangeHair))]
    [HarmonyPostfix]
    public static void ChangeHair_Postfix(PlayerHairController __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerHairController != __instance)
                return;

            PlayerSyncManager.SendLocalCustomization();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in ChangeHair_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerBodyMaterialController), nameof(PlayerBodyMaterialController.SetupBodyPaintFromGameState))]
    [HarmonyPostfix]
    public static void SetupBodyPaintFromGameState_Postfix(PlayerBodyMaterialController __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerBodyMaterialController != __instance)
                return;

            PlayerSyncManager.SendLocalCustomization();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in SetupBodyPaintFromGameState_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.OnChangeClothes))]
    [HarmonyPostfix]
    public static void OnChangeClothes_Postfix(PlayerClothes __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerClothes != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
            PlayerSyncManager.SendTrigger(AnimatorTriggerType.ChangeClothes);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in OnChangeClothes_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.ForceSetClothesStateBlend))]
    [HarmonyPostfix]
    public static void ForceSetClothesStateBlend_Postfix(PlayerClothes __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerClothes != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in ForceSetClothesStateBlend_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.DropClothes), [typeof(Transform)])]
    [HarmonyPostfix]
    public static void DropClothes_Postfix(PlayerClothes __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerClothes != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in DropClothes_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerClothes), nameof(PlayerClothes.PickClothes), [])]
    [HarmonyPostfix]
    public static void PickClothes_Postfix(PlayerClothes __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerClothes != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
            PlayerSyncManager.SendTrigger(AnimatorTriggerType.DirectAfterPick);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in PickClothes_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerCosplayManager), nameof(PlayerCosplayManager.SetCosplayActive))]
    [HarmonyPostfix]
    public static void SetCosplayActive_Postfix(PlayerCosplayManager __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerCosplayManager != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in SetCosplayActive_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerCosplayManager), nameof(PlayerCosplayManager.SetupCostumeFromGameState))]
    [HarmonyPostfix]
    public static void SetupCosplayCostumeFromGameState_Postfix(PlayerCosplayManager __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerCosplayManager != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in SetupCosplayCostumeFromGameState_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerCostumeController), nameof(PlayerCostumeController.SetupCostumeFromGameState))]
    [HarmonyPostfix]
    public static void SetupCostumeFromGameState_Postfix(PlayerCostumeController __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerCostumeController != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in SetupCostumeFromGameState_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAdultGoodsController), nameof(PlayerAdultGoodsController.ChangeAdultGoods))]
    [HarmonyPostfix]
    public static void ChangeAdultGoods_Postfix(PlayerAdultGoodsController __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerAdultGoodsController != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in ChangeAdultGoods_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(FutanariController), nameof(FutanariController.ChangeActive))]
    [HarmonyPostfix]
    public static void FutanariChangeActive_Postfix(FutanariController __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.FutanariController != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in FutanariChangeActive_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.SetHandcuffs))]
    [HarmonyPostfix]
    public static void SetHandcuffs_Postfix(PlayerAnimationManager __instance)
    {
        try
        {
            if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in SetHandcuffs_Postfix: {ex}");
        }
    }

    [HarmonyPatch(typeof(PartsOptionSetupPanelView), nameof(PartsOptionSetupPanelView.OnClickOk))]
    [HarmonyPostfix]
    public static void PartsOptionOnClickOk_Postfix()
    {
        try
        {
            if (InGameManager.Instance == null)
                return;

            PlayerSyncManager.SendLocalEquipment();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlayerCustomizationPatches] Error in PartsOptionOnClickOk_Postfix: {ex}");
        }
    }
}
