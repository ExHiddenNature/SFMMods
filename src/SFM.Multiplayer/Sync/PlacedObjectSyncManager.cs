using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.DropedCoat;
using ExposureUnnoticed2.Object3D.IngameManager;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Scripts.InGame;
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
    }

    // Authoritative across all stages while connected
    private static readonly Dictionary<(ulong PeerId, DroppedItemManager.DropItemType ItemType), RemotePlacedItemState> _remoteState = new();

    // Currently instantiated visual GameObjects in LocalStage
    private static readonly Dictionary<(ulong PeerId, DroppedItemManager.DropItemType ItemType), GameObject> _spawnedVisuals = new();

    public static void SendDrop(Vector3 position, Quaternion rotation, DroppedItemManager.DropItemType itemType)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var stage = NetworkManager.LocalStage;
        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict != null && dropDict.ContainsKey(itemType) && dropDict[itemType] != null)
            stage = dropDict[itemType].StageType;

        if (stage == StageType.None)
            return;

        new PacketPlacedObjectSpawn
        {
            PeerId = NetworkManager.LocalPeerId,
            ItemType = itemType,
            Stage = stage,
            Position = position,
            Rotation = rotation,
        }.Send();
    }

    public static void SendMovedToHome(DroppedItemManager.DropItemType itemType)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var dropDict = GameState.GameStateData?.DropDataDict;
        if (dropDict == null || !dropDict.ContainsKey(itemType))
            return;

        var data = dropDict[itemType];
        if (data == null || !data.IsDropped)
            return;

        new PacketPlacedObjectSpawn
        {
            PeerId = NetworkManager.LocalPeerId,
            ItemType = itemType,
            Stage = data.StageType,
            Position = data.Position,
            Rotation = data.Rotation,
        }.Send();
    }

    public static void SendCollect(DroppedItemManager.DropItemType itemType)
    {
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
                    list.Add(new PlacedObjectSnapshot
                    {
                        PeerId = NetworkManager.LocalPeerId,
                        ItemType = itemType,
                        Position = dropData.Position,
                        Rotation = dropData.Rotation,
                    });
                }
            }
        }

        // 2. Include remote players' tracked items for target stage
        foreach (var (key, state) in _remoteState)
        {
            if (key.PeerId != targetPeerId && state.Stage == stage)
            {
                list.Add(new PlacedObjectSnapshot
                {
                    PeerId = key.PeerId,
                    ItemType = key.ItemType,
                    Position = state.Position,
                    Rotation = state.Rotation,
                });
            }
        }

        new PacketPlacedObjectsSync
        {
            Stage = stage,
            ActiveObjects = list,
        }.Send(targetPeerId);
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

            if (_spawnedVisuals.TryGetValue(key, out var existing) && existing != null)
            {
                existing.transform.SetPositionAndRotation(state.Position, state.Rotation);
            }
            else
            {
                SpawnVisualObject(key.PeerId, key.ItemType, state.Position, state.Rotation);
            }
        }
    }

    public static void OnPeerRemoved(ulong peerId)
    {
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
                if (obj != null)
                    UnityEngine.Object.Destroy(obj);
                visualKeys.Add(k);
            }
        }
        foreach (var k in visualKeys)
            _spawnedVisuals.Remove(k);
    }

    public static void ClearVisuals()
    {
        foreach (var obj in _spawnedVisuals.Values)
        {
            if (obj != null)
                UnityEngine.Object.Destroy(obj);
        }
        _spawnedVisuals.Clear();
    }

    public static void ClearAll()
    {
        ClearVisuals();
        _remoteState.Clear();
    }

    private static void SpawnVisualObject(ulong peerId, DroppedItemManager.DropItemType itemType, Vector3 position, Quaternion rotation)
    {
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

            // Strip interaction areas, colliders, physics, and vanilla item controllers so it stays purely visual
            for (int i = instance.transform.childCount - 1; i >= 0; i--)
            {
                var child = instance.transform.GetChild(i);
                if (child != null && (child.name.Contains("Interact") || child.GetComponentInChildren<InteractAreaController>(true) != null))
                    UnityEngine.Object.DestroyImmediate(child.gameObject);
            }

            foreach (var col in instance.GetComponentsInChildren<Collider>(true))
            {
                col.enabled = false;
                UnityEngine.Object.DestroyImmediate(col);
            }

            foreach (var rb in instance.GetComponentsInChildren<Rigidbody>(true))
                UnityEngine.Object.DestroyImmediate(rb);

            foreach (var interact in instance.GetComponentsInChildren<InteractAreaController>(true))
            {
                interact.enabled = false;
                UnityEngine.Object.DestroyImmediate(interact);
            }

            foreach (var ctrl in instance.GetComponentsInChildren<DroppedItemController>(true))
            {
                ctrl.enabled = false;
                UnityEngine.Object.DestroyImmediate(ctrl);
            }

            instance.SetActive(true);

            _spawnedVisuals[key] = instance;
            Plugin.Log.LogInfo($"[PlacedObjectSync] Spawned remote visual {itemType} for peer {peerId} at {position}");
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
            _remoteState[key] = new RemotePlacedItemState
            {
                Stage = packet.Stage,
                Position = packet.Position,
                Rotation = packet.Rotation,
            };

            if (InGameManager.Instance != null && packet.Stage == NetworkManager.LocalStage && packet.Stage != StageType.None)
                SpawnVisualObject(peerId, packet.ItemType, packet.Position, packet.Rotation);
            else
                DestroyVisual(peerId, packet.ItemType);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PlacedObjectSync] Error in HandlePacketPlacedObjectSpawn: {ex}");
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
}
