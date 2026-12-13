using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Text;

namespace SFM.Multiplayer.Networking.Serialization;

public abstract class BasePacket
{
    // Reflection lookups are slow, so cache it
    private static readonly ConcurrentDictionary<Type, PacketAttribute> _attributeCache = new();

    public abstract void Serialize(BinaryWriter writer);

    // Client: Sends to host
    // Host: Broadcasts to everyone (onlyPeerId != 0 only send to this player)
    public void Send(ulong onlyPeerId = 0)
    {
        var packetAttr = _attributeCache.GetOrAdd(GetType(), t => t.GetCustomAttribute<PacketAttribute>()!);
        if (packetAttr == null)
            throw new InvalidOperationException($"Packet class '{GetType().FullName}' is missing the [Packet] attribute.");

        if (!NetworkManager.IsConnected)
        {
            Plugin.Log.LogWarning($"[BasePacket] Attempted to send packet {packetAttr.Type} while not being connected");
            return;
        }

        if (this is IPlayerPacket playerPacket)
        {
            if (!NetworkManager.IsHandshakeComplete)
                return;

            if (playerPacket.PeerId == 0)
                playerPacket.PeerId = NetworkManager.LocalPeerId;
        }

        StageType routedStage = StageType.None;
        ulong routedTargetPeer = onlyPeerId;
        bool isStageRouted = false;

        if (this is IStageRoutedPacket stagePacket)
        {
            if (!NetworkManager.IsHandshakeComplete)
                return;

            if (stagePacket.SenderPeerId == 0)
                stagePacket.SenderPeerId = NetworkManager.LocalPeerId;

            routedStage = stagePacket.Stage;
            if (routedTargetPeer == 0 && stagePacket.TargetPeerId != 0)
                routedTargetPeer = stagePacket.TargetPeerId;
            isStageRouted = true;
        }

        var payload = SerializeToPayload(packetAttr.Type);
        var channel = GetChannel(packetAttr.Channel);

        if (isStageRouted && NetworkManager.IsHost && routedTargetPeer == 0)
        {
            NetworkManager.SendToStagePeers(routedStage, payload, channel, excludePeerId: NetworkManager.LocalPeerId);
            return;
        }

        if (isStageRouted && NetworkManager.IsHost && routedTargetPeer == NetworkManager.LocalPeerId)
            return;

        NetworkManager.Transport?.SendPacket(routedTargetPeer, payload, channel);
    }

    protected virtual PacketChannel GetChannel(PacketChannel defaultChannel) => defaultChannel;

    internal byte[] SerializeToPayload(PacketType packetType)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(Constants.NETWORK_MAGIC);
        writer.Write((ushort)packetType);
        Serialize(writer);
        return stream.ToArray();
    }
}

public interface IPlayerPacket
{
    ulong PeerId { get; set; }
}

/// <summary>
/// Marker interface for packets routed strictly within a specific game stage or addressed to one peer via the host.
/// </summary>
public interface IStageRoutedPacket
{
    StageType Stage { get; set; }
    ulong SenderPeerId { get; set; }
    ulong TargetPeerId { get; set; }
}
