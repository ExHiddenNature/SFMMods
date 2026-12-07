using System;
using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.NPC.Script;
using SFM.Multiplayer.Attributes;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public enum NpcReactionKind : byte
{
    LookAt = 0,
    TurnAround = 1,
    BumpStagger = 2,
    FoundStranger = 3,
}

public enum NpcAnimEventKind : byte
{
    StateChanged = 0,
    StaggerTrigger = 1,
    ChairAction = 2,
    ConbiniScanner = 3,
    FadeOutStart = 4,
    Teleport = 5,
    SumahoLight = 6,
    ChairSitDown = 7,
    ChairStandUp = 8,
    AnimAction = 9,
}

public enum NpcAnimActionKind : byte
{
    None = 0,
    BuyMachine = 1,
    UsePost = 2,
    UseWasher = 3,
    HandOver = 4,
    StandSmartphone = 5,
    ConbiniTakeGoods = 6,
    ConbiniCrouch = 7,
    ConbiniStand = 8,
    ConbiniShinadashi = 9,
    NoAction = 10,
    ForceExitActionState = 11,
    Wait = 12,
    OverrideIdle = 13,
    IsWorry = 14,
    ConbiniRegiScan = 15,
    MalePeeing = 16,
    HandWash = 17,
    NpcTalk = 18,
    SitSleep = 19,
    SleepAwake = 20,
    SitBook = 21,
    SitSumaho = 22,
    IsSit = 23,
    OpenToiletDoorOutside = 24,
    OpenToiletDoorInside = 25,
    CloseToiletDoor = 26,
    Pinpon = 27,
    MotionSpeed = 28,
    SmartphoneProp = 29,
    FoundStranger = 30,
}

[Flags]
public enum NpcAnimBoolFlags : uint
{
    None = 0,
    Wait = 1u << 0,
    OverrideIdle = 1u << 1,
    IsWorry = 1u << 2,
    RegiScan = 1u << 3,
    IsSumahoWalk = 1u << 4,
    IsSit = 1u << 5,
    IsAwake = 1u << 6,
    MalePeeing = 1u << 7,
    HandWash = 1u << 8,
    IsFoundStranger = 1u << 9,
    SmartphoneActive = 1u << 10,
    SmartphoneLightActive = 1u << 11,
    BookActive = 1u << 12,
    ConbiniScannerActive = 1u << 13,
    ExitActionState = 1u << 14,
}

public struct NpcSpawnData
{
    public int NetId;
    public NpcStateModel.FixedType FixedType;
    public NpcAvatarComponent.AvatarType AvatarType;
    public byte PrefabIndex;
    public byte BodyIndex;
    public byte HairIndex;
    public byte FaceIndex;
    public bool IsHeadSet;
    public bool IsGlasses;
    public bool IsSumahoWalk;
    public bool IsConbiniClerk;
    public float AvatarSizeScale;
    public float MoveSpeedScale;
    public Vector3 Position;
    public float RotationY;
    public NpcStateModel.State State;
    public bool IsInConbiniArea;
    public bool IsInConbiniRegiWait;
    public bool IsFadeOutStarted;
    public bool IsSit;
    public byte ChairActionType;
    public Vector3 AvatarLocalPosition;
    public uint AnimBoolFlags;
    public int ActionStateHash;
    public float ActionNormalizedTime;
    public float MotionSpeed;

    public void Write(BinaryWriter writer)
    {
        writer.Write(NetId);
        writer.Write((byte)FixedType);
        writer.Write((byte)AvatarType);
        writer.Write(PrefabIndex);
        writer.Write(BodyIndex);
        writer.Write(HairIndex);
        writer.Write(FaceIndex);
        writer.Write(IsHeadSet);
        writer.Write(IsGlasses);
        writer.Write(IsSumahoWalk);
        writer.Write(IsConbiniClerk);
        writer.Write(AvatarSizeScale);
        writer.Write(MoveSpeedScale);
        writer.WriteVector3(Position);
        writer.Write(RotationY);
        writer.Write((byte)State);
        writer.Write(IsInConbiniArea);
        writer.Write(IsInConbiniRegiWait);
        writer.Write(IsFadeOutStarted);
        writer.Write(IsSit);
        writer.Write(ChairActionType);
        writer.WriteVector3(AvatarLocalPosition);
        writer.Write(AnimBoolFlags);
        writer.Write(ActionStateHash);
        writer.Write(ActionNormalizedTime);
        writer.Write(MotionSpeed);
    }

