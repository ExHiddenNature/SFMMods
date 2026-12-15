using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.AdultGoods;
using ExposureUnnoticed2.Master.Clothes;
using ExposureUnnoticed2.Master.Costume;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using SFM.Multiplayer.UI;
using UnityEngine;

namespace SFM.Multiplayer.Api.Internal;

internal sealed class MultiplayerApiImpl : IMultiplayerApi
{
    public static MultiplayerApiImpl Instance { get; } = new();

    private readonly Dictionary<string, PluginChannelImpl> _channels = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, MultiplayerPlayerView> _players = new();

    private MultiplayerApiImpl() { }

    public int ApiVersion => MultiplayerApi.CurrentApiVersion;
    public string ModVersion => MyPluginInfo.PLUGIN_VERSION;

    public bool IsConnected => NetworkManager.IsConnected;
    public bool IsHandshakeComplete => NetworkManager.IsHandshakeComplete;
    public bool IsHost => NetworkManager.IsHost;
    public bool IsLocalStageHost => NetworkManager.IsConnected && StageOwnershipManager.IsLocalStageOwner;
    public StageType LocalStage => NetworkManager.LocalStage;

    public IMultiplayerPlayer? LocalPlayer
    {
        get
        {
            if (!NetworkManager.IsHandshakeComplete || NetworkManager.LocalPeerId == 0)
                return null;

            return GetPlayer(NetworkManager.LocalPeerId);
        }
    }

    public IReadOnlyList<IMultiplayerPlayer> Players
    {
        get
        {
            if (!NetworkManager.IsHandshakeComplete)
                return Array.Empty<IMultiplayerPlayer>();

            SyncPlayersWithNetworkPeers();
            var list = new List<IMultiplayerPlayer>(_players.Count);
            foreach (var player in _players.Values)
            {
                if (player.IsConnected)
                    list.Add(player);
            }
            return list;
        }
    }

    public IReadOnlyList<IMultiplayerPlayer> RemotePlayers
    {
        get
        {
            if (!NetworkManager.IsHandshakeComplete)
                return Array.Empty<IMultiplayerPlayer>();

            SyncPlayersWithNetworkPeers();
            var list = new List<IMultiplayerPlayer>(_players.Count);
            foreach (var player in _players.Values)
            {
                if (player.IsConnected && !player.IsLocal)
                    list.Add(player);
            }
            return list;
        }
    }

    public IMultiplayerPlayer? GetPlayer(ulong peerId)
    {
        if (!NetworkManager.IsHandshakeComplete || peerId == 0)
            return null;

        if (_players.TryGetValue(peerId, out var existing) && existing.IsConnected)
            return existing;

        if (NetworkManager.Peers.TryGetValue(peerId, out var peer))
        {
            var created = new MultiplayerPlayerView(peer);
            _players[peerId] = created;
            return created;
        }

        return null;
    }

    public IReadOnlyList<IMultiplayerPlayer> GetPlayersInStage(StageType stage)
    {
        if (!NetworkManager.IsHandshakeComplete || stage == StageType.None)
            return Array.Empty<IMultiplayerPlayer>();

        SyncPlayersWithNetworkPeers();
        var list = new List<IMultiplayerPlayer>();
        foreach (var player in _players.Values)
        {
            if (player.IsConnected && player.CurrentStage == stage)
                list.Add(player);
        }
        return list;
    }

    public IPluginChannel RegisterChannel(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            throw new ArgumentException("Channel ID cannot be null or empty.", nameof(channelId));

        if (channelId.Length > PacketPluginChannelMessage.MaxChannelIdLength)
            throw new ArgumentException($"Channel ID exceeds max length of {PacketPluginChannelMessage.MaxChannelIdLength} characters.", nameof(channelId));

        if (_channels.ContainsKey(channelId))
            throw new InvalidOperationException($"Plugin channel '{channelId}' is already registered.");

        var channel = new PluginChannelImpl(this, channelId);
        _channels[channelId] = channel;
        Plugin.Log.LogInfo($"[ModApi] Registered plugin channel '{channelId}'");
        return channel;
    }

    public bool IsChannelRegistered(string channelId)
    {
        return !string.IsNullOrEmpty(channelId) && _channels.ContainsKey(channelId);
    }

