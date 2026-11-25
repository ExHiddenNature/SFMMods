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

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(Constants.NETWORK_MAGIC);
        writer.Write((ushort)packetAttr.Type);
        Serialize(writer);
        NetworkManager.Transport?.SendPacket(onlyPeerId, stream.ToArray(), packetAttr.Channel);
    }
}

public interface IPlayerPacket
{
    ulong PeerId { get; set; }
}
