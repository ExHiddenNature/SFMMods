using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using SFM.Multiplayer.Api.Internal;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;

namespace SFM.Multiplayer.Sync;

public class RemotePlayerInstance
{
    public ulong PeerId { get; }
    public PuppetAvatarController Avatar { get; }
    public bool IsAlive => Avatar != null && Avatar.IsAlive;
    public UnityEngine.GameObject? GameObject => Avatar != null ? Avatar.SafeGameObject : null;
    public PlayerController Player => Avatar.PlayerController;
    public PlayerClassAccessor Pca => Avatar.Pca;

    public RemotePlayerInstance(ulong peerId, PuppetAvatarController avatar)
    {
        PeerId = peerId;
        Avatar = avatar;
    }

    public void ApplyContinuousAnimation(PacketPlayerAnimationContinuous packet)
        => Avatar.ApplyContinuousAnimation(packet);

    public void ApplyAction(PacketPlayerAnimationAction packet)
        => Avatar.ApplyAction(packet);

    public void ApplyCustomization(PacketPlayerCustomization packet)
        => Avatar.ApplyCustomization(packet);

    public void ApplyEquipment(PacketPlayerEquipment packet)
        => Avatar.ApplyEquipment(packet);
}

public static class RemotePlayerManager
{
    private const float SpawnFailureCooldownSeconds = 2.0f;

    private static readonly Dictionary<ulong, RemotePlayerInstance> _instances = new();
    private static readonly Dictionary<ulong, float> _spawnRetryAfter = new();
    private static UnityEngine.GameObject? _puppetContainer;

    public static IReadOnlyDictionary<ulong, RemotePlayerInstance> Instances => _instances;

    private static UnityEngine.Transform GetOrCreatePuppetContainerTransform()
    {
        if (_puppetContainer == null)
        {
            _puppetContainer = new UnityEngine.GameObject("_SFM_RemotePlayers");
            UnityEngine.Object.DontDestroyOnLoad(_puppetContainer);
        }

        return _puppetContainer.transform;
    }

    private static void PruneDeadInstances()
    {
        if (_instances.Count == 0)
            return;

        List<ulong>? deadIds = null;
        foreach (var (peerId, instance) in _instances)
        {
            if (!instance.IsAlive)
            {
                deadIds ??= new List<ulong>();
                deadIds.Add(peerId);
            }
        }

        if (deadIds == null)
            return;

        for (int i = 0; i < deadIds.Count; i++)
        {
            ulong peerId = deadIds[i];
            _instances.Remove(peerId);
            Plugin.Log.LogWarning($"[RemotePlayerManager] Pruned destroyed remote puppet for peer {peerId}");
        }
    }

    private static bool ShouldPeerBeVisible(NetworkPeer peer, StageType localStage)
        => localStage != StageType.None && peer.CurrentStage == localStage;

    private static void UpdateInstanceVisibility(RemotePlayerInstance instance, NetworkPeer peer, StageType localStage)
    {
        bool visible = ShouldPeerBeVisible(peer, localStage);
        var go = instance.GameObject;
        bool wasActive = go != null && go.activeSelf;

        if (instance.Avatar.SetStageVisibility(visible))
        {
            Plugin.Log.LogInfo(
                $"[RemotePlayerManager] Showing puppet for '{peer.PlayerName}' ({peer.PeerId}) in {localStage} " +
                $"(peerStage={peer.CurrentStage}, active={instance.GameObject?.activeSelf == true})");

            // Re-apply cached appearance when transitioning hidden -> visible so Unity Animator
            // parameters and activeInHierarchy visual adjusters stay synchronized.
            try
            {
                instance.ApplyCustomization(peer.LastCustomization ?? PacketPlayerCustomization.CreateDefault(peer.PeerId));
                instance.ApplyEquipment(peer.LastEquipment ?? PacketPlayerEquipment.CreateDefault(peer.PeerId));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[RemotePlayerManager] Error re-applying appearance for '{peer.PlayerName}' ({peer.PeerId}): {ex}");
            }
        }
        else if (wasActive && !visible)
        {
            Plugin.Log.LogInfo(
                $"[RemotePlayerManager] Hiding puppet for '{peer.PlayerName}' ({peer.PeerId}) " +
                $"(localStage={localStage}, peerStage={peer.CurrentStage})");
        }
    }

