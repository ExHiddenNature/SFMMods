using Steamworks;
using Steamworks.Data;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SFM.Multiplayer.Networking;

public class SteamworksTransport : INetworkTransport
{
    public const uint AppId = 480; // SpaceWar developer test app
    private static bool _steamInitialized;

    public bool IsRunning { get; private set; }
    public bool IsHost { get; private set; }
    public ulong LocalPeerId { get; private set; }

    public event Action<ulong>? OnPeerConnected;
    public event Action<ulong, string>? OnPeerDisconnected;
    public event Action<ulong, byte[], PacketChannel>? OnDataReceived;

    private MultiplayerSocketServer? _socketServer = null;
    private MultiplayerConnectionManager? _connectionManager = null;
    private readonly Dictionary<uint, ulong> _connectionIdToPeer = new();
    private readonly Dictionary<ulong, Connection> _peerToConnection = new();

    public static bool EnsureSteamClient()
    {
        if (_steamInitialized)
            return true;

        try
        {
            SteamClient.Init(AppId, true);
            _steamInitialized = SteamClient.IsValid;
            Plugin.Log.LogInfo($"[Steamworks] Steam Initialized (User={SteamClient.Name} SteamID={SteamClient.SteamId})");
            return _steamInitialized;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Steamworks] Failed to initialize SteamClient: {ex.Message}");
            return false;
        }
    }

    public bool StartHost(int port = 7777)
    {
        if (!EnsureSteamClient())
            return false;

        Disconnect();
        IsHost = true;
        LocalPeerId = SteamClient.SteamId;

        try
        {
            _socketServer = SteamNetworkingSockets.CreateRelaySocket<MultiplayerSocketServer>(0);
            _socketServer.Transport = this;
            IsRunning = true;
            Plugin.Log.LogInfo($"[Steamworks] Host Relay Socket started. My SteamID: {LocalPeerId}");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Steamworks] Error starting host socket: {ex.Message}");
            return false;
        }
    }

    public bool Connect(string addressOrSteamId, int port = 7777)
    {
        if (!EnsureSteamClient())
            return false;

        Disconnect();
        IsHost = false;
        LocalPeerId = 0;

        if (!ulong.TryParse(addressOrSteamId, out var targetSteamId))
        {
            Plugin.Log.LogError($"[Steamworks] Invalid SteamID string: {addressOrSteamId}");
            return false;
        }

        try
        {
            _connectionManager = SteamNetworkingSockets.ConnectRelay<MultiplayerConnectionManager>(targetSteamId);
            _connectionManager.Transport = this;
            IsRunning = true;
            Plugin.Log.LogInfo($"[Steamworks] Connecting to Host SteamID: {targetSteamId}...");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Steamworks] Error connecting to SteamID: {ex.Message}");
            return false;
        }
    }

    public void SendPacket(ulong onlyPeerId, byte[] data, PacketChannel channel)
    {
        if (!IsRunning || data == null || data.Length == 0)
            return;

        var sendType = channel == PacketChannel.Reliable ? SendType.Reliable : SendType.Unreliable;
        if (!IsHost)
        {
            // Send to the host
            _connectionManager?.Connection.SendMessage(data, sendType);
        }
        else if (onlyPeerId != 0)
        {
            // Send only to this client
            if (_peerToConnection.TryGetValue(onlyPeerId, out var connection))
                connection.SendMessage(data, sendType);
        }
        else
        {
            // Send to everyone
            foreach (var (peerId, connection) in _peerToConnection)
                connection.SendMessage(data, sendType);
        }
    }

    public void PollEvents()
    {
        if (!_steamInitialized)
            return;

        SteamClient.RunCallbacks();
        _socketServer?.Receive();
        _connectionManager?.Receive();
    }

    public ulong CreatePeerId(ulong peerId = 0)
    {
        if (peerId != 0)
            return peerId;

        return SteamClient.IsValid ? (ulong)SteamClient.SteamId : 0;
    }

    public void Disconnect()
    {
        if (!IsRunning)
            return;

        try
        {
            _socketServer?.Close();
            _connectionManager?.Close();
        }
        catch
        {
        }

        _socketServer = null;
        _connectionManager = null;
        _connectionIdToPeer.Clear();
        _peerToConnection.Clear();
        IsRunning = false;
        IsHost = false;
        LocalPeerId = 0;
    }

    public void DisconnectPeer(ulong peerId, string reason = "Kicked")
    {
        if (!IsHost || !_peerToConnection.TryGetValue(peerId, out var connection))
            return;

        _peerToConnection.Remove(peerId);
        _connectionIdToPeer.Remove(connection.Id);
        try
        {
            connection.Close(false, 0, reason);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Steamworks] Error disconnecting peer {peerId}: {ex.Message}");
        }

        Plugin.Log.LogInfo($"[Steamworks] Disconnected peer {peerId}: {reason}");
        OnPeerDisconnected?.Invoke(peerId, reason);
    }

    public static void ShutdownSteamClient()
    {
        if (!_steamInitialized)
            return;

        try
        {
            SteamClient.Shutdown();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Steamworks] Error shutting down SteamClient: {ex.Message}");
        }
        finally
        {
            _steamInitialized = false;
        }
    }

    internal void HandleServerConnecting(Connection connection, ConnectionInfo info)
    {
        connection.Accept();
        Plugin.Log.LogInfo($"[Steamworks] Accepted incoming connection from: {info.Identity.SteamId}");
    }

    internal void HandleServerConnected(Connection connection, ConnectionInfo info)
    {
        var peerId = CreatePeerId(info.Identity.SteamId);
        _connectionIdToPeer[connection.Id] = peerId;
        _peerToConnection[peerId] = connection;

        Plugin.Log.LogInfo($"[Steamworks] Client Connected: SteamID {peerId}");
        OnPeerConnected?.Invoke(peerId);
    }

    internal void HandleServerDisconnected(Connection connection, ConnectionInfo info)
    {
        if (_connectionIdToPeer.TryGetValue(connection.Id, out var peerId))
        {
            _connectionIdToPeer.Remove(connection.Id);
            _peerToConnection.Remove(peerId);

            Plugin.Log.LogInfo($"[Steamworks] Client Disconnected: SteamID {peerId}");
            OnPeerDisconnected?.Invoke(peerId, "Disconnected");
        }
    }

    internal void HandleClientConnected(ConnectionInfo info)
    {
        var hostPeerId = info.Identity.SteamId;
        Plugin.Log.LogInfo($"[Steamworks] Connected to Host: SteamID {hostPeerId}");
        OnPeerConnected?.Invoke(hostPeerId);
    }

    internal void HandleClientDisconnected(ConnectionInfo info)
    {
        var hostPeerId = info.Identity.SteamId;
        Plugin.Log.LogInfo($"[Steamworks] Disconnected from Host: SteamID {hostPeerId}");
        OnPeerDisconnected?.Invoke(hostPeerId, "Disconnected from host");
    }

    internal void HandleMessageReceived(ulong peerId, IntPtr dataPtr, int size, PacketChannel channel)
    {
        if (size <= 0) return;

        var buffer = new byte[size];
        Marshal.Copy(dataPtr, buffer, 0, size);

        OnDataReceived?.Invoke(peerId, buffer, channel);
    }
}

