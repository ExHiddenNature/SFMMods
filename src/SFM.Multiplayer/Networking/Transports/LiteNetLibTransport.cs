using LiteNetLib;
using System;
using System.Collections.Generic;

namespace SFM.Multiplayer.Networking;

public class LiteNetLibTransport : INetworkTransport, INetEventListener
{
    private const string ConnectionKey = "SFM.Multiplayer_SECRET_FLASHER";
    private NetManager _netManager;
    private NetPeer? _serverPeer = null;
    private readonly Dictionary<int, ulong> _idToPeerMap = new();
    private readonly Dictionary<ulong, NetPeer> _peerToNetMap = new();
    private ulong _localIdCounter = 1;

    public bool IsRunning { get; private set; }
    public bool IsHost { get; private set; }
    public ulong LocalPeerId { get; private set; }

    public event Action<ulong>? OnPeerConnected;
    public event Action<ulong, string>? OnPeerDisconnected;
    public event Action<ulong, byte[], PacketChannel>? OnDataReceived;

    public LiteNetLibTransport()
    {
        _netManager = new NetManager(this)
        {
            AutoRecycle = true,
            UnconnectedMessagesEnabled = false,
            UpdateTime = 15
        };
    }

    public bool StartHost(int port = 7777)
    {
        Disconnect();
        IsHost = true;
        LocalPeerId = 1; // Host is Peer ID 1
        _localIdCounter = 2;

        if (_netManager.Start(port))
        {
            IsRunning = true;
            Plugin.Log.LogInfo($"[LiteNetLib] Host started on port {port}");
            return true;
        }

        IsHost = false;
        LocalPeerId = 0;
        Plugin.Log.LogError($"[LiteNetLib] Failed to start host on port {port}");
        return false;
    }

    public bool Connect(string addressOrSteamId, int port = 7777)
    {
        Disconnect();
        IsHost = false;
        LocalPeerId = 0;

        if (!_netManager.Start())
        {
            Plugin.Log.LogError("[LiteNetLib] Failed to start client NetManager");
            return false;
        }

        _serverPeer = _netManager.Connect(addressOrSteamId, port, ConnectionKey);
        if (_serverPeer != null)
        {
            IsRunning = true;
            Plugin.Log.LogInfo($"[LiteNetLib] Connecting to {addressOrSteamId}:{port}...");
            return true;
        }

        _netManager.Stop();
        return false;
    }

    public void DisconnectPeer(ulong peerId, string reason = "Kicked")
    {
        if (!IsHost || !_peerToNetMap.TryGetValue(peerId, out var netPeer))
            return;

        _peerToNetMap.Remove(peerId);
        _idToPeerMap.Remove(netPeer.Id);
        try
        {
            _netManager.DisconnectPeer(netPeer);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[LiteNetLib] Error disconnecting peer {peerId}: {ex.Message}");
        }

        Plugin.Log.LogInfo($"[LiteNetLib] Disconnected peer {peerId}: {reason}");
        OnPeerDisconnected?.Invoke(peerId, reason);
    }

    public void SendPacket(ulong onlyPeerId, byte[] data, PacketChannel channel)
    {
        if (!IsRunning || data == null || data.Length == 0)
            return;

        var delivery = channel == PacketChannel.Reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable;
        if (!IsHost)
        {
            // Send to the host
            _serverPeer?.Send(data, delivery);
        }
        else if (onlyPeerId != 0)
        {
            // Send only to this client
            if (_peerToNetMap.TryGetValue(onlyPeerId, out var netMap))
                netMap.Send(data, delivery);
        }
        else
        {
            // Send to everyone
            foreach (var (peerId, netPeer) in _peerToNetMap)
                netPeer.Send(data, delivery);
        }
    }

    public void PollEvents()
    {
        if (IsRunning)
            _netManager.PollEvents();
    }

    public ulong CreatePeerId(ulong peerId = 0)
    {
        if (peerId != 0)
            return peerId;

        return _localIdCounter++;
    }

    public string? GetPeerIdentifier(ulong peerId)
    {
        if (!_peerToNetMap.TryGetValue(peerId, out var netPeer))
            return null;

        var address = netPeer.Address;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
    }

    public void Disconnect()
    {
        if (!IsRunning)
            return;

        _netManager.Stop();
        _serverPeer = null;
        _idToPeerMap.Clear();
        _peerToNetMap.Clear();
        IsRunning = false;
        IsHost = false;
        LocalPeerId = 0;
        _localIdCounter = 1;
    }

    void INetEventListener.OnPeerConnected(NetPeer peer)
    {
        ulong peerId;
        if (IsHost)
        {
            peerId = CreatePeerId();
        }
        else
        {
            peerId = 1; // Host Peer ID
            LocalPeerId = 0;
            _serverPeer = peer;
        }

        _idToPeerMap[peer.Id] = peerId;
        _peerToNetMap[peerId] = peer;

        Plugin.Log.LogInfo($"[LiteNetLib] Peer Connected: ID {peerId} (NetId {peer.Id})");
        OnPeerConnected?.Invoke(peerId);
    }

    void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        if (_idToPeerMap.TryGetValue(peer.Id, out var peerId))
        {
            _idToPeerMap.Remove(peer.Id);
            _peerToNetMap.Remove(peerId);
            if (!IsHost)
                _serverPeer = null;

            Plugin.Log.LogInfo($"[LiteNetLib] Peer Disconnected: ID {peerId}, Reason: {disconnectInfo.Reason}");
            OnPeerDisconnected?.Invoke(peerId, disconnectInfo.Reason.ToString());
        }
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        if (!_idToPeerMap.TryGetValue(peer.Id, out var peerId))
            return;

        var data = reader.GetRemainingBytes();
        var channel = deliveryMethod == DeliveryMethod.ReliableOrdered ? PacketChannel.Reliable : PacketChannel.Unreliable;

        OnDataReceived?.Invoke(peerId, data, channel);
    }

    public void OnNetworkError(System.Net.IPEndPoint endPoint, System.Net.Sockets.SocketError socketError)
    {
        Plugin.Log.LogError($"[LiteNetLib] Network error from {endPoint}: {socketError}");
    }

    public void OnNetworkReceiveUnconnected(System.Net.IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
    }

    public void OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {
    }

    public void OnConnectionRequest(ConnectionRequest request)
    {
        if (IsHost)
        {
            request.AcceptIfKey(ConnectionKey);
            Plugin.Log.LogInfo($"[LiteNetLib] Accepted connection request from {request.RemoteEndPoint}");
        }
        else
        {
            request.Reject();
        }
    }
}