    private static void EnsureRemotePlayersSpawned(StageType localStage)
    {
        if (PlayerController.Instance == null || localStage == StageType.None)
            return;

        foreach (var peer in NetworkManager.Peers.Values)
        {
            if (peer.IsLocal || _instances.ContainsKey(peer.PeerId))
                continue;

            try
            {
                SpawnRemotePlayer(peer);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[RemotePlayerManager] Unexpected error spawning puppet for peer {peer.PeerId}: {ex}");
            }
        }
    }

    public static void OnPeerAdded(NetworkPeer peer)
    {
        if (peer.IsLocal)
            return;

        _spawnRetryAfter.Remove(peer.PeerId);

        if (_instances.TryGetValue(peer.PeerId, out var existing))
        {
            if (existing.IsAlive)
                return;

            _instances.Remove(peer.PeerId);
        }

        if (PlayerController.Instance != null && NetworkManager.LocalStage != StageType.None)
            SpawnRemotePlayer(peer);
    }

    public static void OnPeerRemoved(ulong peerId)
    {
        _spawnRetryAfter.Remove(peerId);

        if (_instances.TryGetValue(peerId, out var instance))
        {
            var go = instance.GameObject;
            if (go != null)
            {
                MultiplayerApiImpl.Instance.NotifyRemoteAvatarDespawning(peerId, go);
                UnityEngine.Object.Destroy(go);
            }

            _instances.Remove(peerId);
            Plugin.Log.LogInfo($"[RemotePlayerManager] Removed remote player for peer {peerId}");
        }

        PlacedObjectSyncManager.OnPeerRemoved(peerId);
        PlayerInteractionManager.Update();
    }

    public static void OnPeerStageChanged(ulong peerId, StageType stage)
    {
        if (!_instances.TryGetValue(peerId, out var instance))
            return;

        if (!instance.IsAlive)
        {
            _instances.Remove(peerId);
            return;
        }

        if (NetworkManager.Peers.TryGetValue(peerId, out var peer))
            UpdateInstanceVisibility(instance, peer, NetworkManager.LocalStage);
        else
            instance.Avatar.SetStageVisibility(false);
    }

    public static void RefreshAllStageVisibility()
    {
        PruneDeadInstances();

        var localStage = NetworkManager.LocalStage;
        foreach (var (peerId, instance) in _instances)
        {
            try
            {
                if (NetworkManager.Peers.TryGetValue(peerId, out var peer))
                    UpdateInstanceVisibility(instance, peer, localStage);
                else
                    instance.Avatar.SetStageVisibility(false);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[RemotePlayerManager] Error refreshing visibility for peer {peerId}: {ex}");
            }
        }
    }

    public static void OnStageUnloading()
    {
        PlayerInteractionManager.UnregisterActivePrompt();
        PruneDeadInstances();

        foreach (var instance in _instances.Values)
            instance.Avatar.SetStageVisibility(false);
    }

    public static void OnStageReady()
    {
        PruneDeadInstances();
        EnsureRemotePlayersSpawned(NetworkManager.LocalStage);
        RefreshAllStageVisibility();
        PlayerInteractionManager.Update();
    }

    public static void ClearSceneInstances()
    {
        PlayerInteractionManager.UnregisterActivePrompt();
        foreach (var (peerId, instance) in _instances)
        {
            var go = instance.GameObject;
            if (go != null)
            {
                MultiplayerApiImpl.Instance.NotifyRemoteAvatarDespawning(peerId, go);
                UnityEngine.Object.Destroy(go);
            }
        }
        _instances.Clear();
        _spawnRetryAfter.Clear();

        if (_puppetContainer != null)
        {
            UnityEngine.Object.Destroy(_puppetContainer);
            _puppetContainer = null;
        }

        PlacedObjectSyncManager.ClearVisuals();
    }

    public static void ClearAll()
    {
        ClearSceneInstances();
        PlacedObjectSyncManager.ClearAll();
        Plugin.Log.LogInfo("[RemotePlayerManager] Cleared all remote players");
    }

    public static void Update()
    {
        if (PlayerController.Instance == null)
        {
            if (_instances.Count > 0 || _puppetContainer != null)
                ClearSceneInstances();
            return;
        }

        PruneDeadInstances();
        EnsureRemotePlayersSpawned(NetworkManager.LocalStage);
        RefreshAllStageVisibility();
        PlayerInteractionManager.Update();
    }

