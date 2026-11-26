using System.IO;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

/// <summary>
/// Sent by the Host to notify clients of the authoritative stage owner, epoch, and optional snapshot target.
/// </summary>
[Packet(PacketType.StageOwnershipSync, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketStageOwnershipSync : BasePacket
{
    public StageType Stage;
    public ulong OwnerPeerId;
    public uint Epoch;
    public ulong SyncTargetPeerId;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(OwnerPeerId);
        writer.Write(Epoch);
        writer.Write(SyncTargetPeerId);
    }

    public static PacketStageOwnershipSync Deserialize(BinaryReader reader)
    {
        return new PacketStageOwnershipSync
        {
            Stage = (StageType)reader.ReadByte(),
            OwnerPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            SyncTargetPeerId = reader.ReadUInt64(),
        };
    }
}

/// <summary>
/// Sent by the Host to synchronize global Daytime/Night across all connected clients.
/// </summary>
[Packet(PacketType.WorldTimeSync, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketWorldTimeSync : BasePacket
{
    public bool IsDaytime;
    public ulong ChangedByPeerId;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(IsDaytime);
        writer.Write(ChangedByPeerId);
    }

    public static PacketWorldTimeSync Deserialize(BinaryReader reader)
    {
        return new PacketWorldTimeSync
        {
            IsDaytime = reader.ReadBoolean(),
            ChangedByPeerId = reader.ReadUInt64(),
        };
    }
}
