using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public struct PlacedObjectSnapshot
{
    public ulong PeerId;
    public DroppedItemManager.DropItemType ItemType;
    public Vector3 Position;
    public Quaternion Rotation;
}

[Packet(PacketType.PlacedObjectSpawn, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectSpawn : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public DroppedItemManager.DropItemType ItemType;
    public StageType Stage;
    public Vector3 Position;
    public Quaternion Rotation;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((int)ItemType);
        writer.Write((byte)Stage);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
    }

    public static PacketPlacedObjectSpawn Deserialize(BinaryReader reader)
    {
        return new PacketPlacedObjectSpawn
        {
            PeerId = reader.ReadUInt64(),
            ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
        };
    }
}

[Packet(PacketType.PlacedObjectRemove, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectRemove : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public DroppedItemManager.DropItemType ItemType;
    public StageType Stage;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((int)ItemType);
        writer.Write((byte)Stage);
    }

    public static PacketPlacedObjectRemove Deserialize(BinaryReader reader)
    {
        return new PacketPlacedObjectRemove
        {
            PeerId = reader.ReadUInt64(),
            ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
        };
    }
}

[Packet(PacketType.PlacedObjectsSync, PacketChannel.Reliable, PacketTarget.Client)]
public class PacketPlacedObjectsSync : BasePacket
{
    public StageType Stage;
    public List<PlacedObjectSnapshot> ActiveObjects = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write((ushort)ActiveObjects.Count);
        for (int i = 0; i < ActiveObjects.Count; i++)
        {
            writer.Write(ActiveObjects[i].PeerId);
            writer.Write((int)ActiveObjects[i].ItemType);
            writer.WriteVector3(ActiveObjects[i].Position);
            writer.WriteQuaternion(ActiveObjects[i].Rotation);
        }
    }

    public static PacketPlacedObjectsSync Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlacedObjectsSync
        {
            Stage = (StageType)reader.ReadByte(),
        };

        ushort count = reader.ReadUInt16();
        packet.ActiveObjects = new List<PlacedObjectSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            packet.ActiveObjects.Add(new PlacedObjectSnapshot
            {
                PeerId = reader.ReadUInt64(),
                ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
                Position = reader.ReadVector3(),
                Rotation = reader.ReadQuaternion(),
            });
        }

        return packet;
    }
}
