using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.ObjectUI.InGame.MessagePanel;
using ExposureUnnoticed2.ObjectUI.SystemMenu;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.Sound;
using SFM.Multiplayer.Api.Internal;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking.Serialization;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;

namespace SFM.Multiplayer.Networking;

public class NetworkPeer
{
    public ulong PeerId { get; set; }
    public string? Identifier { get; set; }
    public string PlayerName { get; set; } = null!;
    public StageType CurrentStage { get; set; } = StageType.None;
    public bool HasStageSequence { get; set; }
    public ushort LastStageSequence { get; set; }
    public Vector3 SpawnPosition { get; set; } = Vector3.zero;
    public float SpawnRotationY { get; set; } = 0f;

    public bool IsLocal => NetworkManager.LocalPeerId == PeerId;

    public PacketPlayerCustomization? LastCustomization { get; set; }
    public PacketPlayerEquipment? LastEquipment { get; set; }

    public bool HasAnimationState { get; set; }
    public Vector3 LastPosition { get; set; }
    public float LastRotationY { get; set; }
    public float LastMoveSpeed { get; set; }
    public bool LastIsCrouching { get; set; }
    public bool LastIsBareta { get; set; }
    public bool LastIsEcstasy { get; set; }
}

public static class NetworkManager
{
    public static INetworkTransport? Transport { get; private set; } = null;
    public static Dictionary<ulong, NetworkPeer> Peers { get; } = new();

    public static bool IsConnected => Transport != null && Transport.IsRunning;
    public static bool IsHandshakeComplete => IsConnected && LocalPeerId != 0 && Peers.ContainsKey(LocalPeerId);
    public static bool IsHost => Transport != null && Transport.IsHost;
    public static ulong LocalPeerId = 0;
    public static ulong HostPeerId = 0;
    public static ushort LocalStageSequence { get; private set; }

    public static string LocalPlayerName { get; private set; } = "Manaka";
    public static StageType LocalStage => InGameManager.Instance?.CurrentStageController?.StageType ?? StageType.None;

    private static bool _isDisconnecting;
    private static bool _initialized;
    private static string _hostPassword = string.Empty;
    private static string _pendingPassword = string.Empty;
    private static string _disconnectReason = "Disconnected";
    private static readonly HashSet<ulong> _allowedSteamPeers = new();

    public static event Action<string>? OnJoinRejected;
    private static readonly Dictionary<PacketTarget, Dictionary<PacketType, Func<BinaryReader, BasePacket>>> _packets = new();
    private static readonly Dictionary<PacketType, PacketChannel> _packetChannels = new();
    private static readonly Dictionary<(PacketTarget, PacketType), List<(PacketFlags, Action<ulong, BasePacket>)>> _listeners = new();

    public static void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        StageOwnershipManager.GlobalOwnershipChanged += (stage, ownerPeerId, _) =>
            MultiplayerApiImpl.Instance.NotifyStageHostChanged(stage, ownerPeerId);

        var assembly = Assembly.GetExecutingAssembly();