    public IDisposable RegisterPlayerInteraction(
        string id,
        Func<PlayerInteractionContext, IReadOnlyList<InteractMenuOption>?> optionsProvider)
    {
        return PlayerInteractionManager.RegisterProvider(id, optionsProvider);
    }

    public void OpenInteractMenu(IReadOnlyList<InteractMenuOption> options)
    {
        PlayerInteractionManager.OpenInteractMenu(options);
    }

    public IDisposable RegisterPluginTab(PluginTabRegistration registration)
    {
        return PluginTabRegistry.Register(registration);
    }

    internal void UnregisterChannel(PluginChannelImpl channel)
    {
        if (_channels.TryGetValue(channel.ChannelId, out var registered) && ReferenceEquals(registered, channel))
        {
            _channels.Remove(channel.ChannelId);
            Plugin.Log.LogInfo($"[ModApi] Unregistered plugin channel '{channel.ChannelId}'");
        }
    }

    public event Action<SessionConnectedEventArgs>? Connected;
    public event Action<SessionDisconnectedEventArgs>? Disconnected;
    public event Action<PlayerEventArgs>? PlayerJoined;
    public event Action<PlayerLeftEventArgs>? PlayerLeft;
    public event Action<PlayerStageChangedEventArgs>? PlayerStageChanged;
    public event Action<LocalStageChangedEventArgs>? LocalStageChanged;
    public event Action<StageHostChangedEventArgs>? StageHostChanged;
    public event Action<PlayerAvatarEventArgs>? PlayerAvatarSpawned;
    public event Action<PlayerAvatarEventArgs>? PlayerAvatarDespawning;

    private void SyncPlayersWithNetworkPeers()
    {
        foreach (var peer in NetworkManager.Peers.Values)
        {
            if (!_players.TryGetValue(peer.PeerId, out var existing) || !existing.IsConnected || !ReferenceEquals(existing.Peer, peer))
                _players[peer.PeerId] = new MultiplayerPlayerView(peer);
        }
    }

    internal void NotifyConnected()
    {
        _players.Clear();
        SyncPlayersWithNetworkPeers();

        var localPlayer = LocalPlayer;
        if (localPlayer == null)
            return;

        InvokeSafely(Connected, new SessionConnectedEventArgs(NetworkManager.IsHost, localPlayer), nameof(Connected));
    }

    internal void NotifyDisconnected(string reason)
    {
        if (_players.Count == 0 && Disconnected == null)
            return;

        foreach (var player in _players.Values)
            player.MarkDisconnected();
        _players.Clear();

        InvokeSafely(Disconnected, new SessionDisconnectedEventArgs(reason), nameof(Disconnected));
    }

    internal void NotifyPeerJoined(NetworkPeer peer)
    {
        if (!NetworkManager.IsHandshakeComplete)
            return;

        var view = new MultiplayerPlayerView(peer);
        _players[peer.PeerId] = view;
        InvokeSafely(PlayerJoined, new PlayerEventArgs(view), nameof(PlayerJoined));
    }

    internal void NotifyPeerLeft(ulong peerId, string reason)
    {
        if (_players.TryGetValue(peerId, out var view))
        {
            view.MarkDisconnected();
            _players.Remove(peerId);
            InvokeSafely(PlayerLeft, new PlayerLeftEventArgs(view, reason), nameof(PlayerLeft));
        }
    }

    internal void NotifyPeerStageChanged(ulong peerId, StageType oldStage, StageType newStage)
    {
        if (GetPlayer(peerId) is not MultiplayerPlayerView view)
            return;

        InvokeSafely(PlayerStageChanged, new PlayerStageChangedEventArgs(view, oldStage, newStage), nameof(PlayerStageChanged));
    }

    internal void NotifyLocalStageChanged(StageType oldStage, StageType newStage)
    {
        InvokeSafely(LocalStageChanged, new LocalStageChangedEventArgs(oldStage, newStage), nameof(LocalStageChanged));
    }

    internal void NotifyStageHostChanged(StageType stage, ulong ownerPeerId)
    {
        if (!NetworkManager.IsHandshakeComplete)
            return;

        var owner = ownerPeerId != 0 ? GetPlayer(ownerPeerId) : null;
        InvokeSafely(StageHostChanged, new StageHostChangedEventArgs(stage, ownerPeerId, owner), nameof(StageHostChanged));
    }

