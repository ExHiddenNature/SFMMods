using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

public static class PlayerSyncManager
{
    private static float _animSendTimer;
    private const float AnimSendInterval = 0.033f; // ~30Hz
    private const float CustomizationDebounceSeconds = 1.0f;
    private static bool _hasPendingCustomization;
    private static float _customizationSendAt;

    // Animator Parameter Hashes
    public static readonly int HashSpeed = Animator.StringToHash("Speed");
    public static readonly int HashMoveSpeed = HashSpeed; // Alias for backward compatibility
    public static readonly int HashIsStrafe = Animator.StringToHash("IsStrafe");
    public static readonly int HashStrafeX = Animator.StringToHash("StrafeX");
    public static readonly int HashStrafeY = Animator.StringToHash("StrafeY");
    public static readonly int HashIsCrouch = Animator.StringToHash("IsCrouch");
    public static readonly int HashLocomotionMotionSpeed = Animator.StringToHash("LocomotionMotionSpeed");
    public static readonly int HashHeadHeight = Animator.StringToHash("HeadHeight");
    public static readonly int HashCoatState = Animator.StringToHash("CoatState");
    public static readonly int HashCoatStateB = Animator.StringToHash("CoatStateB");
    public static readonly int HashDownHip = Animator.StringToHash("DownHip");
    public static readonly int HashOpenHip = Animator.StringToHash("OpenHip");
    public static readonly int HashDirectDropClothes = Animator.StringToHash("DirectDropClothes");
    public static readonly int HashDirectNoHip = Animator.StringToHash("DirectNoHip");
    public static readonly int HashBaretaEscape = Animator.StringToHash("BaretaEscape");
    public static readonly int HashClothesId = Animator.StringToHash("ClothesId");
    public static readonly int HashChangeClothes = Animator.StringToHash("ChangeClothes");
    public static readonly int HashDirectAfterPick = Animator.StringToHash("DirectAfterPick");
    public static readonly int HashHoldInHand = Animator.StringToHash("HoldInHand");
    public static readonly int HashPreviewNakedArmPose = Animator.StringToHash("PreviewNakedArmPose");
    public static readonly int HashEcstasy = Animator.StringToHash("Ecstasy");
    public static readonly int HashPlayerEcstasy = Animator.StringToHash("PlayerEcstasy");
    public static readonly int HashIsEcstasy = Animator.StringToHash("IsEcstasy");
    public static readonly int HashDokidoki = Animator.StringToHash("Dokidoki");
    public static readonly int HashIsBareta = Animator.StringToHash("IsBareta");
    public static readonly int HashBaretaFace = Animator.StringToHash("BaretaFace");
    public static readonly int HashIsHandcuffs = Animator.StringToHash("IsHandcuffs");
    public static readonly int HashHandcuffsWeight = Animator.StringToHash("HandcuffsWeight");
    public static readonly int HashIsGamanBaibu = Animator.StringToHash("IsGamanBaibu");
    public static readonly int HashHadBasket = Animator.StringToHash("HadBasket");
    public static readonly int HashFaceId = Animator.StringToHash("FaceId");
    public static readonly int HashActionId = Animator.StringToHash("ActionId");
    public static readonly int HashAction = Animator.StringToHash("TransAction");
    public static readonly int HashAnotherMotionIndex = Animator.StringToHash("AnotherMotionIndex");
    public static readonly int HashMotionSpeedScale = Animator.StringToHash("MotionSpeedScale");
    public static readonly int HashWalkSpeedScale = Animator.StringToHash("WalkSpeedScale");
    public static readonly int HashMotionSpeedScaleWhenSlow = Animator.StringToHash("MotionSpeedScaleWhenSlow");

    // Events for proxies (Remote Players and Dummy Test Players)
    public static event Action<ulong, PacketPlayerCustomization>? OnRemoteCustomizationReceived;
    public static event Action<ulong, PacketPlayerEquipment>? OnRemoteEquipmentReceived;
    public static event Action<ulong, PacketPlayerAnimationContinuous>? OnRemoteAnimationReceived;
    public static event Action<ulong, PacketPlayerAnimationAction>? OnRemoteActionReceived;

