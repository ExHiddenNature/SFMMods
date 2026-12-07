using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.NPC.Script.State;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.RoutePoint;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;
using UnityEngine.AI;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Synchronizes NPC instances across peers in the same stage under Stage Owner authority.
/// Handles deterministic appearance injection, snapshot replication, batched motion updates,
/// hot-standby interpolation for non-owners, and seamless mid-stage ownership handovers.
/// </summary>
public static class NpcSyncManager
{
    private sealed class TrackedNpc
    {
        public int NetId;
        public NpcController Controller = null!;
        public NpcSpawnData SpawnData;

        // Owner motion delta & mirrored animation state
        public Vector3 LastSentPosition;
        public float LastSentTime;
        public bool HasSentMotion;
        public NpcAnimBoolFlags AnimBoolFlags;
        public int ActionStateHash;
        public float ActionNormalizedTime;
        public float MotionSpeed = 1f;

        // Non-owner interpolation & animation targets
        public Vector3 TargetPosition;
        public float TargetRotationY;
        public Vector3 TargetVelocity;
        public float TargetMoveSpeed;
        public Vector3 TargetAvatarLocalPosition;
        public bool HasMotionSample;
        public float LastPacketTime;
        public float LastAnimTriggerTime;
        public bool WasAnimActive;
    }

    private const float MotionSendInterval = 1f / 18f; // ~18 Hz
    private const float PositionSnapThresholdSqr = 9f; // 3m snap threshold
    private const float StationarySpeedThreshold = 0.02f;
    private const float StationaryVelocitySqrThreshold = 0.0004f; // (0.02 m/s)^2
    private const float StationaryPositionDeadzoneSqr = 0.000004f; // (2 mm)^2
    private const float ActionReconcileGraceSeconds = 0.35f;

    private static readonly Dictionary<int, TrackedNpc> _netIdToNpc = new();
    private static readonly Dictionary<IntPtr, TrackedNpc> _ptrToTracked = new();
    private static readonly List<NpcMotionEntry> _motionScratch = new();
    private static readonly List<int> _deferredFixedSpawnNetIds = new();

    private static int _nextNpcNetId = 1;
    private static uint _motionSequence;
    private static uint _lastAppliedSnapshotEpoch;
    private static float _nextMotionSendTime;
    private static bool _deferFixedSpawnPackets;

    public static bool IsApplyingRemoteSpawn { get; private set; }
    public static bool IsApplyingRemoteState { get; private set; }
    public static NpcSpawnData? ForcedSpawnData { get; private set; }
    public static bool SuppressedInitialStageSpawn { get; set; }

    public static bool HasActiveReplicasForCurrentStage()
        => NetworkManager.IsConnected
        && !StageOwnershipManager.IsLocalStageOwner
        && StageOwnershipManager.CurrentStage != StageType.None
        && _netIdToNpc.Count > 0;

    public static void Initialize()
    {
        StageOwnershipManager.OwnershipChanged += OnStageOwnershipChanged;
        StageOwnershipManager.SnapshotRequestedForPeer += OnSnapshotRequestedForPeer;
        StageOwnershipManager.LocalStageCleared += OnLocalStageCleared;
    }

    public static void ClearStageState()
    {
        if (NpcManager.Instance != null)
        {
            try
            {
                ResetNpcManagerForStageTransition(NpcManager.Instance);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[NpcSyncManager] Error resetting NpcManager during ClearStageState: {ex.Message}");
            }
        }
        else
        {
            ClearPlayerStateNpcRefs(onlyDead: false);
        }

        _netIdToNpc.Clear();
        _ptrToTracked.Clear();
        _motionScratch.Clear();
        _deferredFixedSpawnNetIds.Clear();
        _deferFixedSpawnPackets = false;
        _nextNpcNetId = 1;
        _motionSequence = 0;
        _lastAppliedSnapshotEpoch = 0;
        SuppressedInitialStageSpawn = false;
        ForcedSpawnData = null;
        IsApplyingRemoteSpawn = false;
        IsApplyingRemoteState = false;
        NpcDetectionSyncManager.ClearStageState();
    }

    internal static void ResetNpcManagerForStageTransition(NpcManager npcMgr)
    {
        if (npcMgr == null)
            return;

        bool prevApplyingState = IsApplyingRemoteState;
        IsApplyingRemoteState = true;
        NpcDetectionSyncManager.ClearLocalFoundStrangerNpcs();
        try
        {
            if (npcMgr.ExistNpcList != null)
            {
                for (int i = npcMgr.ExistNpcList.Count - 1; i >= 0; i--)
                {
                    var npc = npcMgr.ExistNpcList[i];
                    if (npc != null && npc.IsAlive)
                        npc.Destroy();
                }
                npcMgr.ExistNpcList.Clear();
            }

            npcMgr.ExistNpcGameObjectDict?.Clear();
            npcMgr.removeList?.Clear();
            npcMgr.spawnNum = 0;
            npcMgr.fixedNpcCount = 0;
            ClearPlayerStateNpcRefs(onlyDead: false);
        }
        finally
        {
            IsApplyingRemoteState = prevApplyingState;
        }
    }

    private static void RemoveNpcFromManagerSafe(NpcManager? npcMgr, NpcController? npc)
    {
        ClearPlayerStateNpcRefs(npc, onlyDead: false);

        if (npcMgr != null && npc != null)
        {
            npcMgr.ExistNpcList?.Remove(npc);
            npcMgr.removeList?.Remove(npc);

            if (npcMgr.ExistNpcGameObjectDict != null)
            {
                try
                {
                    var go = npc.GameObject;
                    if (!ReferenceEquals(go, null))
                        npcMgr.ExistNpcGameObjectDict.Remove(go);
                }
                catch
                {
                    // Native GameObject pointer may already be invalid
                }
            }

            try
            {
                var sm = npc.Nca?.StateModel;
                if (sm != null && sm.CurrentFixedType != NpcStateModel.FixedType.None && npcMgr.fixedNpcCount > 0)
                    npcMgr.fixedNpcCount--;
            }
            catch
            {
                // Ignore partially disposed Nca during teardown
            }
        }

        if (npc != null && npc.IsAlive)
        {
            bool prevApplyingState = IsApplyingRemoteState;
            IsApplyingRemoteState = true;
            try
            {
                npc.Destroy();
            }
            finally
            {
                IsApplyingRemoteState = prevApplyingState;
            }
        }
    }

    private static void PruneDeadNpcsFromManager(NpcManager npcMgr)
    {
        if (npcMgr.ExistNpcList != null)
        {
            for (int i = npcMgr.ExistNpcList.Count - 1; i >= 0; i--)
            {
                var npc = npcMgr.ExistNpcList[i];
                if (npc == null || !npc.IsAlive)
                {
                    npcMgr.ExistNpcList.RemoveAt(i);
                    if (npc != null)
                    {
                        npcMgr.removeList?.Remove(npc);
                        if (npcMgr.ExistNpcGameObjectDict != null)
                        {
                            try
                            {
                                var go = npc.GameObject;
                                if (!ReferenceEquals(go, null))
                                    npcMgr.ExistNpcGameObjectDict.Remove(go);
                            }
                            catch
                            {
                                // Ignore invalid native key
                            }
                        }
                    }
                }
            }
        }

        ClearPlayerStateNpcRefs(onlyDead: true);
    }

    private static void ClearPlayerStateNpcRefs(NpcController? target = null, bool onlyDead = false)
    {
        PlayerStateModel? ps;
        try
        {
            ps = PlayerController.Instance?.Pca?.PlayerState;
        }
        catch
        {
            return;
        }

        if (ps == null)
            return;

        if (ShouldClearNpcRef(ps.NearNpc, target, onlyDead))
            ps.NearNpc = null;
        if (ShouldClearNpcRef(ps.NearNpcForMission, target, onlyDead))
            ps.NearNpcForMission = null;
        if (ShouldClearNpcRef(ps.ChaseTargetNpc, target, onlyDead))
            ps.ChaseTargetNpc = null;

        var maxList = ps.timeStopStrangeMaxNpcList;
        if (maxList != null)
        {
            if (target == null && !onlyDead)
            {
                maxList.Clear();
            }
            else
            {
                for (int i = maxList.Count - 1; i >= 0; i--)
                {
                    if (ShouldClearNpcRef(maxList[i], target, onlyDead))
                        maxList.RemoveAt(i);
                }
            }
        }
    }

    private static bool ShouldClearNpcRef(NpcController? current, NpcController? target, bool onlyDead)
    {
        if (ReferenceEquals(current, null))
            return false;

        bool isDead = current == null || !current.IsAlive;
        if (onlyDead)
            return isDead;

        if (target == null)
            return true;

        return isDead || current!.Pointer == target.Pointer;
    }

    public static bool TryGetNetId(NpcController? npc, out int netId)
    {
        netId = 0;
        if (npc == null)
            return false;
        if (_ptrToTracked.TryGetValue(npc.Pointer, out var tracked))
        {
            netId = tracked.NetId;
            return true;
        }
        return false;
    }

    public static bool TryGetNpc(int netId, out NpcController? npc)
    {
        npc = null;
        if (_netIdToNpc.TryGetValue(netId, out var tracked) && tracked.Controller != null && tracked.Controller.IsAlive)
        {
            npc = tracked.Controller;
            return true;
        }
        return false;
    }

