using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.AdultGoods;
using ExposureUnnoticed2.Master.Clothes;
using ExposureUnnoticed2.Master.Hair;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using SFM.Multiplayer.Attributes;

namespace SFM.Multiplayer.Networking.Serialization.Packets;

public struct HairCustomizeOptionEntry
{
    public HairType HairType;
    public int TextureId;
    public int R;
    public int G;
    public int B;
    public int ShadeColor;
}

public struct CosplayOptionEntry
{
    public int UniqueId;
    public int R;
    public int G;
    public int B;
    public int ShadeColor;
    public int MaterialIndex;
    public bool BoolOption1;
    public bool BoolOption2;
    public bool Invisible;
}

[Packet(PacketType.PlayerCustomizationSync, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlayerCustomization : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    // Proportions
    public int Height;
    public int Head;
    public int Neck;
    public int NeckThick;
    public int Boobs;
    public int SuperBoobs;
    public int HyperBoobs;
    public int Nipple;
    public int Butt;
    public int Waist;
    public int LegInterval;
    public int Thighs;
    public int ThighsLength;
    public int LowerLeg;
    public int LowerLegLength;
    public int UpperBody;
    public int UpperBody2;
    public int UpperBodyLength;
    public int UpperBodyLength2;
    public int Arm;
    public int Shoulder;

    // Skin & Hair
    public int SkinColor;
    public int SkinColorR;
    public int SkinColorG;
    public int SkinColorB;
    public bool CustomIsSkinColorFree;
    public HairType CurrentHair;
    public int Inmou1;
    public int Inmou2;
    public int InmouColorR;
    public int InmouColorG;
    public int InmouColorB;

    // Face & Eyes
    public int EyeBlowColorR;
    public int EyeBlowColorG;
    public int EyeBlowColorB;
    public int EyeLashColorR;
    public int EyeLashColorG;
    public int EyeLashColorB;
    public int LoliFace;
    public int EyeOpenness;
    public int EyeSize;
    public int HitomiSize;
    public int Tareme;
    public int EyeDist;
    public int EyeHeight;
    public bool EyeDark;
    public bool OddEye;
    public int MatsugeThick;
    public int MatsugeLength;
    public int MayuThick;
    public int MayuDog;
    public int CheekFat;
    public int EarElf;
    public int ChinLength;
    public int EyePattern;
    public int EyeLeftPattern;
    public bool Yaeba;
    public bool AdjustHeight;

    // Body Paint
    public ushort BodyPaintMask;

    // Futanari Proportions
    public int FutanariSaoSize;
    public int FutanariTamaSize;
    public int FutanariStraight;
    public int FutanariKitouSize;
    public int FutanariWidth;
    public bool FutanariTamaVisible;

    // Hair Options
    public List<HairCustomizeOptionEntry> HairOptions = new();

    public static PacketPlayerCustomization CreateDefault(ulong peerId = 0)
    {
        return new PacketPlayerCustomization
        {
            PeerId = peerId,
            Height = 160,
            Head = 50,
            Neck = 50,
            NeckThick = 50,
            Boobs = 50,
            SuperBoobs = 0,
            HyperBoobs = 0,
            Nipple = 50,
            Butt = 50,
            Waist = 50,
            LegInterval = 50,
            Thighs = 50,
            ThighsLength = 50,
            LowerLeg = 50,
            LowerLegLength = 50,
            UpperBody = 50,
            UpperBody2 = 50,
            UpperBodyLength = 50,
            UpperBodyLength2 = 50,
            Arm = 50,
            Shoulder = 50,

            SkinColor = 0,
            SkinColorR = 255,
            SkinColorG = 255,
            SkinColorB = 255,
            CustomIsSkinColorFree = false,
            CurrentHair = HairType.Short,
            Inmou1 = 0,
            Inmou2 = 0,
            InmouColorR = 0,
            InmouColorG = 0,
            InmouColorB = 0,

            EyeBlowColorR = 255,
            EyeBlowColorG = 255,
            EyeBlowColorB = 255,
            EyeLashColorR = 255,
            EyeLashColorG = 255,
            EyeLashColorB = 255,
            LoliFace = 0,
            EyeOpenness = 50,
            EyeSize = 50,
            HitomiSize = 50,
            Tareme = 50,
            EyeDist = 50,
            EyeHeight = 50,
            EyeDark = false,
            OddEye = false,
            MatsugeThick = 50,
            MatsugeLength = 50,
            MayuThick = 50,
            MayuDog = 50,
            CheekFat = 50,
            EarElf = 0,
            ChinLength = 50,
            EyePattern = 0,
            EyeLeftPattern = 0,
            Yaeba = false,
            AdjustHeight = false,

            BodyPaintMask = 0,
            FutanariSaoSize = 50,
            FutanariTamaSize = 50,
            FutanariStraight = 50,
            FutanariKitouSize = 50,
            FutanariWidth = 50,
            FutanariTamaVisible = true,
            HairOptions = new List<HairCustomizeOptionEntry>()
        };
    }

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);

        // Proportions (21 ints)
        writer.Write(Height);
        writer.Write(Head);
        writer.Write(Neck);
        writer.Write(NeckThick);
        writer.Write(Boobs);
        writer.Write(SuperBoobs);
        writer.Write(HyperBoobs);
        writer.Write(Nipple);
        writer.Write(Butt);
        writer.Write(Waist);
        writer.Write(LegInterval);
        writer.Write(Thighs);
        writer.Write(ThighsLength);
        writer.Write(LowerLeg);
        writer.Write(LowerLegLength);
        writer.Write(UpperBody);
        writer.Write(UpperBody2);
        writer.Write(UpperBodyLength);
        writer.Write(UpperBodyLength2);
        writer.Write(Arm);
        writer.Write(Shoulder);

        // Skin & Hair
        writer.Write(SkinColor);
        writer.Write(SkinColorR);
        writer.Write(SkinColorG);
        writer.Write(SkinColorB);
        writer.Write(CustomIsSkinColorFree);
        writer.Write((int)CurrentHair);
        writer.Write(Inmou1);
        writer.Write(Inmou2);
        writer.Write(InmouColorR);
        writer.Write(InmouColorG);
        writer.Write(InmouColorB);

        // Face & Eyes
        writer.Write(EyeBlowColorR);
        writer.Write(EyeBlowColorG);
        writer.Write(EyeBlowColorB);
        writer.Write(EyeLashColorR);
        writer.Write(EyeLashColorG);
        writer.Write(EyeLashColorB);
        writer.Write(LoliFace);
        writer.Write(EyeOpenness);
        writer.Write(EyeSize);
        writer.Write(HitomiSize);
        writer.Write(Tareme);
        writer.Write(EyeDist);
        writer.Write(EyeHeight);
        writer.Write(EyeDark);
        writer.Write(OddEye);
        writer.Write(MatsugeThick);
        writer.Write(MatsugeLength);
        writer.Write(MayuThick);
        writer.Write(MayuDog);
        writer.Write(CheekFat);
        writer.Write(EarElf);
        writer.Write(ChinLength);
        writer.Write(EyePattern);
        writer.Write(EyeLeftPattern);
        writer.Write(Yaeba);
        writer.Write(AdjustHeight);

        // Body paint
        writer.Write(BodyPaintMask);

        // Futanari proportions
        writer.Write(FutanariSaoSize);
        writer.Write(FutanariTamaSize);
        writer.Write(FutanariStraight);
        writer.Write(FutanariKitouSize);
        writer.Write(FutanariWidth);
        writer.Write(FutanariTamaVisible);

        // Hair options
        ushort hairCount = HairOptions != null ? (ushort)System.Math.Min(HairOptions.Count, ushort.MaxValue) : (ushort)0;
        writer.Write(hairCount);
        for (int i = 0; i < hairCount; i++)
        {
            var h = HairOptions![i];
            writer.Write((int)h.HairType);
            writer.Write(h.TextureId);
            writer.Write(h.R);
            writer.Write(h.G);
            writer.Write(h.B);
            writer.Write(h.ShadeColor);
        }
    }

    public static PacketPlayerCustomization Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlayerCustomization
        {
            PeerId = reader.ReadUInt64(),

            Height = reader.ReadInt32(),
            Head = reader.ReadInt32(),
            Neck = reader.ReadInt32(),
            NeckThick = reader.ReadInt32(),
            Boobs = reader.ReadInt32(),
            SuperBoobs = reader.ReadInt32(),
            HyperBoobs = reader.ReadInt32(),
            Nipple = reader.ReadInt32(),
            Butt = reader.ReadInt32(),
            Waist = reader.ReadInt32(),
            LegInterval = reader.ReadInt32(),
            Thighs = reader.ReadInt32(),
            ThighsLength = reader.ReadInt32(),
            LowerLeg = reader.ReadInt32(),
            LowerLegLength = reader.ReadInt32(),
            UpperBody = reader.ReadInt32(),
            UpperBody2 = reader.ReadInt32(),
            UpperBodyLength = reader.ReadInt32(),
            UpperBodyLength2 = reader.ReadInt32(),
            Arm = reader.ReadInt32(),
            Shoulder = reader.ReadInt32(),

            SkinColor = reader.ReadInt32(),
            SkinColorR = reader.ReadInt32(),
            SkinColorG = reader.ReadInt32(),
            SkinColorB = reader.ReadInt32(),
            CustomIsSkinColorFree = reader.ReadBoolean(),
            CurrentHair = (HairType)reader.ReadInt32(),
            Inmou1 = reader.ReadInt32(),
            Inmou2 = reader.ReadInt32(),
            InmouColorR = reader.ReadInt32(),
            InmouColorG = reader.ReadInt32(),
            InmouColorB = reader.ReadInt32(),

            EyeBlowColorR = reader.ReadInt32(),
            EyeBlowColorG = reader.ReadInt32(),
            EyeBlowColorB = reader.ReadInt32(),
            EyeLashColorR = reader.ReadInt32(),
            EyeLashColorG = reader.ReadInt32(),
            EyeLashColorB = reader.ReadInt32(),
            LoliFace = reader.ReadInt32(),
            EyeOpenness = reader.ReadInt32(),
            EyeSize = reader.ReadInt32(),
            HitomiSize = reader.ReadInt32(),
            Tareme = reader.ReadInt32(),
            EyeDist = reader.ReadInt32(),
            EyeHeight = reader.ReadInt32(),
            EyeDark = reader.ReadBoolean(),
            OddEye = reader.ReadBoolean(),
            MatsugeThick = reader.ReadInt32(),
            MatsugeLength = reader.ReadInt32(),
            MayuThick = reader.ReadInt32(),
            MayuDog = reader.ReadInt32(),
            CheekFat = reader.ReadInt32(),
            EarElf = reader.ReadInt32(),
            ChinLength = reader.ReadInt32(),
            EyePattern = reader.ReadInt32(),
            EyeLeftPattern = reader.ReadInt32(),
            Yaeba = reader.ReadBoolean(),
            AdjustHeight = reader.ReadBoolean(),

            BodyPaintMask = reader.ReadUInt16(),

            FutanariSaoSize = reader.ReadInt32(),
            FutanariTamaSize = reader.ReadInt32(),
            FutanariStraight = reader.ReadInt32(),
            FutanariKitouSize = reader.ReadInt32(),
            FutanariWidth = reader.ReadInt32(),
            FutanariTamaVisible = reader.ReadBoolean(),
        };

        ushort hairCount = reader.ReadUInt16();
        packet.HairOptions = new List<HairCustomizeOptionEntry>(hairCount);
        for (int i = 0; i < hairCount; i++)
        {
            packet.HairOptions.Add(new HairCustomizeOptionEntry
            {
                HairType = (HairType)reader.ReadInt32(),
                TextureId = reader.ReadInt32(),
                R = reader.ReadInt32(),
                G = reader.ReadInt32(),
                B = reader.ReadInt32(),
                ShadeColor = reader.ReadInt32(),
            });
        }

        return packet;
    }
}

