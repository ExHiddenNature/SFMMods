using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public enum RemoteHoldMode : byte
{
    Stored = 0,
    Worn = 1,
    ReturnedToOwner = 2,
}

public enum WearableSlot : byte
{
    None = 0,
    Outer = 1,
    Bottom = 2,
    Top = 3,
    Custom = 4,
}

public enum RemoteDeviceKind : byte
{
    Vibrator = 0,
    Piston = 1,
}

public enum ItemsReturnReason : byte
{
    PeerLeft = 0,
    PeerCaught = 1,
}

public struct BorrowedItemInfo
{
    public ulong OwnerPeerId;
    public DroppedItemManager.DropItemType OwnerItemType;
    public ulong HolderPeerId;
    public RemoteHoldMode HoldMode;
    public WearableSlot Slot;
    public string CustomWearableId;

    public static void Write(BinaryWriter writer, in BorrowedItemInfo info)
    {
        writer.Write(info.OwnerPeerId);
        writer.Write((int)info.OwnerItemType);
        writer.Write(info.HolderPeerId);
        writer.Write((byte)info.HoldMode);
        writer.Write((byte)info.Slot);
        writer.Write(info.CustomWearableId ?? string.Empty);
    }

    public static BorrowedItemInfo Read(BinaryReader reader)
    {
        return new BorrowedItemInfo
        {
            OwnerPeerId = reader.ReadUInt64(),
            OwnerItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            HolderPeerId = reader.ReadUInt64(),
            HoldMode = (RemoteHoldMode)reader.ReadByte(),
            Slot = (WearableSlot)reader.ReadByte(),
            CustomWearableId = reader.ReadString(),
        };
    }
}

[Packet(PacketType.PlacedObjectPickupClaim, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectPickupClaim : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public ulong OwnerPeerId;
    public DroppedItemManager.DropItemType OwnerItemType;
    public StageType Stage;
    public RemoteHoldMode HoldMode;
    public WearableSlot Slot;
    public string CustomWearableId = string.Empty;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(OwnerPeerId);
        writer.Write((int)OwnerItemType);
        writer.Write((byte)Stage);
        writer.Write((byte)HoldMode);
        writer.Write((byte)Slot);
        writer.Write(CustomWearableId ?? string.Empty);
    }

    public static PacketPlacedObjectPickupClaim Deserialize(BinaryReader reader)
    {
        return new PacketPlacedObjectPickupClaim
        {
            PeerId = reader.ReadUInt64(),
            OwnerPeerId = reader.ReadUInt64(),
            OwnerItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            HoldMode = (RemoteHoldMode)reader.ReadByte(),
            Slot = (WearableSlot)reader.ReadByte(),
            CustomWearableId = reader.ReadString(),
        };
    }
}

[Packet(PacketType.PlacedObjectDropRemote, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectDropRemote : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public ulong OwnerPeerId;
    public DroppedItemManager.DropItemType OwnerItemType;
    public StageType Stage;
    public Vector3 Position;
    public Quaternion Rotation;
    public bool IsOnElevator;
    public float ElevatorOffsetY;
    public bool IsOnBench;
    public int BenchChairIndex;
    public ChairSitController.DildoState BenchDildoState;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(OwnerPeerId);
        writer.Write((int)OwnerItemType);
        writer.Write((byte)Stage);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.Write(IsOnElevator);
        if (IsOnElevator)
            writer.Write(ElevatorOffsetY);
        PlacedObjectPacketHelpers.WriteBenchState(writer, IsOnBench, BenchChairIndex, BenchDildoState);
    }

    public static PacketPlacedObjectDropRemote Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlacedObjectDropRemote
        {
            PeerId = reader.ReadUInt64(),
            OwnerPeerId = reader.ReadUInt64(),
            OwnerItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
            IsOnElevator = reader.ReadBoolean(),
        };

        if (packet.IsOnElevator)
            packet.ElevatorOffsetY = reader.ReadSingle();

        PlacedObjectPacketHelpers.ReadBenchState(reader, out packet.IsOnBench, out packet.BenchChairIndex, out packet.BenchDildoState);
        return packet;
    }
}

