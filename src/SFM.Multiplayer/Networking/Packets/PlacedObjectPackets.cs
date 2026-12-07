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
    public bool IsOnElevator;
    public float ElevatorOffsetY;
}

[Packet(PacketType.PlacedObjectSpawn, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectSpawn : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public DroppedItemManager.DropItemType ItemType;
    public StageType Stage;
    public Vector3 Position;
    public Quaternion Rotation;
    public bool IsOnElevator;
    public float ElevatorOffsetY;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((int)ItemType);
        writer.Write((byte)Stage);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.Write(IsOnElevator);
        if (IsOnElevator)
            writer.Write(ElevatorOffsetY);
    }

    public static PacketPlacedObjectSpawn Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlacedObjectSpawn
        {
            PeerId = reader.ReadUInt64(),
            ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
            IsOnElevator = reader.ReadBoolean(),
        };

        if (packet.IsOnElevator)
            packet.ElevatorOffsetY = reader.ReadSingle();

        return packet;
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
            writer.Write(ActiveObjects[i].IsOnElevator);
            if (ActiveObjects[i].IsOnElevator)
                writer.Write(ActiveObjects[i].ElevatorOffsetY);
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
            var snap = new PlacedObjectSnapshot
            {
                PeerId = reader.ReadUInt64(),
                ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
                Position = reader.ReadVector3(),
                Rotation = reader.ReadQuaternion(),
                IsOnElevator = reader.ReadBoolean(),
            };
            if (snap.IsOnElevator)
                snap.ElevatorOffsetY = reader.ReadSingle();

            packet.ActiveObjects.Add(snap);
        }

        return packet;
    }
}