    public static PacketPlayerCustomization? BuildLocalCustomizationPacket(ulong peerId)
    {
        var customData = GameState.PlayerCustomData;
        if (customData == null)
            return null;

        ushort paintMask = 0;
        if (customData.BodyPaintTypeDict != null)
        {
            foreach (var (paintType, isActive) in customData.BodyPaintTypeDict)
            {
                if (isActive && (int)paintType >= 0 && (int)paintType < 16)
                    paintMask |= (ushort)(1 << (int)paintType);
            }
        }

        var hairOptions = new List<HairCustomizeOptionEntry>();
        if (customData.HairCustomizeDataDict != null)
        {
            foreach (var kv in customData.HairCustomizeDataDict)
            {
                var data = kv.Value;
                if (data == null) continue;
                hairOptions.Add(new HairCustomizeOptionEntry
                {
                    HairType = kv.Key,
                    TextureId = data.TextureId,
                    R = data.R,
                    G = data.G,
                    B = data.B,
                    ShadeColor = data.ShadeColor,
                });
            }
        }

        return new PacketPlayerCustomization
        {
            PeerId = peerId,

            Height = customData.CustomizeHeight,
            Head = customData.CustomizeHead,
            Neck = customData.CustomizeNeck,
            NeckThick = customData.CustomizeNeckThick,
            Boobs = customData.CustomizeBoobs,
            SuperBoobs = customData.CustomizeSuperBoobs,
            HyperBoobs = customData.CustomizeHyperBoobs,
            Nipple = customData.CustomizeNipple,
            Butt = customData.CustomizeButt,
            Waist = customData.CustomizeWaist,
            LegInterval = customData.CustomizeLegInterval,
            Thighs = customData.CustomizeThighs,
            ThighsLength = customData.CustomizeThighsLength,
            LowerLeg = customData.CustomizeLowerLeg,
            LowerLegLength = customData.CustomizeLowerLegLength,
            UpperBody = customData.CustomizeUpperBody,
            UpperBody2 = customData.CustomizeUpperBody2,
            UpperBodyLength = customData.CustomizeUpperBodyLength,
            UpperBodyLength2 = customData.CustomizeUpperBodyLength2,
            Arm = customData.CustomizeArm,
            Shoulder = customData.CustomizeShoulder,

            SkinColor = customData.CustomizeSkinColor,
            SkinColorR = customData.CustomizeSkinColorR,
            SkinColorG = customData.CustomizeSkinColorG,
            SkinColorB = customData.CustomizeSkinColorB,
            CustomIsSkinColorFree = customData.CustomIsSkinColorFree,
            CurrentHair = customData.CurrentHair,
            Inmou1 = customData.CustomizeInmou1,
            Inmou2 = customData.CustomizeInmou2,
            InmouColorR = customData.CustomizeInmouColorR,
            InmouColorG = customData.CustomizeInmouColorG,
            InmouColorB = customData.CustomizeInmouColorB,

            EyeBlowColorR = customData.CustomizeEyeBlowColorR,
            EyeBlowColorG = customData.CustomizeEyeBlowColorG,
            EyeBlowColorB = customData.CustomizeEyeBlowColorB,
            EyeLashColorR = customData.CustomizeEyeLashColorR,
            EyeLashColorG = customData.CustomizeEyeLashColorG,
            EyeLashColorB = customData.CustomizeEyeLashColorB,
            LoliFace = customData.CustomizeLoliFace,
            EyeOpenness = customData.CustomizeEyeOpenness,
            EyeSize = customData.CustomizeEyeSize,
            HitomiSize = customData.CustomizeHitomiSize,
            Tareme = customData.CustomizeTareme,
            EyeDist = customData.CustomizeEyeDist,
            EyeHeight = customData.CustomizeEyeHeight,
            EyeDark = customData.CustomizeEyeDark,
            OddEye = customData.CustomizeOddEye,
            MatsugeThick = customData.CustomizeMatsugeThick,
            MatsugeLength = customData.CustomizeMatsugeLength,
            MayuThick = customData.CustomizeMayuThick,
            MayuDog = customData.CustomizeMayuDog,
            CheekFat = customData.CustomizeCheekFat,
            EarElf = customData.CustomizeEarElf,
            ChinLength = customData.CustomizeChinLength,
            EyePattern = customData.CustomizeEyePattern,
            EyeLeftPattern = customData.CustomizeEyeLeftPattern,
            Yaeba = customData.CustomizeYaeba,
            AdjustHeight = customData.CustomizeAdjustHeight,

            BodyPaintMask = paintMask,

            FutanariSaoSize = customData.CustomizeFutanariSaoSize,
            FutanariTamaSize = customData.CustomizeFutanariTamaSize,
            FutanariStraight = customData.CustomizeFutanariStraight,
            FutanariKitouSize = customData.CustomizeFutanariKitouSize,
            FutanariWidth = customData.CustomizeFutanariWidth,
            FutanariTamaVisible = customData.CustomizeFutanariTamaVisible,

            HairOptions = hairOptions,
        };
    }

