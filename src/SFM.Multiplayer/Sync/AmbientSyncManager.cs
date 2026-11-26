using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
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

    private const byte PinponActionSpawn = 0;
    private const byte PinponActionState = 1;

    private const byte WasherActionStart = 0;
    private const byte WasherActionTake = 1;
    private const byte WasherActionNpcReserve = 2;

    private const byte ElevatorActionOpenClose = 0;
    private const byte ElevatorActionPressFloor = 1;
    private const byte ElevatorActionPressByNpc = 2;

    private const byte ConbiniActionEnterSound = 0;
    private const byte ConbiniActionRegiEnd = 1;

    private const byte AutoDoorActionExit = 0;
    private const byte AutoDoorActionEnter = 1;

    private static readonly Dictionary<int, NpcCarController> _netIdToCar = new();
    private static readonly Dictionary<IntPtr, int> _carPtrToNetId = new();
    private static readonly Dictionary<int, ulong> _remoteWasherOwners = new();
    private static readonly Dictionary<IntPtr, float> _pendingSnapshotWashTimes = new();
    private static readonly Dictionary<int, HashSet<ulong>> _remoteAutoDoorOccupants = new();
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

        SendFacilityPacket(FacilityKind.PinponDoor, idx, PinponActionState, (int)state, npcId, door.isNoOne);
    }

    public static void BroadcastToiletFlush(ToiletController toilet)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(toilet);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Toilet, idx, 0, 0, 0f, false);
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
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(conbini);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Conbini, idx, isRegiEnd ? ConbiniActionRegiEnd : ConbiniActionEnterSound, 0, 0f, isRegiEnd);
    }

    public static void BroadcastElevatorOpenClose(ElevatorController elevator, bool isOpen)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Elevator, idx, ElevatorActionOpenClose, 0, 0f, isOpen);
    }

    public static void BroadcastElevatorPressFloor(ElevatorController elevator, int floor)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Elevator, idx, ElevatorActionPressFloor, floor, 0f, false);
    }

    public static void BroadcastElevatorPressByNpc(ElevatorController elevator, int floor, bool isUp)
    {
        if (!ShouldBroadcastFacility())
            return;

        int idx = StagePlopRegistry.GetIndex(elevator);
        if (idx < 0)
            return;

        SendFacilityPacket(FacilityKind.Elevator, idx, ElevatorActionPressByNpc, floor, 0f, isUp);
    }

    // -------------------------------------------------------------------------
    // Snapshot & Packet Listeners
    // -------------------------------------------------------------------------

    public static void SendSnapshotToPeer(ulong targetPeerId, StageType stage, uint epoch)
    {
        if (targetPeerId == 0 || targetPeerId == NetworkManager.LocalPeerId)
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

        // 3. Facilities state (CommonDoors + PinponDoors + Washers + Elevator)
        var doors = StagePlopRegistry.CommonDoors;
        for (int i = 0; i < doors.Count; i++)
        {
            var d = doors[i];
            if (d == null) continue;
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.CommonDoor,
                PlopIndex = i,
                BoolArg1 = d.IsCurrentOpen,
                BoolArg2 = d.IsLocked,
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
                IntArg = npcId,
            });
        }

        var autoDoors = StagePlopRegistry.AutoDoors;
        var localPlayerGo = PlayerController.Instance?.Pca?.GameObject;
        for (int i = 0; i < autoDoors.Count; i++)
        {
            var d = autoDoors[i];
            if (d == null) continue;

            ulong ownerPeerId = 0;
            if (localPlayerGo != null && d.inAreaObjectSet != null && d.inAreaObjectSet.Contains(localPlayerGo))
            {
                ownerPeerId = NetworkManager.LocalPeerId;
            }
            else if (_remoteAutoDoorOccupants.TryGetValue(i, out var occupants))
            {
                foreach (ulong occ in occupants)
                {
                    if (occ != 0)
                    {
                        ownerPeerId = occ;
                        break;
                    }
                }
            }

            float remainTime = d.closeStartRemainTime;
            float currentOpen = d.openValue != null ? d.openValue.Current : 0f;
            if (ownerPeerId == 0 && remainTime <= 0f && currentOpen <= 0.01f)
                continue;

            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.AutoDoor,
                PlopIndex = i,
                BoolArg1 = ownerPeerId != 0,
                BoolArg2 = currentOpen > 0.5f,
                FloatArg = remainTime,
                OwnerPeerId = ownerPeerId,
            });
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

        var elevators = StagePlopRegistry.Elevators;
        for (int i = 0; i < elevators.Count; i++)
        {
            var e = elevators[i];
            if (e == null) continue;
            snapshot.Facilities.Add(new FacilityStateData
            {
                Kind = FacilityKind.Elevator,
                PlopIndex = i,
                StateByte = (byte)e.CurrentElevatorState,
                IntArg = e.MoveTargetFloor,
            });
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
                    }
                }
                else if (f.Kind == FacilityKind.PinponDoor)
                {
                    var pinpon = StagePlopRegistry.GetPinponDoor(f.PlopIndex);
                    if (pinpon != null)
                    {
                        pinpon.isNoOne = f.BoolArg1;
                        if (f.IntArg != 0 && NpcSyncManager.TryGetNpc(f.IntArg, out var npc) && npc != null)
                            pinpon.npc = npc;
                    }
                }
                else if (f.Kind == FacilityKind.WasherMachine)
                {
                    var washer = StagePlopRegistry.GetWasher(f.PlopIndex);
                    if (washer != null)
                        ApplyWasherSnapshot(f.PlopIndex, washer, f, packet.SenderPeerId);
                }
                else if (f.Kind == FacilityKind.Elevator)
                {
                    var el = StagePlopRegistry.GetElevator(f.PlopIndex);
                    if (el != null && f.IntArg != el.CurrentFloor)
                        el.OnPressFloor(f.IntArg);
                }
                else if (f.Kind == FacilityKind.AutoDoor)
                {
                    var autoDoor = StagePlopRegistry.GetAutoDoor(f.PlopIndex);
                    if (autoDoor != null)
                        ApplyAutoDoorSnapshot(f.PlopIndex, autoDoor, f);
                }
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
                    int npcNetId = Mathf.RoundToInt(packet.FloatArg);
                    if (npcNetId != 0 && NpcSyncManager.TryGetNpc(npcNetId, out var npc) && npc != null)
                        pinpon.npc = npc;
                    pinpon.isNoOne = packet.BoolArg;
                    pinpon.currentState = (PinponDoorController.State)packet.IntArg;
                    if (pinpon.animator != null)
                        pinpon.animator.SetBool(PinponDoorController.IsOpen, pinpon.currentState == PinponDoorController.State.OpenDoor);
                    break;
                }

                case FacilityKind.Toilet:
                {
                    var toilet = StagePlopRegistry.GetToilet(packet.PlopIndex);
                    toilet?.PlayFlash();
                    break;
                }

                case FacilityKind.WasherMachine:
                {
                    var washer = StagePlopRegistry.GetWasher(packet.PlopIndex);
                    if (washer == null) return;
                    if (packet.Action == WasherActionStart)
                        ApplyRemoteWasherStart(packet.PlopIndex, washer, packet.IntArg, packet.BoolArg, senderPeerId);
                    else if (packet.Action == WasherActionTake)
                        ApplyRemoteWasherTake(packet.PlopIndex, washer, packet.BoolArg);
                    else if (packet.Action == WasherActionNpcReserve)
                        ApplyWasherNpcReserve(packet.PlopIndex, washer, packet.BoolArg);
                    break;
                }

                case FacilityKind.Conbini:
                {
                    var conbini = StagePlopRegistry.GetConbini(packet.PlopIndex);
                    if (conbini == null) return;
                    if (packet.Action == ConbiniActionEnterSound)
                        conbini.PlayEnterSoundIfInCondition();
                    else if (packet.Action == ConbiniActionRegiEnd)
                        conbini.OnEndConbiniRegiScan();
                    break;
                }

                case FacilityKind.Elevator:
                {
                    var elevator = StagePlopRegistry.GetElevator(packet.PlopIndex);
                    if (elevator == null) return;
                    if (packet.Action == ElevatorActionOpenClose)
                        elevator.OnPressOpenClose(packet.BoolArg);
                    else if (packet.Action == ElevatorActionPressFloor)
                        elevator.OnPressFloor(packet.IntArg);
                    else if (packet.Action == ElevatorActionPressByNpc)
                        elevator.PressEntranceByNpc(packet.IntArg, packet.BoolArg);
                    break;
                }

                case FacilityKind.AutoDoor:
                {
                    var autoDoor = StagePlopRegistry.GetAutoDoor(packet.PlopIndex);
                    if (autoDoor == null) return;
                    ApplyRemoteAutoDoorPresence(packet.PlopIndex, autoDoor, senderPeerId, packet.Action == AutoDoorActionEnter);
                    break;
                }
            }
        }
        finally
        {
            IsApplyingFacilitySync = false;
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

    private static void ApplyRemoteWasherTake(int plopIndex, WasherMachineController washer, bool isByNpc)
    {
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

    private static void SendFacilityPacket(FacilityKind kind, int plopIndex, byte action, int intArg, float floatArg, bool boolArg)
    {
        new PacketFacilityInteract
        {
            Stage = StageOwnershipManager.CurrentStage,
            Kind = kind,
            PlopIndex = plopIndex,
            Action = action,
            IntArg = intArg,
            FloatArg = floatArg,
            BoolArg = boolArg,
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
