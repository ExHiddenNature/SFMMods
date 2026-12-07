using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Manages per-stage longest-in-stage FIFO ownership (without Host priority),
/// snapshot target notifications, ownership relinquishment on catch/leave,
/// and global Host-authoritative day/night synchronization.
/// </summary>
public static class StageOwnershipManager
{
    private readonly struct OwnershipRecord
    {
        public readonly ulong OwnerPeerId;
        public readonly uint Epoch;

        public OwnershipRecord(ulong ownerPeerId, uint epoch)
        {
            OwnerPeerId = ownerPeerId;
            Epoch = epoch;
        }
    }

    // Host authoritative state: FIFO arrival list per stage, current owner, and monotonic epoch.
    private static readonly Dictionary<StageType, List<ulong>> _stageMembers = new();
    private static readonly Dictionary<StageType, ulong> _stageOwners = new();
    private static readonly Dictionary<StageType, uint> _stageEpochs = new();

    // Local peer state + cached ownership announcements (handles packet arrival slightly before scene ready).
    private static readonly Dictionary<StageType, OwnershipRecord> _knownStageOwnership = new();
    // Global ownership state across all stages (synced by Host to all peers for Modding API).
    private static readonly Dictionary<StageType, OwnershipRecord> _globalStageOwners = new();

    public static StageType CurrentStage { get; private set; } = StageType.None;
    public static ulong CurrentOwnerPeerId { get; private set; }
    public static uint CurrentEpoch { get; private set; }
    public static bool HasResolvedOwnership { get; private set; }
    public static bool HasPendingDaytimeOverride { get; private set; }
    public static bool PendingDaytimeValue { get; private set; } = true;

    /// <summary>
    /// True in singleplayer, or in multiplayer when the local peer owns the currently loaded stage.
    /// </summary>
    public static bool IsLocalStageOwner
    {
        get
        {
            if (!NetworkManager.IsConnected)
                return true;
            if (!NetworkManager.IsHandshakeComplete || CurrentStage == StageType.None)
                return false;
            return HasResolvedOwnership && CurrentOwnerPeerId == NetworkManager.LocalPeerId;
        }
    }

    /// <summary>
    /// True in multiplayer while another peer owns the stage or while ownership is still resolving.
    /// Used to suppress autonomous local NPC/ambient spawning and AI/locomotion mutations.
    /// </summary>
    public static bool ShouldSuppressLocalSimulation => NetworkManager.IsConnected && !IsLocalStageOwner;

    public static event Action<StageType, ulong, uint, bool>? OwnershipChanged;
    public static event Action<StageType, ulong, uint>? GlobalOwnershipChanged;
    public static event Action<StageType, uint, ulong>? SnapshotRequestedForPeer;
    public static event Action<StageType>? LocalStageCleared;
    public static event Action<bool>? WorldTimeChanged;

    public static void InitializeHost(ulong localPeerId, StageType initialStage)
    {
        ClearAll();
        if (initialStage != StageType.None)
            HostOnPeerStageChanged(localPeerId, StageType.None, initialStage);
    }

    public static void ClearAll()
    {
        _stageMembers.Clear();
        _stageOwners.Clear();
        _stageEpochs.Clear();
        _knownStageOwnership.Clear();
        _globalStageOwners.Clear();
        CurrentStage = StageType.None;
        CurrentOwnerPeerId = 0;
        CurrentEpoch = 0;
        HasResolvedOwnership = false;
        HasPendingDaytimeOverride = false;
        NpcSyncManager.ClearStageState();
        AmbientSyncManager.ClearStageState();
        StagePlopRegistry.Clear();
    }

    public static void HostOnPeerJoined(ulong peerId, StageType stage)
    {
        if (!NetworkManager.IsHost)
            return;

        HostOnPeerStageChanged(peerId, StageType.None, stage);
    }

    public static void HostSendAllStageOwners(ulong targetPeerId, StageType excludeStage = StageType.None)
    {
        if (!NetworkManager.IsHost || targetPeerId == 0 || targetPeerId == NetworkManager.LocalPeerId)
            return;

        foreach (var kv in _stageOwners)
        {
            if (kv.Key == StageType.None || kv.Key == excludeStage || kv.Value == 0)
                continue;

            uint epoch = GetEpoch(kv.Key);
            new PacketStageOwnershipSync
            {
                Stage = kv.Key,
                OwnerPeerId = kv.Value,
                Epoch = epoch,
                SyncTargetPeerId = 0,
            }.Send(targetPeerId);
        }
    }