    public static PacketPlayerEquipment? BuildLocalEquipmentPacket(ulong peerId)
    {
        var stateData = GameState.GameStateData;
        if (stateData == null)
            return null;

        ushort costumeMask = 0;
        if (stateData.PlayerCostumeDict != null)
        {
            foreach (var (costume, isActive) in stateData.PlayerCostumeDict)
            {
                if (isActive && (int)costume >= 0 && (int)costume < 16)
                    costumeMask |= (ushort)(1 << (int)costume);
            }
        }

        ushort adultGoodsMask = 0;
        if (stateData.MAdultGoodsDict != null)
        {
            foreach (var (goods, isActive) in stateData.MAdultGoodsDict)
            {
                if (isActive && (int)goods >= 0 && (int)goods < 16)
                    adultGoodsMask |= (ushort)(1 << (int)goods);
            }
        }

        var cosplayParts = new List<int>();
        if (stateData.PlayerCosplayPartsDict != null)
        {
            foreach (var (uniqueId, isActive) in stateData.PlayerCosplayPartsDict)
            {
                if (isActive)
                    cosplayParts.Add(uniqueId);
            }
        }

        var cosplayOptions = new List<CosplayOptionEntry>();
        if (stateData.CosplayPartsOptionDataDict != null)
        {
            foreach (var kv in stateData.CosplayPartsOptionDataDict)
            {
                var opt = kv.Value;
                if (opt == null) continue;
                cosplayOptions.Add(new CosplayOptionEntry
                {
                    UniqueId = kv.Key,
                    R = opt.r,
                    G = opt.g,
                    B = opt.b,
                    ShadeColor = opt.shadeColor,
                    MaterialIndex = opt.materialIndex,
                    BoolOption1 = opt.boolOption1,
                    BoolOption2 = opt.boolOption2,
                    Invisible = opt.invisible,
                });
            }
        }

        CaptureLocalBodyPaintState(
            out float paintRemainTime,
            out BodyPaintController.State paintState,
            out float paintAlpha,
            out bool isPaintReusable);

        return new PacketPlayerEquipment
        {
            PeerId = peerId,
            Clothes = stateData.PlayerCurrentClothes,
            ClothesAState = stateData.PlayerCurrentClothesAState,
            ClothesBState = stateData.PlayerCurrentClothesBState,

            CostumeMask = costumeMask,
            AdultGoodsMask = adultGoodsMask,
            IsAttachHandcuffs = stateData.PlayerIsAttachHandcuffs,
            AttachedHandcuffType = stateData.AttachedHandcuffType,
            IsActiveFutanari = stateData.IsActiveFutanari,

            BodyPaintRemainTime = paintRemainTime,
            BodyPaintState = paintState,
            BodyPaintAlpha = paintAlpha,
            IsBodyPaintReusable = isPaintReusable,

            ActiveCosplayParts = cosplayParts,
            CosplayOptions = cosplayOptions,
        };
    }

    private static void CaptureLocalBodyPaintState(
        out float remainTime,
        out BodyPaintController.State state,
        out float alpha,
        out bool isReusable)
    {
        var stateData = GameState.GameStateData;
        var paintCtrl = PlayerController.Instance?.Pca?.BodyPaintController;

        remainTime = stateData != null ? Mathf.Max(0f, stateData.PlayerRemainBodyPaintTime) : 0f;
        isReusable = stateData != null && stateData.IsActiveBodyPaintReusable;

        if (paintCtrl != null)
        {
            state = paintCtrl.currentState;
            alpha = paintCtrl.alpha != null ? paintCtrl.alpha.Current : -1f;
        }
        else
        {
            state = BodyPaintController.State.NoActiveNoMaterial;
            alpha = -1f;
        }
    }

