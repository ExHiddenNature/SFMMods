using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Attributes;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public enum AmbientEventKind : byte
{
    CarSpawn = 0,
    CarDestroy = 1,
    CarSlowDown = 2,
    TalkPairSpawn = 3,
    TalkTurnSwitch = 4,
    SitSpawn = 5,
    PinponSpawn = 6,
}

public enum FacilityKind : byte
{
    CommonDoor = 0,
    PinponDoor = 1,
    Toilet = 2,
    WasherMachine = 3,
    Conbini = 4,
    Elevator = 5,
    AutoDoor = 6,
    ChangingRoomCurtain = 7,
}

public struct AmbientCarData
{
    public int CarNetId;
    public int DriverNpcNetId;
    public Vector3 Position;
    public Quaternion Rotation;
    public float DestroyDistance;
    public float SpeedKmPerHour;
    public bool IsSlowDown;

    public void Write(BinaryWriter writer)
    {
        writer.Write(CarNetId);
        writer.Write(DriverNpcNetId);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.Write(DestroyDistance);
        writer.Write(SpeedKmPerHour);
        writer.Write(IsSlowDown);
    }

    public static AmbientCarData Read(BinaryReader reader)
    {
        return new AmbientCarData
        {
            CarNetId = reader.ReadInt32(),
            DriverNpcNetId = reader.ReadInt32(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
            DestroyDistance = reader.ReadSingle(),
            SpeedKmPerHour = reader.ReadSingle(),
            IsSlowDown = reader.ReadBoolean(),
        };
    }
}

public struct AmbientTalkPairData
{
    public int PairIndex;
    public int NpcNetIdA;
    public int NpcNetIdB;
    public bool ActiveIsA;

    public void Write(BinaryWriter writer)
    {
        writer.Write(PairIndex);
        writer.Write(NpcNetIdA);
        writer.Write(NpcNetIdB);
        writer.Write(ActiveIsA);
    }

    public static AmbientTalkPairData Read(BinaryReader reader)
    {
        return new AmbientTalkPairData
        {
            PairIndex = reader.ReadInt32(),
            NpcNetIdA = reader.ReadInt32(),
            NpcNetIdB = reader.ReadInt32(),
            ActiveIsA = reader.ReadBoolean(),
        };
    }
}

public struct AmbientSitData
{
    public int PlopIndex;
    public int NpcNetId;
    public byte ChairActionType;

    public void Write(BinaryWriter writer)
    {
        writer.Write(PlopIndex);
        writer.Write(NpcNetId);
        writer.Write(ChairActionType);
    }

    public static AmbientSitData Read(BinaryReader reader)
    {
        return new AmbientSitData
        {
            PlopIndex = reader.ReadInt32(),
            NpcNetId = reader.ReadInt32(),
            ChairActionType = reader.ReadByte(),
        };
    }
}

public struct FacilityStateData
{
    public FacilityKind Kind;
    public int PlopIndex;
    public byte StateByte;
    public bool BoolArg1;
    public bool BoolArg2;
    public int IntArg;
    public float FloatArg;
    public ulong OwnerPeerId;

    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Kind);
        writer.Write(PlopIndex);
        writer.Write(StateByte);
        writer.Write(BoolArg1);
        writer.Write(BoolArg2);
        writer.Write(IntArg);
        writer.Write(FloatArg);
        writer.Write(OwnerPeerId);
    }

    public static FacilityStateData Read(BinaryReader reader)
    {
        return new FacilityStateData
        {
            Kind = (FacilityKind)reader.ReadByte(),
            PlopIndex = reader.ReadInt32(),
            StateByte = reader.ReadByte(),
            BoolArg1 = reader.ReadBoolean(),
            BoolArg2 = reader.ReadBoolean(),
            IntArg = reader.ReadInt32(),
            FloatArg = reader.ReadSingle(),
            OwnerPeerId = reader.ReadUInt64(),
        };
    }
}

[Packet(PacketType.AmbientSnapshot, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketAmbientSnapshot : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public List<AmbientCarData> Cars = new();
    public List<AmbientTalkPairData> TalkPairs = new();
    public List<AmbientSitData> SitEntries = new();
    public List<FacilityStateData> Facilities = new();
    public List<ElevatorStateData> Elevators = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);

        writer.Write((ushort)Cars.Count);
        for (int i = 0; i < Cars.Count; i++)
            Cars[i].Write(writer);

        writer.Write((ushort)TalkPairs.Count);
        for (int i = 0; i < TalkPairs.Count; i++)
            TalkPairs[i].Write(writer);

        writer.Write((ushort)SitEntries.Count);
        for (int i = 0; i < SitEntries.Count; i++)
            SitEntries[i].Write(writer);

        writer.Write((ushort)Facilities.Count);
        for (int i = 0; i < Facilities.Count; i++)
            Facilities[i].Write(writer);

        writer.Write((ushort)Elevators.Count);
        for (int i = 0; i < Elevators.Count; i++)
            Elevators[i].Write(writer);
    }

    public static PacketAmbientSnapshot Deserialize(BinaryReader reader)
    {
        var packet = new PacketAmbientSnapshot
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
        };

        ushort carCount = reader.ReadUInt16();
        packet.Cars = new List<AmbientCarData>(carCount);
        for (int i = 0; i < carCount; i++)
            packet.Cars.Add(AmbientCarData.Read(reader));

        ushort talkCount = reader.ReadUInt16();
        packet.TalkPairs = new List<AmbientTalkPairData>(talkCount);
        for (int i = 0; i < talkCount; i++)
            packet.TalkPairs.Add(AmbientTalkPairData.Read(reader));

        ushort sitCount = reader.ReadUInt16();
        packet.SitEntries = new List<AmbientSitData>(sitCount);
        for (int i = 0; i < sitCount; i++)
            packet.SitEntries.Add(AmbientSitData.Read(reader));

        ushort facCount = reader.ReadUInt16();
        packet.Facilities = new List<FacilityStateData>(facCount);
        for (int i = 0; i < facCount; i++)
            packet.Facilities.Add(FacilityStateData.Read(reader));

        ushort elCount = reader.ReadUInt16();
        packet.Elevators = new List<ElevatorStateData>(elCount);
        for (int i = 0; i < elCount; i++)
            packet.Elevators.Add(ElevatorStateData.Read(reader));

        return packet;
    }
}

