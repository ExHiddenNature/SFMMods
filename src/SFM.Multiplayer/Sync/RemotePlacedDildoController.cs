using System;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Networking;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Drives a placed dildo's bench positioning, blend interpolation, user-scaled sizing,
/// and bone aiming toward whichever peer currently occupies it (or idle owner metrics).
/// </summary>
public class RemotePlacedDildoController : MonoBehaviour
{
    private const float BlendDurationSeconds = 0.2f;
    private const float AimMaxDistanceSq = 2.25f; // 1.5m

    private ulong _peerId;
    private DroppedItemManager.DropItemType _itemType;
    private bool _isWall;
    private Transform? _directBone;
    private Transform? _meshParent;
    private Transform? _heelScaleTarget;
    private float _initMeshY;
    private Quaternion _initLookAtRotation;
    private Vector3 _initHeelScaleTargetScale;

    private bool _isOnBench;
    private int _benchChairIndex = -1;
    private ChairSitController.DildoState _benchDildoState;
    private float _blend;

    private float _userHeightScale = 1.0f;
    private int _userCustomizeHeight = 120;

    public RemotePlacedDildoController(IntPtr ptr) : base(ptr) { }

    public void Initialize(
        ulong peerId,
        DroppedItemManager.DropItemType itemType,
        bool isWall,
        Transform? directBone,
        Transform? meshParent,
        Transform? heelScaleTarget,
        float initMeshY,
        Quaternion initLookAtRotation,
        Vector3 initHeelScaleTargetScale,
        bool isOnBench,
        int benchChairIndex,
        ChairSitController.DildoState benchDildoState)
    {
        _peerId = peerId;
        _itemType = itemType;
        _isWall = isWall;
        _directBone = directBone;
        _meshParent = meshParent;
        _heelScaleTarget = heelScaleTarget;
        _initMeshY = initMeshY;
        _initLookAtRotation = initLookAtRotation;
        _initHeelScaleTargetScale = initHeelScaleTargetScale;

        RefreshUserMetrics(out _);
        ApplyBenchState(isOnBench, benchChairIndex, benchDildoState, snapBlend: true);
    }

    public void ApplyBenchState(
        bool isOnBench,
        int chairIndex,
        ChairSitController.DildoState dildoState,
        bool snapBlend)
    {
        _isOnBench = isOnBench;
        _benchChairIndex = chairIndex;
        _benchDildoState = dildoState;

        float targetBlend = GetTargetBlend(dildoState);
        if (snapBlend)
            _blend = targetBlend;

        if (_isOnBench && PlacedObjectSyncManager.GetActiveUser(_peerId, _itemType) != NetworkManager.LocalPeerId)
            UpdateBenchWorldTransform();
    }

    private void LateUpdate()
    {
        ulong activeUser = PlacedObjectSyncManager.GetActiveUser(_peerId, _itemType);
        bool localUsing = activeUser == NetworkManager.LocalPeerId;
        if (localUsing)
        {
            // Local DildoController.LateUpdate & ChairSitController drive transform, scale, and aiming
            return;
        }

        var puppet = RefreshUserMetrics(out _);

        if (_isOnBench)
        {
            float targetBlend = GetTargetBlend(_benchDildoState);
            if (Mathf.Abs(_blend - targetBlend) > 0.0001f)
                _blend = Mathf.MoveTowards(_blend, targetBlend, Time.deltaTime / BlendDurationSeconds);

            var chair = StagePlopRegistry.GetChair(_benchChairIndex);
            bool localSeatedHere = chair != null &&
                ExposureUnnoticed2.Object3D.Player.Scripts.PlayerController.Instance?.Pca?.PlayerState?.LastChairSitController == chair;
            if (!localSeatedHere)
                UpdateBenchWorldTransform();
        }

        DriveScalesAndAiming(
            transform,
            puppet,
            _isWall,
            _isOnBench,
            _benchDildoState,
            _userHeightScale,
            _userCustomizeHeight,
            _directBone,
            _meshParent,
            _heelScaleTarget,
            _initMeshY,
            _initLookAtRotation,
            _initHeelScaleTargetScale);
    }

    private PuppetAvatarController? RefreshUserMetrics(out ulong targetPeerId)
    {
        ulong activeUser = PlacedObjectSyncManager.GetActiveUser(_peerId, _itemType);
        targetPeerId = activeUser != 0 ? activeUser : _peerId;

        if (targetPeerId != 0 && RemotePlayerManager.Instances.TryGetValue(targetPeerId, out var remote) && remote.IsAlive)
        {
            var avatar = remote.Avatar;
            _userHeightScale = avatar.HeightScale;
            _userCustomizeHeight = avatar.CustomizeHeight;
            return avatar;
        }

        if (_peerId != 0 && RemotePlayerManager.Instances.TryGetValue(_peerId, out var owner) && owner.IsAlive)
        {
            var avatar = owner.Avatar;
            _userHeightScale = avatar.HeightScale;
            _userCustomizeHeight = avatar.CustomizeHeight;
        }

        return null;
    }

