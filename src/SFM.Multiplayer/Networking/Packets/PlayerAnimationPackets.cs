using System.IO;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using SFM.Multiplayer.Attributes;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public enum AnimatorTriggerType : byte
{
    Action = 0,
    OpenHip = 1,
    DownHip = 2,
    DirectDropClothes = 3,
    DirectNoHip = 4,
    BaretaEscape = 5,
    DirectAfterPick = 6,
    ChangeClothes = 7,
}

[Packet(PacketType.PlayerAnimationContinuous, PacketChannel.Unreliable, PacketTarget.Both)]
public class PacketPlayerAnimationContinuous : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }
    public StageType Stage;
    public ushort StageSequence;

    // Transform
    public Vector3 Position;
    public float RotationY;

    // Locomotion
    public float MoveSpeed;
    public bool IsStrafe;
    public float StrafeX;
    public float StrafeY;
    public bool IsCrouch;
    public float LocomotionMotionSpeed;
    public float MotionSpeedScaleWhenSlow;
    public float HeadHeight;
    public float AnotherMotionIndex;

    // Clothes blend & arm overrides
    public float CoatState;
    public float CoatStateB;
    public bool HoldInHand;
    public bool PreviewNakedArmPose;

    // Arousal, face & status
    public float Ecstasy;
    public float PlayerEcstasy;
    public bool IsEcstasy;
    public float Dokidoki;
    public bool IsBareta;
    public bool BaretaFace;
    public bool IsHandcuffs;
    public float HandcuffsWeight;
    public bool IsGamanBaibu;
    public bool HadBasket;
    public int FaceId;

    // Consumable Bodypaint / Bodypaint Infinite fade state
    public float BodyPaintRemainTime;
    public BodyPaintController.State BodyPaintState;
    public float BodyPaintAlpha;
    public bool IsBodyPaintReusable;

    // Optional layer weights and blend shapes
    public float[]? LayerWeights;
    public float[]? CoatBlendShapes;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((byte)Stage);
        writer.Write(StageSequence);

        writer.Write(Position.x);
        writer.Write(Position.y);
        writer.Write(Position.z);
        writer.Write(RotationY);

        writer.Write(MoveSpeed);
        writer.Write(IsStrafe);
        writer.Write(StrafeX);
        writer.Write(StrafeY);
        writer.Write(IsCrouch);
        writer.Write(LocomotionMotionSpeed);
        writer.Write(MotionSpeedScaleWhenSlow);
        writer.Write(HeadHeight);
        writer.Write(AnotherMotionIndex);

        writer.Write(CoatState);
        writer.Write(CoatStateB);
        writer.Write(HoldInHand);
        writer.Write(PreviewNakedArmPose);

        writer.Write(Ecstasy);
        writer.Write(PlayerEcstasy);
        writer.Write(IsEcstasy);
        writer.Write(Dokidoki);
        writer.Write(IsBareta);
        writer.Write(BaretaFace);
        writer.Write(IsHandcuffs);
        writer.Write(HandcuffsWeight);
        writer.Write(IsGamanBaibu);
        writer.Write(HadBasket);
        writer.Write(FaceId);

        writer.Write(BodyPaintRemainTime);
        writer.Write((byte)BodyPaintState);
        writer.Write(BodyPaintAlpha);
        writer.Write(IsBodyPaintReusable);

        if (LayerWeights != null && LayerWeights.Length > 0)
        {
            writer.Write((byte)LayerWeights.Length);
            for (int i = 0; i < LayerWeights.Length; i++)
                writer.Write(LayerWeights[i]);
        }
        else
        {
            writer.Write((byte)0);
        }

        if (CoatBlendShapes != null && CoatBlendShapes.Length > 0)
        {
            writer.Write((byte)CoatBlendShapes.Length);
            for (int i = 0; i < CoatBlendShapes.Length; i++)
                writer.Write(CoatBlendShapes[i]);
        }
        else
        {
            writer.Write((byte)0);
        }
    }

    public static PacketPlayerAnimationContinuous Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlayerAnimationContinuous
        {
            PeerId = reader.ReadUInt64(),
            Stage = (StageType)reader.ReadByte(),
            StageSequence = reader.ReadUInt16(),

            Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            RotationY = reader.ReadSingle(),

            MoveSpeed = reader.ReadSingle(),
            IsStrafe = reader.ReadBoolean(),
            StrafeX = reader.ReadSingle(),
            StrafeY = reader.ReadSingle(),
            IsCrouch = reader.ReadBoolean(),
            LocomotionMotionSpeed = reader.ReadSingle(),
            MotionSpeedScaleWhenSlow = reader.ReadSingle(),
            HeadHeight = reader.ReadSingle(),
            AnotherMotionIndex = reader.ReadSingle(),

            CoatState = reader.ReadSingle(),
            CoatStateB = reader.ReadSingle(),
            HoldInHand = reader.ReadBoolean(),
            PreviewNakedArmPose = reader.ReadBoolean(),

            Ecstasy = reader.ReadSingle(),
            PlayerEcstasy = reader.ReadSingle(),
            IsEcstasy = reader.ReadBoolean(),
            Dokidoki = reader.ReadSingle(),
            IsBareta = reader.ReadBoolean(),
            BaretaFace = reader.ReadBoolean(),
            IsHandcuffs = reader.ReadBoolean(),
            HandcuffsWeight = reader.ReadSingle(),
            IsGamanBaibu = reader.ReadBoolean(),
            HadBasket = reader.ReadBoolean(),
            FaceId = reader.ReadInt32(),

            BodyPaintRemainTime = reader.ReadSingle(),
            BodyPaintState = (BodyPaintController.State)reader.ReadByte(),
            BodyPaintAlpha = reader.ReadSingle(),
            IsBodyPaintReusable = reader.ReadBoolean(),
        };

        byte layerCount = reader.ReadByte();
        if (layerCount > 0)
        {
            packet.LayerWeights = new float[layerCount];
            for (int i = 0; i < layerCount; i++)
                packet.LayerWeights[i] = reader.ReadSingle();
        }

        byte blendCount = reader.ReadByte();
        if (blendCount > 0)
        {
            packet.CoatBlendShapes = new float[blendCount];
            for (int i = 0; i < blendCount; i++)
                packet.CoatBlendShapes[i] = reader.ReadSingle();
        }

        return packet;
    }
}

[Packet(PacketType.PlayerAnimationActionTrigger, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlayerAnimationAction : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public AnimatorTriggerType TriggerType;
    public ActionType ActionId;
    public float AnotherMotionIndex;

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((byte)TriggerType);
        writer.Write((int)ActionId);
        writer.Write(AnotherMotionIndex);
    }

    public static PacketPlayerAnimationAction Deserialize(BinaryReader reader)
    {
        return new PacketPlayerAnimationAction
        {
            PeerId = reader.ReadUInt64(),
            TriggerType = (AnimatorTriggerType)reader.ReadByte(),
            ActionId = (ActionType)reader.ReadInt32(),
            AnotherMotionIndex = reader.ReadSingle(),
        };
    }
}