    public static NpcSpawnData Read(BinaryReader reader)
    {
        return new NpcSpawnData
        {
            NetId = reader.ReadInt32(),
            FixedType = (NpcStateModel.FixedType)reader.ReadByte(),
            AvatarType = (NpcAvatarComponent.AvatarType)reader.ReadByte(),
            PrefabIndex = reader.ReadByte(),
            BodyIndex = reader.ReadByte(),
            HairIndex = reader.ReadByte(),
            FaceIndex = reader.ReadByte(),
            IsHeadSet = reader.ReadBoolean(),
            IsGlasses = reader.ReadBoolean(),
            IsSumahoWalk = reader.ReadBoolean(),
            IsConbiniClerk = reader.ReadBoolean(),
            AvatarSizeScale = reader.ReadSingle(),
            MoveSpeedScale = reader.ReadSingle(),
            Position = reader.ReadVector3(),
            RotationY = reader.ReadSingle(),
            State = (NpcStateModel.State)reader.ReadByte(),
            IsInConbiniArea = reader.ReadBoolean(),
            IsInConbiniRegiWait = reader.ReadBoolean(),
            IsFadeOutStarted = reader.ReadBoolean(),
            IsSit = reader.ReadBoolean(),
            ChairActionType = reader.ReadByte(),
            AvatarLocalPosition = reader.ReadVector3(),
            AnimBoolFlags = reader.ReadUInt32(),
            ActionStateHash = reader.ReadInt32(),
            ActionNormalizedTime = reader.ReadSingle(),
            MotionSpeed = reader.ReadSingle(),
        };
    }
}

public struct NpcMotionEntry
{
    public int NetId;
    public Vector3 Position;
    public float RotationY;
    public Vector3 Velocity;
    public float MoveSpeed;
    public byte State;
    public bool IsWalking;
    public bool IsTurnAround;
    public bool IsStop;
    public uint AnimBoolFlags;
    public int ActionStateHash;
    public float ActionNormalizedTime;

    public void Write(BinaryWriter writer)
    {
        writer.Write(NetId);
        writer.WriteVector3(Position);
        writer.Write(RotationY);
        writer.WriteVector3(Velocity);
        writer.Write(MoveSpeed);
        writer.Write(State);
        writer.Write(IsWalking);
        writer.Write(IsTurnAround);
        writer.Write(IsStop);
        writer.Write(AnimBoolFlags);
        writer.Write(ActionStateHash);
        writer.Write(ActionNormalizedTime);
    }

    public static NpcMotionEntry Read(BinaryReader reader)
    {
        return new NpcMotionEntry
        {
            NetId = reader.ReadInt32(),
            Position = reader.ReadVector3(),
            RotationY = reader.ReadSingle(),
            Velocity = reader.ReadVector3(),
            MoveSpeed = reader.ReadSingle(),
            State = reader.ReadByte(),
            IsWalking = reader.ReadBoolean(),
            IsTurnAround = reader.ReadBoolean(),
            IsStop = reader.ReadBoolean(),
            AnimBoolFlags = reader.ReadUInt32(),
            ActionStateHash = reader.ReadInt32(),
            ActionNormalizedTime = reader.ReadSingle(),
        };
    }
}

[Packet(PacketType.NpcSnapshot, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcSnapshot : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public List<NpcSpawnData> Npcs = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write((ushort)Npcs.Count);
        for (int i = 0; i < Npcs.Count; i++)
            Npcs[i].Write(writer);
    }

    public static PacketNpcSnapshot Deserialize(BinaryReader reader)
    {
        var packet = new PacketNpcSnapshot
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
        };
        ushort count = reader.ReadUInt16();
        packet.Npcs = new List<NpcSpawnData>(count);
        for (int i = 0; i < count; i++)
            packet.Npcs.Add(NpcSpawnData.Read(reader));
        return packet;
    }
}

[Packet(PacketType.NpcSpawn, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcSpawn : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public NpcSpawnData Npc;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        Npc.Write(writer);
    }

    public static PacketNpcSpawn Deserialize(BinaryReader reader)
    {
        return new PacketNpcSpawn
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            Npc = NpcSpawnData.Read(reader),
        };
    }
}

[Packet(PacketType.NpcStateBatch, PacketChannel.Unreliable, PacketTarget.Both)]
public class PacketNpcStateBatch : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public uint Sequence;
    public List<NpcMotionEntry> States = new();

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(Sequence);
        writer.Write((ushort)States.Count);
        for (int i = 0; i < States.Count; i++)
            States[i].Write(writer);
    }

    public static PacketNpcStateBatch Deserialize(BinaryReader reader)
    {
        var packet = new PacketNpcStateBatch
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            Sequence = reader.ReadUInt32(),
        };
        ushort count = reader.ReadUInt16();
        packet.States = new List<NpcMotionEntry>(count);
        for (int i = 0; i < count; i++)
            packet.States.Add(NpcMotionEntry.Read(reader));
        return packet;
    }
}

