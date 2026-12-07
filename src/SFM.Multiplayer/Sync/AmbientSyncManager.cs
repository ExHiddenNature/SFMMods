using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Environment.ChangingRoom;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.NpcCar;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.ScenePlops.AutoDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Object3D.ScenePlops.CommonDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.Conbini;
using ExposureUnnoticed2.Object3D.ScenePlops.Elevator;
using ExposureUnnoticed2.Object3D.ScenePlops.PinponDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.TalkPoint;
using ExposureUnnoticed2.Object3D.ScenePlops.Toilet;
using ExposureUnnoticed2.Object3D.ScenePlops.WasherMachine;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.InGame.SceneProcessManager;
using ExposureUnnoticed2.Scripts.Mission;
using ExposureUnnoticed2.Scripts.Sound;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Synchronizes ambient scene entities (cars, talking pairs, sitting NPCs, pinpon doors)
/// and shared interactive facilities (common doors, toilets, washers, conbini, elevator).
/// </summary>
public static class AmbientSyncManager
{
    private const byte DoorActionOpenClose = 0;
    private const byte DoorActionSetLocked = 1;

    private const byte ToiletActionFlush = 0;
    private const byte ToiletActionSetBlocked = 1;

    private const byte PinponActionSpawn = 0;
    private const byte PinponActionState = 1;
    private const byte PinponActionRing = 2;

    private const byte WasherActionStart = 0;
    private const byte WasherActionTake = 1;
    private const byte WasherActionNpcReserve = 2;

    private const byte ElevatorReqOpenClose = 0;
    private const byte ElevatorReqFloor = 1;
    private const byte ElevatorReqEntranceCall = 2;

    private const float ElevatorMoveSendIntervalSeconds = 0.05f;

    private const byte ConbiniActionEnterSound = 0;
    private const byte ConbiniActionRegiEnd = 1;
    private const byte ConbiniActionCustomerPresence = 2;
    private const byte ConbiniActionCheckoutStart = 3;
    private const byte ConbiniActionHandOver = 4;

    private const byte ConbiniSnapshotCounterState = 0;

    private const byte AutoDoorActionExit = 0;
    private const byte AutoDoorActionEnter = 1;

    private const byte CurtainActionSetOpen = 0;

    private sealed class TrackedElevatorSyncState
    {
        public ElevatorController.ElevatorState LastState;
        public ElevatorController.ArrowState LastArrow;
        public int LastCurrentFloor;
        public int LastMoveTargetFloor;
        public ulong LastUpMask;
        public ulong LastDownMask;
        public float NextMovePacketTime;
        public uint OutMoveSequence;
        public uint InMoveSequence;
        public bool HasRemoteMoveTarget;
        public float TargetBoxY;
        public float TargetVelocityY;
        public float LastMovePacketTime;
    }

    private static readonly Dictionary<int, NpcCarController> _netIdToCar = new();
    private static readonly Dictionary<IntPtr, int> _carPtrToNetId = new();
    private static readonly Dictionary<int, ulong> _remoteWasherOwners = new();
    private static readonly Dictionary<IntPtr, float> _pendingSnapshotWashTimes = new();
    private static readonly Dictionary<int, HashSet<ulong>> _remoteAutoDoorOccupants = new();
    private static readonly Dictionary<int, HashSet<ulong>> _remoteConbiniWaitingPeers = new();
    private static readonly Dictionary<int, ulong> _remoteConbiniTokenHeld = new();
    private static readonly Dictionary<IntPtr, bool> _localConbiniWaitingState = new();
    private static readonly Dictionary<int, int> _pendingPinponNpcLinks = new();
    private static readonly Dictionary<IntPtr, TrackedElevatorSyncState> _elevatorStates = new();
    private static int _nextCarNetId = 1;

    public static bool IsApplyingFacilitySync { get; private set; }
    public static bool IsApplyingAmbientSync { get; private set; }

    public static void Initialize()
    {
        StageOwnershipManager.SnapshotRequestedForPeer += OnSnapshotRequestedForPeer;
        StageOwnershipManager.LocalStageCleared += OnLocalStageCleared;
    }

    public static void ClearStageState()
    {
        if (_netIdToCar.Count > 0)
        {
            bool prevApplying = IsApplyingAmbientSync;
            IsApplyingAmbientSync = true;
            try
            {
                var carMgr = NpcCarManager.Instance;
                foreach (var car in _netIdToCar.Values)
                {
                    if (car == null)
                        continue;
                    carMgr?.CarList?.Remove(car);
                    if (car.gameObject != null)
                        UnityEngine.Object.Destroy(car.gameObject);
                }
            }
            catch
            {
                // Ignore partially torn down scene objects
            }
            finally
            {
                IsApplyingAmbientSync = prevApplying;
            }
        }

        _netIdToCar.Clear();
        _carPtrToNetId.Clear();
        _remoteWasherOwners.Clear();
        _pendingSnapshotWashTimes.Clear();
        _remoteAutoDoorOccupants.Clear();
        _remoteConbiniWaitingPeers.Clear();
        _remoteConbiniTokenHeld.Clear();
        _localConbiniWaitingState.Clear();
        _pendingPinponNpcLinks.Clear();
        _elevatorStates.Clear();
        _nextCarNetId = 1;
        IsApplyingFacilitySync = false;
        IsApplyingAmbientSync = false;
    }

    public static bool ShouldAllowCarUpdate(NpcCarController car)
    {
        if (car == null)
            return false;

        if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
            return true;

        // NpcCarController.Update unconditionally dereferences npc.Nca.StrangenessManager.
        // If a replica car's driver NPC is missing or destroyed, destroy the replica car cleanly.
        var driver = car.npc;
        if (driver != null && driver.IsAlive && driver.Nca != null)
            return true;

        bool prevApplying = IsApplyingAmbientSync;
        IsApplyingAmbientSync = true;
        try
        {
            if (_carPtrToNetId.TryGetValue(car.Pointer, out int carNetId))
            {
                _carPtrToNetId.Remove(car.Pointer);
                _netIdToCar.Remove(carNetId);
            }

            NpcCarManager.Instance?.CarList?.Remove(car);
            if (car.gameObject != null)
                UnityEngine.Object.Destroy(car.gameObject);
        }
        finally
        {
            IsApplyingAmbientSync = prevApplying;
        }

        return false;
    }

    // -------------------------------------------------------------------------
    // Stage Owner Ambient Broadcasts
    // -------------------------------------------------------------------------

