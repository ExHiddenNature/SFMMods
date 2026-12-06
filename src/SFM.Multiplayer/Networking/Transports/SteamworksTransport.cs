using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Core;
using Steamworks;
using Steamworks.Data;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SFM.Multiplayer.Networking;

public class SteamworksTransport : INetworkTransport
{
    public const uint AppId = 480; // SpaceWar developer test app
    public const string RichPresenceTypeKey = "type";
    public const string RichPresenceTypeValue = "sfm";
    public const string ConnectPrefix = "+sfmconnect ";

    private static bool _steamInitialized;
    private static bool _debugOutputHooked;
    private static bool _richPresenceHooked;

    public static bool IsSteamAvailable => _steamInitialized && SteamClient.IsValid;

    public static event Action<string>? OnInviteIgnoredNotInGame;

    // Facepunch.Steamworks 2.3.3 bug: ConnectionInfo.Identity returns `this.address` (IPAddress -> SteamId=0)
    // instead of `this.identity`. Read the underlying internal `identity` field directly via reflection.
    private static readonly FieldInfo? _connectionInfoIdentityField =
        typeof(ConnectionInfo).GetField("identity", BindingFlags.Instance | BindingFlags.NonPublic);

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
    private ulong _fallbackPeerIdCounter = 1_000_000_000UL;

