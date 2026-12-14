using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.DropedCoat;
using ExposureUnnoticed2.Object3D.IngameManager;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Object3D.ScenePlops.Elevator;
using ExposureUnnoticed2.Scripts.InGame;
using HadakaCoat.Objects3D.Dildo;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

public static class PlacedObjectSyncManager
{
    private sealed class RemotePlacedItemState
    {
        public StageType Stage;
        public Vector3 Position;
        public Quaternion Rotation;
        public bool IsOnElevator;
        public float ElevatorOffsetY;
        public bool IsOnBench;
        public int BenchChairIndex = -1;
        public ChairSitController.DildoState BenchDildoState;
        public ulong UsedByPeerId;
    }

    private struct LocalBenchAttachment
    {
        public int ChairIndex;
        public ChairSitController.DildoState DildoState;
    }

    internal static bool IsHandlingSitDildoPut { get; set; }

    // Authoritative across all stages while connected
    private static readonly Dictionary<(ulong PeerId, DroppedItemManager.DropItemType ItemType), RemotePlacedItemState> _remoteState = new();

    // Currently instantiated visual GameObjects in LocalStage
    private static readonly Dictionary<(ulong PeerId, DroppedItemManager.DropItemType ItemType), GameObject> _spawnedVisuals = new();

    // Tracks which remote peer currently uses one of the LOCAL player's placed objects
    private static readonly Dictionary<DroppedItemManager.DropItemType, ulong> _localObjectUsers = new();

    // Tracks which peer is currently sitting on each bench index in the current stage
    private static readonly Dictionary<int, ulong> _benchUsers = new();

    // Currently held lock by local player (so we can release cleanly when action ends)
    private static (ulong OwnerPeerId, DroppedItemManager.DropItemType ItemType)? _activeLocalObjectLock;
    private static int _activeLocalBenchLock = -1;

    // Cached elevator-relative Y offsets for locally dropped items
    private static readonly Dictionary<DroppedItemManager.DropItemType, float> _localElevatorOffsets = new();

    // Cached bench attachments for locally placed dildos
    private static readonly Dictionary<DroppedItemManager.DropItemType, LocalBenchAttachment> _localBenchAttachments = new();

    private static bool TryGetElevatorBoxY(out float boxY)
    {
        boxY = 0f;
        var elevators = StagePlopRegistry.Elevators;
        for (int i = 0; i < elevators.Count; i++)
        {
            var el = elevators[i];
            if (el != null && el.elevatorBox != null)
            {
                boxY = el.elevatorBox.transform.position.y;
                return true;
            }
        }

        var instance = ElevatorController.Instance;
        if (instance != null && instance.elevatorBox != null)
        {
            boxY = instance.elevatorBox.transform.position.y;
            return true;
        }

        return false;
    }

    private static bool TryGetElevatorPlacement(Vector3 worldPos, out float offsetY)
    {
        offsetY = 0f;
        var elevators = StagePlopRegistry.Elevators;
        for (int i = 0; i < elevators.Count; i++)
        {
            var el = elevators[i];
            if (el == null || el.elevatorBox == null)
                continue;

            if (el.PushBounds.Contains(worldPos))
            {
                float delta = worldPos.y - el.elevatorBox.transform.position.y;
                if (delta >= -0.5f && delta <= 3.5f)
                {
                    offsetY = delta;
                    return true;
                }
            }
        }

        var instance = ElevatorController.Instance;
        if (instance != null && instance.elevatorBox != null && instance.PushBounds.Contains(worldPos))
        {
            float delta = worldPos.y - instance.elevatorBox.transform.position.y;
            if (delta >= -0.5f && delta <= 3.5f)
            {
                offsetY = delta;
                return true;
            }
        }

        return false;
    }

    private static Vector3 ResolveWorldPosition(RemotePlacedItemState state)
    {
        if (state.IsOnBench)
        {
            var chair = StagePlopRegistry.GetChair(state.BenchChairIndex);
            if (chair != null && chair.DildoParent != null)
                return chair.DildoParent.position;
        }

        if (state.IsOnElevator && TryGetElevatorBoxY(out float boxY))
            return new Vector3(state.Position.x, boxY + state.ElevatorOffsetY, state.Position.z);

        return state.Position;
    }

    internal static void UpdateRemoteBenchTransform(
        ulong peerId,
        DroppedItemManager.DropItemType itemType,
        Vector3 worldPos,
        Quaternion worldRot)
    {
        if (_remoteState.TryGetValue((peerId, itemType), out var state))
        {
            state.Position = worldPos;
            state.Rotation = worldRot;
        }
    }

    private static PacketPlacedObjectSpawn BuildSpawnPacket(
        DroppedItemManager.DropItemType itemType,
        StageType stage,
        Vector3 position,
        Quaternion rotation,
        bool isOnBench = false,
        int benchChairIndex = -1,
        ChairSitController.DildoState benchDildoState = ChairSitController.DildoState.NoDildo)
    {
        float offsetY = 0f;
        bool isOnElevator = !isOnBench && TryGetElevatorPlacement(position, out offsetY);
        if (isOnElevator)
            _localElevatorOffsets[itemType] = offsetY;
        else
            _localElevatorOffsets.Remove(itemType);

        if (isOnBench)
        {
            _localBenchAttachments[itemType] = new LocalBenchAttachment
            {
                ChairIndex = benchChairIndex,
                DildoState = benchDildoState,
            };
        }
        else
        {
            _localBenchAttachments.Remove(itemType);
        }

        return new PacketPlacedObjectSpawn
        {
            PeerId = NetworkManager.LocalPeerId,
            ItemType = itemType,
            Stage = stage,
            Position = position,
            Rotation = rotation,
            IsOnElevator = isOnElevator,
            ElevatorOffsetY = offsetY,
            IsOnBench = isOnBench,
            BenchChairIndex = benchChairIndex,
            BenchDildoState = benchDildoState,
        };
    }