    public static void OnNpcInitialized(NpcController npc)
    {
        if (!NetworkManager.IsConnected || npc == null || !npc.IsAlive)
            return;

        if (_ptrToTracked.ContainsKey(npc.Pointer))
            return;

        if (IsApplyingRemoteSpawn && ForcedSpawnData.HasValue)
        {
            var data = ForcedSpawnData.Value;
            RegisterTrackedNpc(data.NetId, npc, data);
            if (data.NetId >= _nextNpcNetId)
                _nextNpcNetId = data.NetId + 1;
            return;
        }

        if (!StageOwnershipManager.IsLocalStageOwner)
            return;

        int netId = _nextNpcNetId++;
        var spawnData = BuildSpawnDataFromNpc(npc, netId);
        RegisterTrackedNpc(netId, npc, spawnData);

        if (_deferFixedSpawnPackets)
        {
            _deferredFixedSpawnNetIds.Add(netId);
            return;
        }

        new PacketNpcSpawn
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Npc = spawnData,
        }.Send();
    }

    public static void BeginDeferredFixedSpawn()
    {
        _deferredFixedSpawnNetIds.Clear();
        _deferFixedSpawnPackets = true;
    }

    public static void FlushDeferredFixedSitSpawns()
    {
        _deferFixedSpawnPackets = false;
        try
        {
            if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || _deferredFixedSpawnNetIds.Count == 0)
                return;

            for (int i = 0; i < _deferredFixedSpawnNetIds.Count; i++)
            {
                int netId = _deferredFixedSpawnNetIds[i];
                if (!_netIdToNpc.TryGetValue(netId, out var tracked))
                    continue;

                var npc = tracked.Controller;
                if (npc == null || !npc.IsAlive)
                    continue;

                var spawnData = BuildSpawnDataFromNpc(npc, netId);
                tracked.SpawnData = spawnData;
                tracked.TargetPosition = spawnData.Position;
                tracked.TargetRotationY = spawnData.RotationY;

                new PacketNpcSpawn
                {
                    Stage = StageOwnershipManager.CurrentStage,
                    Epoch = StageOwnershipManager.CurrentEpoch,
                    Npc = spawnData,
                }.Send();
            }
        }
        finally
        {
            _deferredFixedSpawnNetIds.Clear();
        }
    }

    public static void OnNpcDestroying(NpcController npc)
    {
        if (npc == null)
            return;

        if (!_ptrToTracked.TryGetValue(npc.Pointer, out var tracked))
            return;

        _ptrToTracked.Remove(npc.Pointer);
        _netIdToNpc.Remove(tracked.NetId);
        NpcDetectionSyncManager.OnNpcRemoved(tracked.NetId);

        if (NetworkManager.IsConnected
            && !IsApplyingRemoteState
            && StageOwnershipManager.IsLocalStageOwner
            && StageOwnershipManager.CurrentStage != StageType.None)
        {
            new PacketNpcDespawn
            {
                Stage = StageOwnershipManager.CurrentStage,
                Epoch = StageOwnershipManager.CurrentEpoch,
                NetId = tracked.NetId,
            }.Send();
        }
    }

    public static void OnNpcStateChanged(NpcController npc, NpcStateModel.State nextState)
    {
        if (!NetworkManager.IsConnected || IsApplyingRemoteState || !StageOwnershipManager.IsLocalStageOwner)
            return;

        if (!TryGetNetId(npc, out int netId))
            return;

        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            tracked.SpawnData.State = nextState;
            if (nextState != NpcStateModel.State.Interact && tracked.SpawnData.IsSit)
            {
                tracked.SpawnData.IsSit = false;
                tracked.SpawnData.ChairActionType = 0;
                tracked.SpawnData.AvatarLocalPosition = Vector3.zero;
            }
        }

        SendAnimationEvent(netId, NpcAnimEventKind.StateChanged, (int)nextState);
    }

    public static void OnNpcStaggerTriggered(NpcController npc, Vector3 direct)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner)
            return;

        if (!TryGetNetId(npc, out int netId))
            return;

        SendAnimationEvent(netId, NpcAnimEventKind.StaggerTrigger, 0, direct.x, direct.z);
    }

    public static void OnNpcWarped(NpcController npc, Vector3 position, Quaternion rotation)
    {
        if (!NetworkManager.IsConnected || IsApplyingRemoteState || !StageOwnershipManager.IsLocalStageOwner)
            return;

        if (!TryGetNetId(npc, out int netId))
            return;

        var sm = npc.Nca?.StateModel;
        new PacketNpcStateBatch
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Sequence = ++_motionSequence,
            States = new List<NpcMotionEntry>(1)
            {
                new NpcMotionEntry
                {
                    NetId = netId,
                    Position = position,
                    RotationY = rotation.eulerAngles.y,
                    Velocity = Vector3.zero,
                    MoveSpeed = 0f,
                    State = sm != null ? (byte)sm.CurrentState : (byte)0,
                    IsWalking = false,
                    IsTurnAround = sm != null && sm.CurrentState == NpcStateModel.State.TurnAround,
                    IsStop = true,
                }
            },
        }.Send();

        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            tracked.SpawnData.Position = position;
            tracked.SpawnData.RotationY = rotation.eulerAngles.y;
            tracked.TargetPosition = position;
            tracked.TargetRotationY = rotation.eulerAngles.y;
        }
    }

    public static void BroadcastSitPositions()
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner)
            return;

        foreach (var tracked in _netIdToNpc.Values)
        {
            var npc = tracked.Controller;
            var ft = npc?.Nca?.StateModel?.CurrentFixedType ?? NpcStateModel.FixedType.None;
            if (npc != null && npc.IsAlive && npc.Transform != null
                && ft >= NpcStateModel.FixedType.SitWork && ft <= NpcStateModel.FixedType.SitSumaho)
            {
                OnNpcWarped(npc, npc.Transform.position, npc.Transform.rotation);
            }
        }
    }

    public static void OnNpcChairSitDown(NpcChairSubState subState)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || subState == null)
            return;

        var nca = subState.nca;
        var npc = nca?.NpcController;
        var sm = nca?.StateModel;
        if (npc == null || sm == null || !TryGetNetId(npc, out int netId))
            return;

        ChairSitController? chair = null;
        var rp = sm.RouteData?.GetNextPoint();
        var sitMgr = SitNpcManager.Instance;
        if (rp != null && sitMgr?.chairDict != null && sitMgr.chairDict.TryGetValue(rp, out var mappedChair))
            chair = mappedChair;

        var referenceTransform = rp != null ? rp.transform : npc.Transform;
        var localOffset = ComputeChairAvatarLocalOffset(chair, referenceTransform, sm.AvatarSizeScale);
        EmitSitDown(netId, sm.CurrentChairActionType, localOffset);
    }

    public static void OnNpcLaundrySitDown(NpcLaundrySubState subState)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || subState == null)
            return;

        var nca = subState.nca;
        var npc = nca?.NpcController;
        var sm = nca?.StateModel;
        if (npc == null || sm == null || !TryGetNetId(npc, out int netId))
            return;

        var chair = subState.chair;
        var referenceTransform = chair?.routePoint != null ? chair.routePoint.transform : npc.Transform;
        var localOffset = ComputeChairAvatarLocalOffset(chair, referenceTransform, sm.AvatarSizeScale);
        EmitSitDown(netId, sm.CurrentChairActionType, localOffset);
    }

    public static void OnNpcChairAction(NpcController? npc)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || npc == null)
            return;

        if (!TryGetNetId(npc, out int netId))
            return;

        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var avTransform = nca?.AvatarComponent?.transform;
        var actionType = sm != null ? sm.CurrentChairActionType : NpcChairSubState.ChairActionType.None;
        Vector3 localPos = avTransform != null
            ? avTransform.localPosition
            : (_netIdToNpc.TryGetValue(netId, out var t) ? t.SpawnData.AvatarLocalPosition : Vector3.zero);

        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            tracked.SpawnData.IsSit = true;
            tracked.SpawnData.ChairActionType = (byte)actionType;
            tracked.SpawnData.AvatarLocalPosition = localPos;
        }

        SendAnimationEvent(netId, NpcAnimEventKind.ChairAction, (int)actionType, localPos.x, localPos.y, localPos.z);
    }

    public static void OnNpcChairStandUp(NpcController? npc)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner || npc == null)
            return;

        if (!TryGetNetId(npc, out int netId))
            return;

        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            tracked.SpawnData.IsSit = false;
            tracked.SpawnData.ChairActionType = 0;
        }

        SendAnimationEvent(netId, NpcAnimEventKind.ChairStandUp);
    }

    private static void EmitSitDown(int netId, NpcChairSubState.ChairActionType actionType, Vector3 localOffset)
    {
        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            tracked.SpawnData.IsSit = true;
            tracked.SpawnData.ChairActionType = (byte)actionType;
            tracked.SpawnData.AvatarLocalPosition = localOffset;
        }

        SendAnimationEvent(netId, NpcAnimEventKind.ChairSitDown, (int)actionType, localOffset.x, localOffset.y, localOffset.z);
    }

    private static Vector3 ComputeChairAvatarLocalOffset(ChairSitController? chair, Transform? referenceTransform, float avatarSizeScale)
    {
        if (chair == null || referenceTransform == null)
            return Vector3.zero;

        Vector3 forward = referenceTransform.forward;
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.forward;

        Vector3 worldOffset = chair.GetNpcOffset()
            + Vector3.up * -0.55f
            + forward * -0.27f
            + (Vector3.up * 0.51f + forward * -0.12f) * (1f - avatarSizeScale);
        return Quaternion.Inverse(Quaternion.LookRotation(forward, Vector3.up)) * worldOffset;
    }

    public static bool IsNpcOwner(NpcController? npc)
        => !NetworkManager.IsConnected || StageOwnershipManager.IsLocalStageOwner;

    public static int PackAnimAction(NpcAnimActionKind kind, int subValue = 0)
        => ((int)kind & 0xFF) | (subValue << 8);

    private static void UnpackAnimAction(int raw, out NpcAnimActionKind kind, out int subValue)
    {
        kind = (NpcAnimActionKind)(raw & 0xFF);
        subValue = raw >> 8;
    }

    public static void OnNpcAnimAction(NpcController? npc, NpcAnimActionKind kind, int subValue = 0, float floatArg = 0f)
    {
        if (!NetworkManager.IsConnected || IsApplyingRemoteState || !StageOwnershipManager.IsLocalStageOwner || npc == null)
            return;
        if (!TryGetNetId(npc, out int netId))
            return;

        if (_netIdToNpc.TryGetValue(netId, out var tracked))
        {
            UpdateTrackedFlagsForAction(ref tracked.AnimBoolFlags, ref tracked.MotionSpeed, kind, subValue, floatArg);
            if (IsTriggerActionKind(kind))
                tracked.LastAnimTriggerTime = Time.unscaledTime;
        }

        SendAnimationEvent(netId, NpcAnimEventKind.AnimAction, PackAnimAction(kind, subValue), floatArg);
    }

    public static void SendAnimationEvent(int netId, NpcAnimEventKind kind, int intArg = 0, float floatArg1 = 0f, float floatArg2 = 0f, float floatArg3 = 0f)
    {
        if (!NetworkManager.IsConnected || !StageOwnershipManager.IsLocalStageOwner)
            return;
        if (StageOwnershipManager.CurrentStage == StageType.None)
            return;

        new PacketNpcAnimationEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            NetId = netId,
            EventKind = kind,
            IntArg = intArg,
            FloatArg1 = floatArg1,
            FloatArg2 = floatArg2,
            FloatArg3 = floatArg3,
        }.Send();
    }

    public static void Update()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;
        if (StageOwnershipManager.CurrentStage == StageType.None)
            return;

        PruneDeadTrackedNpcs();

        if (StageOwnershipManager.IsLocalStageOwner)
        {
            if (Time.unscaledTime >= _nextMotionSendTime)
            {
                _nextMotionSendTime = Time.unscaledTime + MotionSendInterval;
                SendMotionBatch();
            }
            NpcDetectionSyncManager.UpdateStageOwner();
        }
        else
        {
            InterpolateNonOwnerNpcs();
            NpcDetectionSyncManager.UpdateNonOwner();
        }
    }

    public static NpcSpawnData BuildSpawnDataFromNpc(NpcController npc, int netId)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var av = nca?.AvatarComponent;
        var nc = npc.NpcComponent;
        var avatarType = sm != null ? sm.AvatarType : NpcAvatarComponent.AvatarType.NewFemale;
        byte prefabIndex = ResolvePrefabIndex(nc, avatarType);

        var pos = npc.Transform != null ? npc.Transform.position : Vector3.zero;
        var rotY = npc.Transform != null ? npc.Transform.eulerAngles.y : 0f;

        bool isConbini = sm != null && sm.CurrentFixedType == NpcStateModel.FixedType.Conbini;
        bool inConbiniArea = false;
        bool inConbiniWait = false;
        if (isConbini && npc.npcConbiniState != null)
        {
            int cState = (int)npc.npcConbiniState.currentState;
            inConbiniArea = cState > 0;
            inConbiniWait = cState == 2;
        }

        var anim = nca?.NpcAnimationManager;
        var animFlags = ReadOwnerAnimBoolFlags(npc, _ptrToTracked.TryGetValue(npc.Pointer, out var prevTracked) ? prevTracked.AnimBoolFlags : NpcAnimBoolFlags.None);
        TryReadLayer1State(anim?.animator, out int actionHash, out float actionNormTime);
        float motionSpeed = anim?.animator != null ? anim.animator.speed : (sm != null ? sm.MoveSpeedScale : 1f);

        return new NpcSpawnData
        {
            NetId = netId,
            FixedType = sm != null ? sm.CurrentFixedType : NpcStateModel.FixedType.None,
            AvatarType = avatarType,
            PrefabIndex = prefabIndex,
            BodyIndex = av != null ? (byte)Mathf.Clamp(av.bodyIndex, 0, 255) : (byte)0,
            HairIndex = av != null ? (byte)Mathf.Clamp(av.hairIndex, 0, 255) : (byte)0,
            FaceIndex = av != null ? (byte)Mathf.Clamp(av.faceIndex, 0, 255) : (byte)0,
            IsHeadSet = sm != null && sm.IsHeadSet,
            IsGlasses = sm != null && sm.IsGlassees,
            IsSumahoWalk = sm != null && sm.isSumahoWalk,
            IsConbiniClerk = isConbini,
            AvatarSizeScale = sm != null ? sm.AvatarSizeScale : 1f,
            MoveSpeedScale = sm != null ? sm.MoveSpeedScale : 1f,
            Position = pos,
            RotationY = rotY,
            State = sm != null ? sm.CurrentState : NpcStateModel.State.Idle,
            IsInConbiniArea = inConbiniArea,
            IsInConbiniRegiWait = inConbiniWait,
            IsFadeOutStarted = npc.npcFadeOutState != null && sm != null && sm.CurrentState == NpcStateModel.State.FadeOut,
            IsSit = sm != null && sm.IsSit,
            ChairActionType = sm != null ? (byte)sm.CurrentChairActionType : (byte)0,
            AvatarLocalPosition = av != null && av.transform != null ? av.transform.localPosition : Vector3.zero,
            AnimBoolFlags = (uint)animFlags,
            ActionStateHash = actionHash,
            ActionNormalizedTime = actionNormTime,
            MotionSpeed = motionSpeed,
        };
    }

    public static NpcController? SpawnOrSyncReplica(NpcSpawnData data)
    {
        if (NpcManager.Instance == null)
            return null;

        if (_netIdToNpc.TryGetValue(data.NetId, out var existing) && existing.Controller != null && existing.Controller.IsAlive)
        {
            existing.SpawnData = data;
            return existing.Controller;
        }

        NpcController? spawned = null;
        ForcedSpawnData = data;
        IsApplyingRemoteSpawn = true;
        try
        {
            spawned = NpcManager.Instance.InstantiateNpc(null, false, data.FixedType);
            if (spawned == null)
            {
                Plugin.Log.LogWarning($"[NpcSyncManager] InstantiateNpc returned null for replica NPC {data.NetId} (FixedType={data.FixedType})");
                return null;
            }

            if (data.FixedType != NpcStateModel.FixedType.None)
            {
                spawned.AdditionalInitializeForFixAction(data.FixedType);
                NpcManager.Instance.fixedNpcCount++;
            }

            ApplyReplicaPostSpawn(spawned, data);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcSyncManager] Error spawning replica NPC {data.NetId}: {ex}");
        }
        finally
        {
            IsApplyingRemoteSpawn = false;
            ForcedSpawnData = null;
        }

        return spawned;
    }

    public static byte ResolvePrefabIndex(NpcComponent? nc, NpcAvatarComponent.AvatarType avatarType)
    {
        if (nc == null || nc.AvaterObject == null)
            return 0;

        string instanceName = nc.AvaterObject.name;
        const string cloneSuffix = "(Clone)";
        if (instanceName.EndsWith(cloneSuffix, StringComparison.Ordinal))
            instanceName = instanceName.Substring(0, instanceName.Length - cloneSuffix.Length);

        var prefabs = avatarType == NpcAvatarComponent.AvatarType.NewOji
            ? nc.PrefabOjis
            : avatarType == NpcAvatarComponent.AvatarType.NewOba
                ? nc.PrefabObas
                : null;

        if (prefabs == null)
            return 0;

        for (int i = 0; i < prefabs.Length; i++)
        {
            if (prefabs[i] != null && string.Equals(prefabs[i].name, instanceName, StringComparison.Ordinal))
                return (byte)i;
        }

        return 0;
    }

    public static void SendSnapshotToPeer(ulong targetPeerId, StageType stage, uint epoch, bool allowBroadcast = false)
    {
        if ((!allowBroadcast && targetPeerId == 0) || targetPeerId == NetworkManager.LocalPeerId)
            return;

        PruneDeadTrackedNpcs();

        var packet = new PacketNpcSnapshot
        {
            Stage = stage,
            TargetPeerId = targetPeerId,
            Epoch = epoch,
            Npcs = new List<NpcSpawnData>(_netIdToNpc.Count),
        };

        foreach (var tracked in _netIdToNpc.Values)
        {
            if (tracked.Controller == null || !tracked.Controller.IsAlive)
                continue;

            var latest = BuildSpawnDataFromNpc(tracked.Controller, tracked.NetId);
            tracked.SpawnData = latest;
            packet.Npcs.Add(latest);
        }

        packet.Send();
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcSnapshot(ulong senderPeerId, PacketNpcSnapshot packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        var npcMgr = NpcManager.Instance;
        if (npcMgr == null)
            return;

        // Prune already-dead references and destroy any un-tracked, stale, or lower-epoch NPCs
        bool forceEpochReset = packet.Epoch != 0 && packet.Epoch > _lastAppliedSnapshotEpoch;
        if (packet.Epoch > _lastAppliedSnapshotEpoch)
            _lastAppliedSnapshotEpoch = packet.Epoch;

        var keepNetIds = new HashSet<int>();
        for (int i = 0; i < packet.Npcs.Count; i++)
            keepNetIds.Add(packet.Npcs[i].NetId);

        PruneDeadNpcsFromManager(npcMgr);

        var toRemove = new List<NpcController>();
        if (npcMgr.ExistNpcList != null)
        {
            for (int i = 0; i < npcMgr.ExistNpcList.Count; i++)
            {
                var npc = npcMgr.ExistNpcList[i];
                if (npc == null || !npc.IsAlive)
                    continue;

                if (forceEpochReset || !TryGetNetId(npc, out int existingId) || !keepNetIds.Contains(existingId))
                    toRemove.Add(npc);
            }
        }

        IsApplyingRemoteState = true;
        try
        {
            for (int i = 0; i < toRemove.Count; i++)
            {
                var rem = toRemove[i];
                if (_ptrToTracked.TryGetValue(rem.Pointer, out var remTracked))
                {
                    _netIdToNpc.Remove(remTracked.NetId);
                    _ptrToTracked.Remove(rem.Pointer);
                    NpcDetectionSyncManager.OnNpcRemoved(remTracked.NetId);
                }
                RemoveNpcFromManagerSafe(npcMgr, rem);
            }

            for (int i = 0; i < packet.Npcs.Count; i++)
                SpawnOrSyncReplica(packet.Npcs[i]);
        }
        finally
        {
            IsApplyingRemoteState = false;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcSpawn(ulong senderPeerId, PacketNpcSpawn packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        SpawnOrSyncReplica(packet.Npc);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcStateBatch(ulong senderPeerId, PacketNpcStateBatch packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        for (int i = 0; i < packet.States.Count; i++)
        {
            var entry = packet.States[i];
            if (!_netIdToNpc.TryGetValue(entry.NetId, out var tracked))
                continue;
            if (tracked.Controller == null || !tracked.Controller.IsAlive)
                continue;

            bool stopped = entry.IsStop
                || entry.MoveSpeed <= StationarySpeedThreshold
                || entry.Velocity.sqrMagnitude < StationaryVelocitySqrThreshold;

            tracked.TargetPosition = entry.Position;
            tracked.TargetRotationY = entry.RotationY;
            tracked.TargetVelocity = stopped ? Vector3.zero : entry.Velocity;
            tracked.TargetMoveSpeed = entry.MoveSpeed;
            tracked.ActionStateHash = entry.ActionStateHash;
            tracked.ActionNormalizedTime = entry.ActionNormalizedTime;
            tracked.HasMotionSample = true;
            tracked.LastPacketTime = Time.unscaledTime;

            var npc = tracked.Controller;
            var sm = npc.Nca?.StateModel;
            var incomingState = (NpcStateModel.State)entry.State;
            if (sm != null
                && sm.CurrentState != incomingState
                && !NpcDetectionSyncManager.ShouldProtectLocalCatchFromState(npc, incomingState))
            {
                ApplyRemoteStateChange(npc, incomingState);
            }

            var incomingFlags = (NpcAnimBoolFlags)entry.AnimBoolFlags;
            if (incomingFlags != tracked.AnimBoolFlags)
            {
                tracked.AnimBoolFlags = incomingFlags;
                ApplyAnimBoolFlags(npc, incomingFlags);
            }

            var anim = npc.Nca?.NpcAnimationManager;
            if (anim != null)
            {
                anim.SetSpeed(entry.MoveSpeed);
                if (anim.animator != null && anim.animator.gameObject.activeInHierarchy)
                {
                    anim.animator.SetBool(NpcAnimationManager.IsSumahoWalk, (incomingFlags & NpcAnimBoolFlags.IsSumahoWalk) != 0);
                }
            }
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcDespawn(ulong senderPeerId, PacketNpcDespawn packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        if (_netIdToNpc.TryGetValue(packet.NetId, out var tracked))
        {
            _netIdToNpc.Remove(packet.NetId);
            if (tracked.Controller != null)
                _ptrToTracked.Remove(tracked.Controller.Pointer);
            RemoveNpcFromManagerSafe(NpcManager.Instance, tracked.Controller);
            NpcDetectionSyncManager.OnNpcRemoved(packet.NetId);
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcAnimationEvent(ulong senderPeerId, PacketNpcAnimationEvent packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;
        if (!_netIdToNpc.TryGetValue(packet.NetId, out var tracked) || tracked.Controller == null || !tracked.Controller.IsAlive)
            return;

        var npc = tracked.Controller;
        var anim = npc.Nca?.NpcAnimationManager;
        var sm = npc.Nca?.StateModel;

        switch (packet.EventKind)
        {
            case NpcAnimEventKind.StateChanged:
            {
                var incomingState = (NpcStateModel.State)packet.IntArg;
                if (!NpcDetectionSyncManager.ShouldProtectLocalCatchFromState(npc, incomingState))
                    ApplyRemoteStateChange(npc, incomingState);
                break;
            }

            case NpcAnimEventKind.StaggerTrigger:
                if (anim != null && !NpcDetectionSyncManager.ShouldProtectLocalCatchFromState(npc, NpcStateModel.State.Stagger))
                {
                    ApplyRemoteStateChange(npc, NpcStateModel.State.Stagger);
                    anim.SetStagger(new Vector3(packet.FloatArg1, 0f, packet.FloatArg2));
                }
                break;

            case NpcAnimEventKind.ChairSitDown:
            {
                var actionType = (NpcChairSubState.ChairActionType)packet.IntArg;
                var localOffset = new Vector3(packet.FloatArg1, packet.FloatArg2, packet.FloatArg3);
                ApplyRemoteChairSitDown(npc, tracked, actionType, localOffset);
                break;
            }

            case NpcAnimEventKind.ChairAction:
            {
                var actionType = (NpcChairSubState.ChairActionType)packet.IntArg;
                Vector3? localOffset = (packet.FloatArg1 != 0f || packet.FloatArg2 != 0f || packet.FloatArg3 != 0f)
                    ? new Vector3(packet.FloatArg1, packet.FloatArg2, packet.FloatArg3)
                    : null;
                ApplyRemoteChairAction(npc, tracked, actionType, localOffset);
                break;
            }

            case NpcAnimEventKind.ChairStandUp:
                ResetSitPresentation(npc, clearTargetAvatarLocalPos: false, triggerStandUpAnim: true);
                break;

            case NpcAnimEventKind.ConbiniScanner:
                var scanner = npc.Nca?.AvatarComponent?.ConbiniScanner;
                if (scanner != null)
                    scanner.gameObject.SetActive(packet.IntArg != 0);
                anim?.SetConbiniRegiScan(packet.FloatArg1 > 0.5f);
                break;

            case NpcAnimEventKind.FadeOutStart:
                ApplyRemoteStateChange(npc, NpcStateModel.State.FadeOut);
                break;

            case NpcAnimEventKind.Teleport:
                if (npc.Transform != null)
                {
                    float yRot = packet.IntArg / 100f;
                    var pos = new Vector3(packet.FloatArg1, npc.Transform.position.y, packet.FloatArg2);
                    npc.Transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yRot, 0f));
                    tracked.TargetPosition = pos;
                    tracked.TargetRotationY = yRot;
                }
                break;

            case NpcAnimEventKind.SumahoLight:
                if (npc.NpcComponent?.SmartphoneLight != null)
                    npc.NpcComponent.SmartphoneLight.gameObject.SetActive(packet.IntArg != 0);
                break;

            case NpcAnimEventKind.AnimAction:
                UnpackAnimAction(packet.IntArg, out var actionKind, out int subValue);
                ApplySingleAnimAction(npc, tracked, actionKind, subValue, packet.FloatArg1);
                break;
        }
    }

    private static void RegisterTrackedNpc(int netId, NpcController npc, NpcSpawnData data)
    {
        var initialFlags = (NpcAnimBoolFlags)data.AnimBoolFlags;
        if (data.IsSit)
            initialFlags |= NpcAnimBoolFlags.IsSit;
        if (data.IsSumahoWalk)
            initialFlags |= NpcAnimBoolFlags.IsSumahoWalk;

        var tracked = new TrackedNpc
        {
            NetId = netId,
            Controller = npc,
            SpawnData = data,
            AnimBoolFlags = initialFlags,
            ActionStateHash = data.ActionStateHash,
            ActionNormalizedTime = data.ActionNormalizedTime,
            MotionSpeed = data.MotionSpeed > 0.01f ? data.MotionSpeed : Mathf.Max(0.1f, data.MoveSpeedScale),
            TargetPosition = data.Position,
            TargetRotationY = data.RotationY,
            TargetAvatarLocalPosition = data.IsSit && data.FixedType == NpcStateModel.FixedType.None
                ? data.AvatarLocalPosition
                : Vector3.zero,
            HasMotionSample = true,
            LastPacketTime = Time.unscaledTime,
        };
        _netIdToNpc[netId] = tracked;
        _ptrToTracked[npc.Pointer] = tracked;
    }

    private static void ApplyReplicaPostSpawn(NpcController npc, NpcSpawnData data)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var av = nca?.AvatarComponent;

        if (sm != null)
        {
            sm.MoveSpeedScale = data.MoveSpeedScale;
            sm.isSumahoWalk = data.IsSumahoWalk;
            sm.IsHeadSet = data.IsHeadSet;
            sm.IsGlassees = data.IsGlasses;
            sm.AvatarSizeScale = data.AvatarSizeScale;
        }

        if (av != null)
        {
            if (av.transform != null)
                av.transform.localScale = Vector3.one * data.AvatarSizeScale;
            if (av.Headset != null)
                av.Headset.gameObject.SetActive(data.IsHeadSet && data.FixedType == NpcStateModel.FixedType.None);
            if (av.MeshGlasses != null)
                av.MeshGlasses.gameObject.SetActive(data.IsGlasses);
        }

        if (npc.NpcComponent != null)
        {
            if (npc.NpcComponent.Smartphone != null)
                npc.NpcComponent.Smartphone.gameObject.SetActive(data.IsSumahoWalk);
            if (npc.NpcComponent.SmartphoneLight != null)
                npc.NpcComponent.SmartphoneLight.gameObject.SetActive(data.IsSumahoWalk && !(GameState.GameStateData?.IsDaytime ?? true));
        }

        if (npc.Transform != null)
            npc.Transform.SetPositionAndRotation(data.Position, Quaternion.Euler(0f, data.RotationY, 0f));

        // Disable NavMeshAgent and keep Rigidbody kinematic for replicated NPCs while another peer owns the stage
        DisableNavAgentSafely(nca?.NavAgent);
        if (nca?.Rigidbody != null && !nca.Rigidbody.isKinematic)
            nca.Rigidbody.isKinematic = true;

        if (data.State != NpcStateModel.State.Idle && data.State != NpcStateModel.State.FoundStranger)
        {
            ApplyRemoteStateChange(npc, data.State);
            DisableNavAgentSafely(nca?.NavAgent);
        }

        if (data.IsSit && data.FixedType == NpcStateModel.FixedType.None && _ptrToTracked.TryGetValue(npc.Pointer, out var sitTracked))
        {
            var actionType = (NpcChairSubState.ChairActionType)data.ChairActionType;
            ApplyRemoteChairSitDown(npc, sitTracked, actionType, data.AvatarLocalPosition, snapAvatarOffset: true);
            ApplyRemoteChairAction(npc, sitTracked, actionType, data.AvatarLocalPosition, snapAvatarOffset: true);
        }

        ReapplyPendingAnimState(npc);

        if (data.IsConbiniClerk)
        {
            var conbini = StagePlopRegistry.Conbinis.Count > 0 ? StagePlopRegistry.Conbinis[0] : null;
            if (conbini != null)
                conbini.conbiniNpc = npc;
        }

        AmbientSyncManager.OnReplicaNpcSpawned(data.NetId, npc);
    }

    private static void ApplyRemoteChairSitDown(
        NpcController npc,
        TrackedNpc tracked,
        NpcChairSubState.ChairActionType actionType,
        Vector3 targetLocalPos,
        bool snapAvatarOffset = false)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var anim = nca?.NpcAnimationManager;
        if (sm != null)
        {
            sm.IsSit = true;
            sm.CurrentChairActionType = actionType;
        }

        SetCapsuleColliderSit(nca, isSitting: true);
        anim?.SetIsSit(true);
        anim?.SetChairSitDown();

        tracked.TargetAvatarLocalPosition = targetLocalPos;
        if (snapAvatarOffset && nca?.AvatarComponent?.transform != null)
            nca.AvatarComponent.transform.localPosition = targetLocalPos;
    }

    private static void ApplyRemoteChairAction(
        NpcController npc,
        TrackedNpc tracked,
        NpcChairSubState.ChairActionType actionType,
        Vector3? targetLocalPos,
        bool snapAvatarOffset = false)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var anim = nca?.NpcAnimationManager;
        if (sm != null)
        {
            sm.IsSit = true;
            sm.CurrentChairActionType = actionType;
        }

        SetCapsuleColliderSit(nca, isSitting: true);
        if (anim != null)
        {
            anim.SetIsSit(true);
            TriggerChairActionAnim(anim, actionType);
        }

        SetChairPropsActive(npc, sm, actionType);

        if (targetLocalPos.HasValue)
        {
            tracked.TargetAvatarLocalPosition = targetLocalPos.Value;
            if (snapAvatarOffset && nca?.AvatarComponent?.transform != null)
                nca.AvatarComponent.transform.localPosition = targetLocalPos.Value;
        }
    }

    private static void ResetSitPresentation(NpcController npc, bool clearTargetAvatarLocalPos, bool triggerStandUpAnim)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var anim = nca?.NpcAnimationManager;

        if (sm != null)
        {
            sm.IsSit = false;
            sm.CurrentChairActionType = NpcChairSubState.ChairActionType.None;
        }

        SetCapsuleColliderSit(nca, isSitting: false);
        SetChairPropsActive(npc, sm, NpcChairSubState.ChairActionType.None);
        if (anim != null)
        {
            anim.SetIsSit(false);
            if (triggerStandUpAnim)
                anim.SetChairStandUp();
        }

        if (clearTargetAvatarLocalPos && _ptrToTracked.TryGetValue(npc.Pointer, out var tracked))
            tracked.TargetAvatarLocalPosition = Vector3.zero;
    }

    private static void SetCapsuleColliderSit(NpcComponentAccessor? nca, bool isSitting)
    {
        var col = nca?.CapsuleCollider;
        if (col == null)
            return;

        var center = col.center;
        col.center = new Vector3(center.x, center.y, isSitting ? -0.35f : 0f);
    }

    private static void SetChairPropsActive(NpcController npc, NpcStateModel? sm, NpcChairSubState.ChairActionType actionType)
    {
        var nc = npc.NpcComponent;
        if (nc == null)
            return;

        if (nc.Book != null)
            nc.Book.gameObject.SetActive(actionType == NpcChairSubState.ChairActionType.Book);
        if (nc.Smartphone != null)
        {
            bool walkSmartphone = sm != null && !sm.IsSit && sm.CurrentState == NpcStateModel.State.Idle && sm.isSumahoWalk;
            nc.Smartphone.gameObject.SetActive(actionType == NpcChairSubState.ChairActionType.Smartphone || walkSmartphone);
        }
    }

    private static void TriggerChairActionAnim(NpcAnimationManager anim, NpcChairSubState.ChairActionType actionType)
    {
        switch (actionType)
        {
            case NpcChairSubState.ChairActionType.Sleep:
                anim.SetSitSleep();
                break;
            case NpcChairSubState.ChairActionType.Book:
                anim.SetSitBook();
                break;
            case NpcChairSubState.ChairActionType.Smartphone:
                anim.SetSitSumaho();
                break;
        }
    }

    internal static void ForceNpcIdleState(NpcController npc)
    {
        if (npc == null || !npc.IsAlive)
            return;

        var sm = npc.Nca?.StateModel;
        if (sm != null && sm.CurrentState == NpcStateModel.State.Idle)
            return;

        if (StageOwnershipManager.IsLocalStageOwner)
        {
            npc.ChangeState(NpcStateModel.State.Idle);
            return;
        }

        ApplyRemoteStateChange(npc, NpcStateModel.State.Idle);
    }

    private static void ApplyRemoteStateChange(NpcController npc, NpcStateModel.State state)
    {
        if (state != NpcStateModel.State.FoundStranger || !NpcDetectionSyncManager.HasPendingLocalCatch(npc))
            NpcDetectionSyncManager.UnmarkLocalFoundStranger(npc);
        IsApplyingRemoteState = true;
        try
        {
            npc.ChangeState(state);
            var sm = npc.Nca?.StateModel;
            if (sm != null && sm.CurrentFixedType == NpcStateModel.FixedType.Pinpon && state == NpcStateModel.State.Idle)
                sm.IsAlreadyFoundStranger = false;
            if (state != NpcStateModel.State.Interact && (sm?.CurrentFixedType ?? NpcStateModel.FixedType.None) == NpcStateModel.FixedType.None)
                ResetSitPresentation(npc, clearTargetAvatarLocalPos: true, triggerStandUpAnim: false);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NpcSyncManager] Error applying remote state {state}: {ex.Message}");
        }
        finally
        {
            IsApplyingRemoteState = false;
        }
    }

    private static void SendMotionBatch()
    {
        if (_netIdToNpc.Count == 0)
            return;

        float now = Time.unscaledTime;
        _motionScratch.Clear();
        foreach (var tracked in _netIdToNpc.Values)
        {
            var npc = tracked.Controller;
            if (npc == null || !npc.IsAlive || npc.Transform == null)
                continue;

            var nca = npc.Nca;
            var sm = nca?.StateModel;
            var loco = nca?.NpcLocomotion;
            var anim = nca?.NpcAnimationManager;
            Vector3 pos = npc.Transform.position;
            float rawSpd = anim != null ? anim.GetCurrentMoveSpeed() : 0f;

            Vector3 vel = Vector3.zero;
            if (IsLocomotionVelocityFresh(sm, rawSpd) && loco != null)
            {
                vel = loco.moveV;
            }
            else if (tracked.HasSentMotion)
            {
                float elapsed = now - tracked.LastSentTime;
                Vector3 delta = pos - tracked.LastSentPosition;
                if (elapsed > 0.005f && delta.sqrMagnitude > 0.0001f)
                    vel = Vector3.ClampMagnitude(delta / elapsed, 6f);
            }

            float spd = anim != null ? rawSpd : vel.magnitude;
            tracked.LastSentPosition = pos;
            tracked.LastSentTime = now;
            tracked.HasSentMotion = true;

            NpcAnimBoolFlags animFlags = ReadOwnerAnimBoolFlags(npc, tracked.AnimBoolFlags);
            tracked.AnimBoolFlags = animFlags;
            TryReadLayer1State(anim?.animator, out int actionHash, out float actionNormTime);
            if (actionHash != 0)
            {
                tracked.ActionStateHash = actionHash;
                tracked.ActionNormalizedTime = actionNormTime;
            }
            else
            {
                actionHash = tracked.ActionStateHash;
                actionNormTime = tracked.ActionNormalizedTime;
            }

            _motionScratch.Add(new NpcMotionEntry
            {
                NetId = tracked.NetId,
                Position = pos,
                RotationY = npc.Transform.eulerAngles.y,
                Velocity = vel,
                MoveSpeed = spd,
                State = sm != null ? (byte)sm.CurrentState : (byte)0,
                IsWalking = spd > 0.05f,
                IsTurnAround = sm != null && sm.CurrentState == NpcStateModel.State.TurnAround,
                IsStop = spd <= StationarySpeedThreshold && vel.sqrMagnitude < StationaryVelocitySqrThreshold,
                AnimBoolFlags = (uint)animFlags,
                ActionStateHash = actionHash,
                ActionNormalizedTime = actionNormTime,
            });
        }

        if (_motionScratch.Count == 0)
            return;

        // Chunk motion packets cleanly: 33B framing + 52B * 15 = 813B (< 1,023B LiteNetLib cap)
        const int MaxPerBatch = 15;
        for (int offset = 0; offset < _motionScratch.Count; offset += MaxPerBatch)
        {
            int count = Math.Min(MaxPerBatch, _motionScratch.Count - offset);
            var batch = new PacketNpcStateBatch
            {
                Stage = StageOwnershipManager.CurrentStage,
                Epoch = StageOwnershipManager.CurrentEpoch,
                Sequence = ++_motionSequence,
                States = _motionScratch.GetRange(offset, count),
            };
            batch.Send();
        }
    }

    private static void InterpolateNonOwnerNpcs()
    {
        float dt = Time.deltaTime;
        float posLerp = 1f - Mathf.Exp(-14f * dt);
        float rotLerp = 1f - Mathf.Exp(-16f * dt);
        float now = Time.unscaledTime;

        foreach (var tracked in _netIdToNpc.Values)
        {
            if (!tracked.HasMotionSample || tracked.Controller == null || !tracked.Controller.IsAlive)
                continue;

            var tr = tracked.Controller.Transform;
            if (tr == null)
                continue;

            var nca = tracked.Controller.Nca;
            var sm = nca?.StateModel;
            DisableNavAgentSafely(nca?.NavAgent);
            if (nca?.Rigidbody != null && !nca.Rigidbody.isKinematic)
                nca.Rigidbody.isKinematic = true;

            if (sm?.CurrentFixedType == NpcStateModel.FixedType.Pinpon)
            {
                var pinpon = AmbientSyncManager.FindPinponDoorForNpc(tracked.Controller);
                if (pinpon?.npcParent != null)
                {
                    if (tr.position != pinpon.npcParent.position)
                        tr.position = pinpon.npcParent.position;
                }
                else if ((tracked.TargetPosition - tr.position).sqrMagnitude > 0.0001f)
                {
                    tr.position = tracked.TargetPosition;
                }
            }
            else
            {
                bool isMoving = tracked.TargetVelocity.sqrMagnitude >= StationaryVelocitySqrThreshold;
                float extrapDt = isMoving ? Mathf.Min(now - tracked.LastPacketTime, 0.12f) : 0f;
                Vector3 desiredPos = tracked.TargetPosition + tracked.TargetVelocity * extrapDt;
                float distSqr = (desiredPos - tr.position).sqrMagnitude;

                if (distSqr > PositionSnapThresholdSqr || (!isMoving && distSqr <= StationaryPositionDeadzoneSqr))
                {
                    if (tr.position != desiredPos)
                        tr.position = desiredPos;
                }
                else
                {
                    tr.position = Vector3.Lerp(tr.position, desiredPos, posLerp);
                }
            }

            Quaternion targetRot = Quaternion.Euler(0f, tracked.TargetRotationY, 0f);
            if (Mathf.Abs(Mathf.DeltaAngle(tr.eulerAngles.y, tracked.TargetRotationY)) <= 0.05f)
                tr.rotation = targetRot;
            else
                tr.rotation = Quaternion.Slerp(tr.rotation, targetRot, rotLerp);

            if (sm == null || sm.CurrentFixedType == NpcStateModel.FixedType.None)
            {
                var avTransform = nca?.AvatarComponent?.transform;
                if (avTransform != null)
                {
                    Vector3 targetLocalPos = tracked.TargetAvatarLocalPosition;
                    if ((targetLocalPos - avTransform.localPosition).sqrMagnitude > 0.00001f)
                    {
                        float seatLerp = 1f - Mathf.Exp(-6.5f * dt);
                        avTransform.localPosition = Vector3.Lerp(avTransform.localPosition, targetLocalPos, seatLerp);
                    }
                    else if (avTransform.localPosition != targetLocalPos)
                    {
                        avTransform.localPosition = targetLocalPos;
                    }
                }
            }

            // Guard against NpcController.<Initialize>b__50_0's 3-frame delayed speed.Target = 1f on stationary replicas
            var anim = nca?.NpcAnimationManager;
            if (tracked.TargetMoveSpeed <= 0.01f && anim?.speed != null && anim.speed.Target > 0.01f)
                anim.SetSpeed(0f);

            // Re-apply buffered animations when culled Animator becomes active, and reconcile Layer 1 state
            var animator = anim?.animator;
            bool animActive = animator != null && animator.gameObject.activeInHierarchy;
            if (animActive && !tracked.WasAnimActive)
            {
                ReapplyPendingAnimState(tracked.Controller);
            }
            else if (animActive && tracked.ActionStateHash != 0 && (now - tracked.LastAnimTriggerTime) > ActionReconcileGraceSeconds)
            {
                if (TryReadLayer1State(animator, out int currentHash, out _) && currentHash != tracked.ActionStateHash)
                {
                    animator!.Play(tracked.ActionStateHash, 1, tracked.ActionNormalizedTime);
                    EnsureAnimatorEvaluatedIfNeeded(animator);
                }
            }
            tracked.WasAnimActive = animActive;
        }
    }

    public static void ReapplyPendingAnimState(NpcController? npc)
    {
        if (npc == null || !npc.IsAlive || !_ptrToTracked.TryGetValue(npc.Pointer, out var tracked))
            return;

        ApplyAnimBoolFlags(npc, tracked.AnimBoolFlags);

        var animator = npc.Nca?.NpcAnimationManager?.animator;
        if (animator == null || !animator.gameObject.activeInHierarchy)
            return;

        if (tracked.MotionSpeed > 0.01f)
            animator.speed = tracked.MotionSpeed;

        if (tracked.ActionStateHash != 0)
            animator.Play(tracked.ActionStateHash, 1, tracked.ActionNormalizedTime);

        EnsureAnimatorEvaluatedIfNeeded(animator);
    }

    private static bool IsLocomotionVelocityFresh(NpcStateModel? sm, float moveSpeed)
    {
        if (moveSpeed <= StationarySpeedThreshold)
            return false;
        if (sm == null)
            return true;

        return sm.CurrentState switch
        {
            NpcStateModel.State.Idle => true,
            NpcStateModel.State.TraceSexPlayer => true,
            NpcStateModel.State.Interact => sm.CurrentRouteInteractType == RouteInteractType.Toilet
                || sm.CurrentRouteInteractType == RouteInteractType.FashionShopRoomWait
                || sm.CurrentRouteInteractType == RouteInteractType.CoinLaundry,
            _ => false,
        };
    }

    private static bool IsTriggerActionKind(NpcAnimActionKind kind)
    {
        return kind switch
        {
            NpcAnimActionKind.BuyMachine or NpcAnimActionKind.UsePost or NpcAnimActionKind.UseWasher
                or NpcAnimActionKind.HandOver or NpcAnimActionKind.StandSmartphone or NpcAnimActionKind.ConbiniTakeGoods
                or NpcAnimActionKind.ConbiniCrouch or NpcAnimActionKind.ConbiniStand or NpcAnimActionKind.ConbiniShinadashi
                or NpcAnimActionKind.NoAction or NpcAnimActionKind.NpcTalk or NpcAnimActionKind.SitSleep
                or NpcAnimActionKind.SitBook or NpcAnimActionKind.SitSumaho or NpcAnimActionKind.OpenToiletDoorOutside
                or NpcAnimActionKind.OpenToiletDoorInside or NpcAnimActionKind.CloseToiletDoor or NpcAnimActionKind.Pinpon => true,
            _ => false,
        };
    }

    private static NpcAnimBoolFlags ReadOwnerAnimBoolFlags(NpcController npc, NpcAnimBoolFlags baseFlags)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var nc = npc.NpcComponent;
        var animator = nca?.NpcAnimationManager?.animator;

        NpcAnimBoolFlags flags = baseFlags;
        SetFlag(ref flags, NpcAnimBoolFlags.IsSumahoWalk, sm != null && sm.isSumahoWalk);
        SetFlag(ref flags, NpcAnimBoolFlags.IsSit, sm != null && sm.IsSit);
        SetFlag(ref flags, NpcAnimBoolFlags.IsFoundStranger, sm != null && sm.CurrentState == NpcStateModel.State.FoundStranger);
        SetFlag(ref flags, NpcAnimBoolFlags.SmartphoneActive, nc?.Smartphone != null && nc.Smartphone.gameObject.activeSelf);
        SetFlag(ref flags, NpcAnimBoolFlags.SmartphoneLightActive, nc?.SmartphoneLight != null && nc.SmartphoneLight.gameObject.activeSelf);
        SetFlag(ref flags, NpcAnimBoolFlags.BookActive, nc?.Book != null && nc.Book.gameObject.activeSelf);
        SetFlag(ref flags, NpcAnimBoolFlags.ConbiniScannerActive, nca?.AvatarComponent?.ConbiniScanner != null && nca.AvatarComponent.ConbiniScanner.gameObject.activeSelf);

        if (animator != null && animator.gameObject.activeInHierarchy)
        {
            SetFlag(ref flags, NpcAnimBoolFlags.Wait, animator.GetBool("Wait"));
            SetFlag(ref flags, NpcAnimBoolFlags.OverrideIdle, animator.GetBool("OverrideIdle"));
            SetFlag(ref flags, NpcAnimBoolFlags.IsWorry, animator.GetBool("IsWorry"));
            SetFlag(ref flags, NpcAnimBoolFlags.RegiScan, animator.GetBool("RegiScan"));
            SetFlag(ref flags, NpcAnimBoolFlags.IsAwake, animator.GetBool("IsAwake"));
            SetFlag(ref flags, NpcAnimBoolFlags.MalePeeing, animator.GetBool("MalePeeing"));
            SetFlag(ref flags, NpcAnimBoolFlags.HandWash, animator.GetBool("HandWash"));
            SetFlag(ref flags, NpcAnimBoolFlags.ExitActionState, animator.GetBool("ExitActionState"));
        }

        return flags;
    }

    private static void SetFlag(ref NpcAnimBoolFlags flags, NpcAnimBoolFlags bit, bool enabled)
    {
        if (enabled)
            flags |= bit;
        else
            flags &= ~bit;
    }

    private static void UpdateTrackedFlagsForAction(
        ref NpcAnimBoolFlags flags,
        ref float motionSpeed,
        NpcAnimActionKind kind,
        int subValue,
        float floatArg)
    {
        bool val = subValue != 0;
        switch (kind)
        {
            case NpcAnimActionKind.Wait:
                SetFlag(ref flags, NpcAnimBoolFlags.Wait, val);
                break;
            case NpcAnimActionKind.OverrideIdle:
                SetFlag(ref flags, NpcAnimBoolFlags.OverrideIdle, val);
                break;
            case NpcAnimActionKind.IsWorry:
                SetFlag(ref flags, NpcAnimBoolFlags.IsWorry, val);
                break;
            case NpcAnimActionKind.ConbiniRegiScan:
                SetFlag(ref flags, NpcAnimBoolFlags.RegiScan, val);
                break;
            case NpcAnimActionKind.MalePeeing:
                SetFlag(ref flags, NpcAnimBoolFlags.MalePeeing, val);
                break;
            case NpcAnimActionKind.HandWash:
                SetFlag(ref flags, NpcAnimBoolFlags.HandWash, val);
                break;
            case NpcAnimActionKind.SleepAwake:
                SetFlag(ref flags, NpcAnimBoolFlags.IsAwake, val);
                break;
            case NpcAnimActionKind.IsSit:
                SetFlag(ref flags, NpcAnimBoolFlags.IsSit, val);
                break;
            case NpcAnimActionKind.SmartphoneProp:
                SetFlag(ref flags, NpcAnimBoolFlags.SmartphoneActive, val);
                break;
            case NpcAnimActionKind.FoundStranger:
                SetFlag(ref flags, NpcAnimBoolFlags.IsFoundStranger, val);
                break;
            case NpcAnimActionKind.MotionSpeed:
                if (floatArg > 0.01f)
                    motionSpeed = floatArg;
                break;
        }
    }

    private static void ApplyAnimBoolFlags(NpcController npc, NpcAnimBoolFlags flags)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var nc = npc.NpcComponent;
        var anim = nca?.NpcAnimationManager;
        var animator = anim?.animator;

        if (sm != null)
        {
            sm.isSumahoWalk = (flags & NpcAnimBoolFlags.IsSumahoWalk) != 0;
            sm.IsSit = (flags & NpcAnimBoolFlags.IsSit) != 0;
        }

        if (nc != null)
        {
            if (nc.Smartphone != null)
            {
                bool showPhone = (flags & NpcAnimBoolFlags.SmartphoneActive) != 0 || sm?.isSumahoWalk == true;
                if (nc.Smartphone.gameObject.activeSelf != showPhone)
                    nc.Smartphone.gameObject.SetActive(showPhone);
            }
            if (nc.SmartphoneLight != null)
            {
                bool showLight = (flags & NpcAnimBoolFlags.SmartphoneLightActive) != 0;
                if (nc.SmartphoneLight.gameObject.activeSelf != showLight)
                    nc.SmartphoneLight.gameObject.SetActive(showLight);
            }
            if (nc.Book != null)
            {
                bool showBook = (flags & NpcAnimBoolFlags.BookActive) != 0;
                if (nc.Book.gameObject.activeSelf != showBook)
                    nc.Book.gameObject.SetActive(showBook);
            }
        }

        var scanner = nca?.AvatarComponent?.ConbiniScanner;
        if (scanner != null)
        {
            bool showScanner = (flags & NpcAnimBoolFlags.ConbiniScannerActive) != 0;
            if (scanner.gameObject.activeSelf != showScanner)
                scanner.gameObject.SetActive(showScanner);
        }

        if (animator != null && animator.gameObject.activeInHierarchy)
        {
            animator.SetBool(NpcAnimationManager.Wait, (flags & NpcAnimBoolFlags.Wait) != 0);
            animator.SetBool(NpcAnimationManager.OverrideIdle, (flags & NpcAnimBoolFlags.OverrideIdle) != 0);
            animator.SetBool(NpcAnimationManager.IsWorry, (flags & NpcAnimBoolFlags.IsWorry) != 0);
            animator.SetBool(NpcAnimationManager.RegiScan, (flags & NpcAnimBoolFlags.RegiScan) != 0);
            animator.SetBool(NpcAnimationManager.IsSumahoWalk, (flags & NpcAnimBoolFlags.IsSumahoWalk) != 0);
            animator.SetBool(NpcAnimationManager.IsSit, (flags & NpcAnimBoolFlags.IsSit) != 0);
            animator.SetBool(NpcAnimationManager.IsAwake, (flags & NpcAnimBoolFlags.IsAwake) != 0);
            animator.SetBool(NpcAnimationManager.MalePeeing, (flags & NpcAnimBoolFlags.MalePeeing) != 0);
            animator.SetBool(NpcAnimationManager.HandWash, (flags & NpcAnimBoolFlags.HandWash) != 0);
            animator.SetBool(NpcAnimationManager.ExitActionState, (flags & NpcAnimBoolFlags.ExitActionState) != 0);
            EnsureAnimatorEvaluatedIfNeeded(animator);
        }
    }

    private static void ApplySingleAnimAction(
        NpcController npc,
        TrackedNpc tracked,
        NpcAnimActionKind kind,
        int subValue,
        float floatArg)
    {
        UpdateTrackedFlagsForAction(ref tracked.AnimBoolFlags, ref tracked.MotionSpeed, kind, subValue, floatArg);
        if (IsTriggerActionKind(kind))
            tracked.LastAnimTriggerTime = Time.unscaledTime;

        var nca = npc.Nca;
        var anim = nca?.NpcAnimationManager;
        var animator = anim?.animator;

        if (kind == NpcAnimActionKind.SmartphoneProp)
        {
            if (npc.NpcComponent?.Smartphone != null)
                npc.NpcComponent.Smartphone.gameObject.SetActive(subValue != 0);
            return;
        }

        if (anim == null || animator == null || !animator.gameObject.activeInHierarchy)
            return;

        switch (kind)
        {
            case NpcAnimActionKind.BuyMachine:
                anim.SetBuyMachine();
                break;
            case NpcAnimActionKind.UsePost:
                anim.SetUsePost();
                break;
            case NpcAnimActionKind.UseWasher:
                anim.SetUseWasher();
                break;
            case NpcAnimActionKind.HandOver:
                anim.SetHandOver();
                break;
            case NpcAnimActionKind.StandSmartphone:
                anim.SetStandSmartphone();
                break;
            case NpcAnimActionKind.ConbiniTakeGoods:
                anim.SetConbiniTakeGoods();
                break;
            case NpcAnimActionKind.ConbiniCrouch:
                anim.SetConbiniCrouch();
                break;
            case NpcAnimActionKind.ConbiniStand:
                anim.SetConbiniStand();
                break;
            case NpcAnimActionKind.ConbiniShinadashi:
                anim.SetConbiniShinadashi();
                break;
            case NpcAnimActionKind.NoAction:
                anim.SetNoAction();
                break;
            case NpcAnimActionKind.ForceExitActionState:
                anim.ForceExitActionState();
                break;
            case NpcAnimActionKind.Wait:
                anim.SetWait(subValue != 0);
                break;
            case NpcAnimActionKind.OverrideIdle:
                anim.SetOverrideIdle(subValue != 0);
                break;
            case NpcAnimActionKind.IsWorry:
                anim.SetIsWorry(subValue != 0);
                break;
            case NpcAnimActionKind.ConbiniRegiScan:
                anim.SetConbiniRegiScan(subValue != 0);
                break;
            case NpcAnimActionKind.MalePeeing:
                anim.SetMalePeeing(subValue != 0);
                break;
            case NpcAnimActionKind.HandWash:
                anim.SetHandWash(subValue != 0);
                break;
            case NpcAnimActionKind.NpcTalk:
                anim.SetNpcTalk(subValue);
                break;
            case NpcAnimActionKind.SitSleep:
                anim.SetSitSleep();
                break;
            case NpcAnimActionKind.SleepAwake:
                anim.SetSleepAwake(subValue != 0);
                break;
            case NpcAnimActionKind.SitBook:
                anim.SetSitBook();
                break;
            case NpcAnimActionKind.SitSumaho:
                anim.SetSitSumaho();
                break;
            case NpcAnimActionKind.IsSit:
                anim.SetIsSit(subValue != 0);
                break;
            case NpcAnimActionKind.OpenToiletDoorOutside:
                anim.SetOpenToiletDoorFromOutside();
                break;
            case NpcAnimActionKind.OpenToiletDoorInside:
                anim.SetOpenToiletDoorFromInside();
                break;
            case NpcAnimActionKind.CloseToiletDoor:
                anim.SetCloseToiletDoor();
                break;
            case NpcAnimActionKind.Pinpon:
                anim.SetPinpon((subValue & 1) != 0, floatArg, (subValue & 2) != 0);
                break;
            case NpcAnimActionKind.MotionSpeed:
                anim.SetMotionSpeed(floatArg);
                break;
            case NpcAnimActionKind.FoundStranger:
                anim.SetFoundStranger(subValue != 0);
                break;
        }

        EnsureAnimatorEvaluatedIfNeeded(animator);
    }

    private static bool TryReadLayer1State(Animator? animator, out int stateHash, out float normTime)
    {
        stateHash = 0;
        normTime = 0f;
        if (animator == null || !animator.gameObject.activeInHierarchy)
            return false;

        var info = animator.GetCurrentAnimatorStateInfo(1);
        stateHash = info.m_FullPath;
        normTime = info.m_NormalizedTime;
        return stateHash != 0;
    }

    private static void EnsureAnimatorEvaluatedIfNeeded(Animator? animator)
    {
        if (animator != null && animator.gameObject.activeInHierarchy && !animator.enabled)
            animator.Update(0f);
    }

    private static void PruneDeadTrackedNpcs()
    {
        List<int>? deadIds = null;
        foreach (var kv in _netIdToNpc)
        {
            if (kv.Value.Controller == null || !kv.Value.Controller.IsAlive)
            {
                deadIds ??= new List<int>();
                deadIds.Add(kv.Key);
            }
        }

        if (deadIds == null)
            return;

        for (int i = 0; i < deadIds.Count; i++)
        {
            if (_netIdToNpc.TryGetValue(deadIds[i], out var tracked))
            {
                _netIdToNpc.Remove(deadIds[i]);
                if (tracked.Controller != null)
                    _ptrToTracked.Remove(tracked.Controller.Pointer);
                NpcDetectionSyncManager.OnNpcRemoved(deadIds[i]);
            }
        }
    }

    private static void OnStageOwnershipChanged(StageType stage, ulong newOwnerPeerId, uint epoch, bool wasOwner)
    {
        if (stage == StageType.None)
            return;

        bool isOwner = newOwnerPeerId == NetworkManager.LocalPeerId;
        if (!wasOwner && isOwner)
        {
            PromoteLocalPeerToStageOwner();
        }
        else if (wasOwner && !isOwner)
        {
            DemoteLocalPeerFromStageOwner();
        }
    }

    private static void PromoteLocalPeerToStageOwner()
    {
        var npcMgr = NpcManager.Instance;
        if (npcMgr == null)
            return;

        if (_netIdToNpc.Count == 0 && SuppressedInitialStageSpawn)
        {
            SuppressedInitialStageSpawn = false;
            Plugin.Log.LogInfo("[NpcSyncManager] Initial stage ownership resolved -> running vanilla stage spawn");
            npcMgr.RepopNpc();

            // Ambient spawners depend on StageController.<Start>b__32_1 having populated
            // points/intervals (marked by isAlreadyInit == true). When ownership resolves
            // early in <Start>b__32_0, wait for <Start>b__32_1 to run naturally next frame.
            var sc = InGameManager.Instance?.CurrentStageController;
            if (sc != null && sc.isAlreadyInit)
            {
                sc.talkNpcManager?.Spawn();
                sc.sitNpcManager?.Spawn();
                sc.pinponNpcManager?.Spawn();
                sc.conbiniController?.Spawn();
            }

            // Reconcile any peers in the stage that already received earlier-epoch NPCs before promotion.
            var stage = StageOwnershipManager.CurrentStage;
            uint epoch = StageOwnershipManager.CurrentEpoch;
            if (stage != StageType.None && epoch != 0)
            {
                SendSnapshotToPeer(0, stage, epoch, allowBroadcast: true);
                AmbientSyncManager.SendSnapshotToPeer(0, stage, epoch, allowBroadcast: true);
            }
            return;
        }

        // Mid-stage promotion: seamlessly wake existing replicated NPCs & NavMeshAgents!
        SuppressedInitialStageSpawn = false;
        Plugin.Log.LogInfo($"[NpcSyncManager] Mid-stage promotion to Stage Owner: activating {_netIdToNpc.Count} NPCs");

        List<NpcController>? fadeOutToRemove = null;
        foreach (var tracked in _netIdToNpc.Values)
        {
            var npc = tracked.Controller;
            if (npc == null || !npc.IsAlive)
                continue;

            var nca = npc.Nca;
            var sm = nca?.StateModel;
            if (nca == null || sm == null)
                continue;

            if (sm.CurrentState == NpcStateModel.State.FadeOut)
            {
                fadeOutToRemove ??= new List<NpcController>();
                fadeOutToRemove.Add(npc);
                continue;
            }

            if (sm.CurrentFixedType == NpcStateModel.FixedType.None || sm.CurrentFixedType == NpcStateModel.FixedType.Conbini)
            {
                // Non-owners do not replicate RouteData/token/interact targets, so normalize
                // route-coupled transient states back to Idle before handing AI control back.
                if (sm.CurrentState == NpcStateModel.State.WaitToken
                    || sm.CurrentState == NpcStateModel.State.Interact
                    || sm.CurrentState == NpcStateModel.State.TraceSexPlayer)
                {
                    sm.CurrentState = NpcStateModel.State.Idle;
                    sm.BeforeState = NpcStateModel.State.Idle;
                    sm.HasInteractToken = false;
                    sm.CurrentRouteInteractType = default;
                    sm.IsComeBackInteractFromFoundStranger = false;
                    ResetSitPresentation(npc, clearTargetAvatarLocalPos: true, triggerStandUpAnim: false);
                }

                ActivateNavAgentForOwner(npc, nca, sm);
            }
        }

        if (fadeOutToRemove != null)
        {
            for (int i = 0; i < fadeOutToRemove.Count; i++)
            {
                var npc = fadeOutToRemove[i];
                if (_ptrToTracked.TryGetValue(npc.Pointer, out var tracked))
                {
                    _netIdToNpc.Remove(tracked.NetId);
                    _ptrToTracked.Remove(npc.Pointer);
                    NpcDetectionSyncManager.OnNpcRemoved(tracked.NetId);
                }
                RemoveNpcFromManagerSafe(npcMgr, npc);
            }
        }

        AmbientSyncManager.OnStageOwnershipPromoted();
    }

    private static void DemoteLocalPeerFromStageOwner()
    {
        Plugin.Log.LogInfo("[NpcSyncManager] Demoted from Stage Owner: switching NPCs to hot-standby");
        foreach (var tracked in _netIdToNpc.Values)
        {
            var npc = tracked.Controller;
            if (npc != null && npc.IsAlive)
                DisableNavAgentSafely(npc.Nca?.NavAgent);
        }
    }

    internal static void DisableNavAgentSafely(NavMeshAgent? agent)
    {
        if (agent == null || !agent.enabled)
            return;

        agent.updatePosition = false;
        agent.updateRotation = false;
        agent.updateUpAxis = false;
        agent.enabled = false;
    }

    internal static bool TryEnsureNavAgentOnNavMesh(NavMeshAgent? agent, Transform? npcTransform, bool enableIfDisabled)
    {
        if (agent == null || npcTransform == null || !agent.gameObject.activeInHierarchy)
            return false;

        if (!agent.enabled)
        {
            if (!enableIfDisabled)
                return false;

            if (!NavMesh.SamplePosition(npcTransform.position, out var hit, 4.0f, agent.areaMask))
                return false;

            npcTransform.position = hit.position;
            agent.enabled = true;
            if (!agent.Warp(hit.position))
            {
                DisableNavAgentSafely(agent);
                return false;
            }
            return true;
        }

        if (agent.Warp(npcTransform.position))
            return true;

        if (enableIfDisabled
            && NavMesh.SamplePosition(npcTransform.position, out var sampledHit, 4.0f, agent.areaMask)
            && agent.Warp(sampledHit.position))
        {
            npcTransform.position = sampledHit.position;
            return true;
        }

        return false;
    }

    private static void ActivateNavAgentForOwner(NpcController npc, NpcComponentAccessor nca, NpcStateModel sm)
    {
        var agent = nca.NavAgent;
        TryEnsureNavAgentOnNavMesh(agent, npc.Transform, enableIfDisabled: true);

        bool shouldWalk = sm.CurrentState == NpcStateModel.State.Idle
            || sm.CurrentState == NpcStateModel.State.TraceSexPlayer;
        nca.NpcLocomotion?.SetActiveNavAgent(shouldWalk);
    }

    private static void OnSnapshotRequestedForPeer(StageType stage, uint epoch, ulong targetPeerId)
    {
        if (stage != StageOwnershipManager.CurrentStage || !StageOwnershipManager.IsLocalStageOwner)
            return;

        SendSnapshotToPeer(targetPeerId, stage, epoch);
    }

    private static void OnLocalStageCleared(StageType oldStage)
    {
        ClearStageState();
    }
}
