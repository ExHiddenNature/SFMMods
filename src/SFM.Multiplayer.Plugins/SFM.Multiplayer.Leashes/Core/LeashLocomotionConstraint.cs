using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Core;

public static class LeashLocomotionConstraint
{
    private const float EdgeBuffer = 0.05f;
    private const float HardWarpExcessDistance = 3.2f;

    public static void OnFixedUpdatePrefix(PlayerLocomotion locomotion)
    {
        var manager = LeashManager.Instance;
        if (manager == null || locomotion == null)
            return;

        if (!manager.TryGetLocalAnchorPosition(out var anchorPos, out float radius, out _))
            return;

        var pca = locomotion.pca;
        var ps = pca?.PlayerState;
        var t = pca?.Transform ?? PlayerController.Instance?.transform;
        if (ps == null || t == null)
            return;

        Vector3 horiz = t.position - anchorPos;
        horiz.y = 0f;
        float dist = horiz.magnitude;
        if (dist < Mathf.Max(0.1f, radius - EdgeBuffer))
            return;

        Vector3 outwardDir = dist > 0.0001f ? horiz / dist : Vector3.forward;
        Vector3 moveHoriz = new(ps.MoveV.x, 0f, ps.MoveV.z);
        float outwardSpeed = Vector3.Dot(moveHoriz, outwardDir);
        if (outwardSpeed > 0f)
        {
            Vector3 clamped = moveHoriz - outwardDir * outwardSpeed;
            ps.MoveV = new Vector3(clamped.x, ps.MoveV.y, clamped.z);
        }
    }

    public static void OnFixedUpdatePostfix(PlayerLocomotion locomotion)
    {
        var manager = LeashManager.Instance;
        if (manager == null || locomotion == null)
            return;

        if (!manager.TryGetLocalAnchorPosition(out var anchorPos, out float radius, out bool isHolderAnchor))
            return;

        var pc = PlayerController.Instance;
        var pca = locomotion.pca;
        var ps = pca?.PlayerState;
        var cc = locomotion.characterController ?? pca?.CharacterController;
        if (pc == null || ps == null)
            return;

        Vector3 playerPos = pc.transform.position;
        Vector3 delta = playerPos - anchorPos;
        Vector3 horiz = new(delta.x, 0f, delta.z);
        float horizDist = horiz.magnitude;
        float dist3d = delta.magnitude;

        float maxVerticalSlack = Mathf.Max(radius, 2.0f);
        bool exceedsHorizontal = horizDist > radius;
        bool exceedsVertical = isHolderAnchor && Mathf.Abs(delta.y) > maxVerticalSlack;

        if (!exceedsHorizontal && !exceedsVertical)
            return;

        // Break out of stationary sitting/toy actions if pulled past the circle boundary
        if ((horizDist > radius + 0.1f || exceedsVertical) &&
            (ps.IsSit || ps.LastChairSitController != null || ps.IsPlayingSomeNonMoveAction))
        {
            ps.IsSit = false;
            ps.LastChairSitController = null;
            pca?.PlayerAction?.ChangeAction(ActionType.None);
        }

        // Failsafe warp if separated across geometry or rapid holder movement
        if (dist3d > radius + HardWarpExcessDistance)
        {
            Vector3 safePos = LeashManager.ResolveSafeArrivalPosition(anchorPos, pc.transform.rotation);
            pc.Warp(safePos, pc.transform.rotation);
            return;
        }

        Vector3 clampedHoriz = horizDist > 0.0001f
            ? (horiz / horizDist) * Mathf.Max(0.15f, radius - 0.02f)
            : Vector3.zero;

        Vector3 targetPos = new(
            anchorPos.x + clampedHoriz.x,
            playerPos.y,
            anchorPos.z + clampedHoriz.z);

        float verticalPull = 0f;
        if (exceedsVertical)
        {
            float targetY = anchorPos.y + Mathf.Clamp(delta.y, -maxVerticalSlack * 0.8f, maxVerticalSlack * 0.8f);
            verticalPull = targetY - playerPos.y;
        }

        Vector3 pullDelta = new(
            targetPos.x - playerPos.x,
            verticalPull,
            targetPos.z - playerPos.z);

        if (cc != null && cc.enabled)
            cc.Move(pullDelta);
        else
            pc.transform.position = playerPos + pullDelta;
    }
}