    public static void SyncElevatorObjects(ElevatorController? elevator)
    {
        if (elevator == null || elevator.elevatorBox == null || _spawnedVisuals.Count == 0)
            return;

        var localStage = NetworkManager.LocalStage;
        if (localStage == StageType.None)
            return;

        float boxY = elevator.elevatorBox.transform.position.y;
        foreach (var (key, obj) in _spawnedVisuals)
        {
            if (obj == null)
                continue;

            if (!_remoteState.TryGetValue(key, out var state)
                || state.Stage != localStage
                || !state.IsOnElevator)
            {
                continue;
            }

            var tr = obj.transform;
            var pos = tr.position;
            float targetY = boxY + state.ElevatorOffsetY;
            if (Mathf.Abs(pos.y - targetY) > 0.0001f)
            {
                pos.y = targetY;
                tr.position = pos;
                state.Position = pos;
            }
        }
    }

    public static void SendDrop(Vector3 position, Quaternion rotation, DroppedItemManager.DropItemType itemType)
    {
        _localBenchAttachments.Remove(itemType);

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var stage = NetworkManager.LocalStage;
        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict != null && dropDict.ContainsKey(itemType) && dropDict[itemType] != null)
            stage = dropDict[itemType].StageType;

        if (stage == StageType.None)
            return;