    private void UpdateBenchWorldTransform()
    {
        var chair = StagePlopRegistry.GetChair(_benchChairIndex);
        if (chair == null || chair.DildoParent == null)
            return;

        float z1 = (_blend * -0.19f) * _userHeightScale;
        float z2 = (z1 - 1.26f) + chair.dildoParentZOffset;
        float hDelta = _userHeightScale - 1.0f;
        float hCoeff = hDelta < 0f ? -0.39f : -0.3f;
        float targetLocalZ = (hCoeff * hDelta) + z2;

        var dildoParent = chair.DildoParent;
        var localPos = dildoParent.localPosition;
        var targetLocalPos = new Vector3(localPos.x, localPos.y, targetLocalZ);
        Vector3 worldPos = dildoParent.parent != null
            ? dildoParent.parent.TransformPoint(targetLocalPos)
            : targetLocalPos;
        Quaternion worldRot = dildoParent.rotation;

        transform.SetPositionAndRotation(worldPos, worldRot);
        PlacedObjectSyncManager.UpdateRemoteBenchTransform(_peerId, _itemType, worldPos, worldRot);
    }

    internal static void DriveScalesAndAiming(
        Transform dildoTransform,
        PuppetAvatarController? puppet,
        bool isWall,
        bool isOnBench,
        ChairSitController.DildoState benchDildoState,
        float userHeightScale,
        int userCustomizeHeight,
        Transform? directBone,
        Transform? meshParent,
        Transform? heelScaleTarget,
        float initMeshY,
        Quaternion initLookAtRotation,
        Vector3 initHeelScaleTargetScale)
    {
        if (meshParent != null)
        {
            float baseScale = isWall ? 0.76f : 1.63f;
            float sitScale = isOnBench ? 0.6f : 1.0f;
            meshParent.localScale = Vector3.one * (baseScale * userHeightScale * sitScale);

            if (isWall && !isOnBench)
            {
                float avatarOffsetY = 0f;
                if (puppet != null &&
                    puppet.Pca?.PlayerAvatarOffsetManager != null &&
                    (puppet.transform.position - dildoTransform.position).sqrMagnitude <= AimMaxDistanceSq)
                {
                    avatarOffsetY = puppet.Pca.PlayerAvatarOffsetManager.OffsetY;
                }

                var lp = meshParent.localPosition;
                meshParent.localPosition = new Vector3(lp.x, (initMeshY * userHeightScale) + avatarOffsetY, lp.z);
            }
        }

        if (isOnBench && heelScaleTarget != null)
        {
            float scaleX = ((userCustomizeHeight - 120) * 0.002f) + 0.65f;
            heelScaleTarget.localScale = new Vector3(scaleX, initHeelScaleTargetScale.y, initHeelScaleTargetScale.z);
        }

        if (directBone == null)
            return;

        Transform? aimTarget = ResolveAimTarget(dildoTransform, puppet, isOnBench, benchDildoState);
        if (aimTarget != null)
        {
            directBone.localRotation = initLookAtRotation;
            directBone.LookAt(aimTarget.position, directBone.up);
            return;
        }

        if (!isWall)
            directBone.LookAt(directBone.position + Vector3.up * 10000f, directBone.up);
    }

    private static Transform? ResolveAimTarget(
        Transform dildoTransform,
        PuppetAvatarController? puppet,
        bool isOnBench,
        ChairSitController.DildoState benchDildoState)
    {
        if (puppet == null || puppet.SafeGameObject == null || !puppet.SafeGameObject.activeInHierarchy)
            return null;

        var referencer = puppet.Pca?.PlayerAvatarObjectReferencer;
        var currentAction = puppet.Pca?.PlayerState?.CurrentAction;
        if (referencer == null || currentAction == null)
            return null;

        if ((puppet.transform.position - dildoTransform.position).sqrMagnitude > AimMaxDistanceSq)
            return null;

        var actionType = currentAction.type;
        if (isOnBench)
        {
            if (!IsBenchDildoSittingAction(actionType))
                return null;

            return benchDildoState == ChairSitController.DildoState.PutAnal
                ? referencer.DildoTargetAnal
                : referencer.DildoTargetPussy;
        }

        int actionInt = (int)actionType;
        if (actionInt >= 10030 && actionInt < 10099)
        {
            if (currentAction.IsUsePussy)
                return referencer.DildoTargetPussy;
            if (currentAction.IsUseAnal)
                return referencer.DildoTargetAnal;
            return referencer.DildoTargetFella;
        }

        return null;
    }

    private static bool IsBenchDildoSittingAction(ActionType action)
    {
        return action == ActionType.SitDown
            || action == ActionType.SitDildo
            || action == ActionType.SitDildoPut
            || action == ActionType.SitDildoPick
            || action == ActionType.SitDildoMoveAnal
            || action == ActionType.SitDildoMovePussy;
    }

    private static float GetTargetBlend(ChairSitController.DildoState dildoState)
    {
        return dildoState == ChairSitController.DildoState.PutAnal ? 1.0f : 0.0f;
    }
}