[Packet(PacketType.PlayerEquipmentSync, PacketChannel.Reliable, PacketTarget.Both)]
public class PacketPlayerEquipment : BasePacket, IPlayerPacket
{
    public ulong PeerId { get; set; }

    public ClothesType Clothes;
    public PlayerStateModel.ClothesState ClothesAState;
    public PlayerStateModel.ClothesState ClothesBState;

    public ushort CostumeMask; // Bitmask of active CostumeType values
    public ushort AdultGoodsMask; // Bitmask of active MAdultGoodsType values
    public bool IsAttachHandcuffs;
    public MAdultGoodsType AttachedHandcuffType;
    public bool IsActiveFutanari;

    // Consumable Bodypaint / Bodypaint Infinite
    public float BodyPaintRemainTime;
    public BodyPaintController.State BodyPaintState;
    public float BodyPaintAlpha;
    public bool IsBodyPaintReusable;

    public List<int> ActiveCosplayParts = new();
    public List<CosplayOptionEntry> CosplayOptions = new();

    public static PacketPlayerEquipment CreateDefault(ulong peerId = 0)
    {
        return new PacketPlayerEquipment
        {
            PeerId = peerId,
            Clothes = ClothesType.Coat,
            ClothesAState = PlayerStateModel.ClothesState.CloseA,
            ClothesBState = PlayerStateModel.ClothesState.CloseB,
            CostumeMask = 0,
            AdultGoodsMask = 0,
            IsAttachHandcuffs = false,
            AttachedHandcuffType = 0,
            IsActiveFutanari = false,
            BodyPaintRemainTime = 0f,
            BodyPaintState = BodyPaintController.State.NoActiveNoMaterial,
            BodyPaintAlpha = -1f,
            IsBodyPaintReusable = false,
            ActiveCosplayParts = new List<int>(),
            CosplayOptions = new List<CosplayOptionEntry>()
        };
    }

