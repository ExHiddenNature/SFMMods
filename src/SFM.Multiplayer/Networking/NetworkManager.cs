using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking.Serialization;
using SFM.Multiplayer.Networking.Serialization.Packets;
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
    public string PlayerName { get; set; } = null!;
    public StageType CurrentStage { get; set; } = StageType.None;
    public Vector3 SpawnPosition { get; set; } = Vector3.zero;
    public float SpawnRotationY { get; set; } = 0f;

    public bool IsLocal => NetworkManager.LocalPeerId == PeerId;
}

public static class NetworkManager
{
    public static INetworkTransport? Transport { get; private set; } = null;
    public static Dictionary<ulong, NetworkPeer> Peers { get; } = new();

    public static bool IsConnected => Transport != null && Transport.IsRunning;
    public static bool IsHost => Transport != null && Transport.IsHost;
    public static ulong LocalPeerId = 0;
    public static ulong HostPeerId = 0;

    public static string LocalPlayerName { get; private set; } = "Manaka";
    public static StageType LocalStage => InGameManager.Instance?.CurrentStageController?.StageType ?? StageType.None;

    private static bool _isDisconnecting;
    private static Dictionary<PacketTarget, Dictionary<PacketType, Func<BinaryReader, BasePacket>>> _packets = new();
    private static Dictionary<(PacketTarget, PacketType), List<(PacketFlags, Action<ulong, BasePacket>)>> _listeners = new();

    public static void Initialize()
    {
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
        if (LocalPlayerName == name)
            return;

        LocalPlayerName = name;

        if (IsConnected)
        {
            // TODO: Send a packet
        }
    }

    private static void SetupTransport(INetworkTransport transport)
    {
        Transport = transport;
        Transport.OnPeerConnected += HandlePeerConnected;
        Transport.OnPeerDisconnected += HandlePeerDisconnected;
        Transport.OnDataReceived += HandleDataReceived;
    }