public class MultiplayerSocketServer : SocketManager
{
    public SteamworksTransport? Transport { get; set; } = null;

    public override void OnConnecting(Connection connection, ConnectionInfo info)
    {
        base.OnConnecting(connection, info);
        Transport?.HandleServerConnecting(connection, info);
    }

    public override void OnConnected(Connection connection, ConnectionInfo info)
    {
        base.OnConnected(connection, info);
        Transport?.HandleServerConnected(connection, info);
    }

    public override void OnDisconnected(Connection connection, ConnectionInfo info)
    {
        base.OnDisconnected(connection, info);
        Transport?.HandleServerDisconnected(connection, info);
    }

    public override void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel)
    {
        var peerId = identity.SteamId;
        Transport?.HandleMessageReceived(peerId, data, size, channel == 0 ? PacketChannel.Unreliable : PacketChannel.Reliable);
    }
}

public class MultiplayerConnectionManager : ConnectionManager
{
    public SteamworksTransport? Transport { get; set; } = null;
    public SteamId TargetSteamId { get; set; }

    public override void OnConnected(ConnectionInfo info)
    {
        base.OnConnected(info);
        TargetSteamId = info.Identity.SteamId;
        Transport?.HandleClientConnected(info);
    }

    public override void OnDisconnected(ConnectionInfo info)
    {
        base.OnDisconnected(info);
        Transport?.HandleClientDisconnected(info);
    }

    public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel)
    {
        Transport?.HandleMessageReceived(TargetSteamId, data, size, channel == 0 ? PacketChannel.Unreliable : PacketChannel.Reliable);
    }
}