    public override void Serialize(BinaryWriter writer)
    {
        writer.Write(PeerId);
        writer.Write((int)Clothes);
        writer.Write((int)ClothesAState);
        writer.Write((int)ClothesBState);

        writer.Write(CostumeMask);
        writer.Write(AdultGoodsMask);
        writer.Write(IsAttachHandcuffs);
        writer.Write((int)AttachedHandcuffType);
        writer.Write(IsActiveFutanari);

        writer.Write(BodyPaintRemainTime);
        writer.Write((byte)BodyPaintState);
        writer.Write(BodyPaintAlpha);
        writer.Write(IsBodyPaintReusable);

        writer.WriteIntList(ActiveCosplayParts);

        ushort optCount = CosplayOptions != null ? (ushort)System.Math.Min(CosplayOptions.Count, ushort.MaxValue) : (ushort)0;
        writer.Write(optCount);
        for (int i = 0; i < optCount; i++)
        {
            var opt = CosplayOptions![i];
            writer.Write(opt.UniqueId);
            writer.Write(opt.R);
            writer.Write(opt.G);
            writer.Write(opt.B);
            writer.Write(opt.ShadeColor);
            writer.Write(opt.MaterialIndex);
            writer.Write(opt.BoolOption1);
            writer.Write(opt.BoolOption2);
            writer.Write(opt.Invisible);
        }
    }