    internal void NotifyRemoteAvatarSpawned(ulong peerId, GameObject gameObject)
    {
        if (gameObject == null)
            return;

        var player = GetPlayer(peerId);
        if (player == null)
            return;

        InvokeSafely(PlayerAvatarSpawned, new PlayerAvatarEventArgs(player, gameObject), nameof(PlayerAvatarSpawned));
    }

    internal void NotifyRemoteAvatarDespawning(ulong peerId, GameObject gameObject)
    {
        if (gameObject == null)
            return;

        if (!_players.TryGetValue(peerId, out var player))
            return;

        InvokeSafely(PlayerAvatarDespawning, new PlayerAvatarEventArgs(player, gameObject), nameof(PlayerAvatarDespawning));
    }

    internal void DispatchPluginMessage(PacketPluginChannelMessage packet)
    {
        if (!_channels.TryGetValue(packet.ChannelId, out var channel) || channel.IsDisposed)
            return;

        var sender = GetPlayer(packet.SenderPeerId);
        var delivery = packet.DeliveryChannel == PacketChannel.Unreliable
            ? ChannelDelivery.Unreliable
            : ChannelDelivery.Reliable;

        var message = new PluginMessage(
            packet.ChannelId,
            packet.SenderPeerId,
            sender,
            delivery,
            packet.Scope == PluginChannelRouteScope.Stage,
            packet.Stage,
            packet.Payload);

        channel.RaiseMessageReceived(message);
    }

    private static void InvokeSafely<T>(Action<T>? multicast, T args, string eventName)
    {
        if (multicast == null)
            return;

        foreach (var handler in multicast.GetInvocationList())
        {
            try
            {
                ((Action<T>)handler)(args);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[ModApi] Exception in {eventName} subscriber: {ex}");
            }
        }
    }

    internal sealed class PluginChannelImpl : IPluginChannel
    {
        private readonly MultiplayerApiImpl _owner;
        private bool _warnedOversizedUnreliable;

        public string ChannelId { get; }
        public bool IsDisposed { get; private set; }

        public event Action<PluginMessage>? MessageReceived;

        public PluginChannelImpl(MultiplayerApiImpl owner, string channelId)
        {
            _owner = owner;
            ChannelId = channelId;
        }

        public void SendToAll(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)
        {
            SendInternal(PluginChannelRouteScope.All, StageType.None, 0, data, delivery);
        }

        public void SendToStage(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)
        {
            SendInternal(PluginChannelRouteScope.Stage, NetworkManager.LocalStage, 0, data, delivery);
        }

        public void SendToStage(StageType stage, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)
        {
            SendInternal(PluginChannelRouteScope.Stage, stage, 0, data, delivery);
        }

        public void SendToPeer(ulong targetPeerId, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)
        {
            if (targetPeerId == 0 || targetPeerId == NetworkManager.LocalPeerId)
                return;

            SendInternal(PluginChannelRouteScope.Peer, StageType.None, targetPeerId, data, delivery);
        }

        private void SendInternal(
            PluginChannelRouteScope scope,
            StageType stage,
            ulong targetPeerId,
            byte[] data,
            ChannelDelivery delivery)
        {
            if (IsDisposed)
                throw new ObjectDisposedException(nameof(IPluginChannel), $"Plugin channel '{ChannelId}' has been disposed.");

            if (data == null)
                throw new ArgumentNullException(nameof(data));

            if (data.Length > PacketPluginChannelMessage.MaxPayloadBytes)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(data),
                    data.Length,
                    $"Plugin channel payload exceeds maximum size of {PacketPluginChannelMessage.MaxPayloadBytes} bytes.");
            }

            if (!NetworkManager.IsHandshakeComplete)
                return;

            if (scope == PluginChannelRouteScope.Stage && stage == StageType.None)
                return;

            if (scope == PluginChannelRouteScope.Peer && !NetworkManager.Peers.ContainsKey(targetPeerId))
                return;

            if (delivery == ChannelDelivery.Unreliable
                && data.Length > PacketPluginChannelMessage.RecommendedMaxUnreliableBytes
                && !_warnedOversizedUnreliable)
            {
                _warnedOversizedUnreliable = true;
                Plugin.Log.LogWarning(
                    $"[ModApi] Channel '{ChannelId}' sent an Unreliable payload of {data.Length} bytes " +
                    $"(recommended <= {PacketPluginChannelMessage.RecommendedMaxUnreliableBytes} bytes to avoid UDP fragmentation/drops).");
            }

