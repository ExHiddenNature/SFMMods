using System.IO;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

[Packet(PacketType.ClientJoinRequest, PacketChannel.Reliable, PacketTarget.Host)]
public class PacketClientJoinRequest : BasePacket
{
    public uint Version;
    public string PlayerName = string.Empty;
    public StageType CurrentStage;
    // TODO: Current position, rotation, customization, toys, etc (Nested packets since we need a "Changed" packet anyways?)

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(Version);
        writer.Write(PlayerName);
        writer.Write((byte)CurrentStage);
    }

    public static PacketClientJoinRequest Deserialize(BinaryReader reader)
    {
        return new PacketClientJoinRequest
        {
            Version = reader.ReadUInt32(),
            PlayerName = reader.ReadString(),
            CurrentStage = (StageType)reader.ReadByte(),
        };
    }
}

[Packet(PacketType.ClientJoinResponse, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketClientJoinResponse : BasePacket
{
    public ulong AssignedPeerId;
    public string RejectReason = string.Empty;
    public bool Accepted => RejectReason.Length <= 0;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(AssignedPeerId);
        writer.Write(RejectReason);
    }

    public static PacketClientJoinResponse Deserialize(BinaryReader reader)
    {
        return new PacketClientJoinResponse
        {
            AssignedPeerId = reader.ReadUInt64(),
            RejectReason = reader.ReadString(),
        };
    }
}
