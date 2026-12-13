using System;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public enum PluginChannelRouteScope : byte
{
    All = 0,
    Stage = 1,
    Peer = 2,
}

[Packet(PacketType.PluginChannelMessage, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPluginChannelMessage : BasePacket
{
    public const int MaxChannelIdLength = 128;
    public const int MaxPayloadBytes = 65536;
    public const int RecommendedMaxUnreliableBytes = 1100;

    public ulong SenderPeerId;
    public ulong TargetPeerId;
    public StageType Stage;
    public PluginChannelRouteScope Scope;
    public PacketChannel DeliveryChannel = PacketChannel.Reliable;
    public string ChannelId = string.Empty;
    public byte[] Payload = Array.Empty<byte>();

    protected override PacketChannel GetChannel(PacketChannel defaultChannel) => DeliveryChannel;

    public override void Serialize(BinaryWriter writer)
    {
        if (string.IsNullOrEmpty(ChannelId) || ChannelId.Length > MaxChannelIdLength)
            throw new InvalidOperationException($"Invalid plugin channel ID '{ChannelId}'.");
        if (Payload.Length > MaxPayloadBytes)
            throw new InvalidOperationException($"Plugin channel payload exceeds max size ({Payload.Length} > {MaxPayloadBytes}).");

        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write((byte)Stage);
        writer.Write((byte)Scope);
        writer.Write((byte)DeliveryChannel);
        writer.Write(ChannelId);
        writer.Write(Payload.Length);
        if (Payload.Length > 0)
            writer.Write(Payload);
    }

    public static PacketPluginChannelMessage Deserialize(BinaryReader reader)
    {
        ulong senderPeerId = reader.ReadUInt64();
        ulong targetPeerId = reader.ReadUInt64();
        var stage = (StageType)reader.ReadByte();
        var scope = (PluginChannelRouteScope)reader.ReadByte();
        var deliveryChannel = (PacketChannel)reader.ReadByte();
        if (deliveryChannel != PacketChannel.Unreliable && deliveryChannel != PacketChannel.Reliable)
            deliveryChannel = PacketChannel.Reliable;

        string channelId = reader.ReadString();
        if (string.IsNullOrWhiteSpace(channelId) || channelId.Length > MaxChannelIdLength)
            throw new InvalidDataException($"Invalid plugin channel ID length or content.");

        int length = reader.ReadInt32();
        if (length < 0 || length > MaxPayloadBytes)
            throw new InvalidDataException($"Invalid plugin channel payload length: {length}");

        byte[] payload = length > 0 ? reader.ReadBytes(length) : Array.Empty<byte>();
        if (payload.Length != length)
            throw new EndOfStreamException($"Unexpected end of stream reading plugin channel payload ({payload.Length}/{length} bytes).");

        return new PacketPluginChannelMessage
        {
            SenderPeerId = senderPeerId,
            TargetPeerId = targetPeerId,
            Stage = stage,
            Scope = scope,
            DeliveryChannel = deliveryChannel,
            ChannelId = channelId,
            Payload = payload,
        };
    }
}