            var packetChannel = delivery == ChannelDelivery.Unreliable ? PacketChannel.Unreliable : PacketChannel.Reliable;
            var packet = new PacketPluginChannelMessage
            {
                SenderPeerId = NetworkManager.LocalPeerId,
                TargetPeerId = targetPeerId,
                Stage = stage,
                Scope = scope,
                DeliveryChannel = packetChannel,
                ChannelId = ChannelId,
                Payload = data,
            };

            NetworkManager.SendPluginChannelPacket(packet);
        }

        internal void RaiseMessageReceived(PluginMessage message)
        {
            var handlers = MessageReceived;
            if (handlers == null)
                return;

            foreach (var handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<PluginMessage>)handler)(message);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"[ModApi] Exception in MessageReceived handler for channel '{ChannelId}': {ex}");
                }
            }
        }

        public void Dispose()
        {
            if (IsDisposed)
                return;

            IsDisposed = true;
            MessageReceived = null;
            _owner.UnregisterChannel(this);
        }
    }

    internal sealed class MultiplayerPlayerView : IMultiplayerPlayer
    {
        private bool _isConnected = true;

        internal NetworkPeer Peer { get; }

        public ulong PeerId => Peer.PeerId;
        public string Name => Peer.PlayerName;
        public bool IsLocal => Peer.IsLocal;
        public bool IsHost => Peer.PeerId != 0 && Peer.PeerId == NetworkManager.HostPeerId;

        public bool IsStageHost
        {
            get
            {
                if (!IsConnected || Peer.CurrentStage == StageType.None)
                    return false;

                return StageOwnershipManager.GetStageOwnerPeerId(Peer.CurrentStage) == Peer.PeerId;
            }
        }

        public bool IsConnected => _isConnected && NetworkManager.IsHandshakeComplete;
        public StageType CurrentStage => Peer.CurrentStage;
        public bool IsInLocalStage => IsConnected && Peer.CurrentStage != StageType.None && Peer.CurrentStage == NetworkManager.LocalStage;

        public GameObject? GameObject
        {
            get
            {
                if (!IsConnected)
                    return null;

                if (Peer.IsLocal)
                {
                    var pc = PlayerController.Instance;
                    return pc != null ? pc.gameObject : null;
                }

                if (RemotePlayerManager.Instances.TryGetValue(Peer.PeerId, out var instance) && instance.IsAlive)
                    return instance.GameObject;

                return null;
            }
        }

        public bool HasSpawnedAvatar => GameObject != null;

        public bool IsVisible
        {
            get
            {
                var go = GameObject;
                return go != null && go.activeInHierarchy;
            }
        }

        public Vector3 Position
        {
            get
            {
                if (!IsConnected)
                    return Vector3.zero;

                var go = GameObject;
                if (go != null)
                    return go.transform.position;

                return Peer.IsLocal ? Vector3.zero : Peer.LastPosition;
            }
        }

        public float RotationY
        {
            get
            {
                if (!IsConnected)
                    return 0f;

                var go = GameObject;
                if (go != null)
                    return go.transform.eulerAngles.y;

                return Peer.IsLocal ? 0f : Peer.LastRotationY;
            }
        }

        public IPlayerSyncedState State { get; }

        public MultiplayerPlayerView(NetworkPeer peer)
        {
            Peer = peer;
            State = new PlayerSyncedStateView(this);
        }

        internal void MarkDisconnected()
        {
            _isConnected = false;
        }
    }

    internal sealed class PlayerSyncedStateView : IPlayerSyncedState
    {
        private readonly MultiplayerPlayerView _player;

        public PlayerSyncedStateView(MultiplayerPlayerView player)
        {
            _player = player;
        }

        private NetworkPeer Peer => _player.Peer;

        public bool HasEquipmentState
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                return Peer.IsLocal ? GameState.GameStateData != null : Peer.LastEquipment != null;
            }
        }

        public bool HasAnimationState
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                return Peer.IsLocal ? PlayerController.Instance?.Pca?.Animator != null : Peer.HasAnimationState;
            }
        }

        public ClothesType CurrentClothes
        {
            get
            {
                if (!_player.IsConnected)
                    return ClothesType.None;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.PlayerCurrentClothes ?? ClothesType.None;

                return Peer.LastEquipment?.Clothes ?? ClothesType.None;
            }
        }

        public PlayerStateModel.ClothesState ClothesAState
        {
            get
            {
                if (!_player.IsConnected)
                    return default;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.PlayerCurrentClothesAState ?? default;

                return Peer.LastEquipment != null ? Peer.LastEquipment.ClothesAState : default;
            }
        }

        public PlayerStateModel.ClothesState ClothesBState
        {
            get
            {
                if (!_player.IsConnected)
                    return default;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.PlayerCurrentClothesBState ?? default;

                return Peer.LastEquipment != null ? Peer.LastEquipment.ClothesBState : default;
            }
        }

        public bool IsHandcuffed
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.PlayerIsAttachHandcuffs ?? false;

                return Peer.LastEquipment?.IsAttachHandcuffs ?? false;
            }
        }

        public MAdultGoodsType AttachedHandcuffType
        {
            get
            {
                if (!_player.IsConnected)
                    return default;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.AttachedHandcuffType ?? default;

                return Peer.LastEquipment != null ? Peer.LastEquipment.AttachedHandcuffType : default;
            }
        }

        public bool IsFutanari
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                if (Peer.IsLocal)
                    return GameState.GameStateData?.IsActiveFutanari ?? false;

                return Peer.LastEquipment?.IsActiveFutanari ?? false;
            }
        }

        public bool IsCrouching
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                if (Peer.IsLocal)
                {
                    var anim = PlayerController.Instance?.Pca?.Animator;
                    return anim != null && anim.GetBool(PlayerSyncManager.HashIsCrouch);
                }

                return Peer.LastIsCrouching;
            }
        }

        public bool IsBareta
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                if (Peer.IsLocal)
                {
                    var anim = PlayerController.Instance?.Pca?.Animator;
                    return anim != null && anim.GetBool(PlayerSyncManager.HashIsBareta);
                }

                return Peer.LastIsBareta;
            }
        }

        public bool IsEcstasy
        {
            get
            {
                if (!_player.IsConnected)
                    return false;

                if (Peer.IsLocal)
                {
                    var anim = PlayerController.Instance?.Pca?.Animator;
                    return anim != null && anim.GetBool(PlayerSyncManager.HashIsEcstasy);
                }

                return Peer.LastIsEcstasy;
            }
        }

        public float MoveSpeed
        {
            get
            {
                if (!_player.IsConnected)
                    return 0f;

                if (Peer.IsLocal)
                {
                    var anim = PlayerController.Instance?.Pca?.Animator;
                    return anim != null ? anim.GetFloat(PlayerSyncManager.HashSpeed) : 0f;
                }

                return Peer.LastMoveSpeed;
            }
        }

        public IReadOnlyList<int> ActiveCosplayParts
        {
            get
            {
                if (!_player.IsConnected)
                    return Array.Empty<int>();

                if (Peer.IsLocal)
                {
                    var dict = GameState.GameStateData?.PlayerCosplayPartsDict;
                    if (dict == null)
                        return Array.Empty<int>();

                    var parts = new List<int>();
                    foreach (var (uniqueId, isActive) in dict)
                    {
                        if (isActive)
                            parts.Add(uniqueId);
                    }
                    return parts;
                }

                return Peer.LastEquipment?.ActiveCosplayParts ?? (IReadOnlyList<int>)Array.Empty<int>();
            }
        }

        public bool HasCostume(CostumeType costume)
        {
            if (!_player.IsConnected)
                return false;

            if (Peer.IsLocal)
            {
                var dict = GameState.GameStateData?.PlayerCostumeDict;
                return dict != null && dict.TryGetValue(costume, out bool active) && active;
            }

            if (Peer.LastEquipment == null)
                return false;

            int bit = (int)costume;
            return bit >= 0 && bit < 16 && (Peer.LastEquipment.CostumeMask & (1 << bit)) != 0;
        }

        public bool HasAdultGoods(MAdultGoodsType goods)
        {
            if (!_player.IsConnected)
                return false;

            if (Peer.IsLocal)
            {
                var dict = GameState.GameStateData?.MAdultGoodsDict;
                return dict != null && dict.TryGetValue(goods, out bool active) && active;
            }

            if (Peer.LastEquipment == null)
                return false;

            int bit = (int)goods;
            return bit >= 0 && bit < 16 && (Peer.LastEquipment.AdultGoodsMask & (1 << bit)) != 0;
        }
    }
}