    public static ulong GetStageOwnerPeerId(StageType stage)
    {
        if (stage == StageType.None || !NetworkManager.IsConnected)
            return 0;

        if (NetworkManager.IsHost)
            return _stageOwners.TryGetValue(stage, out var owner) ? owner : 0;

        return _globalStageOwners.TryGetValue(stage, out var record) ? record.OwnerPeerId : 0;
    }

    public static void HostOnPeerLeft(ulong peerId, StageType lastKnownStage)
    {
        if (!NetworkManager.IsHost)
            return;

        if (lastKnownStage != StageType.None)
            HostRemovePeerFromStage(peerId, lastKnownStage);

        // Defensively scrub from any other stage list.
        var stages = new List<StageType>(_stageMembers.Keys);
        for (int i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            if (stage != lastKnownStage)
                HostRemovePeerFromStage(peerId, stage);
        }
    }

    public static void HostOnPeerStageChanged(ulong peerId, StageType oldStage, StageType newStage)
    {
        if (!NetworkManager.IsHost)
            return;

        if (peerId == NetworkManager.LocalPeerId && oldStage != StageType.None && oldStage != newStage)
            ClientOnLocalStageLeft(oldStage);

        if (oldStage != StageType.None && oldStage != newStage)
            HostRemovePeerFromStage(peerId, oldStage);

        if (newStage == StageType.None)
        {
            if (peerId == NetworkManager.LocalPeerId && CurrentStage != StageType.None)
                ClientOnLocalStageLeft(oldStage);
            return;
        }

        if (!_stageMembers.TryGetValue(newStage, out var members))
        {
            members = new List<ulong>();
            _stageMembers[newStage] = members;
        }

        if (!members.Contains(peerId))
            members.Add(peerId);

        _stageOwners.TryGetValue(newStage, out var currentOwner);
        if (currentOwner == 0)
        {
            // No owner yet in this stage: first entrant in FIFO order becomes authoritative owner (no Host priority).
            ulong newOwner = members[0];
            _stageOwners[newStage] = newOwner;
            uint epoch = IncrementEpoch(newStage);

            Plugin.Log.LogInfo($"[StageOwnership] Stage {newStage} owner assigned to peer {newOwner} (epoch {epoch})");
            BroadcastOwnershipSync(newStage, newOwner, epoch, syncTargetPeerId: 0);
        }
        else if (currentOwner != peerId)
        {
            uint epoch = GetEpoch(newStage);

            // Tell the newly entered peer who owns this stage.
            SendOwnershipSync(peerId, newStage, currentOwner, epoch, syncTargetPeerId: 0);

            // Tell the current owner to push an initial snapshot to the newly entered peer.
            if (currentOwner == NetworkManager.LocalPeerId)
                SnapshotRequestedForPeer?.Invoke(newStage, epoch, peerId);
            else
                SendOwnershipSync(currentOwner, newStage, currentOwner, epoch, syncTargetPeerId: peerId);
        }
        else
        {
            // Same owner re-confirmed; refresh their view cleanly.
            uint epoch = GetEpoch(newStage);
            SendOwnershipSync(peerId, newStage, currentOwner, epoch, syncTargetPeerId: 0);
        }
    }

    public static void HostRelinquishStageOwnership(ulong peerId, StageType stage)
    {
        if (!NetworkManager.IsHost || stage == StageType.None)
            return;

        Plugin.Log.LogInfo($"[StageOwnership] Peer {peerId} relinquishing stage {stage} (caught/transition)");
        HostRemovePeerFromStage(peerId, stage);
    }

    public static void ClientOnLocalStageLeft(StageType oldStage)
    {
        if (oldStage != StageType.None)
            _knownStageOwnership.Remove(oldStage);

        bool wasOwner = IsLocalStageOwner;
        CurrentStage = StageType.None;
        CurrentOwnerPeerId = 0;
        CurrentEpoch = 0;
        HasResolvedOwnership = false;

        if (wasOwner || oldStage != StageType.None)
        {
            OwnershipChanged?.Invoke(StageType.None, 0, 0, wasOwner);
            LocalStageCleared?.Invoke(oldStage);
        }
    }

    public static void OnLocalStageReady(StageType stage)
    {
        if (CurrentStage != StageType.None && CurrentStage != stage)
            ClientOnLocalStageLeft(CurrentStage);

        CurrentStage = stage;

        if (!NetworkManager.IsConnected)
        {
            CurrentOwnerPeerId = 0;
            CurrentEpoch = 0;
            HasResolvedOwnership = true;
            return;
        }

        if (_knownStageOwnership.TryGetValue(stage, out var record))
        {
            ApplyResolvedOwnership(stage, record.OwnerPeerId, record.Epoch);
        }
        else
        {
            HasResolvedOwnership = false;
            CurrentOwnerPeerId = 0;
            CurrentEpoch = 0;
        }
    }