[Packet(PacketType.NpcDespawn, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcDespawn : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public int NetId;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(NetId);
    }

    public static PacketNpcDespawn Deserialize(BinaryReader reader)
    {
        return new PacketNpcDespawn
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            NetId = reader.ReadInt32(),
        };
    }
}

[Packet(PacketType.NpcAnimationEvent, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcAnimationEvent : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public int NetId;
    public NpcAnimEventKind EventKind;
    public int IntArg;
    public float FloatArg1;
    public float FloatArg2;
    public float FloatArg3;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(NetId);
        writer.Write((byte)EventKind);
        writer.Write(IntArg);
        writer.Write(FloatArg1);
        writer.Write(FloatArg2);
        writer.Write(FloatArg3);
    }

    public static PacketNpcAnimationEvent Deserialize(BinaryReader reader)
    {
        return new PacketNpcAnimationEvent
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            NetId = reader.ReadInt32(),
            EventKind = (NpcAnimEventKind)reader.ReadByte(),
            IntArg = reader.ReadInt32(),
            FloatArg1 = reader.ReadSingle(),
            FloatArg2 = reader.ReadSingle(),
            FloatArg3 = reader.ReadSingle(),
        };
    }
}

[Packet(PacketType.NpcReactionRequest, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcReactionRequest : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public int NetId;
    public NpcReactionKind Kind;
    public float Strangeness;
    public float BumpX;
    public float BumpY;
    public bool IsFromFront;
    public Vector3 TargetPosition;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(NetId);
        writer.Write((byte)Kind);
        writer.Write(Strangeness);
        writer.Write(BumpX);
        writer.Write(BumpY);
        writer.Write(IsFromFront);
        writer.WriteVector3(TargetPosition);
    }

    public static PacketNpcReactionRequest Deserialize(BinaryReader reader)
    {
        return new PacketNpcReactionRequest
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            NetId = reader.ReadInt32(),
            Kind = (NpcReactionKind)reader.ReadByte(),
            Strangeness = reader.ReadSingle(),
            BumpX = reader.ReadSingle(),
            BumpY = reader.ReadSingle(),
            IsFromFront = reader.ReadBoolean(),
            TargetPosition = reader.ReadVector3(),
        };
    }
}

[Packet(PacketType.NpcLookAtSync, PacketChannel.Unreliable, PacketTarget.Both)]
public class PacketNpcLookAtSync : BasePacket, IStageRoutedPacket
{
    public StageType Stage { get; set; }
    public ulong SenderPeerId { get; set; }
    public ulong TargetPeerId { get; set; }
    public uint Epoch;
    public int NetId;
    public bool IsActive;
    public ulong LookAtTargetPeerId;
    public Vector3 FallbackWorldPos;
    public byte LookAtLayer;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write(SenderPeerId);
        writer.Write(TargetPeerId);
        writer.Write(Epoch);
        writer.Write(NetId);
        writer.Write(IsActive);
        writer.Write(LookAtTargetPeerId);
        writer.WriteVector3(FallbackWorldPos);
        writer.Write(LookAtLayer);
    }

    public static PacketNpcLookAtSync Deserialize(BinaryReader reader)
    {
        return new PacketNpcLookAtSync
        {
            Stage = (StageType)reader.ReadByte(),
            SenderPeerId = reader.ReadUInt64(),
            TargetPeerId = reader.ReadUInt64(),
            Epoch = reader.ReadUInt32(),
            NetId = reader.ReadInt32(),
            IsActive = reader.ReadBoolean(),
            LookAtTargetPeerId = reader.ReadUInt64(),
            FallbackWorldPos = reader.ReadVector3(),
            LookAtLayer = reader.ReadByte(),
        };
    }
}

[Packet(PacketType.NpcCaughtNotify, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketNpcCaughtNotify : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }
    public StageType Stage;
    public int NetId;
    public bool IsCleared;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((byte)Stage);
        writer.Write(NetId);
        writer.Write(IsCleared);
    }

    public static PacketNpcCaughtNotify Deserialize(BinaryReader reader)
    {
        return new PacketNpcCaughtNotify
        {
            PeerId = reader.ReadUInt64(),
            Stage = (StageType)reader.ReadByte(),
            NetId = reader.ReadInt32(),
            IsCleared = reader.ReadBoolean(),
        };
    }
}
