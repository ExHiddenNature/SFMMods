using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using HarmonyLib;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;

namespace SFM.Multiplayer.Patches;

[HarmonyPatch]
public static class PlayerAnimationPatches
{
    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.OnUpdate))]
    [HarmonyPostfix]
    public static void OnUpdate_Postfix(PlayerAnimationManager __instance)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.UpdateAnimation();
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.TransAction), new[] { typeof(ActionType) })]
    [HarmonyPostfix]
    public static void TransAction_Postfix(PlayerAnimationManager __instance, ActionType type)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.SendAction(type);
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.SetHip), new[] { typeof(bool) })]
    [HarmonyPostfix]
    public static void SetHip_Postfix(PlayerAnimationManager __instance, bool isOpenAction)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.SendTrigger(isOpenAction ? AnimatorTriggerType.OpenHip : AnimatorTriggerType.DownHip);
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.DirectDropClothes))]
    [HarmonyPostfix]
    public static void DirectDropClothes_Postfix(PlayerAnimationManager __instance)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.SendTrigger(AnimatorTriggerType.DirectDropClothes);
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.DirectNoHip))]
    [HarmonyPostfix]
    public static void DirectNoHip_Postfix(PlayerAnimationManager __instance)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.SendTrigger(AnimatorTriggerType.DirectNoHip);
    }

    [HarmonyPatch(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.TransBaretaEscape))]
    [HarmonyPostfix]
    public static void TransBaretaEscape_Postfix(PlayerAnimationManager __instance)
    {
        if (PlayerController.Instance?.Pca?.PlayerAnimationManager != __instance)
            return;

        PlayerSyncManager.SendTrigger(AnimatorTriggerType.BaretaEscape);
    }
}