    public static void ApplyCustomization(ulong peerId, PacketPlayerCustomization packet)
    {
        if (_instances.TryGetValue(peerId, out var instance))
        {
            if (!instance.IsAlive)
            {
                _instances.Remove(peerId);
                return;
            }
            instance.ApplyCustomization(packet);
        }
    }

    public static void ApplyEquipment(ulong peerId, PacketPlayerEquipment packet)
    {
        if (_instances.TryGetValue(peerId, out var instance))
        {
            if (!instance.IsAlive)
            {
                _instances.Remove(peerId);
                return;
            }
            instance.ApplyEquipment(packet);
        }
    }

    public static void ApplyAnimation(ulong peerId, PacketPlayerAnimationContinuous packet)
    {
        var localStage = NetworkManager.LocalStage;
        if (localStage == StageType.None ||
            !NetworkManager.Peers.TryGetValue(peerId, out var peer) ||
            peer.CurrentStage != localStage)
        {
            return;
        }

        if (_instances.TryGetValue(peerId, out var instance))
        {
            if (!instance.IsAlive)
            {
                _instances.Remove(peerId);
                return;
            }
            instance.ApplyContinuousAnimation(packet);
        }
    }

    public static void ApplyAction(ulong peerId, PacketPlayerAnimationAction packet)
    {
        var localStage = NetworkManager.LocalStage;
        if (localStage == StageType.None ||
            !NetworkManager.Peers.TryGetValue(peerId, out var peer) ||
            peer.CurrentStage != localStage)
        {
            return;
        }

        if (_instances.TryGetValue(peerId, out var instance))
        {
            if (!instance.IsAlive)
            {
                _instances.Remove(peerId);
                return;
            }
            instance.ApplyAction(packet);
        }
    }

    private static bool SpawnRemotePlayer(NetworkPeer peer)
    {
        if (_spawnRetryAfter.TryGetValue(peer.PeerId, out float retryAt) &&
            UnityEngine.Time.unscaledTime < retryAt)
        {
            return false;
        }

        var localController = PlayerController.Instance;
        var localStage = NetworkManager.LocalStage;
        if (localController == null || localStage == StageType.None)
            return false;

        PuppetAvatarController? avatar = null;
        try
        {
            avatar = PuppetStripper.CreatePuppet(
                $"RemotePlayer_{peer.PeerId}",
                localController.transform.position,
                localController.transform.rotation,
                GetOrCreatePuppetContainerTransform());

            if (avatar == null)
            {
                _spawnRetryAfter[peer.PeerId] = UnityEngine.Time.unscaledTime + SpawnFailureCooldownSeconds;
                return false;
            }

            var instance = new RemotePlayerInstance(peer.PeerId, avatar);
            PlayerInteractionManager.AttachToPuppet(avatar, peer);

            // Apply customization before equipment so hair, body sliders, and censors are in place for outfit adjusters
            instance.ApplyCustomization(peer.LastCustomization ?? PacketPlayerCustomization.CreateDefault(peer.PeerId));
            instance.ApplyEquipment(peer.LastEquipment ?? PacketPlayerEquipment.CreateDefault(peer.PeerId));

            avatar.SetStageVisibility(ShouldPeerBeVisible(peer, localStage));

            _instances[peer.PeerId] = instance;
            _spawnRetryAfter.Remove(peer.PeerId);
            Plugin.Log.LogInfo($"[RemotePlayerManager] Successfully spawned RemotePlayer_{peer.PeerId} for '{peer.PlayerName}'");
            if (instance.GameObject != null)
                MultiplayerApiImpl.Instance.NotifyRemoteAvatarSpawned(peer.PeerId, instance.GameObject);
            return true;
        }
        catch (Exception ex)
        {
            _spawnRetryAfter[peer.PeerId] = UnityEngine.Time.unscaledTime + SpawnFailureCooldownSeconds;
            var go = avatar != null ? avatar.SafeGameObject : null;
            if (go != null)
            {
                go.SetActive(false);
                UnityEngine.Object.DestroyImmediate(go);
            }

            Plugin.Log.LogError($"[RemotePlayerManager] Failed to spawn RemotePlayer_{peer.PeerId} for '{peer.PlayerName}': {ex}");
            return false;
        }
    }
}
