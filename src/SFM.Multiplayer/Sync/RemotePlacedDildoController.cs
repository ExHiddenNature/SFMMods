using System;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Scripts.InGame;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Drives a remote player's placed dildo visual without binding to the local player's
/// <c>PlayerController.Instance</c>, reproducing bench positioning, blend interpolation,
/// owner-scaled sizing, and bone aiming toward the remote puppet.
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

    private float _ownerHeightScale = 1.0f;
    private int _ownerCustomizeHeight = 120;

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

        RefreshOwnerMetrics();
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

        if (_isOnBench)
            UpdateBenchWorldTransform();
    }

    private void LateUpdate()
    {
        var puppet = RefreshOwnerMetrics();

        if (_isOnBench)
        {
            float targetBlend = GetTargetBlend(_benchDildoState);
            if (Mathf.Abs(_blend - targetBlend) > 0.0001f)
                _blend = Mathf.MoveTowards(_blend, targetBlend, Time.deltaTime / BlendDurationSeconds);

            UpdateBenchWorldTransform();
        }

        UpdateScales(puppet);
        UpdateAiming(puppet);
    }

    private PuppetAvatarController? RefreshOwnerMetrics()
    {
        if (!RemotePlayerManager.Instances.TryGetValue(_peerId, out var remote) || !remote.IsAlive)
            return null;

        var avatar = remote.Avatar;
        _ownerHeightScale = avatar.HeightScale;
        _ownerCustomizeHeight = avatar.CustomizeHeight;
        return avatar;
    }

    private void UpdateBenchWorldTransform()
    {
        var chair = StagePlopRegistry.GetChair(_benchChairIndex);
        if (chair == null || chair.DildoParent == null)
            return;

        // Compute the bench Z offset independently from ChairSitController.Update(),
        // which overwrites chair.DildoParent.localPosition every frame using the local player's state.
        float z1 = (_blend * -0.19f) * _ownerHeightScale;
        float z2 = (z1 - 1.26f) + chair.dildoParentZOffset;
        float hDelta = _ownerHeightScale - 1.0f;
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

    private void UpdateScales(PuppetAvatarController? puppet)
    {
        if (_meshParent != null)
        {
            float baseScale = _isWall ? 0.76f : 1.63f;
            float sitScale = _isOnBench ? 0.6f : 1.0f;
            _meshParent.localScale = Vector3.one * (baseScale * _ownerHeightScale * sitScale);

            if (_isWall && !_isOnBench)
            {
                float avatarOffsetY = 0f;
                if (puppet != null &&
                    puppet.Pca?.PlayerAvatarOffsetManager != null &&
                    (puppet.transform.position - transform.position).sqrMagnitude <= AimMaxDistanceSq)
                {
                    avatarOffsetY = puppet.Pca.PlayerAvatarOffsetManager.OffsetY;
                }

                var lp = _meshParent.localPosition;
                _meshParent.localPosition = new Vector3(lp.x, (_initMeshY * _ownerHeightScale) + avatarOffsetY, lp.z);
            }
        }

        if (_isOnBench && _heelScaleTarget != null)
        {
            float scaleX = ((_ownerCustomizeHeight - 120) * 0.002f) + 0.65f;
            _heelScaleTarget.localScale = new Vector3(scaleX, _initHeelScaleTargetScale.y, _initHeelScaleTargetScale.z);
        }
    }

    private void UpdateAiming(PuppetAvatarController? puppet)
    {
        if (_directBone == null)
            return;

        Transform? aimTarget = ResolveAimTarget(puppet);
        if (aimTarget != null)
        {
            _directBone.localRotation = _initLookAtRotation;
            _directBone.LookAt(aimTarget.position, _directBone.up);
            return;
        }

        if (!_isWall)
            _directBone.LookAt(_directBone.position + Vector3.up * 10000f, _directBone.up);
    }

    private Transform? ResolveAimTarget(PuppetAvatarController? puppet)
    {
        if (puppet == null || puppet.SafeGameObject == null || !puppet.SafeGameObject.activeInHierarchy)
            return null;

        var referencer = puppet.Pca?.PlayerAvatarObjectReferencer;
        var currentAction = puppet.Pca?.PlayerState?.CurrentAction;
        if (referencer == null || currentAction == null)
            return null;

        if ((puppet.transform.position - transform.position).sqrMagnitude > AimMaxDistanceSq)
            return null;

        var actionType = currentAction.type;
        if (_isOnBench)
        {
            if (!IsBenchDildoSittingAction(actionType))
                return null;

            return _benchDildoState == ChairSitController.DildoState.PutAnal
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