    public static bool StartHost(INetworkTransport transport, int port = 7777)
    {
        Disconnect();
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

            Plugin.Log.LogInfo($"[NetworkManager] Started host. LocalPeerId: {LocalPeerId}, HostPeerId: {HostPeerId}");
            return true;
        }
        return false;
    }

    public static bool Connect(INetworkTransport transport, string targetAddressOrSteamId, int port = 7777)
    {
        Disconnect();
        LocalPeerId = 0;
        HostPeerId = 0;
        SetupTransport(transport);
        return transport.Connect(targetAddressOrSteamId, port);
    }

    public static void Disconnect()
    {
        if (_isDisconnecting)
            return;
        _isDisconnecting = true;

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
            Peers.Clear();
            // TODO: Remove all players, reset everything, maybe reload the stage for easier resetting everything?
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
                Version = SemVerPacker.ToUInt32(MyPluginInfo.PLUGIN_VERSION),
                PlayerName = LocalPlayerName,
                CurrentStage = LocalStage,
            }.Send();
        }
    }

    private static void HandlePeerDisconnected(ulong peerId, string reason)
    {
        Plugin.Log.LogInfo($"[NetworkManager] Peer {peerId} disconnected. Reason: {reason}");
        if (Peers.TryGetValue(peerId, out var peer))
        {
            // TODO: Despawn the player
            Peers.Remove(peerId);
        }

        if (IsHost)
        {
            // TODO: We are the host, so tell everyone else this client left
        }
        else if (peerId == HostPeerId)
        {
            // Host disconnected
            Disconnect();
        }
    }

    private static void HandleDataReceived(ulong senderPeerId, byte[] data, PacketChannel channel)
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
            Plugin.Log.LogWarning($"[NetworkManager] Client sent invalid packet magic");
            if (!IsHost)
                Disconnect();
            // TODO: The host should be kicking the client, too lazy to implement this right now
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

        foreach (var (packetFlags, callback) in entries)
        {
            if (packetFlags.HasFlag(PacketFlags.IgnoreSelf))
            {
                if (packet is IPlayerPacket playerPacket)
                {
                    if (playerPacket.PeerId == LocalPeerId)
                    {
                        // No log here because we send deltas every tick which will spam a lot
                        continue;
                    }
                }
                else
                {
                    Plugin.Log.LogError($"[NetworkManager] Packet {packetType} has flag {PacketFlags.IgnoreSelf} but not inheriting 'IPlayerPacket' interface");
                    continue;
                }
            }

            if (packetFlags.HasFlag(PacketFlags.Connectionless))
            {
                // Block if we know about this client already
                if (Peers.ContainsKey(senderPeerId))
                {
                    Plugin.Log.LogWarning($"[NetworkManager] Packet {packetType} has flag {PacketFlags.Connectionless} but we already know about the client");
                    continue;
                }
            }
            else
            {
                // Block if we don't know about this client yet
                if (!Peers.ContainsKey(senderPeerId))
                {
                    Plugin.Log.LogWarning($"[NetworkManager] Packet {packetType} does not have flag {PacketFlags.Connectionless} but we don't know about this client yet");
                    continue;
                }
            }

            callback(senderPeerId, packet);
        }
    }

    [PacketListener(PacketTarget.Host, PacketFlags.Connectionless)]
    private static void HandlePacketClientJoinRequest(ulong senderPeerId, PacketClientJoinRequest packet)
    {
        Plugin.Log.LogInfo($"[NetworkManager] Received join request from peer {senderPeerId} ('{packet.PlayerName}') for stage {packet.CurrentStage}");

        uint localVersion = SemVerPacker.ToUInt32(MyPluginInfo.PLUGIN_VERSION);
        if (packet.Version != localVersion)
        {
            string clientVer = SemVerPacker.ToSemVer(packet.Version);
            Plugin.Log.LogWarning($"[NetworkManager] Rejecting client {senderPeerId} due to version mismatch (Client: {clientVer}, Host: {MyPluginInfo.PLUGIN_VERSION})");
            new PacketClientJoinResponse
            {
                AssignedPeerId = 0,
                RejectReason = $"Version mismatch: Client is {clientVer}, Host is {MyPluginInfo.PLUGIN_VERSION}",
            }.Send(senderPeerId);
            return;
        }

        ulong assignedPeerId = Transport?.CreatePeerId(senderPeerId) ?? senderPeerId;

        new PacketClientJoinResponse
        {
            AssignedPeerId = assignedPeerId,
            RejectReason = string.Empty,
        }.Send(senderPeerId);

        Peers[assignedPeerId] = new NetworkPeer
        {
            PeerId = assignedPeerId,
            PlayerName = packet.PlayerName,
            CurrentStage = packet.CurrentStage,
        };

        Plugin.Log.LogInfo($"[NetworkManager] Client '{packet.PlayerName}' joined successfully with PeerId {assignedPeerId}");

        // TODO: Synchronize existing peers with the new client
        // TODO: Send current world/stage state and existing players to the new client
        // TODO: Broadcast the new player to all existing peers
    }

    [PacketListener(PacketTarget.Client, PacketFlags.Connectionless)]
    private static void HandlePacketClientJoinResponse(ulong senderPeerId, PacketClientJoinResponse packet)
    {
        if (!packet.Accepted)
        {
            Plugin.Log.LogError($"[NetworkManager] Join rejected by host: {packet.RejectReason}");
            Disconnect();
            return;
        }

        HostPeerId = senderPeerId;
        LocalPeerId = packet.AssignedPeerId;

        Peers[LocalPeerId] = new NetworkPeer
        {
            PeerId = LocalPeerId,
            PlayerName = LocalPlayerName,
            CurrentStage = LocalStage,
        };

        Plugin.Log.LogInfo($"[NetworkManager] Handshake completed successfully. LocalPeerId: {LocalPeerId}, HostPeerId: {HostPeerId}");

        // TODO: Request/receive existing player data and world state from host
        // TODO: Spawn remote representations for existing peers in current stage
        // TODO: Start sending transform and state update packets to host
    }
}