        // Validate that all PacketAttributes are part of a BasePacket
        var nonPacketTypesWithAttribute = assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<PacketAttribute>() != null && !typeof(BasePacket).IsAssignableFrom(t))
            .ToList();
        if (nonPacketTypesWithAttribute.Any())
        {
            throw new InvalidOperationException(
                $"The following types have [Packet] but do not inherit from BasePacket: " +
                $"{string.Join(", ", nonPacketTypesWithAttribute.Select(t => t.FullName))}");
        }

        // Validate that all BasePackets have a PacketAttribute attached
        var packetsMissingAttribute = assembly.GetTypes()
            .Where(t => typeof(BasePacket).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<PacketAttribute>() == null)
            .ToList();
        if (packetsMissingAttribute.Any())
        {
            throw new InvalidOperationException(
                $"The following concrete BasePacket classes are missing the [Packet] attribute: " +
                $"{string.Join(", ", packetsMissingAttribute.Select(t => t.FullName))}");
        }

        // Track every packet
        foreach (var type in assembly.GetTypes().Where(t => typeof(BasePacket).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var attribute = type.GetCustomAttribute<PacketAttribute>();
            if (attribute == null)
                continue;

            var method = type.GetMethod("Deserialize", BindingFlags.Public | BindingFlags.Static, [typeof(BinaryReader)]);
            if (method == null)
                throw new InvalidOperationException($"Type '{type.FullName}' is missing a 'public static {type.Name} Deserialize(BinaryReader)' method");

            var readerParam = Expression.Parameter(typeof(BinaryReader), "reader");
            var callExp = Expression.Call(method, readerParam);
            var castExp = Expression.Convert(callExp, typeof(BasePacket));
            Func<BinaryReader, BasePacket> factory = Expression.Lambda<Func<BinaryReader, BasePacket>>(castExp, readerParam).Compile();

            var targets = attribute.Target switch
            {
                PacketTarget.Both => [PacketTarget.Client, PacketTarget.Host],
                _ => new[] { attribute.Target }
            };

            foreach (var target in targets)
            {
                Plugin.Log.LogInfo($"Registering packet {attribute.Type} for {target}");

                if (!_packets.TryGetValue(target, out var packetMap))
                {
                    packetMap = new Dictionary<PacketType, Func<BinaryReader, BasePacket>>();
                    _packets[target] = packetMap;
                }

                if (packetMap.ContainsKey(attribute.Type))
                    throw new InvalidOperationException($"Duplicate packet registration for Target: {target}, Type: {attribute.Type}");

                packetMap[attribute.Type] = factory;
            }

            _packetChannels[attribute.Type] = attribute.Channel;
        }

        // Register listeners
        var methods = assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(m => m.GetCustomAttribute<PacketListenerAttribute>() != null);
        foreach (var method in methods)
        {
            var listenerAttr = method.GetCustomAttribute<PacketListenerAttribute>()!;
            var parameters = method.GetParameters();
            if (
                parameters.Length != 2 ||
                parameters[0].ParameterType != typeof(ulong) ||
                !typeof(BasePacket).IsAssignableFrom(parameters[1].ParameterType) ||
                parameters[1].ParameterType == typeof(BasePacket)
            )
                throw new InvalidOperationException($"Method '{method.DeclaringType?.FullName}.{method.Name}' decorated with [PacketListener] must have signature: (ulong, Derived : BasePacket)");

            // Resolve the PacketType enum from the packet class's [Packet] attribute
            var packetClassType = parameters[1].ParameterType;
            var packetAttr = packetClassType.GetCustomAttribute<PacketAttribute>();
            if (packetAttr == null)
                throw new InvalidOperationException($"Packet class '{packetClassType.FullName}' used in listener '{method.Name}' is missing [Packet] attribute");

            // Parameters for compiled lambda: (ulong peerId, BasePacket packet)
            var peerIdParam = Expression.Parameter(typeof(ulong), "peerId");
            var packetParam = Expression.Parameter(typeof(BasePacket), "packet");
            var castParam = Expression.Convert(packetParam, packetClassType);

            // Call: Method(peerId, (ConcretePacket)packet)
            Expression callExpression = Expression.Call(method, peerIdParam, castParam);
            var compiledCallback = Expression.Lambda<Action<ulong, BasePacket>>(callExpression, peerIdParam, packetParam).Compile();

            var targets = listenerAttr.Target switch
            {
                PacketTarget.Both => [PacketTarget.Client, PacketTarget.Host],
                _ => new[] { listenerAttr.Target }
            };

            foreach (var target in targets)
            {
                var key = (target, packetAttr.Type);
                if (!_listeners.TryGetValue(key, out var callbacks))
                {
                    callbacks = new List<(PacketFlags, Action<ulong, BasePacket>)>();
                    _listeners[key] = callbacks;
                }

                callbacks.Add((listenerAttr.Flags, compiledCallback));
            }
        }
    }

    public static void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || LocalPlayerName == name)
            return;

        LocalPlayerName = name;

        if (IsHandshakeComplete)
        {
            if (Peers.TryGetValue(LocalPeerId, out var localPeer))
                localPeer.PlayerName = name;

            new PacketPeerNameChanged
            {
                PeerId = LocalPeerId,
                PlayerName = name,
            }.Send();
        }
    }

    public static void NotifyLocalStageChanged(StageType stage)
    {
        if (!IsHandshakeComplete)
            return;

        LocalStageSequence = unchecked((ushort)(LocalStageSequence + 1));
        if (LocalStageSequence == 0)
            LocalStageSequence = 1;

        StageType oldStage = StageType.None;
        if (Peers.TryGetValue(LocalPeerId, out var localPeer))
        {
            if (localPeer.CurrentStage == stage && localPeer.HasStageSequence)
                return;
            oldStage = localPeer.CurrentStage;
            localPeer.CurrentStage = stage;
            localPeer.LastStageSequence = LocalStageSequence;
            localPeer.HasStageSequence = true;
        }

        if (IsHost)
            StageOwnershipManager.HostOnPeerStageChanged(LocalPeerId, oldStage, stage);
        else if (stage == StageType.None)
            StageOwnershipManager.ClientOnLocalStageLeft(oldStage);

        new PacketPeerStageChanged
        {
            PeerId = LocalPeerId,
            Stage = stage,
            StageSequence = LocalStageSequence,
        }.Send();

        MultiplayerApiImpl.Instance.NotifyLocalStageChanged(oldStage, stage);
    }

    private static void SetupTransport(INetworkTransport transport)
    {
        Transport = transport;
        Transport.OnPeerConnected += HandlePeerConnected;
        Transport.OnPeerDisconnected += HandlePeerDisconnected;
        Transport.OnDataReceived += HandleDataReceived;
    }

    public static bool StartHost(INetworkTransport transport, int port = 7777, string? password = null)
    {
        Disconnect();
        _hostPassword = transport is LiteNetLibTransport ? (password ?? string.Empty) : string.Empty;
        _allowedSteamPeers.Clear();
        SetupTransport(transport);
        if (transport.StartHost(port))
        {
            LocalPeerId = transport.LocalPeerId;
            HostPeerId = transport.LocalPeerId;

            Peers[LocalPeerId] = new NetworkPeer
            {
                PeerId = LocalPeerId,
                PlayerName = LocalPlayerName,
                CurrentStage = LocalStage,
            };

            StageOwnershipManager.InitializeHost(LocalPeerId, LocalStage);
            Plugin.Log.LogInfo($"[NetworkManager] Started host. LocalPeerId: {LocalPeerId}, HostPeerId: {HostPeerId}");
            MultiplayerApiImpl.Instance.NotifyConnected();
            return true;
        }

        Disconnect();
        return false;
    }

    public static bool Connect(INetworkTransport transport, string targetAddressOrSteamId, int port = 7777, string? password = null)
    {
        Disconnect();
        LocalPeerId = 0;
        HostPeerId = 0;
        _pendingPassword = transport is LiteNetLibTransport ? (password ?? string.Empty) : string.Empty;
        SetupTransport(transport);
        if (transport.Connect(targetAddressOrSteamId, port))
            return true;

        Disconnect();
        return false;
    }

    public static void Disconnect()
    {
        if (_isDisconnecting)
            return;
        _isDisconnecting = true;

        bool wasConnected = IsHandshakeComplete || Transport != null;
        string reason = _disconnectReason;
        _disconnectReason = "Disconnected";

        try
        {
            if (Transport != null)
            {
                Transport.OnPeerConnected -= HandlePeerConnected;
                Transport.OnPeerDisconnected -= HandlePeerDisconnected;
                Transport.OnDataReceived -= HandleDataReceived;
                Transport.Disconnect();
                Transport = null;
            }

            LocalPeerId = 0;
            HostPeerId = 0;
            LocalStageSequence = 0;
            _hostPassword = string.Empty;
            _pendingPassword = string.Empty;
            _allowedSteamPeers.Clear();
            BackpackManager.OnLocalDisconnectedCleanup();
            Peers.Clear();
            PlayerSyncManager.ClearPendingCustomization();
            StageOwnershipManager.ClearAll();
            PlayerInteractionManager.ClearAll();
            RemotePlayerManager.ClearAll();

            if (wasConnected)
                MultiplayerApiImpl.Instance.NotifyDisconnected(reason);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NetworkManager] Error during disconnect: {ex}");
        }
        finally
        {
            _isDisconnecting = false;
        }
    }

    public static void Update()
    {
        if (Transport != null)
            Transport.PollEvents();
    }

    private static void HandlePeerConnected(ulong peerId)
    {
        Plugin.Log.LogInfo($"[NetworkManager] Transport peer connected: {peerId}");
        if (!IsHost)
        {
            new PacketClientJoinRequest
            {
                Version = MyPluginInfo.PLUGIN_VERSION,
                PlayerName = LocalPlayerName,
                CurrentStage = LocalStage,
                Password = Transport is LiteNetLibTransport ? _pendingPassword : string.Empty,
            }.Send();
        }
    }

    private static void HandlePeerDisconnected(ulong peerId, string reason)
    {
        Plugin.Log.LogInfo($"[NetworkManager] Peer {peerId} disconnected. Reason: {reason}");
        StageType oldStage = StageType.None;
        bool wasKnownPeer = Peers.TryGetValue(peerId, out var peer);
        if (wasKnownPeer && peer != null)
        {
            oldStage = peer.CurrentStage;
            RemotePlayerManager.OnPeerRemoved(peerId);
            Peers.Remove(peerId);
            AmbientSyncManager.OnPeerLeftCurrentStage(peerId);
            NpcDetectionSyncManager.OnPeerLeftCurrentStage(peerId);
        }

        if (IsHost)
        {
            if (wasKnownPeer)
            {
                StageOwnershipManager.HostOnPeerLeft(peerId, oldStage);
                MultiplayerApiImpl.Instance.NotifyPeerLeft(peerId, reason);
                new PacketPeerLeft
                {
                    PeerId = peerId,
                    Reason = reason,
                }.Send();
            }
        }
        else if (!IsHandshakeComplete || peerId == HostPeerId)
        {
            // Host disconnected or connection failed before handshake completed
            ShowErrorMessage($"Disconnected: {reason}");
            _disconnectReason = reason;
            Disconnect();
        }
    }

    private static void HandleDataReceived(ulong senderPeerId, byte[] data, PacketChannel channel)
    {
        if (data == null || data.Length < 6)
        {
            Plugin.Log.LogWarning($"[NetworkManager] Ignoring malformed/short packet from peer {senderPeerId}");
            return;
        }

        try
        {
            using var stream = new MemoryStream(data);
            using var reader = new BinaryReader(stream);
            var ourTarget = IsHost ? PacketTarget.Host : PacketTarget.Client;
            if (!_packets.TryGetValue(ourTarget, out var packets))
            {
                Plugin.Log.LogWarning($"[NetworkManager] No packets registered for {ourTarget}");
                return;
            }

            var magic = reader.ReadUInt32();
            if (magic != Constants.NETWORK_MAGIC)
            {
                Plugin.Log.LogWarning($"[NetworkManager] Peer {senderPeerId} sent invalid packet magic");
                if (!IsHost)
                    Disconnect();
                else
                    Transport?.DisconnectPeer(senderPeerId, "Invalid packet magic");
                return;
            }

            var packetType = (PacketType)reader.ReadUInt16();
            if (!packets.TryGetValue(packetType, out var factory))
            {
                Plugin.Log.LogWarning($"[NetworkManager] Missing packet factory for {packetType} received on {ourTarget}");
                return;
            }

            var packet = factory.Invoke(reader);
            if (!_listeners.TryGetValue((ourTarget, packetType), out var entries) || entries.Count <= 0)
            {
                Plugin.Log.LogWarning($"[NetworkManager] Packet {packetType} for {ourTarget} has no listeners");
                return;
            }

            bool peerKnown = Peers.ContainsKey(senderPeerId);
            bool handledValidly = false;
            bool shouldRelayStagePacket = false;

            if (packet is IStageRoutedPacket stagePacket)
            {
                if (!peerKnown)
                {
                    Plugin.Log.LogWarning($"[NetworkManager] Ignoring {packetType} from unauthenticated peer {senderPeerId}");
                    return;
                }

                byte[] stageRelayData = data;
                if (IsHost && stagePacket.SenderPeerId != senderPeerId)
                {
                    stagePacket.SenderPeerId = senderPeerId;
                    stageRelayData = packet.SerializeToPayload(packetType);
                }

                shouldRelayStagePacket = IsHost && senderPeerId != LocalPeerId;
                bool isForLocalPeer = stagePacket.TargetPeerId != 0
                    ? stagePacket.TargetPeerId == LocalPeerId
                    : (stagePacket.Stage == StageType.None || stagePacket.Stage == LocalStage);

                if (isForLocalPeer)
                {
                    foreach (var (packetFlags, callback) in entries)
                    {
                        if (packetFlags.HasFlag(PacketFlags.IgnoreSelf) && stagePacket.SenderPeerId == LocalPeerId)
                            continue;

                        if (packetFlags.HasFlag(PacketFlags.Connectionless))
                        {
                            Plugin.Log.LogWarning($"[NetworkManager] Packet {packetType} has flag {PacketFlags.Connectionless} but peer {senderPeerId} is already known");
                            continue;
                        }

                        callback(senderPeerId, packet);
                    }
                }

                if (shouldRelayStagePacket)
                {
                    var relayChannel = _packetChannels.TryGetValue(packetType, out var registeredChannel) ? registeredChannel : channel;
                    if (stagePacket.TargetPeerId != 0)
                    {
                        if (stagePacket.TargetPeerId != LocalPeerId && Peers.ContainsKey(stagePacket.TargetPeerId))
                            Transport?.SendPacket(stagePacket.TargetPeerId, stageRelayData, relayChannel);
                    }
                    else
                    {
                        SendToStagePeers(stagePacket.Stage, stageRelayData, relayChannel, excludePeerId: senderPeerId);
                    }
                }
                return;
            }

            byte[]? rewrittenRelayData = null;
            foreach (var (packetFlags, callback) in entries)
            {
                if (packetFlags.HasFlag(PacketFlags.IgnoreSelf))
                {
                    if (packet is IPlayerPacket playerPacket)
                    {
                        if (playerPacket.PeerId == LocalPeerId)
                            continue;
                    }
                    else
                    {
                        Plugin.Log.LogError($"[NetworkManager] Packet {packetType} has flag {PacketFlags.IgnoreSelf} but does not implement 'IPlayerPacket'");
                        continue;
                    }
                }

                if (packetFlags.HasFlag(PacketFlags.Connectionless))
                {
                    if (peerKnown)
                    {
                        Plugin.Log.LogWarning($"[NetworkManager] Packet {packetType} has flag {PacketFlags.Connectionless} but peer {senderPeerId} is already known");
                        continue;
                    }
                }
                else
                {
                    if (!peerKnown)
                    {
                        Plugin.Log.LogWarning($"[NetworkManager] Ignoring {packetType} from unauthenticated peer {senderPeerId}");
                        continue;
                    }
                }

                if (IsHost && peerKnown && packet is IPlayerPacket senderPacket && senderPacket.PeerId != senderPeerId)
                {
                    senderPacket.PeerId = senderPeerId;
                    rewrittenRelayData ??= packet.SerializeToPayload(packetType);
                }

                callback(senderPeerId, packet);
                handledValidly = true;
            }

            // Host relay: Only relay authenticated player packets using authoritative PacketAttribute.Channel
            if (IsHost && peerKnown && senderPeerId != LocalPeerId && packet is IPlayerPacket && handledValidly)
            {
                var relayChannel = _packetChannels.TryGetValue(packetType, out var registeredChannel) ? registeredChannel : channel;
                RelayPacketToOthers(senderPeerId, rewrittenRelayData ?? data, relayChannel);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NetworkManager] Failed processing packet from peer {senderPeerId}: {ex}");
        }
    }

    public static void SendToStagePeers(StageType stage, byte[] data, PacketChannel channel, ulong excludePeerId = 0)
    {
        if (Transport == null || !IsHost || stage == StageType.None)
            return;

        foreach (var peer in Peers.Values)
        {
            if (peer.IsLocal || peer.PeerId == excludePeerId)
                continue;
            if (peer.CurrentStage == stage)
                Transport.SendPacket(peer.PeerId, data, channel);
        }
    }

    public static void RelayPacketToOthers(ulong senderPeerId, byte[] data, PacketChannel channel)
    {
        if (Transport == null || !IsHost)
            return;

        foreach (var peerId in Peers.Keys)
        {
            if (peerId != LocalPeerId && peerId != senderPeerId)
                Transport.SendPacket(peerId, data, channel);
        }
    }

    internal static void ShowErrorMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        OnJoinRejected?.Invoke(message);

        if (MessagePanelView.Instance == null || UiSoundPlayer.Instance == null || GameState.OptionData == null)
            return;

        try
        {
            MessagePanelView.AddMessage(message, MessagePanelView.MessageType.Caution);
        }
        catch
        {
            // Ignore transient UI state during scene transitions
        }
    }

    public static void AllowSteamPlayer(ulong steamId)
    {
        if (!IsHost || Transport is not SteamworksTransport || steamId == 0 || steamId == LocalPeerId)
            return;

        if (Plugin.BanService.IsBanned(steamId.ToString()))
        {
            Plugin.Log.LogWarning($"[NetworkManager] Ignoring Steam invite allowlist for banned SteamID {steamId}.");
            return;
        }

        if (_allowedSteamPeers.Add(steamId))
            Plugin.Log.LogInfo($"[NetworkManager] Added SteamID {steamId} to allowed players list.");
    }

    public static void BanPeer(ulong peerId)
    {
        if (!IsHost || peerId == LocalPeerId || !Peers.TryGetValue(peerId, out var peer))
            return;

        string? identifier = !string.IsNullOrEmpty(peer.Identifier)
            ? peer.Identifier
            : Transport?.GetPeerIdentifier(peerId);

        if (!string.IsNullOrEmpty(identifier))
            Plugin.BanService.Ban(identifier, peer.PlayerName);
        else
            Plugin.Log.LogWarning($"[NetworkManager] Could not resolve identifier for peer {peerId} ('{peer.PlayerName}') during ban.");

        if (Transport is SteamworksTransport)
            _allowedSteamPeers.Remove(peerId);

        const string banReason = "You have been banned by the host.";
        new PacketPeerKicked
        {
            Reason = banReason,
        }.Send(peerId);

        StageType oldStage = peer.CurrentStage;
        RemotePlayerManager.OnPeerRemoved(peerId);
        Peers.Remove(peerId);
        AmbientSyncManager.OnPeerLeftCurrentStage(peerId);
        NpcDetectionSyncManager.OnPeerLeftCurrentStage(peerId);
        StageOwnershipManager.HostOnPeerLeft(peerId, oldStage);
        MultiplayerApiImpl.Instance.NotifyPeerLeft(peerId, "Banned by host");

        new PacketPeerLeft
        {
            PeerId = peerId,
            Reason = "Banned by host",
        }.Send();

        Plugin.Log.LogInfo($"[NetworkManager] Banned peer {peerId} ('{peer.PlayerName}', Identifier={identifier ?? "unknown"}).");

        MainThreadDispatcher.EnqueueDelayed(() =>
        {
            Transport?.DisconnectPeer(peerId, "Banned by host");
        }, 0.15f);
    }

    private static void RejectJoinRequest(ulong senderPeerId, string rejectReason, string disconnectReason)
    {
        new PacketClientJoinResponse
        {
            AssignedPeerId = 0,
            RejectReason = rejectReason,
        }.Send(senderPeerId);

        MainThreadDispatcher.EnqueueDelayed(() =>
        {
            if (IsHost && !Peers.ContainsKey(senderPeerId))
                Transport?.DisconnectPeer(senderPeerId, disconnectReason);
        }, 0.2f);
    }

    [PacketListener(PacketTarget.Host, PacketFlags.None)]
    private static void HandlePacketSteamInviteNotify(ulong senderPeerId, PacketSteamInviteNotify packet)
    {
        AllowSteamPlayer(packet.InvitedSteamId);
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketPeerKicked(ulong senderPeerId, PacketPeerKicked packet)
    {
        Plugin.Log.LogWarning($"[NetworkManager] Kicked by host: {packet.Reason}");
        ShowErrorMessage(packet.Reason);
        _disconnectReason = packet.Reason;
        Disconnect();
    }

    [PacketListener(PacketTarget.Host, PacketFlags.Connectionless)]
    private static void HandlePacketClientJoinRequest(ulong senderPeerId, PacketClientJoinRequest packet)
    {
        Plugin.Log.LogInfo($"[NetworkManager] Received join request from peer {senderPeerId} ('{packet.PlayerName}') for stage {packet.CurrentStage}");

        if (packet.Version != MyPluginInfo.PLUGIN_VERSION)
        {
            Plugin.Log.LogWarning($"[NetworkManager] Rejecting client {senderPeerId} due to version mismatch (Client: {packet.Version}, Host: {MyPluginInfo.PLUGIN_VERSION})");
            RejectJoinRequest(senderPeerId, $"Version mismatch: Client is {packet.Version}, Host is {MyPluginInfo.PLUGIN_VERSION}", "Version mismatch");
            return;
        }

        string? peerIdentifier = Transport?.GetPeerIdentifier(senderPeerId);
        if (Plugin.BanService.IsBanned(peerIdentifier))
        {
            Plugin.Log.LogWarning($"[NetworkManager] Rejecting banned client {senderPeerId} ('{packet.PlayerName}', Identifier={peerIdentifier})");
            RejectJoinRequest(senderPeerId, "You are banned from this session.", "Banned");
            return;
        }

        if (Transport is SteamworksTransport && !_allowedSteamPeers.Contains(senderPeerId))
        {
            Plugin.Log.LogWarning($"[NetworkManager] Rejecting uninvited Steam client {senderPeerId} ('{packet.PlayerName}')");
            RejectJoinRequest(senderPeerId, "You must be invited to join this Steam session.", "Not invited");
            return;
        }

        if (Transport is LiteNetLibTransport
            && !string.IsNullOrEmpty(_hostPassword)
            && !string.Equals(packet.Password, _hostPassword, StringComparison.Ordinal))
        {
            Plugin.Log.LogWarning($"[NetworkManager] Rejecting client {senderPeerId} ('{packet.PlayerName}') due to incorrect password.");
            RejectJoinRequest(senderPeerId, "Incorrect password.", "Incorrect password");
            return;
        }

        ulong assignedPeerId = Transport?.CreatePeerId(senderPeerId) ?? senderPeerId;

        if (Peers.TryGetValue(assignedPeerId, out var stalePeer))
        {
            Plugin.Log.LogWarning($"[NetworkManager] Peer {assignedPeerId} ('{stalePeer.PlayerName}') rejoining before disconnect cleanup; scrubbing stale session.");
            Peers.Remove(assignedPeerId);
            RemotePlayerManager.OnPeerRemoved(assignedPeerId);
            AmbientSyncManager.OnPeerLeftCurrentStage(assignedPeerId);
            NpcDetectionSyncManager.OnPeerLeftCurrentStage(assignedPeerId);
            StageOwnershipManager.HostOnPeerLeft(assignedPeerId, stalePeer.CurrentStage);
        }

        // Build list of already connected peers (excluding host and the joining peer)
        var existingList = new List<PeerInfoSnapshot>();
        foreach (var existing in Peers.Values)
        {
            if (existing.PeerId != LocalPeerId && existing.PeerId != assignedPeerId)
            {
                existingList.Add(new PeerInfoSnapshot
                {
                    PeerId = existing.PeerId,
                    PlayerName = existing.PlayerName,
                    CurrentStage = existing.CurrentStage,
                });
            }
        }

        var newPeer = new NetworkPeer
        {
            PeerId = assignedPeerId,
            Identifier = peerIdentifier,
            PlayerName = packet.PlayerName,
            CurrentStage = packet.CurrentStage,
        };
        Peers[assignedPeerId] = newPeer;

        new PacketClientJoinResponse
        {
            AssignedPeerId = assignedPeerId,
            RejectReason = string.Empty,
            HostPeerId = LocalPeerId,
            HostPlayerName = LocalPlayerName,
            HostStage = LocalStage,
            IsDaytime = GameState.GameStateData?.IsDaytime ?? true,
            ExistingPeers = existingList,
        }.Send(senderPeerId);

        // Tell all other existing clients that this new peer joined
        foreach (var existingPeerId in Peers.Keys)
        {
            if (existingPeerId != LocalPeerId && existingPeerId != assignedPeerId)
            {
                new PacketPeerJoined
                {
                    PeerId = assignedPeerId,
                    PlayerName = packet.PlayerName,
                    CurrentStage = packet.CurrentStage,
                }.Send(existingPeerId);
            }
        }

        Plugin.Log.LogInfo($"[NetworkManager] Client '{packet.PlayerName}' joined successfully with PeerId {assignedPeerId}");

        // Spawn remote player avatar on host
        RemotePlayerManager.OnPeerAdded(newPeer);

        // Assign stage ownership and trigger snapshot sync for joining peer's stage
        StageOwnershipManager.HostOnPeerJoined(assignedPeerId, newPeer.CurrentStage);
        StageOwnershipManager.HostSendAllStageOwners(assignedPeerId, excludeStage: newPeer.CurrentStage);

        MultiplayerApiImpl.Instance.NotifyPeerJoined(newPeer);

        // Phase 1 Synchronization:
        // 1. Send Host's current customization and equipment to joining peer
        PlayerSyncManager.SendLocalCustomization(assignedPeerId);
        PlayerSyncManager.SendLocalEquipment(assignedPeerId);

        // 2. Send joining peer's stage placed objects and borrowed item state
        PlacedObjectSyncManager.SendStageObjects(assignedPeerId, newPeer.CurrentStage);
        BackpackManager.BroadcastBorrowedStateSync(assignedPeerId);

        // 3. Send cached customization and equipment of existing peers to joining peer
        foreach (var existingPeer in Peers.Values)
        {
            if (existingPeer.PeerId != LocalPeerId && existingPeer.PeerId != assignedPeerId)
            {
                existingPeer.LastCustomization?.Send(assignedPeerId);
                existingPeer.LastEquipment?.Send(assignedPeerId);
            }
        }
    }

    [PacketListener(PacketTarget.Client, PacketFlags.Connectionless)]
    private static void HandlePacketClientJoinResponse(ulong senderPeerId, PacketClientJoinResponse packet)
    {
        if (!packet.Accepted)
        {
            Plugin.Log.LogError($"[NetworkManager] Join rejected by host: {packet.RejectReason}");
            ShowErrorMessage(packet.RejectReason);
            _disconnectReason = packet.RejectReason;
            Disconnect();
            return;
        }

        HostPeerId = packet.HostPeerId != 0 ? packet.HostPeerId : senderPeerId;
        LocalPeerId = packet.AssignedPeerId;

        // 1. Register Host in Peers
        var hostPeer = new NetworkPeer
        {
            PeerId = HostPeerId,
            PlayerName = string.IsNullOrEmpty(packet.HostPlayerName) ? "Host" : packet.HostPlayerName,
            CurrentStage = packet.HostStage,
        };
        Peers[HostPeerId] = hostPeer;

        // 2. Register other existing peers in Peers
        if (packet.ExistingPeers != null)
        {
            foreach (var existing in packet.ExistingPeers)
            {
                var otherPeer = new NetworkPeer
                {
                    PeerId = existing.PeerId,
                    PlayerName = existing.PlayerName,
                    CurrentStage = existing.CurrentStage,
                };
                Peers[existing.PeerId] = otherPeer;
                RemotePlayerManager.OnPeerAdded(otherPeer);
            }
        }

        // 3. Register Local player in Peers
        Peers[LocalPeerId] = new NetworkPeer
        {
            PeerId = LocalPeerId,
            PlayerName = LocalPlayerName,
            CurrentStage = LocalStage,
        };

        Plugin.Log.LogInfo($"[NetworkManager] Handshake completed successfully. LocalPeerId: {LocalPeerId}, HostPeerId: {HostPeerId}. Known peers count: {Peers.Count}");

        // Synchronize initial global day/night state from Host
        StageOwnershipManager.ApplyWorldTime(packet.IsDaytime, fromNetwork: true);

        // Spawn avatar for host
        RemotePlayerManager.OnPeerAdded(hostPeer);

        // Phase 1: Send client's local customization and equipment to Host
        PlayerSyncManager.SendLocalCustomization();
        PlayerSyncManager.SendLocalEquipment();

        MultiplayerApiImpl.Instance.NotifyConnected();
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketPeerJoined(ulong senderPeerId, PacketPeerJoined packet)
    {
        if (packet.PeerId == LocalPeerId)
            return;

        if (Peers.ContainsKey(packet.PeerId))
        {
            RemotePlayerManager.OnPeerRemoved(packet.PeerId);
            AmbientSyncManager.OnPeerLeftCurrentStage(packet.PeerId);
            NpcDetectionSyncManager.OnPeerLeftCurrentStage(packet.PeerId);
        }

        var peer = new NetworkPeer
        {
            PeerId = packet.PeerId,
            PlayerName = packet.PlayerName,
            CurrentStage = packet.CurrentStage,
        };
        Peers[packet.PeerId] = peer;
        Plugin.Log.LogInfo($"[NetworkManager] Remote peer joined: {packet.PlayerName} (ID: {packet.PeerId})");

        RemotePlayerManager.OnPeerAdded(peer);
        MultiplayerApiImpl.Instance.NotifyPeerJoined(peer);
    }

    [PacketListener(PacketTarget.Client, PacketFlags.None)]
    private static void HandlePacketPeerLeft(ulong senderPeerId, PacketPeerLeft packet)
    {
        if (Peers.TryGetValue(packet.PeerId, out var peer))
        {
            RemotePlayerManager.OnPeerRemoved(packet.PeerId);
            Peers.Remove(packet.PeerId);
            Plugin.Log.LogInfo($"[NetworkManager] Remote peer left: {peer.PlayerName} (ID: {packet.PeerId}). Reason: {packet.Reason}");
            AmbientSyncManager.OnPeerLeftCurrentStage(packet.PeerId);
            NpcDetectionSyncManager.OnPeerLeftCurrentStage(packet.PeerId);
            MultiplayerApiImpl.Instance.NotifyPeerLeft(packet.PeerId, packet.Reason);
        }
    }

    internal static bool TryApplyPeerStageTransition(ulong peerId, StageType newStage, ushort stageSequence, string source)
    {
        if (!Peers.TryGetValue(peerId, out var peer))
            return false;

        if (stageSequence != 0)
        {
            if (peer.HasStageSequence)
            {
                short diff = unchecked((short)(stageSequence - peer.LastStageSequence));
                if (diff < 0)
                    return false;
                if (diff == 0 && peer.CurrentStage == newStage)
                    return true;
            }

            peer.LastStageSequence = stageSequence;
            peer.HasStageSequence = true;
        }

        if (peer.CurrentStage == newStage)
            return true;

        var oldStage = peer.CurrentStage;
        peer.CurrentStage = newStage;
        Plugin.Log.LogInfo($"[NetworkManager] Peer '{peer.PlayerName}' ({peerId}) moved {oldStage} -> {newStage} (seq={stageSequence}, via={source})");
        RemotePlayerManager.OnPeerStageChanged(peerId, newStage);

        if (newStage != StageOwnershipManager.CurrentStage)
        {
            AmbientSyncManager.OnPeerLeftCurrentStage(peerId);
            NpcDetectionSyncManager.OnPeerLeftCurrentStage(peerId);
        }

        if (IsHost && !peer.IsLocal)
        {
            PlacedObjectSyncManager.SendStageObjects(peerId, newStage);
            StageOwnershipManager.HostOnPeerStageChanged(peerId, oldStage, newStage);
        }

        MultiplayerApiImpl.Instance.NotifyPeerStageChanged(peerId, oldStage, newStage);

        return true;
    }

    internal static void SendPluginChannelPacket(PacketPluginChannelMessage packet)
    {
        if (!IsHandshakeComplete || Transport == null)
            return;

        if (!IsHost)
        {
            packet.Send(0);
            return;
        }

        byte[] payload = packet.SerializeToPayload(PacketType.PluginChannelMessage);
        RelayPluginChannelPacket(LocalPeerId, packet, payload);
    }

    private static void RelayPluginChannelPacket(ulong senderPeerId, PacketPluginChannelMessage packet, byte[] payload)
    {
        switch (packet.Scope)
        {
            case PluginChannelRouteScope.All:
                RelayPacketToOthers(senderPeerId, payload, packet.DeliveryChannel);
                break;
            case PluginChannelRouteScope.Stage:
                SendToStagePeers(packet.Stage, payload, packet.DeliveryChannel, excludePeerId: senderPeerId);
                break;
            case PluginChannelRouteScope.Peer:
                if (packet.TargetPeerId != 0
                    && packet.TargetPeerId != LocalPeerId
                    && packet.TargetPeerId != senderPeerId
                    && Peers.ContainsKey(packet.TargetPeerId))
                {
                    Transport?.SendPacket(packet.TargetPeerId, payload, packet.DeliveryChannel);
                }
                break;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketPluginChannelMessage(ulong senderPeerId, PacketPluginChannelMessage packet)
    {
        if (IsHost)
        {
            if (packet.SenderPeerId != senderPeerId)
                packet.SenderPeerId = senderPeerId;

            byte[] relayPayload = packet.SerializeToPayload(PacketType.PluginChannelMessage);
            RelayPluginChannelPacket(senderPeerId, packet, relayPayload);
        }

        if (packet.SenderPeerId == LocalPeerId)
            return;

        bool deliverLocally = packet.Scope switch
        {
            PluginChannelRouteScope.All => true,
            PluginChannelRouteScope.Stage => packet.Stage != StageType.None && packet.Stage == LocalStage,
            PluginChannelRouteScope.Peer => packet.TargetPeerId == LocalPeerId,
            _ => false,
        };

        if (deliverLocally)
            MultiplayerApiImpl.Instance.DispatchPluginMessage(packet);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPeerStageChanged(ulong senderPeerId, PacketPeerStageChanged packet)
    {
        TryApplyPeerStageTransition(packet.PeerId, packet.Stage, packet.StageSequence, "PeerStageChanged");
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPeerNameChanged(ulong senderPeerId, PacketPeerNameChanged packet)
    {
        if (Peers.TryGetValue(packet.PeerId, out var peer))
        {
            peer.PlayerName = packet.PlayerName;
            Plugin.Log.LogInfo($"[NetworkManager] Peer {packet.PeerId} updated name to '{packet.PlayerName}'");
        }
    }
}