    public static bool IsValidStagePacket(StageType stage, uint epoch)
    {
        if (!NetworkManager.IsConnected)
            return false;
        if (stage == StageType.None || stage != CurrentStage)
            return false;
        return !HasResolvedOwnership || epoch == 0 || epoch >= CurrentEpoch;
    }

    public static void HostBroadcastWorldTime(bool isDaytime, ulong changedByPeerId)
    {
        if (!NetworkManager.IsHost || !NetworkManager.IsConnected)
            return;

        Plugin.Log.LogInfo($"[WorldTime] Host broadcasting IsDaytime={isDaytime} (by peer {changedByPeerId})");
        new PacketWorldTimeSync
        {
            IsDaytime = isDaytime,
            ChangedByPeerId = changedByPeerId,
        }.Send();
    }

    public static void ApplyWorldTime(bool isDaytime, bool fromNetwork)
    {
        var gameData = GameState.GameStateData;
        if (gameData == null)
        {
            HasPendingDaytimeOverride = true;
            PendingDaytimeValue = isDaytime;
            return;
        }

        HasPendingDaytimeOverride = false;
        bool changed = gameData.IsDaytime != isDaytime;
        gameData.IsDaytime = isDaytime;

        if (!fromNetwork)
            return;

        Plugin.Log.LogInfo($"[WorldTime] Applied global IsDaytime={isDaytime} (changed={changed})");

        if (InGameManager.Instance != null)
        {
            try
            {
                PlayerController.Instance?.ChangeLighting();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[WorldTime] ChangeLighting warning: {ex.Message}");
            }

            try
            {
                InGameManager.Instance.CurrentStageController?.UpdateByDaytimeNight(false);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[WorldTime] UpdateByDaytimeNight warning: {ex.Message}");
            }

            try
            {
                var evt = Events.ChangeTimeEvent;
                if (evt != null)
                    EventManager.Broadcast(evt);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[WorldTime] ChangeTimeEvent warning: {ex.Message}");
            }

            if (IsLocalStageOwner && changed)
            {
                try
                {
                    NpcManager.Instance?.RepopNpc();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[WorldTime] RepopNpc warning: {ex.Message}");
                }
            }
        }

        WorldTimeChanged?.Invoke(isDaytime);
    }