    public static bool EnsureSteamClient()
    {
        if (_steamInitialized)
            return SteamClient.IsValid;

        try
        {
            // asyncCallbacks: false ensures Dispatch runs strictly on Unity's main thread inside PollEvents()
            SteamClient.Init(AppId, false);
            _steamInitialized = SteamClient.IsValid;
            if (!_steamInitialized)
            {
                Plugin.Log.LogError("[Steamworks] SteamClient.Init completed but SteamClient.IsValid is false.");
                return false;
            }

            HookDebugOutput();
            HookRichPresence();
            SteamFriends.SetRichPresence(RichPresenceTypeKey, RichPresenceTypeValue);

            if (!string.IsNullOrWhiteSpace(SteamClient.Name))
                NetworkManager.SetName(SteamClient.Name);

            SteamNetworkingUtils.InitRelayNetworkAccess();
            Plugin.Log.LogInfo($"[Steamworks] Steam Initialized (User={SteamClient.Name} SteamID={SteamClient.SteamId}, RelayStatus={SteamNetworkingUtils.Status})");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Steamworks] Failed to initialize SteamClient: {ex.Message}");
            return false;
        }
    }

    private static void HookDebugOutput()
    {
        if (_debugOutputHooked)
            return;

        _debugOutputHooked = true;
        SteamNetworkingUtils.OnDebugOutput += (type, message) =>
        {
            switch (type)
            {
                case NetDebugOutput.Bug:
                case NetDebugOutput.Error:
                    Plugin.Log.LogError($"[Steamworks SDR/{type}] {message}");
                    break;
                case NetDebugOutput.Important:
                case NetDebugOutput.Warning:
                    Plugin.Log.LogWarning($"[Steamworks SDR/{type}] {message}");
                    break;
                default:
                    Plugin.Log.LogInfo($"[Steamworks SDR/{type}] {message}");
                    break;
            }
        };
        SteamNetworkingUtils.DebugLevel = NetDebugOutput.Important;
    }

    private static void HookRichPresence()
    {
        if (_richPresenceHooked)
            return;

        _richPresenceHooked = true;
        SteamFriends.OnGameRichPresenceJoinRequested += HandleGameRichPresenceJoinRequested;
    }

    private static void HandleGameRichPresenceJoinRequested(Friend friend, string connectString)
    {
        Plugin.Log.LogInfo($"[Steamworks] Received rich presence join request from '{friend.Name}' ({friend.Id}): '{connectString}'");

        if (string.IsNullOrWhiteSpace(connectString))
            return;

        string trimmed = connectString.Trim();
        if (!trimmed.StartsWith(ConnectPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Plugin.Log.LogWarning($"[Steamworks] Ignoring unrecognized connect string: '{connectString}'");
            return;
        }

        string steamIdPart = trimmed.Substring(ConnectPrefix.Length).Trim();
        int spaceIdx = steamIdPart.IndexOf(' ');
        if (spaceIdx >= 0)
            steamIdPart = steamIdPart.Substring(0, spaceIdx);

        if (!ulong.TryParse(steamIdPart, out ulong hostSteamId) || hostSteamId == 0)
        {
            Plugin.Log.LogWarning($"[Steamworks] Invalid host SteamID in connect string: '{connectString}'");
            return;
        }

        MainThreadDispatcher.Enqueue(() =>
        {
            bool inGame = PlayerController.Instance != null && InGameManager.Instance?.CurrentStageController != null;
            if (!inGame)
            {
                Plugin.Log.LogWarning($"[Steamworks] Ignoring Steam invite from '{friend.Name}' while in Main Menu. Load a game save first.");
                OnInviteIgnoredNotInGame?.Invoke(friend.Name);
                return;
            }

            if (hostSteamId == (ulong)SteamClient.SteamId)
            {
                Plugin.Log.LogWarning("[Steamworks] Ignoring Steam invite pointing to local SteamID.");
                return;
            }

            Plugin.Log.LogInfo($"[Steamworks] Connecting to invited host SteamID {hostSteamId} (from '{friend.Name}')...");
            NetworkManager.Connect(new SteamworksTransport(), hostSteamId.ToString());
        });
    }

    public static void RunCallbacks()
    {
        if (!_steamInitialized || !SteamClient.IsValid)
            return;

        SteamClient.RunCallbacks();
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
            if (SteamNetworkingUtils.Status != SteamNetworkingAvailability.Current)
                SteamNetworkingUtils.InitRelayNetworkAccess();

            _socketServer = SteamNetworkingSockets.CreateRelaySocket<MultiplayerSocketServer>(0);
            _socketServer.Transport = this;
            IsRunning = true;
            Plugin.Log.LogInfo($"[Steamworks] Host Relay Socket started. My SteamID: {LocalPeerId} (RelayStatus={SteamNetworkingUtils.Status})");
            return true;
        }
        catch (Exception ex)
        {
            IsHost = false;
            LocalPeerId = 0;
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

        string trimmed = addressOrSteamId?.Trim() ?? "";
        if (!ulong.TryParse(trimmed, out var targetSteamId) || targetSteamId == 0)
        {
            Plugin.Log.LogError($"[Steamworks] Invalid SteamID string: '{addressOrSteamId}'");
            return false;
        }

        if (targetSteamId == (ulong)SteamClient.SteamId)
            Plugin.Log.LogWarning($"[Steamworks] Target SteamID ({targetSteamId}) matches local SteamClient.SteamId; Steam P2P relay connections require two distinct Steam accounts.");

        try
        {
            if (SteamNetworkingUtils.Status != SteamNetworkingAvailability.Current)
                SteamNetworkingUtils.InitRelayNetworkAccess();

            _connectionManager = SteamNetworkingSockets.ConnectRelay<MultiplayerConnectionManager>(targetSteamId);
            _connectionManager.Transport = this;
            _connectionManager.TargetSteamId = targetSteamId;
            IsRunning = true;
            Plugin.Log.LogInfo($"[Steamworks] Connecting to Host SteamID: {targetSteamId} (ConnId={_connectionManager.Connection.Id}, RelayStatus={SteamNetworkingUtils.Status})...");
            return true;
        }
        catch (Exception ex)
        {
            _connectionManager = null;
            Plugin.Log.LogError($"[Steamworks] Error connecting to SteamID {targetSteamId}: {ex.Message}");
            return false;
        }
    }

    public void SendPacket(ulong onlyPeerId, byte[] data, PacketChannel channel)
    {
        if (!IsRunning || data == null || data.Length == 0)
            return;

        var sendType = channel == PacketChannel.Reliable
            ? (SendType.Reliable | SendType.NoNagle)
            : SendType.Unreliable;

        if (!IsHost)
        {
            if (_connectionManager == null)
                return;

            var res = _connectionManager.Connection.SendMessage(data, sendType);
            if (res != Result.OK && channel == PacketChannel.Reliable)
                Plugin.Log.LogWarning($"[Steamworks] Client SendMessage failed: {res}");
        }
        else if (onlyPeerId != 0)
        {
            if (_peerToConnection.TryGetValue(onlyPeerId, out var connection))
            {
                var res = connection.SendMessage(data, sendType);
                if (res != Result.OK && channel == PacketChannel.Reliable)
                    Plugin.Log.LogWarning($"[Steamworks] Host SendMessage to peer {onlyPeerId} failed: {res}");
            }
            else
            {
                Plugin.Log.LogWarning($"[Steamworks] SendPacket dropped: no active connection for peer {onlyPeerId}");
            }
        }
        else
        {
            foreach (var (peerId, connection) in _peerToConnection)
            {
                var res = connection.SendMessage(data, sendType);
                if (res != Result.OK && channel == PacketChannel.Reliable)
                    Plugin.Log.LogWarning($"[Steamworks] Host broadcast SendMessage to peer {peerId} failed: {res}");
            }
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

        return _fallbackPeerIdCounter++;
    }

    public string? GetPeerIdentifier(ulong peerId)
    {
        if (peerId == 0 || !_peerToConnection.ContainsKey(peerId))
            return null;

        return peerId.ToString();
    }

    public void Disconnect()
    {
        if (!IsRunning)
            return;

        try
        {
            foreach (var connection in _peerToConnection.Values)
            {
                try
                {
                    connection.Close(false, 0, "Host disconnected");
                }
                catch
                {
                }
            }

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
            if (_richPresenceHooked)
            {
                SteamFriends.OnGameRichPresenceJoinRequested -= HandleGameRichPresenceJoinRequested;
                _richPresenceHooked = false;
            }

            SteamFriends.ClearRichPresence();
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
        var remoteSteamId = GetRemoteSteamId(info);
        var acceptResult = connection.Accept();
        if (acceptResult != Result.OK)
            Plugin.Log.LogWarning($"[Steamworks] AcceptConnection returned {acceptResult} for remote SteamID {remoteSteamId} (ConnId={connection.Id})");
        else
            Plugin.Log.LogInfo($"[Steamworks] Accepted incoming connection from SteamID {remoteSteamId} (ConnId={connection.Id})");
    }

    internal void HandleServerConnected(Connection connection, ConnectionInfo info)
    {
        var remoteSteamId = GetRemoteSteamId(info);
        if (remoteSteamId == 0)
            Plugin.Log.LogWarning($"[Steamworks] Connected client on ConnId={connection.Id} reported SteamID 0; assigning fallback PeerId.");

        var peerId = CreatePeerId(remoteSteamId);
        _connectionIdToPeer[connection.Id] = peerId;
        _peerToConnection[peerId] = connection;

        Plugin.Log.LogInfo($"[Steamworks] Client Connected: SteamID {peerId} (ConnId={connection.Id})");
        OnPeerConnected?.Invoke(peerId);
    }

    internal void HandleServerDisconnected(Connection connection, ConnectionInfo info)
    {
        string detail = $"State={info.State}, EndReason={info.EndReason}";
        if (_connectionIdToPeer.TryGetValue(connection.Id, out var peerId))
        {
            _connectionIdToPeer.Remove(connection.Id);
            _peerToConnection.Remove(peerId);

            Plugin.Log.LogInfo($"[Steamworks] Client Disconnected: SteamID {peerId} ({detail})");
            OnPeerDisconnected?.Invoke(peerId, detail);
        }
        else
        {
            var remoteSteamId = GetRemoteSteamId(info);
            Plugin.Log.LogWarning($"[Steamworks] Unregistered incoming connection {connection.Id} closed (SteamID={remoteSteamId}, {detail})");
        }
    }

    internal void HandleClientConnected(ConnectionInfo info)
    {
        var hostPeerId = GetRemoteSteamId(info);
        if (hostPeerId == 0 && _connectionManager != null)
            hostPeerId = _connectionManager.TargetSteamId;

        if (_connectionManager != null && hostPeerId != 0)
            _connectionManager.TargetSteamId = hostPeerId;

        Plugin.Log.LogInfo($"[Steamworks] Connected to Host: SteamID {hostPeerId} (State={info.State})");
        OnPeerConnected?.Invoke(hostPeerId);
    }

    internal void HandleClientDisconnected(ConnectionInfo info)
    {
        var hostPeerId = GetRemoteSteamId(info);
        if (hostPeerId == 0 && _connectionManager != null)
            hostPeerId = _connectionManager.TargetSteamId;

        string detail = $"State={info.State}, EndReason={info.EndReason}";
        Plugin.Log.LogWarning($"[Steamworks] Disconnected from Host SteamID {hostPeerId} ({detail})");
        OnPeerDisconnected?.Invoke(hostPeerId, detail);
    }

    internal ulong ResolveServerMessagePeerId(Connection connection, NetIdentity identity)
    {
        if (_connectionIdToPeer.TryGetValue(connection.Id, out var peerId))
            return peerId;

        return identity.IsSteamId ? (ulong)identity.SteamId : 0UL;
    }

    internal void HandleMessageReceived(ulong peerId, IntPtr dataPtr, int size, PacketChannel channel)
    {
        if (size <= 0) return;

        var buffer = new byte[size];
        Marshal.Copy(dataPtr, buffer, 0, size);

        OnDataReceived?.Invoke(peerId, buffer, channel);
    }

    private static ulong GetRemoteSteamId(ConnectionInfo info)
    {
        if (_connectionInfoIdentityField != null)
        {
            try
            {
                if (_connectionInfoIdentityField.GetValue(info) is NetIdentity realIdentity && realIdentity.IsSteamId)
                    return realIdentity.SteamId;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Steamworks] Failed to inspect ConnectionInfo.identity: {ex.Message}");
            }
        }

        return info.Identity.IsSteamId ? (ulong)info.Identity.SteamId : 0UL;
    }
}

public class MultiplayerSocketServer : SocketManager
{
    public SteamworksTransport? Transport { get; set; } = null;

    public override void OnConnecting(Connection connection, ConnectionInfo info)
    {
        // Do not call base.OnConnecting (it also calls connection.Accept() when Interface == null)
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
        var peerId = Transport?.ResolveServerMessagePeerId(connection, identity) ?? (ulong)identity.SteamId;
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