    public static void ScheduleLocalCustomizationSync()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        _hasPendingCustomization = true;
        _customizationSendAt = Time.unscaledTime + CustomizationDebounceSeconds;
    }

    public static void Update()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
        {
            _hasPendingCustomization = false;
            return;
        }

        if (_hasPendingCustomization && Time.unscaledTime >= _customizationSendAt)
        {
            _hasPendingCustomization = false;
            SendLocalCustomization();
        }
    }

    public static void FlushPendingCustomization()
    {
        if (!_hasPendingCustomization)
            return;

        _hasPendingCustomization = false;
        SendLocalCustomization();
    }

    public static void ClearPendingCustomization()
    {
        _hasPendingCustomization = false;
    }

    public static void SendLocalCustomization(ulong targetPeerId = 0)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        if (targetPeerId == 0)
            _hasPendingCustomization = false;

        var packet = BuildLocalCustomizationPacket(NetworkManager.LocalPeerId);
        if (packet == null)
            return;

        if (NetworkManager.Peers.TryGetValue(NetworkManager.LocalPeerId, out var localPeer))
            localPeer.LastCustomization = packet;

        packet.Send(targetPeerId);
    }

    public static void SendLocalEquipment(ulong targetPeerId = 0)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var packet = BuildLocalEquipmentPacket(NetworkManager.LocalPeerId);
        if (packet == null)
            return;

        if (NetworkManager.Peers.TryGetValue(NetworkManager.LocalPeerId, out var localPeer))
            localPeer.LastEquipment = packet;

        packet.Send(targetPeerId);
    }

    public static void UpdateAnimation()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var localStage = NetworkManager.Peers.TryGetValue(NetworkManager.LocalPeerId, out var localPeer)
            ? localPeer.CurrentStage
            : NetworkManager.LocalStage;
        if (localStage == ExposureUnnoticed2.Master.Stage.StageType.None)
            return;

        _animSendTimer += Time.unscaledDeltaTime;
        if (_animSendTimer < AnimSendInterval)
            return;
        _animSendTimer = 0f;

        var controller = PlayerController.Instance;
        var pca = controller?.Pca;
        var animator = pca?.Animator;
        if (controller == null || animator == null)
            return;

        var t = controller.transform;

        int layerCount = animator.layerCount;
        float[] layerWeights = new float[layerCount];
        for (int i = 0; i < layerCount; i++)
            layerWeights[i] = animator.GetLayerWeight(i);

        float[]? coatBlendShapes = null;
        var coatObj = pca?.PlayerAvatarObjectReferencer?.Coat;
        if (coatObj != null && coatObj.activeSelf)
        {
            var smr = coatObj.GetComponent<SkinnedMeshRenderer>();
            if (smr != null && smr.sharedMesh != null)
            {
                int count = smr.sharedMesh.blendShapeCount;
                coatBlendShapes = new float[count];
                for (int i = 0; i < count; i++)
                    coatBlendShapes[i] = smr.GetBlendShapeWeight(i);
            }
        }

        CaptureLocalBodyPaintState(
            out float paintRemainTime,
            out BodyPaintController.State paintState,
            out float paintAlpha,
            out bool isPaintReusable);

        new PacketPlayerAnimationContinuous
        {
            PeerId = NetworkManager.LocalPeerId,
            Stage = localStage,
            StageSequence = NetworkManager.LocalStageSequence,

            Position = t.position,
            RotationY = t.eulerAngles.y,

            MoveSpeed = animator.GetFloat(HashSpeed),
            IsStrafe = animator.GetBool(HashIsStrafe),
            StrafeX = animator.GetFloat(HashStrafeX),
            StrafeY = animator.GetFloat(HashStrafeY),
            IsCrouch = animator.GetBool(HashIsCrouch),
            LocomotionMotionSpeed = animator.GetFloat(HashLocomotionMotionSpeed),
            MotionSpeedScaleWhenSlow = animator.GetFloat(HashMotionSpeedScaleWhenSlow),
            HeadHeight = animator.GetFloat(HashHeadHeight),
            AnotherMotionIndex = animator.GetFloat(HashAnotherMotionIndex),

            CoatState = animator.GetFloat(HashCoatState),
            CoatStateB = animator.GetFloat(HashCoatStateB),
            HoldInHand = animator.GetBool(HashHoldInHand),
            PreviewNakedArmPose = animator.GetBool(HashPreviewNakedArmPose),

            Ecstasy = animator.GetFloat(HashEcstasy),
            PlayerEcstasy = animator.GetFloat(HashPlayerEcstasy),
            IsEcstasy = animator.GetBool(HashIsEcstasy),
            Dokidoki = animator.GetFloat(HashDokidoki),
            IsBareta = animator.GetBool(HashIsBareta),
            BaretaFace = animator.GetBool(HashBaretaFace),
            IsHandcuffs = animator.GetBool(HashIsHandcuffs),
            HandcuffsWeight = animator.GetFloat(HashHandcuffsWeight),
            IsGamanBaibu = animator.GetBool(HashIsGamanBaibu),
            HadBasket = animator.GetBool(HashHadBasket),
            FaceId = animator.GetInteger(HashFaceId),

            BodyPaintRemainTime = paintRemainTime,
            BodyPaintState = paintState,
            BodyPaintAlpha = paintAlpha,
            IsBodyPaintReusable = isPaintReusable,

            LayerWeights = layerWeights,
            CoatBlendShapes = coatBlendShapes,
        }.Send();
    }

    public static void SendAction(ActionType actionId)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var anim = PlayerController.Instance?.Pca?.Animator;
        float anotherIdx = anim != null ? anim.GetFloat(HashAnotherMotionIndex) : 0f;

        new PacketPlayerAnimationAction
        {
            PeerId = NetworkManager.LocalPeerId,
            TriggerType = AnimatorTriggerType.Action,
            ActionId = actionId,
            AnotherMotionIndex = anotherIdx,
        }.Send();
    }

    public static void SendTrigger(AnimatorTriggerType triggerType)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        new PacketPlayerAnimationAction
        {
            PeerId = NetworkManager.LocalPeerId,
            TriggerType = triggerType,
            ActionId = 0,
            AnotherMotionIndex = 0f,
        }.Send();
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePlayerCustomizationSync(ulong senderPeerId, PacketPlayerCustomization packet)
    {
        if (NetworkManager.Peers.TryGetValue(packet.PeerId, out var peer))
            peer.LastCustomization = packet;

        RemotePlayerManager.ApplyCustomization(packet.PeerId, packet);
        OnRemoteCustomizationReceived?.Invoke(packet.PeerId, packet);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePlayerEquipmentSync(ulong senderPeerId, PacketPlayerEquipment packet)
    {
        if (NetworkManager.Peers.TryGetValue(packet.PeerId, out var peer))
            peer.LastEquipment = packet;

        RemotePlayerManager.ApplyEquipment(packet.PeerId, packet);
        OnRemoteEquipmentReceived?.Invoke(packet.PeerId, packet);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePlayerAnimationContinuous(ulong senderPeerId, PacketPlayerAnimationContinuous packet)
    {
        if (!NetworkManager.TryApplyPeerStageTransition(packet.PeerId, packet.Stage, packet.StageSequence, "AnimSelfHeal"))
            return;

        if (NetworkManager.Peers.TryGetValue(packet.PeerId, out var peer))
        {
            peer.HasAnimationState = true;
            peer.LastPosition = packet.Position;
            peer.LastRotationY = packet.RotationY;
            peer.LastMoveSpeed = packet.MoveSpeed;
            peer.LastIsCrouching = packet.IsCrouch;
            peer.LastIsBareta = packet.IsBareta;
            peer.LastIsEcstasy = packet.IsEcstasy;
        }

        RemotePlayerManager.ApplyAnimation(packet.PeerId, packet);
        OnRemoteAnimationReceived?.Invoke(packet.PeerId, packet);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePlayerAnimationAction(ulong senderPeerId, PacketPlayerAnimationAction packet)
    {
        RemotePlayerManager.ApplyAction(packet.PeerId, packet);
        OnRemoteActionReceived?.Invoke(packet.PeerId, packet);
    }
}