[Packet(PacketType.PlacedObjectUseLock, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlacedObjectUseLock : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public ulong OwnerPeerId;
    public DroppedItemManager.DropItemType OwnerItemType;
    public StageType Stage;
    public bool IsAcquire;
    public bool IsBenchChairLock;
    public int BenchChairIndex;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(OwnerPeerId);
        writer.Write((int)OwnerItemType);
        writer.Write((byte)Stage);
        writer.Write(IsAcquire);
        writer.Write(IsBenchChairLock);
        if (IsBenchChairLock)
            writer.Write(BenchChairIndex);
    }

    public static PacketPlacedObjectUseLock Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlacedObjectUseLock
        {
            PeerId = reader.ReadUInt64(),
            OwnerPeerId = reader.ReadUInt64(),
            OwnerItemType = (DroppedItemManager.DropItemType)reader.ReadInt32(),
            Stage = (StageType)reader.ReadByte(),
            IsAcquire = reader.ReadBoolean(),
            IsBenchChairLock = reader.ReadBoolean(),
        };

        if (packet.IsBenchChairLock)
            packet.BenchChairIndex = reader.ReadInt32();

        return packet;
    }
}

[Packet(PacketType.RemoteDeviceToggle, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketRemoteDeviceToggle : BasePacket, IStageRoutedPacket
{
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public StageType Stage { get; set; }

    public RemoteDeviceKind DeviceKind;
    public bool IsResult;
    public int ResultMode;
    public string StatusText = string.Empty;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write((byte)Stage);
        writer.Write((byte)DeviceKind);
        writer.Write(IsResult);
        writer.Write(ResultMode);
        writer.Write(StatusText ?? string.Empty);
    }

    public static PacketRemoteDeviceToggle Deserialize(BinaryReader reader)
    {
        return new PacketRemoteDeviceToggle
        {
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Stage = (StageType)reader.ReadByte(),
            DeviceKind = (RemoteDeviceKind)reader.ReadByte(),
            IsResult = reader.ReadBoolean(),
            ResultMode = reader.ReadInt32(),
            StatusText = reader.ReadString(),
        };
    }
}

[Packet(PacketType.ItemsReturnedNotify, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketItemsReturnedNotify : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public ItemsReturnReason Reason;
    public ulong ActorPeerId;
    public string ActorName = string.Empty;
    public List<BorrowedItemInfo> ReturnedItems = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((byte)Reason);
        writer.Write(ActorPeerId);
        writer.Write(ActorName ?? string.Empty);
        writer.Write((ushort)ReturnedItems.Count);
        for (int i = 0; i < ReturnedItems.Count; i++)
            BorrowedItemInfo.Write(writer, ReturnedItems[i]);
    }

    public static PacketItemsReturnedNotify Deserialize(BinaryReader reader)
    {
        var packet = new PacketItemsReturnedNotify
        {
            PeerId = reader.ReadUInt64(),
            Reason = (ItemsReturnReason)reader.ReadByte(),
            ActorPeerId = reader.ReadUInt64(),
            ActorName = reader.ReadString(),
        };

        ushort count = reader.ReadUInt16();
        packet.ReturnedItems = new List<BorrowedItemInfo>(count);
        for (int i = 0; i < count; i++)
            packet.ReturnedItems.Add(BorrowedItemInfo.Read(reader));

        return packet;
    }
}

[Packet(PacketType.PeerBorrowedStateSync, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPeerBorrowedStateSync : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public List<BorrowedItemInfo> Items = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((ushort)Items.Count);
        for (int i = 0; i < Items.Count; i++)
            BorrowedItemInfo.Write(writer, Items[i]);
    }

    public static PacketPeerBorrowedStateSync Deserialize(BinaryReader reader)
    {
        var packet = new PacketPeerBorrowedStateSync
        {
            PeerId = reader.ReadUInt64(),
        };

        ushort count = reader.ReadUInt16();
        packet.Items = new List<BorrowedItemInfo>(count);
        for (int i = 0; i < count; i++)
            packet.Items.Add(BorrowedItemInfo.Read(reader));

        return packet;
    }
}