    public static void OnCarInitialized(NpcCarController car, NpcController? driverNpc, float destroyDist, float speedKmH)
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner || car == null)
            return;

        if (_carPtrToNetId.ContainsKey(car.Pointer))
            return;

        int carNetId = _nextCarNetId++;
        _netIdToCar[carNetId] = car;
        _carPtrToNetId[car.Pointer] = carNetId;

        NpcSyncManager.TryGetNetId(driverNpc, out int driverNpcNetId);

        new PacketAmbientEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Kind = AmbientEventKind.CarSpawn,
            EntityId = carNetId,
            NpcIdA = driverNpcNetId,
            Position = car.transform.position,
            Rotation = car.transform.rotation,
            FloatArg1 = destroyDist,
            FloatArg2 = speedKmH,
        }.Send();
    }

    public static void OnCarDestroying(NpcCarController car)
    {
        if (car == null)
            return;

        if (!_carPtrToNetId.TryGetValue(car.Pointer, out int carNetId))
            return;

        _carPtrToNetId.Remove(car.Pointer);
        _netIdToCar.Remove(carNetId);

        if (NetworkManager.IsConnected && !IsApplyingAmbientSync && StageOwnershipManager.IsLocalStageOwner)
        {
            new PacketAmbientEvent
            {
                Stage = StageOwnershipManager.CurrentStage,
                Epoch = StageOwnershipManager.CurrentEpoch,
                Kind = AmbientEventKind.CarDestroy,
                EntityId = carNetId,
            }.Send();
        }
    }

    public static void OnCarStateChanged(NpcCarController car, NpcCarController.State nextState)
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner || car == null)
            return;

        if (!_carPtrToNetId.TryGetValue(car.Pointer, out int carNetId))
            return;

        new PacketAmbientEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Kind = AmbientEventKind.CarSlowDown,
            SubAction = (byte)nextState,
            EntityId = carNetId,
            Position = car.transform.position,
            Rotation = car.transform.rotation,
        }.Send();
    }

    public static void OnTalkPairSpawned(TalkNpcManager manager, int pairIndex, NpcController npc1, NpcController npc2)
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner)
            return;

        if (!NpcSyncManager.TryGetNetId(npc1, out int idA) || !NpcSyncManager.TryGetNetId(npc2, out int idB))
            return;

        new PacketAmbientEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Kind = AmbientEventKind.TalkPairSpawn,
            EntityId = pairIndex,
            NpcIdA = idA,
            NpcIdB = idB,
        }.Send();
    }

    public static void OnTalkTurnSwitched(TalkNpcManager.TalkModel model, bool reverse)
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner)
            return;

        var talkMgr = InGameManager.Instance?.CurrentStageController?.talkNpcManager;
        if (talkMgr?.modelList == null)
            return;

        int pairIdx = -1;
        for (int i = 0; i < talkMgr.modelList.Count; i++)
        {
            if (talkMgr.modelList[i]?.Pointer == model.Pointer)
            {
                pairIdx = i;
                break;
            }
        }

        if (pairIdx < 0)
            return;

        new PacketAmbientEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Kind = AmbientEventKind.TalkTurnSwitch,
            EntityId = pairIdx,
            BoolArg = reverse,
        }.Send();
    }

    public static void SyncOccupiedChairsFromScene()
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner)
            return;

        var entries = new List<AmbientSitData>();
        CollectOccupiedChairs(entries);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            new PacketAmbientEvent
            {
                Stage = StageOwnershipManager.CurrentStage,
                Epoch = StageOwnershipManager.CurrentEpoch,
                Kind = AmbientEventKind.SitSpawn,
                PlopIndex = entry.PlopIndex,
                NpcIdA = entry.NpcNetId,
                SubAction = entry.ChairActionType,
            }.Send();
        }
    }

    public static void OnSitNpcSpawned(ChairSitController chair, NpcController npc)
    {
        if (!NetworkManager.IsConnected || IsApplyingAmbientSync || !StageOwnershipManager.IsLocalStageOwner)
            return;

        int plopIndex = StagePlopRegistry.GetIndex(chair);
        if (plopIndex < 0 || !NpcSyncManager.TryGetNetId(npc, out int npcNetId))
            return;

        byte chairAction = npc.Nca?.StateModel != null ? (byte)npc.Nca.StateModel.CurrentChairActionType : (byte)0;
        new PacketAmbientEvent
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Kind = AmbientEventKind.SitSpawn,
            PlopIndex = plopIndex,
            NpcIdA = npcNetId,
            SubAction = chairAction,
        }.Send();
    }

    // -------------------------------------------------------------------------
    // Shared Interactive Facilities (CommonDoor, PinponDoor, Toilet, Washer, Conbini, Elevator)
    // -------------------------------------------------------------------------

    public static void BroadcastDoorOpenClose(CommonDoorController door)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.CommonDoor, idx, DoorActionOpenClose, 0, 0f, !door.IsCurrentOpen);
    }

    public static void BroadcastDoorSetLocked(CommonDoorController door, bool isLocked)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.CommonDoor, idx, DoorActionSetLocked, 0, 0f, isLocked);
    }

    public static void BroadcastAutoDoorPresence(AutoDoorController door, bool entered)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.AutoDoor, idx, entered ? AutoDoorActionEnter : AutoDoorActionExit, 0, 0f, entered);
    }

    public static void BroadcastChangingRoomCurtainState(ChangingRoomCurtainController curtain, bool isOpen, bool isPlaySound)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(curtain);
        if (idx < 0)
            return;

        SendFacilityPacket(
            FacilityKind.ChangingRoomCurtain,
            idx,
            CurtainActionSetOpen,
            0,
            0f,
            isOpen,
            boolArg2: isPlaySound);
    }

    public static void BroadcastPinponDoorState(PinponDoorController door, PinponDoorController.State state)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0)
            return;

        int npcId = 0;
        if (door.npc != null)
            NpcSyncManager.TryGetNetId(door.npc, out npcId);

        SendFacilityPacket(
            FacilityKind.PinponDoor,
            idx,
            PinponActionState,
            (int)state,
            door.animSpeed,
            door.isNoOne,
            intArg2: npcId,
            boolArg2: door.isActive);
    }

    public static void BroadcastPinponDoorRing(PinponDoorController door)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.PinponDoor, idx, PinponActionRing, 0, 0f, false);
    }

    public static void BroadcastToiletFlush(ToiletController toilet)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(toilet);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Toilet, idx, ToiletActionFlush, 0, 0f, false);
    }

    public static void BroadcastToiletPlayerBlock(ToiletController toilet, bool isBlocked)
    {
        if (!ShouldBroadcastFacility() || StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;

        int idx = StagePlopRegistry.GetIndex(toilet);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Toilet, idx, ToiletActionSetBlocked, 0, 0f, isBlocked);
    }

    public static void BroadcastWasherStart(WasherMachineController washer, int useTime, bool byNpc)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(washer);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.WasherMachine, idx, WasherActionStart, useTime, 0f, byNpc);
    }

    public static void BroadcastWasherTake(WasherMachineController washer, bool isByNpc)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(washer);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.WasherMachine, idx, WasherActionTake, 0, 0f, isByNpc);
    }

    public static void BroadcastWasherNpcReserve(WasherMachineController washer, bool reserved)
    {
        if (!ShouldBroadcastFacility() || StageOwnershipManager.ShouldSuppressLocalSimulation)
            return;

        int idx = StagePlopRegistry.GetIndex(washer);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.WasherMachine, idx, WasherActionNpcReserve, 0, 0f, reserved);
    }

    public static void BroadcastConbiniEvent(ConbiniController conbini, bool isRegiEnd)
    {
        int idx = StagePlopRegistry.GetIndex(conbini);
        if (isRegiEnd && idx >= 0)
            _remoteConbiniTokenHeld.Remove(idx);

        if (!ShouldBroadcastFacility())
            return;

        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Conbini, idx, isRegiEnd ? ConbiniActionRegiEnd : ConbiniActionEnterSound, 0, 0f, isRegiEnd);
    }

    public static void SyncLocalConbiniCustomerPresence(ConbiniController? conbini)
    {
        if (conbini == null)
            return;

        bool isReady = conbini.areaController != null
            && conbini.areaController.isInArea
            && conbini.playerBringGoodsNum > 0;

        bool prevReady = _localConbiniWaitingState.TryGetValue(conbini.Pointer, out bool prev) && prev;
        if (isReady == prevReady)
            return;

        _localConbiniWaitingState[conbini.Pointer] = isReady;

        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(conbini);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Conbini, idx, ConbiniActionCustomerPresence, 0, 0f, isReady);
    }

    public static void BroadcastConbiniCheckoutStart(ConbiniController? conbini)
    {
        if (conbini == null || !ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(conbini);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Conbini, idx, ConbiniActionCheckoutStart, 0, 0f, true);
    }

    public static void BroadcastConbiniHandOver(ConbiniController? conbini, int putGoodsNum, bool isForPlayer)
    {
        if (conbini == null || !ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(conbini);
        if (idx < 0)
            return;

        SendFacilityPacket(
            FacilityKind.Conbini,
            idx,
            ConbiniActionHandOver,
            Math.Max(1, putGoodsNum),
            0f,
            isForPlayer);
    }

    public static void OnConbiniTimeChanged(ConbiniController? conbini)
    {
        if (conbini == null)
            return;

        int idx = StagePlopRegistry.GetIndex(conbini);
        if (idx >= 0)
        {
            _remoteConbiniWaitingPeers.Remove(idx);
            _remoteConbiniTokenHeld.Remove(idx);
        }

        if (conbini.regiTargetObject != null && conbini.PutGoodsNum <= 0 && conbini.regiTargetObject.activeSelf)
            conbini.regiTargetObject.SetActive(false);

        SyncLocalConbiniCustomerPresence(conbini);
    }

    public static bool ShouldTreatConbiniRegiAsOccupied(ConbiniCallRegiAreaController? area)
    {
        if (!NetworkManager.IsConnected || area == null)
            return false;

        var conbinis = StagePlopRegistry.Conbinis;
        for (int i = 0; i < conbinis.Count; i++)
        {
            var c = conbinis[i];
            if (c == null || c.areaController == null || c.areaController.Pointer != area.Pointer)
                continue;

            if (c.PutGoodsNum > 0)
                return true;

            return HasRemoteConbiniWaitingCustomer(i);
        }

        return false;
    }

    private static bool HasRemoteConbiniWaitingCustomer(int plopIndex)
    {
        if (!_remoteConbiniWaitingPeers.TryGetValue(plopIndex, out var waiters) || waiters.Count == 0)
            return false;

        var currentStage = StageOwnershipManager.CurrentStage;
        List<ulong>? stale = null;
        foreach (ulong peerId in waiters)
        {
            if (peerId == 0 || peerId == NetworkManager.LocalPeerId
                || !NetworkManager.Peers.TryGetValue(peerId, out var peer)
                || currentStage == StageType.None
                || peer.CurrentStage != currentStage)
            {
                stale ??= new List<ulong>();
                stale.Add(peerId);
            }
        }

        if (stale != null)
        {
            for (int i = 0; i < stale.Count; i++)
                waiters.Remove(stale[i]);
            if (waiters.Count == 0)
                _remoteConbiniWaitingPeers.Remove(plopIndex);
        }

        return waiters.Count > 0;
    }

    public static void RequestElevatorOpenClose(ElevatorController elevator, bool isOpen)
    {
        SendElevatorRequest(elevator, ElevatorReqOpenClose, 0, isOpen);
    }

    public static void RequestElevatorFloor(ElevatorController elevator, int floor)
    {
        SendElevatorRequest(elevator, ElevatorReqFloor, floor, false);
    }

    public static void RequestElevatorEntranceCall(ElevatorController elevator, int floor, bool isUp)
    {
        SendElevatorRequest(elevator, ElevatorReqEntranceCall, floor, isUp);
    }

    private static void SendElevatorRequest(ElevatorController? elevator, byte action, int intArg, bool boolArg)
    {
        if (!ShouldBroadcastFacility() || elevator == null)
            return;

        ulong ownerPeer = StageOwnershipManager.CurrentOwnerPeerId;
        if (ownerPeer == 0 || ownerPeer == NetworkManager.LocalPeerId)
            return;

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Elevator, idx, action, intArg, 0f, boolArg, targetPeerId: ownerPeer);
    }

    public static void SyncElevatorStateIfChanged(ElevatorController? elevator)
    {
        if (elevator == null
            || !NetworkManager.IsConnected
            || !NetworkManager.IsHandshakeComplete
            || !StageOwnershipManager.IsLocalStageOwner
            || StageOwnershipManager.CurrentStage == StageType.None)
        {
            return;
        }

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        ulong upMask = PackBoolArray(elevator.entranceButtonUpState);
        ulong downMask = PackBoolArray(elevator.entranceButtonDownState);
        var state = elevator.CurrentElevatorState;
        var arrow = elevator.CurrentArrowState;
        int curFloor = elevator.CurrentFloor;
        int targetFloor = elevator.MoveTargetFloor;

        if (!_elevatorStates.TryGetValue(elevator.Pointer, out var tracked))
        {
            tracked = new TrackedElevatorSyncState
            {
                LastState = state,
                LastArrow = arrow,
                LastCurrentFloor = curFloor,
                LastMoveTargetFloor = targetFloor,
                LastUpMask = upMask,
                LastDownMask = downMask,
            };
            _elevatorStates[elevator.Pointer] = tracked;

            // Avoid spurious startup packet when elevator is idle in default state with empty queues
            if (state == ElevatorController.ElevatorState.StopDoorClose
                && arrow == ElevatorController.ArrowState.Stop
                && curFloor == 0
                && targetFloor == 0
                && upMask == 0
                && downMask == 0)
            {
                return;
            }
        }
        else if (tracked.LastState == state
            && tracked.LastArrow == arrow
            && tracked.LastCurrentFloor == curFloor
            && tracked.LastMoveTargetFloor == targetFloor
            && tracked.LastUpMask == upMask
            && tracked.LastDownMask == downMask)
        {
            return;
        }

        tracked.LastState = state;
        tracked.LastArrow = arrow;
        tracked.LastCurrentFloor = curFloor;
        tracked.LastMoveTargetFloor = targetFloor;
        tracked.LastUpMask = upMask;
        tracked.LastDownMask = downMask;

        new PacketElevatorState
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Data = BuildElevatorStateData(idx, elevator, upMask, downMask),
        }.Send();
    }

    public static void OnStageOwnerElevatorFixedTick(ElevatorController? elevator)
    {
        if (elevator == null
            || !NetworkManager.IsConnected
            || !NetworkManager.IsHandshakeComplete
            || !StageOwnershipManager.IsLocalStageOwner
            || StageOwnershipManager.CurrentStage == StageType.None)
        {
            return;
        }

        SyncElevatorStateIfChanged(elevator);
        PlacedObjectSyncManager.SyncElevatorObjects(elevator);

        if (elevator.CurrentElevatorState != ElevatorController.ElevatorState.Moving || elevator.elevatorBox == null)
            return;

        if (!_elevatorStates.TryGetValue(elevator.Pointer, out var tracked))
            return;

        float now = Time.unscaledTime;
        if (now < tracked.NextMovePacketTime)
            return;

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        tracked.NextMovePacketTime = now + ElevatorMoveSendIntervalSeconds;

        float boxY = elevator.elevatorBox.transform.position.y;
        float speedVal = elevator.speed != null ? elevator.speed.Current : 0f;
        float velY = 0f;
        var entrances = elevator.elevatorEntrances;
        int targetFloor = elevator.MoveTargetFloor;
        if (entrances != null && targetFloor >= 0 && targetFloor < entrances.Length && entrances[targetFloor] != null)
        {
            float targetY = entrances[targetFloor].transform.position.y;
            velY = targetY - boxY > 0f ? speedVal : -speedVal;
        }

        new PacketElevatorMove
        {
            Stage = StageOwnershipManager.CurrentStage,
            Epoch = StageOwnershipManager.CurrentEpoch,
            Sequence = ++tracked.OutMoveSequence,
            PlopIndex = idx,
            Arrow = (byte)elevator.CurrentArrowState,
            CurrentFloor = elevator.CurrentFloor,
            MoveTargetFloor = targetFloor,
            BoxY = boxY,
            VelocityY = velY,
        }.Send();
    }

    public static void UpdateReplicaElevatorFixed(ElevatorController? elevator)
    {
        if (elevator == null
            || elevator.elevatorBox == null
            || elevator.CurrentElevatorState != ElevatorController.ElevatorState.Moving)
        {
            return;
        }

        if (!_elevatorStates.TryGetValue(elevator.Pointer, out var tracked) || !tracked.HasRemoteMoveTarget)
            return;

        float extrapAge = Mathf.Clamp(Time.unscaledTime - tracked.LastMovePacketTime, 0f, 0.12f);
        float desiredY = tracked.TargetBoxY + tracked.TargetVelocityY * extrapAge;

        var entrances = elevator.elevatorEntrances;
        if (entrances != null && entrances.Length > 0)
        {
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            for (int i = 0; i < entrances.Length; i++)
            {
                if (entrances[i] == null) continue;
                float y = entrances[i].transform.position.y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            if (minY <= maxY)
                desiredY = Mathf.Clamp(desiredY, minY, maxY);
        }

        var boxTr = elevator.elevatorBox.transform;
        Vector3 boxPos = boxTr.position;
        float oldY = boxPos.y;
        float error = desiredY - oldY;
        float fixedDt = Time.fixedDeltaTime;

        float newY;
        if (Mathf.Abs(error) > 2.5f || fixedDt <= 0.0001f)
        {
            newY = desiredY;
        }
        else
        {
            float stepVel = tracked.TargetVelocityY + error * 8f;
            newY = oldY + stepVel * fixedDt;
        }

        boxPos.y = newY;
        boxTr.position = boxPos;
        PlacedObjectSyncManager.SyncElevatorObjects(elevator);

        if (entrances != null)
        {
            for (int i = 0; i < entrances.Length; i++)
            {
                var ent = entrances[i];
                if (ent != null && Mathf.Abs(ent.transform.position.y - newY) < 1.0f)
                {
                    elevator.CurrentFloor = i;
                    break;
                }
            }

            int targetFloor = elevator.MoveTargetFloor;
            if (!elevator.isSoundedBell
                && targetFloor >= 0
                && targetFloor < entrances.Length
                && entrances[targetFloor] != null
                && Mathf.Abs(entrances[targetFloor].transform.position.y - newY) <= 0.8f)
            {
                elevator.isSoundedBell = true;
                elevator.soundController?.PlayBell();
            }
        }

        if (fixedDt > 0.0001f)
        {
            float appliedVelY = (newY - oldY) / fixedDt;
            var pushVel = new Vector3(0f, appliedVelY, 0f);
            var playerTr = PlayerController.Instance?.Pca?.Transform;
            if (playerTr != null && elevator.PushBounds.Contains(playerTr.position))
                PlayerFacade.Instance?.Push(pushVel, isFixed: true);

            DroppedItemManager.Instance?.PushInElevator(elevator.PushBounds, pushVel, isFixed: true, isConstant: false);
        }
    }

    // -------------------------------------------------------------------------
    // Snapshot & Packet Listeners
    // -------------------------------------------------------------------------

    public static void SendSnapshotToPeer(ulong targetPeerId, StageType stage, uint epoch, bool allowBroadcast = false)
    {
        if ((!allowBroadcast && targetPeerId == 0) || targetPeerId == NetworkManager.LocalPeerId)
            return;

        var snapshot = new PacketAmbientSnapshot
        {
            Stage = stage,
            TargetPeerId = targetPeerId,
            Epoch = epoch,
        };

        // 1. Active cars
        foreach (var kv in _netIdToCar)
        {
            var car = kv.Value;
            if (car == null)
                continue;

            int driverNetId = 0;
            if (car.npc != null)
                NpcSyncManager.TryGetNetId(car.npc, out driverNetId);

            snapshot.Cars.Add(new AmbientCarData
            {
                CarNetId = kv.Key,
                DriverNpcNetId = driverNetId,
                Position = car.transform.position,
                Rotation = car.transform.rotation,
                DestroyDistance = car.destroyDistance,
                SpeedKmPerHour = car.MaxSpeed > 0f ? car.MaxSpeed * 3.6f : 35f,
                IsSlowDown = car.currentState == NpcCarController.State.Brake || car.currentState == NpcCarController.State.Stop,
            });
        }

        // 2. Talk pairs
        var sc = InGameManager.Instance?.CurrentStageController;
        if (sc?.talkNpcManager?.modelList != null)
        {
            var list = sc.talkNpcManager.modelList;
            for (int i = 0; i < list.Count; i++)
            {
                var tm = list[i];
                if (tm == null)
                    continue;
                NpcSyncManager.TryGetNetId(tm.Npc1, out int idA);
                NpcSyncManager.TryGetNetId(tm.Npc2, out int idB);
                snapshot.TalkPairs.Add(new AmbientTalkPairData
                {
                    PairIndex = i,
                    NpcNetIdA = idA,
                    NpcNetIdB = idB,
                    ActiveIsA = !tm.reverse,
                });
            }
        }

        // 3. Facilities state (CommonDoors + Toilets + PinponDoors + AutoDoors + Washers + Elevator)
        var doors = StagePlopRegistry.CommonDoors;
        for (int i = 0; i < doors.Count; i++)
        {
            var d = doors[i];
            if (d == null) continue;
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.CommonDoor,
                PlopIndex = i,
                StateByte = (byte)(d.currentIsActiveInteract ? 0 : 1),
                BoolArg1 = d.IsCurrentOpen,
                BoolArg2 = d.IsLocked,
            });
        }

        var toilets = StagePlopRegistry.Toilets;
        for (int i = 0; i < toilets.Count; i++)
        {
            var t = toilets[i];
            if (t == null) continue;
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.Toilet,
                PlopIndex = i,
                BoolArg1 = t.playerBlocker != null && t.playerBlocker.activeInHierarchy,
            });
        }

        var pinpons = StagePlopRegistry.PinponDoors;
        for (int i = 0; i < pinpons.Count; i++)
        {
            var p = pinpons[i];
            if (p == null) continue;
            int npcId = 0;
            if (p.npc != null) NpcSyncManager.TryGetNetId(p.npc, out npcId);
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.PinponDoor,
                PlopIndex = i,
                StateByte = (byte)p.currentState,
                BoolArg1 = p.isNoOne,
                BoolArg2 = p.isActive,
                IntArg = npcId,
                FloatArg = p.animSpeed,
            });
        }

        var autoDoors = StagePlopRegistry.AutoDoors;
        var localPlayerGo = PlayerController.Instance?.Pca?.GameObject;
        for (int i = 0; i < autoDoors.Count; i++)
        {
            var d = autoDoors[i];
            if (d == null) continue;

            float remainTime = d.closeStartRemainTime;
            float currentOpen = d.openValue != null ? d.openValue.Current : 0f;
            bool isOpen = currentOpen > 0.5f;
            bool emittedOccupant = false;

            if (localPlayerGo != null
                && d.inAreaObjectSet != null
                && d.inAreaObjectSet.Contains(localPlayerGo)
                && NetworkManager.LocalPeerId != 0)
            {
                snapshot.Facilities.Add(new FacilityStateData
                {
                    Kind = FacilityKind.AutoDoor,
                    PlopIndex = i,
                    BoolArg1 = true,
                    BoolArg2 = isOpen,
                    FloatArg = remainTime,
                    OwnerPeerId = NetworkManager.LocalPeerId,
                });
                emittedOccupant = true;
            }

            if (_remoteAutoDoorOccupants.TryGetValue(i, out var occupants) && occupants.Count > 0)
            {
                foreach (ulong occ in occupants)
                {
                    if (occ == 0 || occ == NetworkManager.LocalPeerId)
                        continue;

                    snapshot.Facilities.Add(new FacilityStateData
                    {
                        Kind = FacilityKind.AutoDoor,
                        PlopIndex = i,
                        BoolArg1 = true,
                        BoolArg2 = isOpen,
                        FloatArg = remainTime,
                        OwnerPeerId = occ,
                    });
                    emittedOccupant = true;
                }
            }

            if (!emittedOccupant && (remainTime > 0f || currentOpen > 0.01f))
            {
                snapshot.Facilities.Add(new FacilityStateData
                {
                    Kind = FacilityKind.AutoDoor,
                    PlopIndex = i,
                    BoolArg1 = false,
                    BoolArg2 = isOpen,
                    FloatArg = remainTime,
                    OwnerPeerId = 0,
                });
            }
        }

        var washers = StagePlopRegistry.Washers;
        for (int i = 0; i < washers.Count; i++)
        {
            var w = washers[i];
            if (w == null) continue;
            ulong ownerPeerId = w.IsUseByPlayer
                ? NetworkManager.LocalPeerId
                : (_remoteWasherOwners.TryGetValue(i, out ulong remoteOwner) ? remoteOwner : 0UL);
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.WasherMachine,
                PlopIndex = i,
                StateByte = (byte)w.CurrentState,
                BoolArg1 = w.IsUseByNpc,
                BoolArg2 = ownerPeerId != 0,
                IntArg = w.useTime,
                FloatArg = w.remainWashTime,
                OwnerPeerId = ownerPeerId,
            });
        }

        var curtains = StagePlopRegistry.ChangingRoomCurtains;
        for (int i = 0; i < curtains.Count; i++)
        {
            var c = curtains[i];
            if (c == null) continue;
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.ChangingRoomCurtain,
                PlopIndex = i,
                BoolArg1 = c.IsOpen,
            });
        }

        var conbinis = StagePlopRegistry.Conbinis;
        for (int i = 0; i < conbinis.Count; i++)
        {
            var c = conbinis[i];
            if (c == null) continue;

            bool hasItemsOnCounter = (c.regiTargetObject != null && c.regiTargetObject.activeSelf) || c.PutGoodsNum > 0;
            bool localWaiting = c.areaController != null && c.areaController.isInArea && c.playerBringGoodsNum > 0;
            ulong tokenHolder = _remoteConbiniTokenHeld.TryGetValue(i, out ulong holder) ? holder : 0UL;
            bool tokenExhausted = c.regiCustomerTokenPublisher != null && c.regiCustomerTokenPublisher.remainTokenCount <= 0;

            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.Conbini,
                PlopIndex = i,
                StateByte = ConbiniSnapshotCounterState,
                BoolArg1 = hasItemsOnCounter,
                BoolArg2 = tokenExhausted,
                IntArg = c.PutGoodsNum,
                OwnerPeerId = tokenHolder,
            });

            if (localWaiting && NetworkManager.LocalPeerId != 0)
            {
                snapshot.Facilities.Add(new FacilityStateData
                {
                    Kind = FacilityKind.Conbini,
                    PlopIndex = i,
                    StateByte = ConbiniActionCustomerPresence,
                    BoolArg1 = true,
                    OwnerPeerId = NetworkManager.LocalPeerId,
                });
            }

            if (_remoteConbiniWaitingPeers.TryGetValue(i, out var waiters))
            {
                foreach (ulong waiter in waiters)
                {
                    if (waiter == 0 || waiter == targetPeerId) continue;
                    snapshot.Facilities.Add(new FacilityStateData
                    {
                        Kind = FacilityKind.Conbini,
                        PlopIndex = i,
                        StateByte = ConbiniActionCustomerPresence,
                        BoolArg1 = true,
                        OwnerPeerId = waiter,
                    });
                }
            }
        }

        var elevators = StagePlopRegistry.Elevators;
        for (int i = 0; i < elevators.Count; i++)
        {
            var e = elevators[i];
            if (e == null) continue;
            snapshot.Elevators.Add(BuildElevatorStateData(
                i,
                e,
                PackBoolArray(e.entranceButtonUpState),
                PackBoolArray(e.entranceButtonDownState)));
        }

        // 4. Occupied sit benches
        CollectOccupiedChairs(snapshot.SitEntries);

        snapshot.Send();
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketAmbientSnapshot(ulong senderPeerId, PacketAmbientSnapshot packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        IsApplyingAmbientSync = true;
        IsApplyingFacilitySync = true;
        try
        {
            for (int i = 0; i < packet.Cars.Count; i++)
            {
                var c = packet.Cars[i];
                if (c.DriverNpcNetId != 0 && NpcSyncManager.TryGetNpc(c.DriverNpcNetId, out var driver) && driver != null && driver.IsAlive)
                    SpawnReplicaCar(c.CarNetId, driver, c.Position, c.Rotation, c.DestroyDistance, c.SpeedKmPerHour, c.IsSlowDown);
            }

            var talkMgr = InGameManager.Instance?.CurrentStageController?.talkNpcManager;
            if (talkMgr != null)
            {
                for (int i = 0; i < packet.TalkPairs.Count; i++)
                {
                    var tp = packet.TalkPairs[i];
                    NpcSyncManager.TryGetNpc(tp.NpcNetIdA, out var n1);
                    NpcSyncManager.TryGetNpc(tp.NpcNetIdB, out var n2);
                    if (n1 != null && n2 != null)
                        ApplyTalkPair(talkMgr, tp.PairIndex, n1, n2, !tp.ActiveIsA);
                }
            }

            for (int i = 0; i < packet.Facilities.Count; i++)
            {
                var f = packet.Facilities[i];
                if (f.Kind == FacilityKind.CommonDoor)
                {
                    var door = StagePlopRegistry.GetCommonDoor(f.PlopIndex);
                    if (door != null)
                    {
                        door.SetLocked(f.BoolArg2);
                        if (door.IsCurrentOpen != f.BoolArg1)
                            door.OpenClose();
                        door.currentIsActiveInteract = f.StateByte == 0;
                    }
                }
                else if (f.Kind == FacilityKind.Toilet)
                {
                    var toilet = StagePlopRegistry.GetToilet(f.PlopIndex);
                    if (toilet != null)
                        ApplyToiletPlayerBlock(toilet, f.BoolArg1);
                }
                else if (f.Kind == FacilityKind.PinponDoor)
                {
                    var pinpon = StagePlopRegistry.GetPinponDoor(f.PlopIndex);
                    if (pinpon != null)
                    {
                        ApplyPinponDoorState(
                            f.PlopIndex,
                            pinpon,
                            (PinponDoorController.State)f.StateByte,
                            f.IntArg,
                            f.FloatArg,
                            f.BoolArg1,
                            f.BoolArg2);
                    }
                }
                else if (f.Kind == FacilityKind.WasherMachine)
                {
                    var washer = StagePlopRegistry.GetWasher(f.PlopIndex);
                    if (washer != null)
                        ApplyWasherSnapshot(f.PlopIndex, washer, f, packet.SenderPeerId);
                }
                else if (f.Kind == FacilityKind.AutoDoor)
                {
                    var autoDoor = StagePlopRegistry.GetAutoDoor(f.PlopIndex);
                    if (autoDoor != null)
                        ApplyAutoDoorSnapshot(f.PlopIndex, autoDoor, f);
                }
                else if (f.Kind == FacilityKind.ChangingRoomCurtain)
                {
                    var curtain = StagePlopRegistry.GetChangingRoomCurtain(f.PlopIndex);
                    if (curtain != null)
                        ApplyChangingRoomCurtainState(curtain, f.BoolArg1, isPlaySound: false, snapBlend: true);
                }
                else if (f.Kind == FacilityKind.Conbini)
                {
                    var conbini = StagePlopRegistry.GetConbini(f.PlopIndex);
                    if (conbini != null)
                        ApplyConbiniSnapshot(f.PlopIndex, conbini, f);
                }
            }

            for (int i = 0; i < packet.Elevators.Count; i++)
            {
                var elData = packet.Elevators[i];
                var el = StagePlopRegistry.GetElevator(elData.PlopIndex);
                if (el != null)
                    ApplyElevatorState(el, elData, isSnapshot: true);
            }

            for (int i = 0; i < packet.SitEntries.Count; i++)
            {
                var sit = packet.SitEntries[i];
                ApplyChairOccupied(sit.PlopIndex);
            }
        }
        finally
        {
            IsApplyingFacilitySync = false;
            IsApplyingAmbientSync = false;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketAmbientEvent(ulong senderPeerId, PacketAmbientEvent packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;

        IsApplyingAmbientSync = true;
        try
        {
            switch (packet.Kind)
            {
                case AmbientEventKind.CarSpawn:
                {
                    if (packet.NpcIdA != 0 && NpcSyncManager.TryGetNpc(packet.NpcIdA, out var driver) && driver != null && driver.IsAlive)
                        SpawnReplicaCar(packet.EntityId, driver, packet.Position, packet.Rotation, packet.FloatArg1, packet.FloatArg2, false);
                    break;
                }

                case AmbientEventKind.CarDestroy:
                {
                    if (_netIdToCar.TryGetValue(packet.EntityId, out var car))
                    {
                        _netIdToCar.Remove(packet.EntityId);
                        if (car != null)
                        {
                            _carPtrToNetId.Remove(car.Pointer);
                            var carMgr = NpcCarManager.Instance;
                            if (carMgr?.CarList != null)
                                carMgr.CarList.Remove(car);
                            UnityEngine.Object.Destroy(car.gameObject);
                        }
                    }
                    break;
                }

                case AmbientEventKind.CarSlowDown:
                {
                    if (_netIdToCar.TryGetValue(packet.EntityId, out var car) && car != null)
                    {
                        car.transform.SetPositionAndRotation(packet.Position, packet.Rotation);
                        car.ChangeState((NpcCarController.State)packet.SubAction);
                    }
                    break;
                }

                case AmbientEventKind.TalkPairSpawn:
                {
                    var talkMgr = InGameManager.Instance?.CurrentStageController?.talkNpcManager;
                    if (talkMgr != null && NpcSyncManager.TryGetNpc(packet.NpcIdA, out var n1) && NpcSyncManager.TryGetNpc(packet.NpcIdB, out var n2)
                        && n1 != null && n2 != null)
                    {
                        ApplyTalkPair(talkMgr, packet.EntityId, n1, n2, reverse: false);
                    }
                    break;
                }

                case AmbientEventKind.TalkTurnSwitch:
                {
                    var talkMgr = InGameManager.Instance?.CurrentStageController?.talkNpcManager;
                    if (talkMgr?.modelList != null && packet.EntityId >= 0 && packet.EntityId < talkMgr.modelList.Count)
                    {
                        var model = talkMgr.modelList[packet.EntityId];
                        if (model != null)
                        {
                            model.reverse = packet.BoolArg;
                            model.Npc1?.Nca?.NpcAnimationManager?.SetNpcTalk(packet.BoolArg ? 1 : 2);
                            model.Npc2?.Nca?.NpcAnimationManager?.SetNpcTalk(packet.BoolArg ? 2 : 1);
                        }
                    }
                    break;
                }

                case AmbientEventKind.SitSpawn:
                {
                    ApplyChairOccupied(packet.PlopIndex);
                    break;
                }
            }
        }
        finally
        {
            IsApplyingAmbientSync = false;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketFacilityInteract(ulong senderPeerId, PacketFacilityInteract packet)
    {
        if (!NetworkManager.IsConnected || packet.Stage != StageOwnershipManager.CurrentStage)
            return;
        if (packet.SenderPeerId == NetworkManager.LocalPeerId)
            return;

        IsApplyingFacilitySync = true;
        ulong actorPeerId = packet.SenderPeerId != 0 ? packet.SenderPeerId : senderPeerId;
        try
        {
            switch (packet.Kind)
            {
                case FacilityKind.CommonDoor:
                {
                    var door = StagePlopRegistry.GetCommonDoor(packet.PlopIndex);
                    if (door == null) return;
                    if (packet.Action == DoorActionOpenClose)
                    {
                        if (door.IsCurrentOpen != packet.BoolArg)
                            door.OpenClose();
                    }
                    else if (packet.Action == DoorActionSetLocked)
                    {
                        door.SetLocked(packet.BoolArg);
                    }
                    break;
                }

                case FacilityKind.PinponDoor:
                {
                    var pinpon = StagePlopRegistry.GetPinponDoor(packet.PlopIndex);
                    if (pinpon == null) return;

                    if (packet.Action == PinponActionRing)
                    {
                        if (StageOwnershipManager.IsLocalStageOwner && pinpon.currentState == PinponDoorController.State.NoActive)
                        {
                            pinpon.ignoreByBaretaRemainTime = 0f;
                            pinpon.isJustInteract = true;
                        }
                        break;
                    }

                    ApplyPinponDoorState(
                        packet.PlopIndex,
                        pinpon,
                        (PinponDoorController.State)packet.IntArg,
                        packet.IntArg2,
                        packet.FloatArg,
                        packet.BoolArg,
                        packet.BoolArg2);
                    break;
                }

                case FacilityKind.Toilet:
                {
                    var toilet = StagePlopRegistry.GetToilet(packet.PlopIndex);
                    if (toilet == null) return;
                    if (packet.Action == ToiletActionFlush)
                        toilet.PlayFlash();
                    else if (packet.Action == ToiletActionSetBlocked)
                        ApplyToiletPlayerBlock(toilet, packet.BoolArg);
                    break;
                }

                case FacilityKind.WasherMachine:
                {
                    var washer = StagePlopRegistry.GetWasher(packet.PlopIndex);
                    if (washer == null) return;
                    if (packet.Action == WasherActionStart)
                        ApplyRemoteWasherStart(packet.PlopIndex, washer, packet.IntArg, packet.BoolArg, actorPeerId);
                    else if (packet.Action == WasherActionTake)
                        ApplyRemoteWasherTake(packet.PlopIndex, washer, packet.BoolArg, actorPeerId);
                    else if (packet.Action == WasherActionNpcReserve)
                        ApplyWasherNpcReserve(packet.PlopIndex, washer, packet.BoolArg);
                    break;
                }

                case FacilityKind.Conbini:
                {
                    var conbini = StagePlopRegistry.GetConbini(packet.PlopIndex);
                    if (conbini == null) return;
                    if (packet.Action == ConbiniActionEnterSound)
                    {
                        conbini.PlayEnterSoundIfInCondition();
                    }
                    else if (packet.Action == ConbiniActionRegiEnd)
                    {
                        _remoteConbiniTokenHeld.Remove(packet.PlopIndex);
                        conbini.OnEndConbiniRegiScan();
                    }
                    else if (packet.Action == ConbiniActionCustomerPresence)
                    {
                        ApplyRemoteConbiniCustomerPresence(packet.PlopIndex, actorPeerId, packet.BoolArg);
                    }
                    else if (packet.Action == ConbiniActionCheckoutStart)
                    {
                        ConsumeRemoteConbiniTokenIfNeeded(packet.PlopIndex, conbini, actorPeerId);
                    }
                    else if (packet.Action == ConbiniActionHandOver)
                    {
                        ApplyRemoteConbiniHandOver(packet.PlopIndex, conbini, actorPeerId, packet.IntArg);
                    }
                    break;
                }

                case FacilityKind.Elevator:
                {
                    if (!StageOwnershipManager.IsLocalStageOwner)
                        return;

                    var elevator = StagePlopRegistry.GetElevator(packet.PlopIndex);
                    if (elevator == null) return;
                    if (packet.Action == ElevatorReqOpenClose)
                        elevator.OnPressOpenClose(packet.BoolArg);
                    else if (packet.Action == ElevatorReqFloor)
                        elevator.OnPressFloor(packet.IntArg);
                    else if (packet.Action == ElevatorReqEntranceCall)
                        ApplyEntranceButtonCall(elevator, packet.IntArg, packet.BoolArg);

                    SyncElevatorStateIfChanged(elevator);
                    break;
                }

                case FacilityKind.AutoDoor:
                {
                    var autoDoor = StagePlopRegistry.GetAutoDoor(packet.PlopIndex);
                    if (autoDoor == null) return;
                    ApplyRemoteAutoDoorPresence(packet.PlopIndex, autoDoor, actorPeerId, packet.Action == AutoDoorActionEnter);
                    break;
                }

                case FacilityKind.ChangingRoomCurtain:
                {
                    var curtain = StagePlopRegistry.GetChangingRoomCurtain(packet.PlopIndex);
                    if (curtain == null) return;
                    if (packet.Action == CurtainActionSetOpen)
                        ApplyChangingRoomCurtainState(curtain, packet.BoolArg, isPlaySound: packet.BoolArg2, snapBlend: false);
                    break;
                }
            }
        }
        finally
        {
            IsApplyingFacilitySync = false;
        }
    }

    private static void ApplyChangingRoomCurtainState(
        ChangingRoomCurtainController curtain,
        bool isOpen,
        bool isPlaySound,
        bool snapBlend)
    {
        curtain.SetOpen(isOpen, isPlaySound);

        if (snapBlend)
        {
            float target = isOpen ? 0f : 100f;
            if (curtain.closeBlend != null)
            {
                curtain.closeBlend.Current = target;
                curtain.closeBlend.Target = target;
            }
            curtain.mesh?.SetBlendShapeWeight(0, target);
        }
    }

    private static void ApplyToiletPlayerBlock(ToiletController toilet, bool isBlocked)
    {
        toilet.ActiveBlockPlayer(isActive: isBlocked, isForce: true);
        var door = toilet.commonDoorController;
        if (door != null)
            door.currentIsActiveInteract = !isBlocked;
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketElevatorState(ulong senderPeerId, PacketElevatorState packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (packet.SenderPeerId == NetworkManager.LocalPeerId || StageOwnershipManager.IsLocalStageOwner)
            return;

        var elevator = StagePlopRegistry.GetElevator(packet.Data.PlopIndex);
        if (elevator == null)
            return;

        bool prevApplying = IsApplyingFacilitySync;
        IsApplyingFacilitySync = true;
        try
        {
            ApplyElevatorState(elevator, packet.Data, isSnapshot: false);
        }
        finally
        {
            IsApplyingFacilitySync = prevApplying;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketElevatorMove(ulong senderPeerId, PacketElevatorMove packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (packet.SenderPeerId == NetworkManager.LocalPeerId || StageOwnershipManager.IsLocalStageOwner)
            return;

        var elevator = StagePlopRegistry.GetElevator(packet.PlopIndex);
        if (elevator == null)
            return;

        var tracked = GetOrCreateTrackedElevatorState(elevator);
        if ((int)(packet.Sequence - tracked.InMoveSequence) <= 0 && tracked.InMoveSequence != 0)
            return;

        tracked.InMoveSequence = packet.Sequence;
        tracked.TargetBoxY = packet.BoxY;
        tracked.TargetVelocityY = packet.VelocityY;
        tracked.HasRemoteMoveTarget = true;
        tracked.LastMovePacketTime = Time.unscaledTime;

        elevator.CurrentArrowState = (ElevatorController.ArrowState)packet.Arrow;
        elevator.CurrentFloor = packet.CurrentFloor;
        elevator.MoveTargetFloor = packet.MoveTargetFloor;
    }

    private static TrackedElevatorSyncState GetOrCreateTrackedElevatorState(ElevatorController elevator)
    {
        if (!_elevatorStates.TryGetValue(elevator.Pointer, out var tracked))
        {
            tracked = new TrackedElevatorSyncState();
            _elevatorStates[elevator.Pointer] = tracked;
        }
        return tracked;
    }

    private static ElevatorStateData BuildElevatorStateData(
        int plopIndex,
        ElevatorController elevator,
        ulong upMask,
        ulong downMask)
    {
        return new ElevatorStateData
        {
            PlopIndex = plopIndex,
            State = (byte)elevator.CurrentElevatorState,
            Arrow = (byte)elevator.CurrentArrowState,
            CurrentFloor = elevator.CurrentFloor,
            MoveTargetFloor = elevator.MoveTargetFloor,
            BoxY = elevator.elevatorBox != null ? elevator.elevatorBox.transform.position.y : 0f,
            OpenExtendRemainTime = elevator.openExtendRemainTime,
            UpMask = upMask,
            DownMask = downMask,
        };
    }

    private static ulong PackBoolArray(Il2CppStructArray<bool>? arr)
    {
        if (arr == null)
            return 0UL;

        ulong mask = 0UL;
        int len = Mathf.Min(arr.Length, 64);
        for (int i = 0; i < len; i++)
        {
            if (arr[i])
                mask |= 1UL << i;
        }
        return mask;
    }

    private static void ApplyButtonMasks(ElevatorController elevator, ulong upMask, ulong downMask)
    {
        var upArr = elevator.entranceButtonUpState;
        if (upArr != null)
        {
            int len = Mathf.Min(upArr.Length, 64);
            for (int i = 0; i < len; i++)
                upArr[i] = (upMask & (1UL << i)) != 0;
        }

        var downArr = elevator.entranceButtonDownState;
        if (downArr != null)
        {
            int len = Mathf.Min(downArr.Length, 64);
            for (int i = 0; i < len; i++)
                downArr[i] = (downMask & (1UL << i)) != 0;
        }
    }

    private static void ApplyEntranceButtonCall(ElevatorController elevator, int floor, bool isUp)
    {
        var arr = isUp ? elevator.entranceButtonUpState : elevator.entranceButtonDownState;
        if (arr == null || floor < 0 || floor >= arr.Length)
            return;

        arr[floor] = true;
    }

    private static void ApplyElevatorState(ElevatorController elevator, ElevatorStateData data, bool isSnapshot)
    {
        var prevState = elevator.CurrentElevatorState;
        int prevFloor = elevator.CurrentFloor;
        var nextState = (ElevatorController.ElevatorState)data.State;

        ApplyButtonMasks(elevator, data.UpMask, data.DownMask);

        elevator.CurrentArrowState = (ElevatorController.ArrowState)data.Arrow;
        elevator.CurrentFloor = data.CurrentFloor;
        elevator.MoveTargetFloor = data.MoveTargetFloor;
        elevator.openExtendRemainTime = data.OpenExtendRemainTime;
        elevator.CurrentElevatorState = nextState;

        var tracked = GetOrCreateTrackedElevatorState(elevator);
        tracked.LastState = nextState;
        tracked.LastArrow = elevator.CurrentArrowState;
        tracked.LastCurrentFloor = data.CurrentFloor;
        tracked.LastMoveTargetFloor = data.MoveTargetFloor;
        tracked.LastUpMask = data.UpMask;
        tracked.LastDownMask = data.DownMask;
        tracked.TargetBoxY = data.BoxY;
        tracked.HasRemoteMoveTarget = true;
        tracked.LastMovePacketTime = Time.unscaledTime;
        if (nextState != ElevatorController.ElevatorState.Moving)
            tracked.TargetVelocityY = 0f;

        if (elevator.elevatorBox != null && (isSnapshot || nextState != ElevatorController.ElevatorState.Moving))
        {
            var boxTr = elevator.elevatorBox.transform;
            Vector3 boxPos = boxTr.position;
            float deltaY = data.BoxY - boxPos.y;
            if (Mathf.Abs(deltaY) > 0.002f)
            {
                boxPos.y = data.BoxY;
                boxTr.position = boxPos;
                PlacedObjectSyncManager.SyncElevatorObjects(elevator);
                DroppedItemManager.Instance?.PushInElevator(
                    elevator.PushBounds,
                    new Vector3(0f, deltaY, 0f),
                    isFixed: false,
                    isConstant: true);

                if (!isSnapshot && Mathf.Abs(deltaY) < 2.5f)
                {
                    var playerTr = PlayerController.Instance?.Pca?.Transform;
                    if (playerTr != null && elevator.PushBounds.Contains(playerTr.position))
                    {
                        var ctrl = PlayerController.Instance;
                        if (ctrl != null)
                        {
                            Vector3 p = playerTr.position;
                            p.y += deltaY;
                            playerTr.position = p;
                        }
                    }
                }
            }
        }

        bool doorShouldBeOpen = nextState == ElevatorController.ElevatorState.DoorOpening
            || nextState == ElevatorController.ElevatorState.StopDoorOpen;

        if (isSnapshot)
        {
            SetElevatorDoorsOpen(elevator, data.CurrentFloor, doorShouldBeOpen, closeAllOthers: true);
            if (elevator.soundController?.moveVolume != null)
                elevator.soundController.moveVolume.Target = nextState == ElevatorController.ElevatorState.Moving ? 1f : 0f;
            if (elevator.speed != null)
                elevator.speed.Current = nextState == ElevatorController.ElevatorState.Moving ? 0.8f : 0f;
            return;
        }

        if (nextState == prevState && prevFloor == data.CurrentFloor)
            return;

        switch (nextState)
        {
            case ElevatorController.ElevatorState.Moving:
                elevator.isSoundedBell = false;
                if (elevator.speed != null)
                    elevator.speed.Current = 0f;
                elevator.soundController?.PlayMove();
                break;

            case ElevatorController.ElevatorState.DoorOpening:
                SetElevatorDoorsOpen(elevator, data.CurrentFloor, isOpen: true, closeAllOthers: true);
                elevator.soundController?.OnOpenDoor();
                if (StageOwnershipManager.CurrentStage == StageType.Mansion && MissionStopElevatorNaked.Instance != null)
                    MissionStopElevatorNaked.Instance.IsJustOpenElevatorEntranceFloor = elevator.CurrentFloor;
                break;

            case ElevatorController.ElevatorState.StopDoorOpen:
                SetElevatorDoorsOpen(elevator, data.CurrentFloor, isOpen: true, closeAllOthers: prevFloor != data.CurrentFloor);
                break;

            case ElevatorController.ElevatorState.DoorClosing:
                SetElevatorDoorsOpen(elevator, data.CurrentFloor, isOpen: false, closeAllOthers: prevFloor != data.CurrentFloor);
                elevator.soundController?.OnCloseDoor();
                break;

            case ElevatorController.ElevatorState.StopDoorClose:
                SetElevatorDoorsOpen(elevator, data.CurrentFloor, isOpen: false, closeAllOthers: prevFloor != data.CurrentFloor);
                if (elevator.speed != null)
                    elevator.speed.Current = 0f;
                if (elevator.soundController?.moveVolume != null)
                    elevator.soundController.moveVolume.Target = 0f;
                break;
        }
    }

    private static void SetElevatorDoorsOpen(
        ElevatorController elevator,
        int floor,
        bool isOpen,
        bool closeAllOthers)
    {
        if (elevator.elevatorBox != null)
        {
            if (isOpen)
                elevator.elevatorBox.OpenDoor();
            else
                elevator.elevatorBox.CloseDoor();
        }

        var entrances = elevator.elevatorEntrances;
        if (entrances == null)
            return;

        for (int i = 0; i < entrances.Length; i++)
        {
            var ent = entrances[i];
            if (ent == null) continue;
            if (i == floor)
            {
                if (isOpen)
                    ent.OpenDoor();
                else
                    ent.CloseDoor();
            }
            else if (closeAllOthers)
            {
                ent.CloseDoor();
            }
        }
    }

    private static void SpawnReplicaCar(
        int carNetId,
        NpcController? driverNpc,
        Vector3 position,
        Quaternion rotation,
        float destroyDistance,
        float speedKmPerHour,
        bool isSlowDown)
    {
        if (driverNpc == null || !driverNpc.IsAlive)
            return;

        if (_netIdToCar.ContainsKey(carNetId))
            return;

        var carMgr = NpcCarManager.Instance;
        if (carMgr == null || carMgr.carPrefab == null)
            return;

        var carGo = UnityEngine.Object.Instantiate(carMgr.carPrefab, carMgr.transform);
        carGo.transform.SetPositionAndRotation(position, rotation);
        var car = carGo.GetComponent<NpcCarController>();
        if (car == null)
        {
            UnityEngine.Object.Destroy(carGo);
            return;
        }

        if (carMgr.CarList == null)
            carMgr.CarList = new Il2CppSystem.Collections.Generic.List<NpcCarController>();
        carMgr.CarList.Add(car);

        Action<NpcCarController> onDestroy = (c) =>
        {
            if (carMgr != null && carMgr.CarList != null)
                carMgr.CarList.Remove(c);
        };
        car.Initialize(destroyDistance, speedKmPerHour, driverNpc, onDestroy);
        if (isSlowDown)
            car.ChangeState(NpcCarController.State.Brake);

        _netIdToCar[carNetId] = car;
        _carPtrToNetId[car.Pointer] = carNetId;
        if (carNetId >= _nextCarNetId)
            _nextCarNetId = carNetId + 1;
    }

    private static void CollectOccupiedChairs(List<AmbientSitData> output)
    {
        var chairs = StagePlopRegistry.Chairs;
        if (chairs.Count == 0)
            return;

        var existList = NpcManager.Instance?.ExistNpcList;
        for (int i = 0; i < chairs.Count; i++)
        {
            var chair = chairs[i];
            if (chair == null || chair.remainTokenCount > 0)
                continue;

            int matchedNpcId = 0;
            byte chairAction = 0;
            if (existList != null)
            {
                Vector3 chairPos = chair.transform.position;
                float bestDistSqr = 4f; // 2m threshold around bench seat
                for (int j = 0; j < existList.Count; j++)
                {
                    var npc = existList[j];
                    if (npc == null || !npc.IsAlive || npc.Transform == null)
                        continue;

                    var sm = npc.Nca?.StateModel;
                    if (sm == null)
                        continue;

                    bool isSitNpc = sm.IsSit
                        || (sm.CurrentFixedType >= NpcStateModel.FixedType.SitWork
                            && sm.CurrentFixedType <= NpcStateModel.FixedType.SitSumaho);
                    if (!isSitNpc)
                        continue;

                    float distSqr = (npc.Transform.position - chairPos).sqrMagnitude;
                    if (distSqr < bestDistSqr && NpcSyncManager.TryGetNetId(npc, out int npcId))
                    {
                        bestDistSqr = distSqr;
                        matchedNpcId = npcId;
                        chairAction = (byte)sm.CurrentChairActionType;
                    }
                }
            }

            output.Add(new AmbientSitData
            {
                PlopIndex = i,
                NpcNetId = matchedNpcId,
                ChairActionType = chairAction,
            });
        }
    }

    private static void ApplyChairOccupied(int plopIndex)
    {
        var chair = StagePlopRegistry.GetChair(plopIndex);
        if (chair == null)
            return;

        chair.remainTokenCount = 0;

        var floorDict = SitNpcManager.Instance?.nonRouteTargetedChairFloorDict;
        if (floorDict != null)
        {
            foreach (var list in floorDict.Values)
                list?.Remove(chair);
        }
    }

    private static void ApplyTalkPair(TalkNpcManager talkMgr, int pairIdx, NpcController npc1, NpcController npc2, bool reverse)
    {
        if (talkMgr.modelList == null)
            talkMgr.modelList = new Il2CppSystem.Collections.Generic.List<TalkNpcManager.TalkModel>();

        var model = new TalkNpcManager.TalkModel
        {
            Npc1 = npc1,
            Npc2 = npc2,
            reverse = reverse,
            intervalTime = 0.5f,
        };
        while (talkMgr.modelList.Count <= pairIdx)
            talkMgr.modelList.Add(null);
        talkMgr.modelList[pairIdx] = model;

        var h1 = npc1.Nca?.AvatarComponent?.Head;
        var h2 = npc2.Nca?.AvatarComponent?.Head;
        if (h2 != null)
            npc1.Nca?.LookAtController?.EnableLookAt(LookAtController.LookAtLayer.NpcTalkTarget, h2, true);
        if (h1 != null)
            npc2.Nca?.LookAtController?.EnableLookAt(LookAtController.LookAtLayer.NpcTalkTarget, h1, true);
    }

    public static bool IsWasherOccupiedByRemotePlayer(WasherMachineController? washer)
    {
        if (!NetworkManager.IsConnected || washer == null)
            return false;

        int idx = StagePlopRegistry.GetIndex(washer);
        if (idx < 0)
            return false;

        return _remoteWasherOwners.TryGetValue(idx, out ulong ownerPeerId)
            && ownerPeerId != 0
            && ownerPeerId != NetworkManager.LocalPeerId;
    }

    public static void ApplyPendingSnapshotWashTimeIfAny(WasherMachineController? washer)
    {
        if (washer == null)
            return;

        if (_pendingSnapshotWashTimes.TryGetValue(washer.Pointer, out float remaining))
        {
            _pendingSnapshotWashTimes.Remove(washer.Pointer);
            washer.remainWashTime = remaining;
        }
    }

    public static void OnWasherCleared(WasherMachineController? washer)
    {
        if (washer == null)
            return;

        _pendingSnapshotWashTimes.Remove(washer.Pointer);

        int idx = StagePlopRegistry.GetIndex(washer);
        if (idx >= 0 && _remoteWasherOwners.Remove(idx) && !StageOwnershipManager.ShouldSuppressLocalSimulation)
            EnsureWasherInNpcTargetList(washer);
    }

    public static bool HasRemoteAutoDoorOccupant(AutoDoorController? door)
    {
        if (!NetworkManager.IsConnected || door == null || _remoteAutoDoorOccupants.Count == 0)
            return false;

        int idx = StagePlopRegistry.GetIndex(door);
        if (idx < 0 || !_remoteAutoDoorOccupants.TryGetValue(idx, out var occupants) || occupants.Count == 0)
            return false;

        var currentStage = StageOwnershipManager.CurrentStage;
        List<ulong>? stale = null;
        foreach (ulong peerId in occupants)
        {
            if (peerId == 0 || peerId == NetworkManager.LocalPeerId
                || !NetworkManager.Peers.TryGetValue(peerId, out var peer)
                || currentStage == StageType.None
                || peer.CurrentStage != currentStage)
            {
                stale ??= new List<ulong>();
                stale.Add(peerId);
            }
        }

        if (stale != null)
        {
            for (int i = 0; i < stale.Count; i++)
                occupants.Remove(stale[i]);
            if (occupants.Count == 0)
                _remoteAutoDoorOccupants.Remove(idx);
        }

        return occupants.Count > 0;
    }

    public static void OnPeerLeftCurrentStage(ulong peerId)
    {
        if (peerId == 0 || peerId == NetworkManager.LocalPeerId)
            return;

        if (_remoteAutoDoorOccupants.Count > 0)
        {
            List<int>? emptyDoors = null;
            foreach (var kv in _remoteAutoDoorOccupants)
            {
                if (kv.Value.Remove(peerId) && kv.Value.Count == 0)
                {
                    emptyDoors ??= new List<int>();
                    emptyDoors.Add(kv.Key);
                }
            }

            if (emptyDoors != null)
            {
                for (int i = 0; i < emptyDoors.Count; i++)
                    _remoteAutoDoorOccupants.Remove(emptyDoors[i]);
            }
        }

        if (_remoteConbiniWaitingPeers.Count > 0)
        {
            List<int>? emptyConbinis = null;
            foreach (var kv in _remoteConbiniWaitingPeers)
            {
                if (kv.Value.Remove(peerId) && kv.Value.Count == 0)
                {
                    emptyConbinis ??= new List<int>();
                    emptyConbinis.Add(kv.Key);
                }
            }

            if (emptyConbinis != null)
            {
                for (int i = 0; i < emptyConbinis.Count; i++)
                    _remoteConbiniWaitingPeers.Remove(emptyConbinis[i]);
            }
        }

        if (_remoteConbiniTokenHeld.Count > 0)
        {
            List<int>? heldIndices = null;
            foreach (var kv in _remoteConbiniTokenHeld)
            {
                if (kv.Value == peerId)
                {
                    heldIndices ??= new List<int>();
                    heldIndices.Add(kv.Key);
                }
            }

            if (heldIndices != null)
            {
                for (int i = 0; i < heldIndices.Count; i++)
                {
                    int idx = heldIndices[i];
                    _remoteConbiniTokenHeld.Remove(idx);
                    var conbini = StagePlopRegistry.GetConbini(idx);
                    if (conbini != null && conbini.PutGoodsNum <= 0 && conbini.regiCustomerTokenPublisher != null)
                    {
                        var pub = conbini.regiCustomerTokenPublisher;
                        pub.remainTokenCount = Math.Min(pub.maxNum, pub.remainTokenCount + 1);
                    }
                }
            }
        }

        if (_remoteWasherOwners.Count == 0)
            return;

        var ownedWasherIndices = new List<int>();
        foreach (var kv in _remoteWasherOwners)
        {
            if (kv.Value == peerId)
                ownedWasherIndices.Add(kv.Key);
        }

        for (int i = 0; i < ownedWasherIndices.Count; i++)
        {
            int idx = ownedWasherIndices[i];
            _remoteWasherOwners.Remove(idx);

            var washer = StagePlopRegistry.GetWasher(idx);
            if (washer == null)
                continue;

            ResetRemoteWasherToIdle(washer);
            if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
                EnsureWasherInNpcTargetList(washer);
        }
    }

    private static void ApplyRemoteAutoDoorPresence(int plopIndex, AutoDoorController door, ulong senderPeerId, bool entered)
    {
        if (senderPeerId == 0 || senderPeerId == NetworkManager.LocalPeerId)
            return;

        if (entered)
        {
            if (!_remoteAutoDoorOccupants.TryGetValue(plopIndex, out var occupants))
            {
                occupants = new HashSet<ulong>();
                _remoteAutoDoorOccupants[plopIndex] = occupants;
            }
            occupants.Add(senderPeerId);
            door.closeStartRemainTime = 5.0f;
            return;
        }

        if (_remoteAutoDoorOccupants.TryGetValue(plopIndex, out var existing))
        {
            existing.Remove(senderPeerId);
            if (existing.Count == 0)
                _remoteAutoDoorOccupants.Remove(plopIndex);
        }
    }

    private static void ApplyAutoDoorSnapshot(int plopIndex, AutoDoorController door, FacilityStateData f)
    {
        if (f.BoolArg1 && f.OwnerPeerId != 0 && f.OwnerPeerId != NetworkManager.LocalPeerId)
        {
            if (!_remoteAutoDoorOccupants.TryGetValue(plopIndex, out var occupants))
            {
                occupants = new HashSet<ulong>();
                _remoteAutoDoorOccupants[plopIndex] = occupants;
            }
            occupants.Add(f.OwnerPeerId);
            door.closeStartRemainTime = Math.Max(door.closeStartRemainTime, 5.0f);
        }
        else if (f.FloatArg > 0f)
        {
            door.closeStartRemainTime = Math.Max(door.closeStartRemainTime, f.FloatArg);
        }

        if (f.BoolArg2 && door.openValue != null && door.openValue.Current < 0.5f)
            door.openValue.Current = 1.0f;
    }

    private static void ApplyRemoteConbiniCustomerPresence(int plopIndex, ulong peerId, bool entered)
    {
        if (peerId == 0 || peerId == NetworkManager.LocalPeerId)
            return;

        if (entered)
        {
            if (!_remoteConbiniWaitingPeers.TryGetValue(plopIndex, out var waiters))
            {
                waiters = new HashSet<ulong>();
                _remoteConbiniWaitingPeers[plopIndex] = waiters;
            }
            waiters.Add(peerId);
            return;
        }

        if (_remoteConbiniWaitingPeers.TryGetValue(plopIndex, out var existing))
        {
            existing.Remove(peerId);
            if (existing.Count == 0)
                _remoteConbiniWaitingPeers.Remove(plopIndex);
        }
    }

    private static void ConsumeRemoteConbiniTokenIfNeeded(int plopIndex, ConbiniController conbini, ulong actorPeerId)
    {
        if (_remoteConbiniTokenHeld.ContainsKey(plopIndex))
            return;

        _remoteConbiniTokenHeld[plopIndex] = actorPeerId;
        var tokenPub = conbini.regiCustomerTokenPublisher;
        if (tokenPub != null && tokenPub.remainTokenCount > 0)
            tokenPub.remainTokenCount--;
    }

    private static void ApplyRemoteConbiniHandOver(int plopIndex, ConbiniController conbini, ulong actorPeerId, int putGoodsNum)
    {
        ConsumeRemoteConbiniTokenIfNeeded(plopIndex, conbini, actorPeerId);

        conbini.PutGoodsNum = Math.Max(1, putGoodsNum);
        conbini.isForPlayer = false;
        if (conbini.regiTargetObject != null)
            conbini.regiTargetObject.SetActive(true);
    }

    private static void ApplyConbiniSnapshot(int plopIndex, ConbiniController conbini, FacilityStateData f)
    {
        if (f.StateByte == ConbiniActionCustomerPresence)
        {
            ApplyRemoteConbiniCustomerPresence(plopIndex, f.OwnerPeerId, f.BoolArg1);
            return;
        }

        bool hasItems = f.BoolArg1;
        conbini.PutGoodsNum = hasItems ? Math.Max(1, f.IntArg) : 0;
        if (!hasItems)
            conbini.isForPlayer = false;
        if (conbini.regiTargetObject != null)
            conbini.regiTargetObject.SetActive(hasItems);

        if (f.BoolArg2)
        {
            if (conbini.regiCustomerTokenPublisher != null)
                conbini.regiCustomerTokenPublisher.remainTokenCount = 0;
            if (f.OwnerPeerId != 0 && f.OwnerPeerId != NetworkManager.LocalPeerId)
                _remoteConbiniTokenHeld[plopIndex] = f.OwnerPeerId;
            else
                _remoteConbiniTokenHeld.Remove(plopIndex);
        }
        else
        {
            _remoteConbiniTokenHeld.Remove(plopIndex);
        }
    }

    public static PinponDoorController? FindPinponDoorForNpc(NpcController? npc)
    {
        if (npc == null)
            return null;

        var pinpons = StagePlopRegistry.PinponDoors;
        for (int i = 0; i < pinpons.Count; i++)
        {
            var p = pinpons[i];
            if (p != null && p.npc != null && p.npc.Pointer == npc.Pointer)
                return p;
        }

        return null;
    }

    public static void NotifyPinponNpcCaught(NpcController? npc, bool clearCooldown, bool keepDoorOpen)
    {
        var door = FindPinponDoorForNpc(npc);
        if (door == null)
            return;

        if (keepDoorOpen && door.currentState == PinponDoorController.State.OpenDoor)
            door.isMaxStrangeness = true;

        if (clearCooldown)
            door.ignoreByBaretaRemainTime = 0f;
    }

    public static void OnStageOwnershipPromoted()
    {
        var pinpons = StagePlopRegistry.PinponDoors;
        for (int i = 0; i < pinpons.Count; i++)
        {
            var p = pinpons[i];
            if (p == null)
                continue;

            if (p.npc != null && !p.npc.IsAlive)
                p.npc = null;

            if (p.npc != null)
            {
                bool snapTransform = p.currentState == PinponDoorController.State.NoActive
                    || p.currentState == PinponDoorController.State.Wait;
                EnsurePinponNpcPlaced(p, p.npc, snapTransform);
            }

            float resolvedSpeed = p.animSpeed > 0.01f ? p.animSpeed : 1.0f;
            switch (p.currentState)
            {
                case PinponDoorController.State.OpenDoor:
                    p.animSpeed = resolvedSpeed;
                    if (p.startOpenRemainTime <= 0f)
                        p.startOpenRemainTime = 4.0f / resolvedSpeed;
                    if (p.npc?.Nca?.StateModel?.CurrentState == NpcStateModel.State.FoundStranger)
                        p.isMaxStrangeness = true;
                    p.ignoreByBaretaRemainTime = 0f;
                    break;

                case PinponDoorController.State.CloseDoor:
                    p.animSpeed = resolvedSpeed;
                    if (p.startCloseRemainTime <= 0f)
                        p.startCloseRemainTime = 1.2f / resolvedSpeed;
                    break;

                case PinponDoorController.State.Wait:
                    if (p.waitRemainTime <= 0f)
                        p.waitRemainTime = 0.5f;
                    break;

                case PinponDoorController.State.NoActive:
                    p.ignoreByBaretaRemainTime = 0f;
                    p.isMaxStrangeness = false;
                    if (p.npc != null)
                        ResetPinponNpcState(p.npc, isHide: true, isSkipStrangeness: true, resetPinponTriggers: true, resetStrangeness: true, rebindAnimator: true);
                    break;
            }
        }
    }

    public static void OnPinponDoorBeforeOpen(PinponDoorController pinpon)
    {
        if (pinpon == null)
            return;

        pinpon.isMaxStrangeness = false;

        if (pinpon.npc == null || !pinpon.npc.IsAlive)
            return;

        EnsurePinponNpcPlaced(pinpon, pinpon.npc, snapRotation: true);
        SetPinponNpcVisualActive(pinpon.npc, active: true);
        ResetPinponNpcState(pinpon.npc, isHide: false, isSkipStrangeness: false, resetPinponTriggers: true, resetStrangeness: true, rebindAnimator: true);
    }

    public static void OnPinponDoorOpened(PinponDoorController pinpon)
    {
        if (pinpon == null || pinpon.npc == null || !pinpon.npc.IsAlive)
            return;

        EnsurePinponNpcPlaced(pinpon, pinpon.npc, snapRotation: true);
        SetPinponNpcVisualActive(pinpon.npc, active: true);
        var sm = pinpon.npc.Nca?.StateModel;
        if (sm != null)
        {
            sm.IsHidePinponNpc = false;
            sm.IsSkipRiseStrangenessPinponNpc = false;
        }
    }

    public static void OnPinponDoorClosedToNoActive(PinponDoorController pinpon)
    {
        if (pinpon == null)
            return;

        pinpon.isMaxStrangeness = false;

        if (pinpon.npc == null || !pinpon.npc.IsAlive)
            return;

        EnsurePinponNpcPlaced(pinpon, pinpon.npc, snapRotation: true);
        ResetPinponNpcState(pinpon.npc, isHide: true, isSkipStrangeness: true, resetPinponTriggers: true, resetStrangeness: true, rebindAnimator: true);
        SetPinponNpcVisualActive(pinpon.npc, active: false);
    }

    public static void OnReplicaNpcSpawned(int netId, NpcController npc)
    {
        if (netId == 0 || npc == null || !_pendingPinponNpcLinks.Remove(netId, out int plopIndex))
            return;

        var pinpon = StagePlopRegistry.GetPinponDoor(plopIndex);
        if (pinpon == null)
            return;

        pinpon.npc = npc;
        EnsurePinponNpcPlaced(pinpon, npc, snapRotation: true);
        ApplyPinponDoorNpcPresentation(pinpon, pinpon.currentState, npc, forceTriggerOpen: pinpon.currentState == PinponDoorController.State.OpenDoor);
    }

    private static void ApplyPinponDoorState(
        int plopIndex,
        PinponDoorController pinpon,
        PinponDoorController.State nextState,
        int npcNetId,
        float animSpeed,
        bool isNoOne,
        bool isActive)
    {
        var prevState = pinpon.currentState;
        float resolvedSpeed = animSpeed > 0.01f ? animSpeed : (pinpon.animSpeed > 0.01f ? pinpon.animSpeed : 1.0f);

        pinpon.isNoOne = isNoOne;
        pinpon.animSpeed = resolvedSpeed;
        pinpon.isActive = isActive || nextState != PinponDoorController.State.NoActive;
        pinpon.currentState = nextState;

        if (npcNetId != 0)
        {
            if (NpcSyncManager.TryGetNpc(npcNetId, out var resolvedNpc) && resolvedNpc != null && resolvedNpc.IsAlive)
            {
                pinpon.npc = resolvedNpc;
                _pendingPinponNpcLinks.Remove(npcNetId);
            }
            else
            {
                RemovePendingLinksForDoor(plopIndex);
                _pendingPinponNpcLinks[npcNetId] = plopIndex;
            }
        }

        if (pinpon.npc != null && !pinpon.npc.IsAlive)
            pinpon.npc = null;

        if (pinpon.animator != null)
        {
            pinpon.animator.speed = resolvedSpeed;
            pinpon.animator.SetBool(PinponDoorController.IsOpen, nextState == PinponDoorController.State.OpenDoor);
        }

        if (nextState == PinponDoorController.State.NoActive)
        {
            pinpon.isDuringPinponMission = false;
            pinpon.isMaxStrangeness = false;
            pinpon.ignoreByBaretaRemainTime = 0f;
        }

        if (pinpon.npc != null)
        {
            ApplyPinponDoorNpcPresentation(pinpon, nextState, pinpon.npc, forceTriggerOpen: nextState == PinponDoorController.State.OpenDoor && prevState != PinponDoorController.State.OpenDoor, triggerClose: nextState == PinponDoorController.State.CloseDoor && prevState != PinponDoorController.State.CloseDoor);
        }
        else if (nextState == PinponDoorController.State.OpenDoor)
        {
            Plugin.Log.LogWarning($"[AmbientSyncManager] PinponDoor[{plopIndex}] entered OpenDoor without resolved NPC (npcNetId={npcNetId})");
        }
    }

    private static void ApplyPinponDoorNpcPresentation(
        PinponDoorController pinpon,
        PinponDoorController.State state,
        NpcController npc,
        bool forceTriggerOpen = false,
        bool triggerClose = false)
    {
        if (npc == null || !npc.IsAlive)
            return;

        float resolvedSpeed = pinpon.animSpeed > 0.01f ? pinpon.animSpeed : 1.0f;

        if (state == PinponDoorController.State.OpenDoor)
        {
            if (forceTriggerOpen)
            {
                EnsurePinponNpcPlaced(pinpon, npc, snapRotation: true);
                SetPinponNpcVisualActive(npc, active: true);
                ResetPinponNpcState(npc, isHide: false, isSkipStrangeness: false, resetPinponTriggers: true, resetStrangeness: true, rebindAnimator: true);
                npc.FirePinponAction(true, resolvedSpeed, pinpon.isMirror);
            }
            else
            {
                EnsurePinponNpcPlaced(pinpon, npc, snapRotation: false);
                var sm = npc.Nca?.StateModel;
                if (sm != null)
                {
                    sm.IsHidePinponNpc = false;
                    sm.IsSkipRiseStrangenessPinponNpc = false;
                }
                SetPinponNpcVisualActive(npc, active: true);
            }
            return;
        }

        if (state == PinponDoorController.State.CloseDoor)
        {
            EnsurePinponNpcPlaced(pinpon, npc, snapRotation: false);
            var sm = npc.Nca?.StateModel;
            if (sm != null)
                sm.IsHidePinponNpc = false;
            if (triggerClose)
            {
                ResetPinponNpcState(npc, isHide: false, isSkipStrangeness: true, resetPinponTriggers: true, resetStrangeness: false);
                SetPinponNpcVisualActive(npc, active: true);
                npc.FirePinponAction(false, resolvedSpeed, pinpon.isMirror);
            }
            return;
        }

        EnsurePinponNpcPlaced(pinpon, npc, snapRotation: true);
        ResetPinponNpcState(npc, isHide: true, isSkipStrangeness: true, resetPinponTriggers: true, resetStrangeness: true, rebindAnimator: true);
        SetPinponNpcVisualActive(npc, active: false);
    }

    internal static void KeepPinponNpcPlaced(PinponDoorController pinpon, NpcController npc, bool snapRotation)
    {
        EnsurePinponNpcPlaced(pinpon, npc, snapRotation);
    }

    private static void EnsurePinponNpcPlaced(PinponDoorController pinpon, NpcController npc, bool snapRotation)
    {
        var tr = npc.Transform;
        if (tr == null)
            return;

        // Ensure fixed Pinpon NPCs never retain an enabled NavMeshAgent that snaps them outside.
        NpcSyncManager.DisableNavAgentSafely(npc.Nca?.NavAgent);

        // Keep FixedType.Pinpon NPCs under NpcManager.Instance.transform (never under pinpon.npcParent)
        // so local OutRangeCuller/ObjectCuller deactivation of distant buildings does not trigger
        // NpcManager.OnUpdate's !activeInHierarchy NPC destruction.
        var npcMgr = NpcManager.Instance;
        if (npcMgr != null && tr.parent != npcMgr.transform)
            tr.SetParent(npcMgr.transform, worldPositionStays: false);

        // Clear any non-unit / negative localScale introduced by SetParent(pinpon.npcParent) with worldPositionStays=true.
        if (tr.localScale != Vector3.one)
            tr.localScale = Vector3.one;

        if (pinpon.npcParent == null)
            return;

        if (snapRotation)
        {
            var uprightRot = Quaternion.Euler(0f, pinpon.npcParent.eulerAngles.y, 0f);
            tr.SetPositionAndRotation(pinpon.npcParent.position, uprightRot);
        }
        else
        {
            tr.position = pinpon.npcParent.position;
        }
    }

    private static void SetPinponNpcVisualActive(NpcController npc, bool active)
    {
        var nca = npc.Nca;
        var meshParent = nca?.AvatarComponent?.MeshParent;
        if (meshParent != null && meshParent.activeSelf != active)
            meshParent.SetActive(active);

        if (active)
        {
            var animator = nca?.NpcAnimationManager?.animator;
            if (animator != null && !animator.enabled)
                animator.enabled = true;
        }
    }

    private static void RemovePendingLinksForDoor(int plopIndex)
    {
        if (_pendingPinponNpcLinks.Count == 0)
            return;

        List<int>? staleKeys = null;
        foreach (var kv in _pendingPinponNpcLinks)
        {
            if (kv.Value == plopIndex)
            {
                staleKeys ??= new List<int>();
                staleKeys.Add(kv.Key);
            }
        }

        if (staleKeys != null)
        {
            for (int i = 0; i < staleKeys.Count; i++)
                _pendingPinponNpcLinks.Remove(staleKeys[i]);
        }
    }

    private static void ResetPinponNpcState(
        NpcController npc,
        bool isHide,
        bool isSkipStrangeness,
        bool resetPinponTriggers,
        bool resetStrangeness,
        bool rebindAnimator = false)
    {
        var nca = npc.Nca;
        NpcSyncManager.DisableNavAgentSafely(nca?.NavAgent);

        var sm = nca?.StateModel;
        if (sm != null)
        {
            if (sm.CurrentState != NpcStateModel.State.Idle)
                NpcSyncManager.ForceNpcIdleState(npc);

            sm.IsAlreadyFoundStranger = false;
            sm.IsHidePinponNpc = isHide;
            sm.IsSkipRiseStrangenessPinponNpc = isSkipStrangeness;
        }

        if (resetStrangeness && nca?.StrangenessManager?.Strangeness != null)
            nca.StrangenessManager.Strangeness.val = 0f;

        var lookAt = nca?.LookAtController;
        if (lookAt != null)
        {
            lookAt.DisableLookAt(LookAtController.LookAtLayer.FoundStranger);
            lookAt.DisableLookAt(LookAtController.LookAtLayer.NpcLookPlayer);
        }

        var anim = nca?.NpcAnimationManager;
        if (anim != null)
        {
            anim.SetFoundStranger(false);
            if (anim.animator != null)
            {
                anim.animator.SetBool(NpcAnimationManager.IsFoundStranger, false);
                anim.animator.ResetTrigger(NpcAnimationManager.PinponClose);
                if (resetPinponTriggers)
                    anim.animator.ResetTrigger(NpcAnimationManager.Pinpon);

                if (rebindAnimator)
                {
                    bool wasEnabled = anim.animator.enabled;
                    anim.animator.enabled = true;
                    anim.animator.Rebind();
                    bool isFemale = sm != null
                        && (sm.AvatarType == NpcAvatarComponent.AvatarType.NewFemale
                            || sm.AvatarType == NpcAvatarComponent.AvatarType.PreviousFemale);
                    anim.animator.SetBool(NpcAnimationManager.IsFemale, isFemale);
                    anim.animator.speed = 1f;
                    if (anim.animator.gameObject.activeInHierarchy)
                        anim.animator.Update(0f);
                    if (!wasEnabled && isHide)
                        anim.animator.enabled = false;
                }
            }
        }
    }

    private static void ApplyWasherSnapshot(int plopIndex, WasherMachineController washer, FacilityStateData f, ulong snapshotSenderPeerId)
    {
        var state = (WasherMachineController.State)f.StateByte;

        if (f.BoolArg1)
            washer.UseByNpc();
        else
            washer.ReleaseByNpc();

        ulong ownerPeerId = f.OwnerPeerId != 0 ? f.OwnerPeerId : (f.BoolArg2 ? snapshotSenderPeerId : 0UL);

        if (state == WasherMachineController.State.Washing)
        {
            ApplyRemoteWasherStart(plopIndex, washer, f.IntArg, f.BoolArg1, ownerPeerId);
            _pendingSnapshotWashTimes[washer.Pointer] = f.FloatArg;
            washer.remainWashTime = f.FloatArg;
            washer.CurrentState = WasherMachineController.State.Washing;
        }
        else if (state == WasherMachineController.State.FinishWash)
        {
            if (!f.BoolArg1 && ownerPeerId != 0 && ownerPeerId != NetworkManager.LocalPeerId)
            {
                _remoteWasherOwners[plopIndex] = ownerPeerId;
                if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
                    RemoveWasherFromNpcTargetList(washer);
            }

            washer.useTime = f.IntArg;
            washer.remainWashTime = 0f;
            washer.CurrentState = WasherMachineController.State.FinishWash;
        }
    }

    private static void ApplyRemoteWasherStart(int plopIndex, WasherMachineController washer, int useTime, bool byNpc, ulong senderPeerId)
    {
        _pendingSnapshotWashTimes.Remove(washer.Pointer);

        if (byNpc)
        {
            _remoteWasherOwners.Remove(plopIndex);
            washer.UseByNpc();
            washer.StartWash(useTime, true);
            return;
        }

        if (senderPeerId != 0 && senderPeerId != NetworkManager.LocalPeerId)
        {
            _remoteWasherOwners[plopIndex] = senderPeerId;
            if (!StageOwnershipManager.ShouldSuppressLocalSimulation)
                RemoveWasherFromNpcTargetList(washer);
        }

        // Mirror only the washer animator/audio state on remote peers; do not touch PlayerFacade,
        // drop/pick player clothes, or set IsUseByPlayer (which grants RP bonus and claims ownership).
        washer.ReleaseByNpc();
        if (washer.animator != null)
        {
            washer.animator.SetBool(WasherMachineController.ByNpc, false);
            washer.animator.SetBool(WasherMachineController.Use, true);
        }
        if (washer.startVolumeScale != null)
            washer.startVolumeScale.Current = 1.0f;
        if (washer.audioSource != null)
            washer.audioSource.volume = washer.insideVolumeScale != null ? washer.insideVolumeScale.Current : 1.0f;
        washer.useTime = useTime;
    }

    private static void ApplyRemoteWasherTake(int plopIndex, WasherMachineController washer, bool isByNpc, ulong actorPeerId = 0)
    {
        if (!isByNpc
            && actorPeerId != 0
            && _remoteWasherOwners.TryGetValue(plopIndex, out ulong ownerPeerId)
            && ownerPeerId != 0
            && ownerPeerId != actorPeerId)
        {
            return;
        }

        _pendingSnapshotWashTimes.Remove(washer.Pointer);
        bool hadRemoteOwner = _remoteWasherOwners.Remove(plopIndex);

        if (!isByNpc && hadRemoteOwner && !StageOwnershipManager.ShouldSuppressLocalSimulation)
            EnsureWasherInNpcTargetList(washer);

        if (isByNpc)
        {
            washer.TakeClothes(true);
            return;
        }

        if (washer.startVolumeScale != null)
            washer.startVolumeScale.Current = 1.0f;
        if (washer.audioSource != null)
            washer.audioSource.volume = 1.0f;
        washer.animator?.SetTrigger(WasherMachineController.Take);
    }

    private static void ApplyWasherNpcReserve(int plopIndex, WasherMachineController washer, bool reserved)
    {
        if (reserved)
        {
            _remoteWasherOwners.Remove(plopIndex);
            washer.UseByNpc();
        }
        else
        {
            washer.ReleaseByNpc();
        }
    }

    private static void ResetRemoteWasherToIdle(WasherMachineController washer)
    {
        _pendingSnapshotWashTimes.Remove(washer.Pointer);
        washer.ReleaseByNpc();
        washer.CurrentState = WasherMachineController.State.Idle;
        washer.currentSoundState = WasherMachineController.SoundState.None;
        washer.remainWashTime = 0f;

        if (washer.animator != null)
            washer.animator.SetBool(WasherMachineController.Use, false);

        if (washer.loopBgmController != null)
        {
            if (washer.loopBgmController.bgmVolumeScale != null)
            {
                washer.loopBgmController.bgmVolumeScale.SetSecond(1.0f);
                washer.loopBgmController.bgmVolumeScale.Target = 0f;
            }
            washer.loopBgmController.isPlay = false;
            if (washer.loopBgmController.bgmSources != null)
            {
                for (int i = 0; i < washer.loopBgmController.bgmSources.Length; i++)
                    washer.loopBgmController.bgmSources[i]?.Stop();
            }
        }

        washer.audioSource?.Stop();
    }

    private static void RemoveWasherFromNpcTargetList(WasherMachineController washer)
    {
        LaundryManager.Instance?.nonNpcTargetWasherList?.Remove(washer);
    }

    private static void EnsureWasherInNpcTargetList(WasherMachineController washer)
    {
        var list = LaundryManager.Instance?.nonNpcTargetWasherList;
        if (list != null && !list.Contains(washer))
            list.Add(washer);
    }

    private static bool ShouldBroadcastFacility()
    {
        return NetworkManager.IsConnected
            && NetworkManager.IsHandshakeComplete
            && !IsApplyingFacilitySync
            && StageOwnershipManager.CurrentStage != StageType.None;
    }

    private static void SendFacilityPacket(
        FacilityKind kind,
        int plopIndex,
        byte action,
        int intArg,
        float floatArg,
        bool boolArg,
        int intArg2 = 0,
        bool boolArg2 = false,
        ulong targetPeerId = 0)
    {
        new PacketFacilityInteract
        {
            Stage = StageOwnershipManager.CurrentStage,
            TargetPeerId = targetPeerId,
            Kind = kind,
            PlopIndex = plopIndex,
            Action = action,
            IntArg = intArg,
            IntArg2 = intArg2,
            FloatArg = floatArg,
            BoolArg = boolArg,
            BoolArg2 = boolArg2,
        }.Send();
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
