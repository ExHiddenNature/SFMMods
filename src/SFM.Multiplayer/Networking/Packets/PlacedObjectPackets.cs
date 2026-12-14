using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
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
    public bool IsOnBench;
    public int BenchChairIndex;
    public ChairSitController.DildoState BenchDildoState;
    public ulong UsedByPeerId;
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
    public bool IsOnBench;
    public int BenchChairIndex;
    public ChairSitController.DildoState BenchDildoState;
    public ulong UsedByPeerId;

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
        PlacedObjectPacketHelpers.WriteBenchState(writer, IsOnBench, BenchChairIndex, BenchDildoState);
        writer.Write(UsedByPeerId);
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

        PlacedObjectPacketHelpers.ReadBenchState(reader, out packet.IsOnBench, out packet.BenchChairIndex, out packet.BenchDildoState);
        packet.UsedByPeerId = reader.ReadUInt64();
        return packet;
    }
}

[Packet(PacketType.PlacedObjectUpdate, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectUpdate : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public DroppedItemManager.DropItemType ItemType;
    public StageType Stage;
    public Vector3 Position;
    public Quaternion Rotation;
    public bool IsOnBench;
    public int BenchChairIndex;
    public ChairSitController.DildoState BenchDildoState;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((int)ItemType);
        writer.Write((byte)Stage);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        PlacedObjectPacketHelpers.WriteBenchState(writer, IsOnBench, BenchChairIndex, BenchDildoState);
    }

    public static PacketPlacedObjectUpdate Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlacedObjectUpdate
        {
            PeerId = reader.ReadUInt64(),
            ItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
        };

        PlacedObjectPacketHelpers.ReadBenchState(reader, out packet.IsOnBench, out packet.BenchChairIndex, out packet.BenchDildoState);
        return packet;
    }
}

internal static class PlacedObjectPacketHelpers
{
    public static void WriteBenchState(
        BinaryWriter writer,
        bool isOnBench,
        int chairIndex,
        ChairSitController.DildoState dildoState)
    {
        writer.Write(isOnBench);
        if (isOnBench)
        {
            writer.Write(chairIndex);
            writer.Write((byte)dildoState);
        }
    }

    public static void ReadBenchState(
        BinaryReader reader,
        out bool isOnBench,
        out int chairIndex,
        out ChairSitController.DildoState dildoState)
    {
        isOnBench = reader.ReadBoolean();
        if (isOnBench)
        {
            chairIndex = reader.ReadInt32();
            dildoState = (ChairSitController.DildoState)reader.ReadByte();
        }
        else
        {
            chairIndex = -1;
            dildoState = ChairSitController.DildoState.NoDildo;
        }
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
            PlacedObjectPacketHelpers.WriteBenchState(
                writer,
                ActiveObjects[i].IsOnBench,
                ActiveObjects[i].BenchChairIndex,
                ActiveObjects[i].BenchDildoState);
            writer.Write(ActiveObjects[i].UsedByPeerId);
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

            PlacedObjectPacketHelpers.ReadBenchState(
                reader,
                out snap.IsOnBench,
                out snap.BenchChairIndex,
                out snap.BenchDildoState);
            snap.UsedByPeerId = reader.ReadUInt64();

            packet.ActiveObjects.Add(snap);
        }

        return packet;
    }
}