[Packet(PacketType.AmbientEvent, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketAmbientEvent : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public AmbientEventKind Kind;
    public byte SubAction;
    public int EntityId;
    public int PlopIndex;
    public int NpcIdA;
    public int NpcIdB;
    public Vector3 Position;
    public Quaternion Rotation;
    public float FloatArg1;
    public float FloatArg2;
    public bool BoolArg;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write((byte)Kind);
        writer.Write(SubAction);
        writer.Write(EntityId);
        writer.Write(PlopIndex);
        writer.Write(NpcIdA);
        writer.Write(NpcIdB);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.Write(FloatArg1);
        writer.Write(FloatArg2);
        writer.Write(BoolArg);
    }

    public static PacketAmbientEvent Deserialize(BinaryReader reader)
    {
        return new PacketAmbientEvent
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            Kind = (AmbientEventKind)reader.ReadByte(),
            SubAction = reader.ReadByte(),
            EntityId = reader.ReadInt32(),
            PlopIndex = reader.ReadInt32(),
            NpcIdA = reader.ReadInt32(),
            NpcIdB = reader.ReadInt32(),
            Position = reader.ReadVector3(),
            Rotation = reader.ReadQuaternion(),
            FloatArg1 = reader.ReadSingle(),
            FloatArg2 = reader.ReadSingle(),
            BoolArg = reader.ReadBoolean(),
        };
    }
}

[Packet(PacketType.FacilityInteract, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketFacilityInteract : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public FacilityKind Kind;
    public int PlopIndex;
    public byte Action;
    public int IntArg;
    public int IntArg2;
    public float FloatArg;
    public bool BoolArg;
    public bool BoolArg2;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write((byte)Kind);
        writer.Write(PlopIndex);
        writer.Write(Action);
        writer.Write(IntArg);
        writer.Write(IntArg2);
        writer.Write(FloatArg);
        writer.Write(BoolArg);
        writer.Write(BoolArg2);
    }

    public static PacketFacilityInteract Deserialize(BinaryReader reader)
    {
        return new PacketFacilityInteract
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Kind = (FacilityKind)reader.ReadByte(),
            PlopIndex = reader.ReadInt32(),
            Action = reader.ReadByte(),
            IntArg = reader.ReadInt32(),
            IntArg2 = reader.ReadInt32(),
            FloatArg = reader.ReadSingle(),
            BoolArg = reader.ReadBoolean(),
            BoolArg2 = reader.ReadBoolean(),
        };
    }
}

public struct ElevatorStateData
{
    public int PlopIndex;
    public byte State;
    public byte Arrow;
    public int CurrentFloor;
    public int MoveTargetFloor;
    public float BoxY;
    public float OpenExtendRemainTime;
    public ulong UpMask;
    public ulong DownMask;

    public void Write(BinaryWriter writer)
    {
        writer.Write(PlopIndex);
        writer.Write(State);
        writer.Write(Arrow);
        writer.Write(CurrentFloor);
        writer.Write(MoveTargetFloor);
        writer.Write(BoxY);
        writer.Write(OpenExtendRemainTime);
        writer.Write(UpMask);
        writer.Write(DownMask);
    }

    public static ElevatorStateData Read(BinaryReader reader)
    {
        return new ElevatorStateData
        {
            PlopIndex = reader.ReadInt32(),
            State = reader.ReadByte(),
            Arrow = reader.ReadByte(),
            CurrentFloor = reader.ReadInt32(),
            MoveTargetFloor = reader.ReadInt32(),
            BoxY = reader.ReadSingle(),
            OpenExtendRemainTime = reader.ReadSingle(),
            UpMask = reader.ReadUInt64(),
            DownMask = reader.ReadUInt64(),
        };
    }
}

[Packet(PacketType.ElevatorState, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketElevatorState : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public ElevatorStateData Data;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        Data.Write(writer);
    }

    public static PacketElevatorState Deserialize(BinaryReader reader)
    {
        return new PacketElevatorState
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            Data = ElevatorStateData.Read(reader),
        };
    }
}

[Packet(PacketType.ElevatorMove, PacketChannel.Unreliable, PacketTarget.Both)]
public class PacketElevatorMove : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public uint Sequence;
    public int PlopIndex;
    public byte Arrow;
    public int CurrentFloor;
    public int MoveTargetFloor;
    public float BoxY;
    public float VelocityY;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(Sequence);
        writer.Write(PlopIndex);
        writer.Write(Arrow);
        writer.Write(CurrentFloor);
        writer.Write(MoveTargetFloor);
        writer.Write(BoxY);
        writer.Write(VelocityY);
    }

    public static PacketElevatorMove Deserialize(BinaryReader reader)
    {
        return new PacketElevatorMove
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            Sequence = reader.ReadUInt32(),
            PlopIndex = reader.ReadInt32(),
            Arrow = reader.ReadByte(),
            CurrentFloor = reader.ReadInt32(),
            MoveTargetFloor = reader.ReadInt32(),
            BoxY = reader.ReadSingle(),
            VelocityY = reader.ReadSingle(),
        };
    }
}
