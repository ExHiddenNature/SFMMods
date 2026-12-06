using System;

namespace SFM.Multiplayer.Networking;

public interface INetworkTransport
{
    bool IsRunning { get; }
    bool IsHost { get; }
    ulong LocalPeerId { get; }

    event Action<ulong> OnPeerConnected;
    event Action<ulong, string> OnPeerDisconnected;
    event Action<ulong, byte[], PacketChannel> OnDataReceived;

    bool StartHost(int port = 7777);
    bool Connect(string addressOrSteamId, int port = 7777);
    ulong CreatePeerId(ulong peerId = 0);
    string? GetPeerIdentifier(ulong peerId);
    // Client: Sends to host
    // Host: Broadcasts to everyone (onlyPeerId != 0 only send to this player)
    // Not perfectly optimal but this isn't a competitive game with cheaters, just some fun between friends
    void SendPacket(ulong onlyPeerId, byte[] data, PacketChannel channel);
    void DisconnectPeer(ulong peerId, string reason = "Kicked");
    void PollEvents();
    void Disconnect();
}
