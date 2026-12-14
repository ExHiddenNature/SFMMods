using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

[Packet(PacketType.ClientJoinRequest, PacketChannel.Reliable, PacketTarget.Host)]
public class PacketClientJoinRequest : BasePacket
{
    public string Version = string.Empty; // DO NOT CHANGE: Required for compatibility with different versions
    public string PlayerName = string.Empty; // DO NOT CHANGE: Required for compatibility with different versions
    public StageType CurrentStage; // DO NOT CHANGE: Required for compatibility with different versions
    public string Password = string.Empty; // DO NOT CHANGE: Required for compatibility with different versions

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(Version);
        writer.Write(PlayerName);
        writer.Write((byte)CurrentStage);
        writer.Write(Password);
    }

    public static PacketClientJoinRequest Deserialize(BinaryReader reader)
    {
        return new PacketClientJoinRequest
        {
            Version = reader.ReadString(),
            PlayerName = reader.ReadString(),
            CurrentStage = (StageType)reader.ReadByte(),
            Password = reader.ReadString(),
        };
    }
}

public struct PeerInfoSnapshot
{
    public ulong PeerId;
    public string PlayerName;
    public StageType CurrentStage;
}

[Packet(PacketType.ClientJoinResponse, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketClientJoinResponse : BasePacket
{
    public ulong AssignedPeerId; // DO NOT CHANGE: Required for compatibility with different versions
    public string RejectReason = string.Empty; // DO NOT CHANGE: Required for compatibility with different versions
    public bool Accepted => RejectReason.Length <= 0;

    public ulong HostPeerId;
    public string HostPlayerName = string.Empty;
    public StageType HostStage;
    public bool IsDaytime = true;
    public List<PeerInfoSnapshot> ExistingPeers = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(AssignedPeerId);
        writer.Write(RejectReason);

        if (Accepted)
        {
            writer.Write(HostPeerId);
            writer.Write(HostPlayerName);
            writer.Write((byte)HostStage);
            writer.Write(IsDaytime);

            writer.Write(ExistingPeers.Count);
            for (int i = 0; i < ExistingPeers.Count; i++)
            {
                writer.Write(ExistingPeers[i].PeerId);
                writer.Write(ExistingPeers[i].PlayerName);
                writer.Write((byte)ExistingPeers[i].CurrentStage);
            }
        }
    }

    public static PacketClientJoinResponse Deserialize(BinaryReader reader)
    {
        var response = new PacketClientJoinResponse
        {
            AssignedPeerId = reader.ReadUInt64(),
            RejectReason = reader.ReadString(),
        };

        if (response.Accepted)
        {
            response.HostPeerId = reader.ReadUInt64();
            response.HostPlayerName = reader.ReadString();
            response.HostStage = (StageType)reader.ReadByte();
            response.IsDaytime = reader.ReadBoolean();

            int count = reader.ReadInt32();
            response.ExistingPeers = new List<PeerInfoSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                response.ExistingPeers.Add(new PeerInfoSnapshot
                {
                    PeerId = reader.ReadUInt64(),
                    PlayerName = reader.ReadString(),
                    CurrentStage = (StageType)reader.ReadByte(),
                });
            }
        }

        return response;
    }
}

[Packet(PacketType.PeerJoined, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketPeerJoined : BasePacket
{
    public ulong PeerId;
    public string PlayerName = string.Empty;
    public StageType CurrentStage;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(PlayerName);
        writer.Write((byte)CurrentStage);
    }

    public static PacketPeerJoined Deserialize(BinaryReader reader)
    {
        return new PacketPeerJoined
        {
            PeerId = reader.ReadUInt64(),
            PlayerName = reader.ReadString(),
            CurrentStage = (StageType)reader.ReadByte(),
        };
    }
}

[Packet(PacketType.PeerLeft, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketPeerLeft : BasePacket
{
    public ulong PeerId;
    public string Reason = string.Empty;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(Reason);
    }

    public static PacketPeerLeft Deserialize(BinaryReader reader)
    {
        return new PacketPeerLeft
        {
            PeerId = reader.ReadUInt64(),
            Reason = reader.ReadString(),
        };
    }
}

[Packet(PacketType.PeerStageChanged, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPeerStageChanged : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }
    public StageType Stage;
    public ushort StageSequence;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((byte)Stage);
        writer.Write(StageSequence);
    }

    public static PacketPeerStageChanged Deserialize(BinaryReader reader)
    {
        return new PacketPeerStageChanged
        {
            PeerId = reader.ReadUInt64(),
            Stage = (StageType)reader.ReadByte(),
            StageSequence = reader.ReadUInt16(),
        };
    }
}

[Packet(PacketType.PeerNameChanged, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPeerNameChanged : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }
    public string PlayerName = string.Empty;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(PlayerName);
    }

    public static PacketPeerNameChanged Deserialize(BinaryReader reader)
    {
        return new PacketPeerNameChanged
        {
            PeerId = reader.ReadUInt64(),
            PlayerName = reader.ReadString(),
        };
    }
}

[Packet(PacketType.SteamInviteNotify, PacketChannel.Reliable, PacketTarget.Host)]
public class PacketSteamInviteNotify : BasePacket
{
    public ulong InvitedSteamId;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(InvitedSteamId);
    }

    public static PacketSteamInviteNotify Deserialize(BinaryReader reader)
    {
        return new PacketSteamInviteNotify
        {
            InvitedSteamId = reader.ReadUInt64(),
        };
    }
}

[Packet(PacketType.PeerKicked, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketPeerKicked : BasePacket
{
    public string Reason = string.Empty;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(Reason);
    }

    public static PacketPeerKicked Deserialize(BinaryReader reader)
    {
        return new PacketPeerKicked
        {
            Reason = reader.ReadString(),
        };
    }
}