    public static PacketPlayerEquipment Deserialize(BinaryReader reader)
    {
        var packet = new PacketPlayerEquipment
        {
            PeerId = reader.ReadUInt64(),
            Clothes = (ClothesType)reader.ReadInt32(),
            ClothesAState = (PlayerStateModel.ClothesState)reader.ReadInt32(),
            ClothesBState = (PlayerStateModel.ClothesState)reader.ReadInt32(),

            CostumeMask = reader.ReadUInt16(),
            AdultGoodsMask = reader.ReadUInt16(),
            IsAttachHandcuffs = reader.ReadBoolean(),
            AttachedHandcuffType = (MAdultGoodsType)reader.ReadInt32(),
            IsActiveFutanari = reader.ReadBoolean(),

            BodyPaintRemainTime = reader.ReadSingle(),
            BodyPaintState = (BodyPaintController.State)reader.ReadByte(),
            BodyPaintAlpha = reader.ReadSingle(),
            IsBodyPaintReusable = reader.ReadBoolean(),

            ActiveCosplayParts = reader.ReadIntList(),
        };

        ushort optCount = reader.ReadUInt16();
        packet.CosplayOptions = new List<CosplayOptionEntry>(optCount);
        for (int i = 0; i < optCount; i++)
        {
            packet.CosplayOptions.Add(new CosplayOptionEntry
            {
                UniqueId = reader.ReadInt32(),
                R = reader.ReadInt32(),
                G = reader.ReadInt32(),
                B = reader.ReadInt32(),
                ShadeColor = reader.ReadInt32(),
                MaterialIndex = reader.ReadInt32(),
                BoolOption1 = reader.ReadBoolean(),
                BoolOption2 = reader.ReadBoolean(),
                Invisible = reader.ReadBoolean(),
            });
        }

        return packet;
    }
}