    public static void ApplyPendingWorldTimeIfAny()
    {
        if (!HasPendingDaytimeOverride || GameState.GameStateData == null)
            return;

        ApplyWorldTime(PendingDaytimeValue, fromNetwork: true);
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketStageOwnershipSync(ulong senderPeerId, PacketStageOwnershipSync packet)
    {
        if (_globalStageOwners.TryGetValue(packet.Stage, out var existingGlobal) && packet.Epoch < existingGlobal.Epoch)
            return;

        bool globalChanged = !_globalStageOwners.TryGetValue(packet.Stage, out existingGlobal)
            || existingGlobal.OwnerPeerId != packet.OwnerPeerId
            || existingGlobal.Epoch != packet.Epoch;

        _globalStageOwners[packet.Stage] = new OwnershipRecord(packet.OwnerPeerId, packet.Epoch);
        _knownStageOwnership[packet.Stage] = new OwnershipRecord(packet.OwnerPeerId, packet.Epoch);

        if (packet.Stage == CurrentStage || CurrentStage == StageType.None && NetworkManager.LocalStage == packet.Stage)
        {
            if (CurrentStage == StageType.None && NetworkManager.LocalStage == packet.Stage)
                CurrentStage = packet.Stage;

            ApplyResolvedOwnership(packet.Stage, packet.OwnerPeerId, packet.Epoch);
        }

        if (globalChanged)
            GlobalOwnershipChanged?.Invoke(packet.Stage, packet.OwnerPeerId, packet.Epoch);

        if (packet.SyncTargetPeerId != 0
            && packet.SyncTargetPeerId != NetworkManager.LocalPeerId
            && packet.OwnerPeerId == NetworkManager.LocalPeerId
            && packet.Stage == CurrentStage)
        {
            SnapshotRequestedForPeer?.Invoke(packet.Stage, packet.Epoch, packet.SyncTargetPeerId);
        }
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketWorldTimeSync(ulong senderPeerId, PacketWorldTimeSync packet)
    {
        if (NetworkManager.IsHost)
            return;

        ApplyWorldTime(packet.IsDaytime, fromNetwork: true);
    }

    private static void HostRemovePeerFromStage(ulong peerId, StageType stage)
    {
        if (!_stageMembers.TryGetValue(stage, out var members))
            return;

        bool removed = members.Remove(peerId);
        if (!removed)
            return;

        _stageOwners.TryGetValue(stage, out var currentOwner);
        if (currentOwner != peerId)
            return;

        if (members.Count > 0)
        {
            ulong nextOwner = members[0];
            _stageOwners[stage] = nextOwner;
            uint epoch = IncrementEpoch(stage);
            Plugin.Log.LogInfo($"[StageOwnership] Stage {stage} ownership promoted {peerId} -> {nextOwner} (epoch {epoch})");
            BroadcastOwnershipSync(stage, nextOwner, epoch, syncTargetPeerId: 0);
        }
        else
        {
            _stageOwners[stage] = 0;
            uint epoch = IncrementEpoch(stage);
            _stageMembers.Remove(stage);
            Plugin.Log.LogInfo($"[StageOwnership] Stage {stage} is now empty (epoch {epoch})");
            BroadcastOwnershipSync(stage, 0, epoch, syncTargetPeerId: 0);
        }
    }

    private static uint GetEpoch(StageType stage) => _stageEpochs.TryGetValue(stage, out uint e) ? e : 0;

    private static uint IncrementEpoch(StageType stage)
    {
        uint next = GetEpoch(stage) + 1;
        _stageEpochs[stage] = next;
        return next;
    }

    private static void BroadcastOwnershipSync(StageType stage, ulong ownerPeerId, uint epoch, ulong syncTargetPeerId)
    {
        _globalStageOwners[stage] = new OwnershipRecord(ownerPeerId, epoch);
        _knownStageOwnership[stage] = new OwnershipRecord(ownerPeerId, epoch);

        bool hostInStage = NetworkManager.LocalStage == stage || CurrentStage == stage;
        if (hostInStage)
        {
            if (CurrentStage == StageType.None)
                CurrentStage = stage;
            ApplyResolvedOwnership(stage, ownerPeerId, epoch);

            if (syncTargetPeerId != 0
                && syncTargetPeerId != NetworkManager.LocalPeerId
                && ownerPeerId == NetworkManager.LocalPeerId)
            {
                SnapshotRequestedForPeer?.Invoke(stage, epoch, syncTargetPeerId);
            }
        }

        foreach (var peer in NetworkManager.Peers.Values)
        {
            if (peer.IsLocal)
                continue;

            SendOwnershipSync(peer.PeerId, stage, ownerPeerId, epoch, syncTargetPeerId);
        }

        GlobalOwnershipChanged?.Invoke(stage, ownerPeerId, epoch);
    }

    private static void SendOwnershipSync(ulong targetPeerId, StageType stage, ulong ownerPeerId, uint epoch, ulong syncTargetPeerId)
    {
        if (targetPeerId == NetworkManager.LocalPeerId)
        {
            _knownStageOwnership[stage] = new OwnershipRecord(ownerPeerId, epoch);
            if (stage == CurrentStage || (CurrentStage == StageType.None && NetworkManager.LocalStage == stage))
            {
                if (CurrentStage == StageType.None)
                    CurrentStage = stage;
                ApplyResolvedOwnership(stage, ownerPeerId, epoch);
            }
            return;
        }

        new PacketStageOwnershipSync
        {
            Stage = stage,
            OwnerPeerId = ownerPeerId,
            Epoch = epoch,
            SyncTargetPeerId = syncTargetPeerId,
        }.Send(targetPeerId);
    }

    private static void ApplyResolvedOwnership(StageType stage, ulong ownerPeerId, uint epoch)
    {
        if (HasResolvedOwnership && CurrentStage == stage && CurrentOwnerPeerId == ownerPeerId && CurrentEpoch == epoch)
            return;

        bool wasOwner = HasResolvedOwnership && CurrentOwnerPeerId == NetworkManager.LocalPeerId;
        CurrentStage = stage;
        CurrentOwnerPeerId = ownerPeerId;
        CurrentEpoch = epoch;
        HasResolvedOwnership = true;

        bool isOwner = ownerPeerId == NetworkManager.LocalPeerId;
        Plugin.Log.LogInfo($"[StageOwnership] Local stage {stage} resolved: owner={ownerPeerId}, isLocalOwner={isOwner}, epoch={epoch}");
        OwnershipChanged?.Invoke(stage, ownerPeerId, epoch, wasOwner);
    }
}