        BuildSpawnPacket(itemType, stage, position, rotation).Send();
    }

    public static void SendBenchDildoSpawn(ChairSitController? chair)
    {
        if (chair == null || chair.DildoController == null)
            return;

        var itemType = chair.DildoController.DildoId;
        if ((int)itemType < 0)
            return;

        int chairIndex = StagePlopRegistry.GetIndex(chair);
        bool isOnBench = chairIndex >= 0;
        var benchDildoState = chair.CurrentDildoState;

        if (isOnBench)
        {
            _localBenchAttachments[itemType] = new LocalBenchAttachment
            {
                ChairIndex = chairIndex,
                DildoState = benchDildoState,
            };
        }
        else
        {
            _localBenchAttachments.Remove(itemType);
        }

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var stage = NetworkManager.LocalStage;
        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict != null && dropDict.ContainsKey(itemType) && dropDict[itemType] != null)
            stage = dropDict[itemType].StageType;

        if (stage == StageType.None)
            return;

        Transform refTransform = isOnBench && chair.DildoParent != null
            ? chair.DildoParent
            : chair.DildoController.transform;

        BuildSpawnPacket(
            itemType,
            stage,
            refTransform.position,
            refTransform.rotation,
            isOnBench,
            chairIndex,
            benchDildoState).Send();
    }

    public static void SendBenchDildoMove(ChairSitController? chair)
    {
        if (chair == null || chair.DildoController == null)
            return;

        var itemType = chair.DildoController.DildoId;
        if ((int)itemType < 0)
            return;

        int chairIndex = StagePlopRegistry.GetIndex(chair);
        bool isOnBench = chairIndex >= 0;
        var benchDildoState = chair.CurrentDildoState;

        if (isOnBench)
        {
            _localBenchAttachments[itemType] = new LocalBenchAttachment
            {
                ChairIndex = chairIndex,
                DildoState = benchDildoState,
            };
        }
        else
        {
            _localBenchAttachments.Remove(itemType);
        }

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var stage = NetworkManager.LocalStage;
        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict != null && dropDict.ContainsKey(itemType) && dropDict[itemType] != null)
            stage = dropDict[itemType].StageType;

        if (stage == StageType.None)
            return;

        Transform refTransform = isOnBench && chair.DildoParent != null
            ? chair.DildoParent
            : chair.DildoController.transform;

        new PacketPlacedObjectUpdate
        {
            PeerId = NetworkManager.LocalPeerId,
            ItemType = itemType,
            Stage = stage,
            Position = refTransform.position,
            Rotation = refTransform.rotation,
            IsOnBench = isOnBench,
            BenchChairIndex = chairIndex,
            BenchDildoState = benchDildoState,
        }.Send();
    }

    public static void OnLocalChairTimeChanged(ChairSitController? chair)
    {
        if (chair == null || chair.DildoController == null)
            return;

        _localBenchAttachments.Remove(chair.DildoController.DildoId);
    }

    public static void SendMovedToHome(DroppedItemManager.DropItemType itemType)
    {
        _localBenchAttachments.Remove(itemType);

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict == null || !dropDict.ContainsKey(itemType))
            return;

        var data = dropDict[itemType];
        if (data == null || !data.IsDropped)
            return;

        BuildSpawnPacket(itemType, data.StageType, data.Position, data.Rotation).Send();
    }

    public static void SendCollect(DroppedItemManager.DropItemType itemType)
    {
        _localElevatorOffsets.Remove(itemType);
        _localBenchAttachments.Remove(itemType);

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        new PacketPlacedObjectRemove
        {
            PeerId = NetworkManager.LocalPeerId,
            ItemType = itemType,
            Stage = NetworkManager.LocalStage,
        }.Send();
    }

    public static void SendStageObjects(ulong targetPeerId)
    {
        SendStageObjects(targetPeerId, NetworkManager.LocalStage);
    }

    public static void SendStageObjects(ulong targetPeerId, StageType stage)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete || stage == StageType.None)
            return;

        var list = new List<PlacedObjectSnapshot>();

        // 1. Include local player's dropped items on target stage
        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict != null)
        {
            foreach (var (itemType, dropData) in dropDict)
            {
                if (dropData != null && dropData.IsDropped && dropData.StageType == stage)
                {
                    Vector3 pos = dropData.Position;
                    Quaternion rot = dropData.Rotation;
                    bool isOnElevator = _localElevatorOffsets.TryGetValue(itemType, out float elevatorOffsetY);
                    bool isOnBench = _localBenchAttachments.TryGetValue(itemType, out var benchAttachment);
                    int benchChairIndex = isOnBench ? benchAttachment.ChairIndex : -1;
                    var benchDildoState = isOnBench ? benchAttachment.DildoState : ChairSitController.DildoState.NoDildo;

                    if (stage == NetworkManager.LocalStage)
                    {
                        var cache = DroppedItemManager.Instance?.GetCache(itemType);
                        if (cache != null)
                        {
                            pos = cache.transform.position;
                            rot = cache.transform.rotation;
                        }

                        if (isOnBench)
                        {
                            var chair = StagePlopRegistry.GetChair(benchChairIndex);
                            if (chair != null)
                            {
                                benchDildoState = chair.CurrentDildoState;
                                benchAttachment.DildoState = benchDildoState;
                                _localBenchAttachments[itemType] = benchAttachment;
                                if (chair.DildoParent != null)
                                {
                                    pos = chair.DildoParent.position;
                                    rot = chair.DildoParent.rotation;
                                }
                            }
                            isOnElevator = false;
                            elevatorOffsetY = 0f;
                        }
                        else if (!isOnElevator && TryGetElevatorPlacement(pos, out elevatorOffsetY))
                        {
                            isOnElevator = true;
                            _localElevatorOffsets[itemType] = elevatorOffsetY;
                        }
                        else if (isOnElevator && TryGetElevatorBoxY(out float boxY))
                        {
                            pos.y = boxY + elevatorOffsetY;
                        }
                    }

                    list.Add(new PlacedObjectSnapshot
                    {
                        PeerId = NetworkManager.LocalPeerId,
                        ItemType = itemType,
                        Position = pos,
                        Rotation = rot,
                        IsOnElevator = isOnElevator,
                        ElevatorOffsetY = elevatorOffsetY,
                        IsOnBench = isOnBench,
                        BenchChairIndex = benchChairIndex,
                        BenchDildoState = benchDildoState,
                    });
                }
            }
        }

        // 2. Include remote players' tracked items for target stage
        foreach (var (key, state) in _remoteState)
        {
            if (key.PeerId != targetPeerId && state.Stage == stage)
            {
                Vector3 pos = stage == NetworkManager.LocalStage ? ResolveWorldPosition(state) : state.Position;
                list.Add(new PlacedObjectSnapshot
                {
                    PeerId = key.PeerId,
                    ItemType = key.ItemType,
                    Position = pos,
                    Rotation = state.Rotation,
                    IsOnElevator = state.IsOnElevator,
                    ElevatorOffsetY = state.ElevatorOffsetY,
                    IsOnBench = state.IsOnBench,
                    BenchChairIndex = state.BenchChairIndex,
                    BenchDildoState = state.BenchDildoState,
                    UsedByPeerId = state.UsedByPeerId,
                });
            }
        }

        // Also update own item snapshots with UsedByPeerId
        for (int i = 0; i < list.Count; i++)
        {
            var snap = list[i];
            if (snap.PeerId == NetworkManager.LocalPeerId && _localObjectUsers.TryGetValue(snap.ItemType, out ulong userPeer))
            {
                snap.UsedByPeerId = userPeer;
                list[i] = snap;
            }
        }

        new PacketPlacedObjectsSync
        {
            Stage = stage,
            ActiveObjects = list,
        }.Send(targetPeerId);
    }

    public static ulong GetActiveUser(ulong ownerPeerId, DroppedItemManager.DropItemType itemType)
    {
        if (ownerPeerId == NetworkManager.LocalPeerId)
            return _localObjectUsers.TryGetValue(itemType, out ulong localUser) ? localUser : 0;

        return _remoteState.TryGetValue((ownerPeerId, itemType), out var state) ? state.UsedByPeerId : 0;
    }

    public static bool IsObjectOccupiedByOther(ulong ownerPeerId, DroppedItemManager.DropItemType itemType, out ulong userPeerId)
    {
        userPeerId = GetActiveUser(ownerPeerId, itemType);
        return userPeerId != 0 && userPeerId != NetworkManager.LocalPeerId;
    }

    public static bool IsBenchOccupiedByOther(int chairIndex, out ulong userPeerId)
    {
        if (chairIndex >= 0 && _benchUsers.TryGetValue(chairIndex, out userPeerId) && userPeerId != 0 && userPeerId != NetworkManager.LocalPeerId)
            return true;

        var chair = StagePlopRegistry.GetChair(chairIndex);
        if (chair != null && chair.DildoController != null)
        {
            var marker = chair.DildoController.GetComponent<RemotePlacedItemMarker>();
            ulong owner = marker != null ? marker.OwnerPeerId : NetworkManager.LocalPeerId;
            var itemType = marker != null ? marker.OwnerItemType : chair.DildoController.DildoId;
            if (IsObjectOccupiedByOther(owner, itemType, out userPeerId))
                return true;
        }

        userPeerId = 0;
        return false;
    }

    public static bool TryAcquireObjectLock(ulong ownerPeerId, DroppedItemManager.DropItemType itemType)
    {
        if (IsObjectOccupiedByOther(ownerPeerId, itemType, out ulong existingUser))
        {
            BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(existingUser)} is currently using this");
            return false;
        }

        if (_activeLocalObjectLock.HasValue &&
            (_activeLocalObjectLock.Value.OwnerPeerId != ownerPeerId || _activeLocalObjectLock.Value.ItemType != itemType))
        {
            ReleaseActiveObjectLock();
        }

        _activeLocalObjectLock = (ownerPeerId, itemType);
        SetObjectUser(ownerPeerId, itemType, NetworkManager.LocalPeerId);

        if (NetworkManager.IsConnected && NetworkManager.IsHandshakeComplete)
        {
            new PacketPlacedObjectUseLock
            {
                PeerId = NetworkManager.LocalPeerId,
                OwnerPeerId = ownerPeerId,
                OwnerItemType = itemType,
                Stage = NetworkManager.LocalStage,
                IsAcquire = true,
                IsBenchChairLock = false,
            }.Send();
        }

        return true;
    }

    public static void ReleaseActiveObjectLock()
    {
        if (!_activeLocalObjectLock.HasValue)
            return;

        var key = _activeLocalObjectLock.Value;
        _activeLocalObjectLock = null;

        if (GetActiveUser(key.OwnerPeerId, key.ItemType) == NetworkManager.LocalPeerId)
            SetObjectUser(key.OwnerPeerId, key.ItemType, 0);

        if (NetworkManager.IsConnected && NetworkManager.IsHandshakeComplete)
        {
            new PacketPlacedObjectUseLock
            {
                PeerId = NetworkManager.LocalPeerId,
                OwnerPeerId = key.OwnerPeerId,
                OwnerItemType = key.ItemType,
                Stage = NetworkManager.LocalStage,
                IsAcquire = false,
                IsBenchChairLock = false,
            }.Send();
        }
    }

    public static bool TryAcquireBenchLock(int chairIndex)
    {
        if (chairIndex < 0)
            return true;

        if (IsBenchOccupiedByOther(chairIndex, out ulong existingUser))
        {
            BackpackManager.ShowLogToast($"{BackpackManager.ResolvePeerName(existingUser)} is currently using this bench");
            return false;
        }

        if (_activeLocalBenchLock >= 0 && _activeLocalBenchLock != chairIndex)
            ReleaseActiveBenchLock();

        _activeLocalBenchLock = chairIndex;
        _benchUsers[chairIndex] = NetworkManager.LocalPeerId;

        if (NetworkManager.IsConnected && NetworkManager.IsHandshakeComplete)
        {
            new PacketPlacedObjectUseLock
            {
                PeerId = NetworkManager.LocalPeerId,
                OwnerPeerId = 0,
                OwnerItemType = DroppedItemManager.DropItemType.None,
                Stage = NetworkManager.LocalStage,
                IsAcquire = true,
                IsBenchChairLock = true,
                BenchChairIndex = chairIndex,
            }.Send();
        }

        return true;
    }

    public static void ReleaseActiveBenchLock()
    {
        if (_activeLocalBenchLock < 0)
            return;

        int chairIdx = _activeLocalBenchLock;
        _activeLocalBenchLock = -1;

        if (_benchUsers.TryGetValue(chairIdx, out ulong user) && user == NetworkManager.LocalPeerId)
            _benchUsers.Remove(chairIdx);

        if (NetworkManager.IsConnected && NetworkManager.IsHandshakeComplete)
        {
            new PacketPlacedObjectUseLock
            {
                PeerId = NetworkManager.LocalPeerId,
                OwnerPeerId = 0,
                OwnerItemType = DroppedItemManager.DropItemType.None,
                Stage = NetworkManager.LocalStage,
                IsAcquire = false,
                IsBenchChairLock = true,
                BenchChairIndex = chairIdx,
            }.Send();
        }
    }

    private static void SetObjectUser(ulong ownerPeerId, DroppedItemManager.DropItemType itemType, ulong userPeerId)
    {
        if (ownerPeerId == NetworkManager.LocalPeerId)
        {
            if (userPeerId == 0)
                _localObjectUsers.Remove(itemType);
            else
                _localObjectUsers[itemType] = userPeerId;
            return;
        }

        if (_remoteState.TryGetValue((ownerPeerId, itemType), out var state))
            state.UsedByPeerId = userPeerId;
    }

    public static void SendPickupClaim(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        RemoteHoldMode holdMode,
        WearableSlot slot = WearableSlot.None,
        string customWearableId = "")
    {
        RemoveRemotePlacedObject(ownerPeerId, ownerItemType);

        if (_activeLocalObjectLock.HasValue &&
            _activeLocalObjectLock.Value.OwnerPeerId == ownerPeerId &&
            _activeLocalObjectLock.Value.ItemType == ownerItemType)
        {
            _activeLocalObjectLock = null;
        }

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        new PacketPlacedObjectPickupClaim
        {
            PeerId = NetworkManager.LocalPeerId,
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            Stage = NetworkManager.LocalStage,
            HoldMode = holdMode,
            Slot = slot,
            CustomWearableId = customWearableId ?? string.Empty,
        }.Send();
    }

    public static void SendDropRemoteObject(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        Vector3 position,
        Quaternion rotation,
        bool isOnBench = false,
        int benchChairIndex = -1,
        ChairSitController.DildoState benchDildoState = ChairSitController.DildoState.NoDildo)
    {
        float offsetY = 0f;
        bool isOnElevator = !isOnBench && TryGetElevatorPlacement(position, out offsetY);
        var stage = NetworkManager.LocalStage;

        if (ownerPeerId != NetworkManager.LocalPeerId && stage != StageType.None)
        {
            var key = (ownerPeerId, ownerItemType);
            var state = new RemotePlacedItemState
            {
                Stage = stage,
                Position = position,
                Rotation = rotation,
                IsOnElevator = isOnElevator,
                ElevatorOffsetY = offsetY,
                IsOnBench = isOnBench,
                BenchChairIndex = benchChairIndex,
                BenchDildoState = benchDildoState,
                UsedByPeerId = 0,
            };
            _remoteState[key] = state;
            SpawnVisualObject(ownerPeerId, ownerItemType, state);
        }

        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete || stage == StageType.None)
            return;

        new PacketPlacedObjectDropRemote
        {
            PeerId = NetworkManager.LocalPeerId,
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            Stage = stage,
            Position = position,
            Rotation = rotation,
            IsOnElevator = isOnElevator,
            ElevatorOffsetY = offsetY,
            IsOnBench = isOnBench,
            BenchChairIndex = benchChairIndex,
            BenchDildoState = benchDildoState,
        }.Send();
    }

    public static void SendRemoteBenchDildoMove(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType, ChairSitController? chair)
    {
        if (chair == null || !NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        int chairIndex = StagePlopRegistry.GetIndex(chair);
        bool isOnBench = chairIndex >= 0;
        var benchDildoState = chair.CurrentDildoState;
        Transform refTransform = isOnBench && chair.DildoParent != null
            ? chair.DildoParent
            : chair.transform;

        if (_remoteState.TryGetValue((ownerPeerId, ownerItemType), out var state))
        {
            state.BenchDildoState = benchDildoState;
            state.Position = refTransform.position;
            state.Rotation = refTransform.rotation;
        }

        new PacketPlacedObjectDropRemote
        {
            PeerId = NetworkManager.LocalPeerId,
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            Stage = NetworkManager.LocalStage,
            Position = refTransform.position,
            Rotation = refTransform.rotation,
            IsOnElevator = false,
            ElevatorOffsetY = 0f,
            IsOnBench = isOnBench,
            BenchChairIndex = chairIndex,
            BenchDildoState = benchDildoState,
        }.Send();
    }

    public static void RefreshStageVisuals()
    {
        var localStage = NetworkManager.LocalStage;
        if (InGameManager.Instance == null || localStage == StageType.None)
        {
            ClearVisuals();
            return;
        }

        // Destroy visuals that no longer belong to the active stage
        var toDestroy = new List<(ulong PeerId, DroppedItemManager.DropItemType ItemType)>();
        foreach (var (key, obj) in _spawnedVisuals)
        {
            if (!_remoteState.TryGetValue(key, out var state) || state.Stage != localStage || obj == null)
            {
                if (obj != null)
                    UnityEngine.Object.Destroy(obj);
                toDestroy.Add(key);
            }
        }
        foreach (var key in toDestroy)
            _spawnedVisuals.Remove(key);

        // Spawn or reposition visuals matching the active stage
        foreach (var (key, state) in _remoteState)
        {
            if (state.Stage != localStage)
                continue;

            Vector3 resolvedPos = ResolveWorldPosition(state);
            state.Position = resolvedPos;

            if (_spawnedVisuals.TryGetValue(key, out var existing) && existing != null)
            {
                existing.transform.SetPositionAndRotation(resolvedPos, state.Rotation);
                var dildoCtrl = existing.GetComponent<RemotePlacedDildoController>();
                if (dildoCtrl != null)
                    dildoCtrl.ApplyBenchState(state.IsOnBench, state.BenchChairIndex, state.BenchDildoState, snapBlend: true);
            }
            else
            {
                SpawnVisualObject(key.PeerId, key.ItemType, state);
            }
        }
    }

    public static void OnPeerRemoved(ulong peerId)
    {
        string peerName = BackpackManager.ResolvePeerName(peerId);

        ReleaseLocksHeldByPeer(peerId);

        var stateKeys = new List<(ulong PeerId, DroppedItemManager.DropItemType ItemType)>();
        foreach (var k in _remoteState.Keys)
        {
            if (k.PeerId == peerId)
                stateKeys.Add(k);
        }
        foreach (var k in stateKeys)
            _remoteState.Remove(k);

        var visualKeys = new List<(ulong PeerId, DroppedItemManager.DropItemType ItemType)>();
        foreach (var (k, obj) in _spawnedVisuals)
        {
            if (k.PeerId == peerId)
            {
                DetachFromBenchIfMounted(obj);
                if (obj != null)
                    UnityEngine.Object.Destroy(obj);
                visualKeys.Add(k);
            }
        }
        foreach (var k in visualKeys)
            _spawnedVisuals.Remove(k);

        BackpackManager.HandlePeerDisconnectedCleanup(peerId, peerName);
    }

    public static void ReleaseLocksHeldByPeer(ulong peerId)
    {
        if (peerId == 0)
            return;

        foreach (var state in _remoteState.Values)
        {
            if (state.UsedByPeerId == peerId)
                state.UsedByPeerId = 0;
        }

        var localLockKeys = new List<DroppedItemManager.DropItemType>();
        foreach (var kv in _localObjectUsers)
        {
            if (kv.Value == peerId)
                localLockKeys.Add(kv.Key);
        }
        for (int i = 0; i < localLockKeys.Count; i++)
            _localObjectUsers.Remove(localLockKeys[i]);

        var benchKeys = new List<int>();
        foreach (var kv in _benchUsers)
        {
            if (kv.Value == peerId)
                benchKeys.Add(kv.Key);
        }
        for (int i = 0; i < benchKeys.Count; i++)
            _benchUsers.Remove(benchKeys[i]);
    }

    public static void ClearVisuals()
    {
        foreach (var obj in _spawnedVisuals.Values)
        {
            DetachFromBenchIfMounted(obj);
            if (obj != null)
                UnityEngine.Object.Destroy(obj);
        }
        _spawnedVisuals.Clear();
        _benchUsers.Clear();
        _activeLocalBenchLock = -1;
        _activeLocalObjectLock = null;
    }

    public static void ClearAll()
    {
        ClearVisuals();
        _remoteState.Clear();
        _localObjectUsers.Clear();
        _benchUsers.Clear();
        _localElevatorOffsets.Clear();
        _localBenchAttachments.Clear();
        _activeLocalObjectLock = null;
        _activeLocalBenchLock = -1;
        IsHandlingSitDildoPut = false;
    }

    private static void DetachFromBenchIfMounted(GameObject? obj)
    {
        if (obj == null)
            return;

        var dildo = obj.GetComponentInChildren<DildoController>(true);
        if (dildo == null)
            return;

        var chairs = StagePlopRegistry.Chairs;
        for (int i = 0; i < chairs.Count; i++)
        {
            var chair = chairs[i];
            if (chair != null && chair.DildoController == dildo)
            {
                chair.DildoController = null;
                chair.CurrentDildoState = ChairSitController.DildoState.NoDildo;
            }
        }
    }

    private static void SpawnVisualObject(ulong peerId, DroppedItemManager.DropItemType itemType, RemotePlacedItemState state)
    {
        Vector3 position = state.Position;
        Quaternion rotation = state.Rotation;
        try
        {
            GameObject? prefab = null;
            int typeInt = (int)itemType;
            var ar = AssetReferencer.Instance;
            if (ar != null)
            {
                if (typeInt >= 0 && typeInt < 10000 && ar.DroppedPrefabs != null)
                {
                    if (typeInt < ar.DroppedPrefabs.Length)
                        prefab = ar.DroppedPrefabs[typeInt];
                }
                else if (typeInt >= 10000 && ar.MultipleDroppedPrefabs != null)
                {
                    int idx = (typeInt / 100) - 100;
                    if (idx >= 0 && idx < ar.MultipleDroppedPrefabs.Length)
                        prefab = ar.MultipleDroppedPrefabs[idx];
                }
            }

            if (prefab == null)
            {
                Plugin.Log.LogWarning($"[PlacedObjectSync] Could not find prefab for remote placed object {itemType} (id: {typeInt})");
                return;
            }

            var key = (peerId, itemType);
            if (_spawnedVisuals.TryGetValue(key, out var oldObj) && oldObj != null)
            {
                UnityEngine.Object.Destroy(oldObj);
            }

            // Deactivate prefab before Instantiate so no Awake/OnEnable/OnTriggerEnter fires on the clone
            bool wasActive = prefab.activeSelf;
            try
            {
                prefab.SetActive(false);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[PlacedObjectSync] Could not deactivate prefab before instantiate: {ex.Message}");
            }

            GameObject instance;
            try
            {
                instance = UnityEngine.Object.Instantiate(prefab, position, rotation);
            }
            finally
            {
                try
                {
                    prefab.SetActive(wasActive);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[PlacedObjectSync] Could not restore prefab active state: {ex.Message}");
                }
            }

            instance.name = $"RemotePlacedObject_{peerId}_{itemType}";

            // Disable and defer-destroy rigidbodies so local physics bumps/gravity never drift synced transforms,
            // while remaining safe inside animation event callbacks (e.g. OnAnimDrop, DropPants, DropBra).
            foreach (var rb in instance.GetComponentsInChildren<Rigidbody>(true))
            {
                rb.isKinematic = true;
                rb.useGravity = false;
                rb.detectCollisions = false;
                UnityEngine.Object.Destroy(rb);
            }

            var interactArea = instance.GetComponentInChildren<InteractAreaController>(true);
            var interactType = interactArea != null
                ? interactArea.Type
                : ExposureUnnoticed2.Scripts.Base.InteractType.None;
            var wearableSlot = BackpackManager.ClassifyWearableSlot(itemType, interactType);

            var marker = instance.AddComponent<RemotePlacedItemMarker>();
            marker.Configure(peerId, itemType, interactType, wearableSlot);

            var vanillaDildo = instance.GetComponentInChildren<DildoController>(true);
            bool hasDildo = vanillaDildo != null;
            bool dildoIsWall = false;
            Transform? dildoDirectBone = null;
            Transform? dildoMeshParent = null;
            Transform? dildoHeelScaleTarget = null;
            float dildoInitMeshY = 0f;
            Quaternion dildoInitLookAtRot = Quaternion.identity;
            Vector3 dildoInitHeelScale = Vector3.one;

            if (vanillaDildo != null)
            {
                vanillaDildo.DildoId = itemType;
                vanillaDildo.IsSit = state.IsOnBench;

                dildoIsWall = vanillaDildo.isWall;
                dildoDirectBone = vanillaDildo.directBone;
                dildoMeshParent = vanillaDildo.meshParent;
                dildoHeelScaleTarget = vanillaDildo.heelScaleTarget;

                if (dildoMeshParent != null)
                    dildoInitMeshY = dildoMeshParent.localPosition.y;
                if (dildoDirectBone != null)
                    dildoInitLookAtRot = dildoDirectBone.localRotation;
                if (dildoHeelScaleTarget != null)
                    dildoInitHeelScale = dildoHeelScaleTarget.localScale;
            }

            if (hasDildo)
            {
                var remoteDildo = instance.AddComponent<RemotePlacedDildoController>();
                remoteDildo.Initialize(
                    peerId,
                    itemType,
                    dildoIsWall,
                    dildoDirectBone,
                    dildoMeshParent,
                    dildoHeelScaleTarget,
                    dildoInitMeshY,
                    dildoInitLookAtRot,
                    dildoInitHeelScale,
                    state.IsOnBench,
                    state.BenchChairIndex,
                    state.BenchDildoState);
            }

            instance.SetActive(true);

            var droppedCtrl = instance.GetComponentInChildren<DroppedItemController>(true);
            if (droppedCtrl != null)
                droppedCtrl.Initialize(itemType);

            if (state.IsOnBench)
            {
                var chair = StagePlopRegistry.GetChair(state.BenchChairIndex);
                if (chair != null)
                {
                    if (chair.DildoParent != null)
                    {
                        instance.transform.SetParent(chair.DildoParent, worldPositionStays: false);
                        instance.transform.localPosition = Vector3.zero;
                        instance.transform.localRotation = Quaternion.identity;
                    }
                    if (interactArea != null)
                        interactArea.gameObject.SetActive(false);
                    if (vanillaDildo != null && chair.DildoController == null)
                    {
                        chair.DildoController = vanillaDildo;
                        chair.CurrentDildoState = state.BenchDildoState;
                    }
                }
            }

            _spawnedVisuals[key] = instance;
            Plugin.Log.LogInfo($"[PlacedObjectSync] Spawned interactable remote object {itemType} for peer {peerId} at {position}");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error spawning remote placed object {itemType} for peer {peerId}: {ex}");
        }
    }

    private static void DestroyVisual(ulong peerId, DroppedItemManager.DropItemType itemType)
    {
        var key = (peerId, itemType);
        if (_spawnedVisuals.TryGetValue(key, out var obj))
        {
            DetachFromBenchIfMounted(obj);
            if (obj != null)
                UnityEngine.Object.Destroy(obj);
            _spawnedVisuals.Remove(key);
        }
    }

    private static void RemoveRemotePlacedObject(ulong peerId, DroppedItemManager.DropItemType itemType)
    {
        var key = (peerId, itemType);
        bool existed = _remoteState.Remove(key);
        DestroyVisual(peerId, itemType);
        if (existed)
            Plugin.Log.LogInfo($"[PlacedObjectSync] Removed remote placed object {itemType} for peer {peerId}");
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectSpawn(ulong senderPeerId, PacketPlacedObjectSpawn packet)
    {
        try
        {
            ulong peerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            if (peerId == NetworkManager.LocalPeerId)
                return;

            var key = (peerId, packet.ItemType);
            var state = new RemotePlacedItemState
            {
                Stage = packet.Stage,
                Position = packet.Position,
                Rotation = packet.Rotation,
                IsOnElevator = packet.IsOnElevator,
                ElevatorOffsetY = packet.ElevatorOffsetY,
                IsOnBench = packet.IsOnBench,
                BenchChairIndex = packet.BenchChairIndex,
                BenchDildoState = packet.BenchDildoState,
                UsedByPeerId = packet.UsedByPeerId,
            };
            _remoteState[key] = state;
            BackpackManager.ClearNetworkLedgerEntry(peerId, packet.ItemType);

            if (InGameManager.Instance != null && packet.Stage == NetworkManager.LocalStage && packet.Stage != StageType.None)
            {
                Vector3 spawnPos = ResolveWorldPosition(state);
                state.Position = spawnPos;
                SpawnVisualObject(peerId, packet.ItemType, state);
            }
            else
            {
                DestroyVisual(peerId, packet.ItemType);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectSpawn: {ex}");
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectUpdate(ulong senderPeerId, PacketPlacedObjectUpdate packet)
    {
        try
        {
            ulong peerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            if (peerId == NetworkManager.LocalPeerId)
                return;

            var key = (peerId, packet.ItemType);
            if (!_remoteState.TryGetValue(key, out var state))
            {
                state = new RemotePlacedItemState();
                _remoteState[key] = state;
            }

            state.Stage = packet.Stage;
            state.Position = packet.Position;
            state.Rotation = packet.Rotation;
            state.IsOnBench = packet.IsOnBench;
            state.BenchChairIndex = packet.BenchChairIndex;
            state.BenchDildoState = packet.BenchDildoState;

            if (InGameManager.Instance != null && packet.Stage == NetworkManager.LocalStage && packet.Stage != StageType.None)
            {
                Vector3 resolvedPos = ResolveWorldPosition(state);
                state.Position = resolvedPos;

                if (_spawnedVisuals.TryGetValue(key, out var existing) && existing != null)
                {
                    bool localUsing = state.UsedByPeerId == NetworkManager.LocalPeerId;
                    if (!localUsing)
                        existing.transform.SetPositionAndRotation(resolvedPos, state.Rotation);

                    var dildoCtrl = existing.GetComponent<RemotePlacedDildoController>();
                    if (dildoCtrl != null)
                        dildoCtrl.ApplyBenchState(state.IsOnBench, state.BenchChairIndex, state.BenchDildoState, snapBlend: false);

                    if (state.IsOnBench)
                    {
                        var chair = StagePlopRegistry.GetChair(state.BenchChairIndex);
                        if (chair != null)
                            chair.CurrentDildoState = state.BenchDildoState;
                    }
                }
                else
                {
                    SpawnVisualObject(peerId, packet.ItemType, state);
                }
            }
            else
            {
                DestroyVisual(peerId, packet.ItemType);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectUpdate: {ex}");
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectRemove(ulong senderPeerId, PacketPlacedObjectRemove packet)
    {
        try
        {
            ulong peerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            RemoveRemotePlacedObject(peerId, packet.ItemType);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectRemove: {ex}");
        }
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketPlacedObjectsSync(ulong senderPeerId, PacketPlacedObjectsSync packet)
    {
        try
        {
            Plugin.Log.LogInfo($"[PlacedObjectSync] Received snapshot of {packet.ActiveObjects.Count} placed objects for stage {packet.Stage}");

            // Remove stale tracked entries previously recorded on packet.Stage
            var activeKeys = new HashSet<(ulong PeerId, DroppedItemManager.DropItemType ItemType)>();
            for (int i = 0; i < packet.ActiveObjects.Count; i++)
            {
                var item = packet.ActiveObjects[i];
                if (item.PeerId != NetworkManager.LocalPeerId)
                    activeKeys.Add((item.PeerId, item.ItemType));
            }

            var staleKeys = new List<(ulong PeerId, DroppedItemManager.DropItemType ItemType)>();
            foreach (var (key, state) in _remoteState)
            {
                if (state.Stage == packet.Stage && !activeKeys.Contains(key))
                    staleKeys.Add(key);
            }
            foreach (var k in staleKeys)
            {
                _remoteState.Remove(k);
                DestroyVisual(k.PeerId, k.ItemType);
            }

            for (int i = 0; i < packet.ActiveObjects.Count; i++)
            {
                var item = packet.ActiveObjects[i];
                if (item.PeerId == NetworkManager.LocalPeerId)
                    continue;

                _remoteState[(item.PeerId, item.ItemType)] = new RemotePlacedItemState
                {
                    Stage = packet.Stage,
                    Position = item.Position,
                    Rotation = item.Rotation,
                    IsOnElevator = item.IsOnElevator,
                    ElevatorOffsetY = item.ElevatorOffsetY,
                    IsOnBench = item.IsOnBench,
                    BenchChairIndex = item.BenchChairIndex,
                    BenchDildoState = item.BenchDildoState,
                    UsedByPeerId = item.UsedByPeerId,
                };
            }

            if (packet.Stage == NetworkManager.LocalStage)
                RefreshStageVisuals();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectsSync: {ex}");
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectPickupClaim(ulong senderPeerId, PacketPlacedObjectPickupClaim packet)
    {
        try
        {
            ulong claimerPeerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            if (claimerPeerId == NetworkManager.LocalPeerId)
                return;

            // Remove world instance on every peer
            if (packet.OwnerPeerId == NetworkManager.LocalPeerId)
            {
                _localObjectUsers.Remove(packet.OwnerItemType);
                _localElevatorOffsets.Remove(packet.OwnerItemType);
                _localBenchAttachments.Remove(packet.OwnerItemType);

                var cache = DroppedItemManager.Instance?.GetCache(packet.OwnerItemType);
                if (cache != null)
                    DetachFromBenchIfMounted(cache.gameObject);

                DroppedItemManager.Instance?.Collect(packet.OwnerItemType);
            }
            else
            {
                RemoveRemotePlacedObject(packet.OwnerPeerId, packet.OwnerItemType);
            }

            if (packet.OwnerPeerId != claimerPeerId)
            {
                BackpackManager.UpdateNetworkLedger(
                    packet.OwnerPeerId,
                    packet.OwnerItemType,
                    claimerPeerId,
                    packet.HoldMode,
                    packet.Slot,
                    packet.CustomWearableId);
            }
            else
            {
                BackpackManager.ClearNetworkLedgerEntry(packet.OwnerPeerId, packet.OwnerItemType);
            }

            Plugin.Log.LogInfo($"[PlacedObjectSync] Peer {claimerPeerId} claimed ({packet.OwnerPeerId}, {packet.OwnerItemType}) [{packet.HoldMode}]");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectPickupClaim: {ex}");
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectDropRemote(ulong senderPeerId, PacketPlacedObjectDropRemote packet)
    {
        try
        {
            ulong dropperPeerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            if (dropperPeerId == NetworkManager.LocalPeerId)
                return;

            BackpackManager.ClearNetworkLedgerEntry(packet.OwnerPeerId, packet.OwnerItemType);

            if (packet.OwnerPeerId == NetworkManager.LocalPeerId)
            {
                // Restore as owner's native dropped item on matching stage
                if (packet.Stage == NetworkManager.LocalStage && DroppedItemManager.Instance != null)
                {
                    try
                    {
                        BackpackManager.SuppressNextLocalDropSync = true;
                        var dropData = DroppedItemManager.Instance.Drop(packet.Position, packet.Rotation, packet.OwnerItemType);
                        var cache = DroppedItemManager.Instance.GetCache(packet.OwnerItemType);
                        if (packet.IsOnBench && cache != null)
                        {
                            var chair = StagePlopRegistry.GetChair(packet.BenchChairIndex);
                            if (chair != null)
                            {
                                if (chair.DildoParent != null)
                                {
                                    cache.transform.SetParent(chair.DildoParent, worldPositionStays: false);
                                    cache.transform.localPosition = Vector3.zero;
                                    cache.transform.localRotation = Quaternion.identity;
                                }
                                var dildo = cache.GetComponentInChildren<DildoController>(true);
                                if (dildo != null)
                                {
                                    dildo.DildoId = packet.OwnerItemType;
                                    dildo.IsSit = true;
                                    chair.DildoController = dildo;
                                    chair.CurrentDildoState = packet.BenchDildoState;
                                }
                            }
                            _localBenchAttachments[packet.OwnerItemType] = new LocalBenchAttachment
                            {
                                ChairIndex = packet.BenchChairIndex,
                                DildoState = packet.BenchDildoState,
                            };
                        }
                    }
                    finally
                    {
                        BackpackManager.SuppressNextLocalDropSync = false;
                    }
                }
                else
                {
                    var dropDict = GameState.GameStateData?.DropDataDict;
                    if (dropDict != null && dropDict.ContainsKey(packet.OwnerItemType) && dropDict[packet.OwnerItemType] != null)
                    {
                        var dd = dropDict[packet.OwnerItemType];
                        dd.IsDropped = true;
                        dd.StageType = packet.Stage;
                        dd.Position = packet.Position;
                        dd.Rotation = packet.Rotation;
                    }
                }
                return;
            }

            var key = (packet.OwnerPeerId, packet.OwnerItemType);
            var state = new RemotePlacedItemState
            {
                Stage = packet.Stage,
                Position = packet.Position,
                Rotation = packet.Rotation,
                IsOnElevator = packet.IsOnElevator,
                ElevatorOffsetY = packet.ElevatorOffsetY,
                IsOnBench = packet.IsOnBench,
                BenchChairIndex = packet.BenchChairIndex,
                BenchDildoState = packet.BenchDildoState,
                UsedByPeerId = 0,
            };
            _remoteState[key] = state;

            if (InGameManager.Instance != null && packet.Stage == NetworkManager.LocalStage && packet.Stage != StageType.None)
            {
                Vector3 resolvedPos = ResolveWorldPosition(state);
                state.Position = resolvedPos;
                if (_spawnedVisuals.TryGetValue(key, out var existing) && existing != null)
                {
                    existing.transform.SetPositionAndRotation(resolvedPos, state.Rotation);
                    var dildoCtrl = existing.GetComponent<RemotePlacedDildoController>();
                    if (dildoCtrl != null)
                        dildoCtrl.ApplyBenchState(state.IsOnBench, state.BenchChairIndex, state.BenchDildoState, snapBlend: false);
                    if (state.IsOnBench)
                    {
                        var chair = StagePlopRegistry.GetChair(state.BenchChairIndex);
                        if (chair != null)
                            chair.CurrentDildoState = state.BenchDildoState;
                    }
                }
                else
                {
                    SpawnVisualObject(packet.OwnerPeerId, packet.OwnerItemType, state);
                }
            }
            else
            {
                DestroyVisual(packet.OwnerPeerId, packet.OwnerItemType);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectDropRemote: {ex}");
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPlacedObjectUseLock(ulong senderPeerId, PacketPlacedObjectUseLock packet)
    {
        try
        {
            ulong actorPeerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
            if (actorPeerId == NetworkManager.LocalPeerId)
                return;

            if (packet.Stage != StageType.None && packet.Stage != NetworkManager.LocalStage)
                return;

            if (packet.IsBenchChairLock)
            {
                if (packet.BenchChairIndex < 0)
                    return;

                if (packet.IsAcquire)
                {
                    _benchUsers[packet.BenchChairIndex] = actorPeerId;
                }
                else if (_benchUsers.TryGetValue(packet.BenchChairIndex, out ulong existing) && existing == actorPeerId)
                {
                    _benchUsers.Remove(packet.BenchChairIndex);
                }
                return;
            }

            if (packet.IsAcquire)
            {
                SetObjectUser(packet.OwnerPeerId, packet.OwnerItemType, actorPeerId);
            }
            else if (GetActiveUser(packet.OwnerPeerId, packet.OwnerItemType) == actorPeerId)
            {
                SetObjectUser(packet.OwnerPeerId, packet.OwnerItemType, 0);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectUseLock: {ex}");
        }
    }
}
