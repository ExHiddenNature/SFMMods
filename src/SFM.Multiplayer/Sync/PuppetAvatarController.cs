using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.AdultGoods;
using ExposureUnnoticed2.Master.BodyPaint;
using ExposureUnnoticed2.Master.Clothes;
using ExposureUnnoticed2.Master.Cosplay;
using ExposureUnnoticed2.Master.Costume;
using ExposureUnnoticed2.Master.Hair;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Player.Scripts.Clothes;
using ExposureUnnoticed2.Object3D.Player.Scripts.CosplayPartsOptionApplyer;
using ExposureUnnoticed2.Object3D.Player.Scripts.Costume;
using ExposureUnnoticed2.Object3D.Player.Scripts.Hair;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

public class PuppetAvatarController : MonoBehaviour
{
    public static bool IsApplyingPuppetState { get; internal set; }

    private static readonly List<PuppetAvatarController> _activePuppets = new();
    public static IReadOnlyList<PuppetAvatarController> ActivePuppets => _activePuppets;

    public PlayerController PlayerController { get; private set; } = null!;
    public PlayerClassAccessor Pca { get; private set; } = null!;
    public Animator? MainAnimator { get; private set; }
    public Animator? FutanariAnimator { get; private set; }

    private readonly List<GameObject> _visualRendererObjects = new();
    public IReadOnlyList<GameObject> VisualRendererObjects => _visualRendererObjects;

    private GameStateData _puppetStateData = null!;
    private PlayerCustomData _puppetCustomData = null!;

    private Vector3 _targetPosition;
    private float _targetRotationY;
    private bool _hasReceivedPosition;
    private bool _isActiveFutanari;
    private bool _isDestroyed;
    private bool _loggedLateUpdateError;
    private bool _hasSyncedCensorOptions;
    private bool _lastIsBlackCensor;
    private int _lastBlackCensorSize100;
    private BodyPaintController.State _bodyPaintState = BodyPaintController.State.NoActiveNoMaterial;
    private float _currentBodyPaintAlpha = -1f;
    private float _targetBodyPaintAlpha = -1f;
    private float _lastBodyPaintRemainTime;
    private bool _isBodyPaintReusable;
    private bool _hasAppliedEquipment;
    private bool _needsActiveVisualRefresh;
    private string _lastLoggedEquipmentSignature = string.Empty;
    private readonly HashSet<string> _loggedVisualErrors = new();

    private struct BoneScaleCompensator
    {
        public Transform Target;
        public Transform Compensator;
    }

    private readonly List<BoneScaleCompensator> _boneScaleCompensators = new();
    private readonly List<Transform> _reparentScratch = new();
    private bool _isBoneScaleWrapped;

    public bool IsAlive => this != null && !_isDestroyed;
    public GameObject? SafeGameObject => IsAlive ? gameObject : null;
    public float HeightScale => Pca?.PlayerBodyCustomizeAdjuster != null ? Pca.PlayerBodyCustomizeAdjuster.HeightScale : 1.0f;
    public int CustomizeHeight => _puppetCustomData != null ? _puppetCustomData.CustomizeHeight : 120;

    public PuppetAvatarController(IntPtr ptr) : base(ptr) { }

    public void Initialize(
        PlayerController playerController,
        PlayerClassAccessor pca,
        Animator? mainAnim,
        Animator? futanariAnim)
    {
        PlayerController = playerController;
        Pca = pca;
        MainAnimator = mainAnim;
        FutanariAnimator = futanariAnim;

        _targetPosition = transform.position;
        _targetRotationY = transform.eulerAngles.y;

        _puppetStateData = CreateEmptyStateData();
        _puppetCustomData = CreateEmptyCustomData();

        if (Pca?.PlayerState != null)
        {
            try
            {
                Pca.PlayerState.CurrentClothes = MClothes.Get(ClothesType.Coat);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[PuppetAvatar] Failed to set initial CurrentClothes Coat: {ex.Message}");
            }
        }

        if (!_activePuppets.Contains(this))
            _activePuppets.Add(this);

        SetupBoneScaleCompensators();
        RefreshVisualLayers();
    }

    public void OnDestroy()
    {
        _isDestroyed = true;
        _activePuppets.Remove(this);
        _visualRendererObjects.Clear();
    }

    public void RefreshVisualLayers()
    {
        var go = SafeGameObject;
        if (go == null)
            return;

        PuppetStripper.RemapPuppetLayers(go);

        _visualRendererObjects.Clear();
        var seenPointers = new HashSet<IntPtr>();
        foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.gameObject == null)
                continue;

            var rendererGo = renderer.gameObject;
            if (seenPointers.Add(rendererGo.Pointer))
                _visualRendererObjects.Add(rendererGo);
        }
    }

    public bool SetStageVisibility(bool visible)
    {
        var go = SafeGameObject;
        if (go == null)
            return false;

        bool becameVisible = !go.activeSelf && visible;
        if (go.activeSelf != visible)
        {
            if (visible)
                UnwrapBoneScaleCompensators();

            PuppetStripper.ExecuteWithEventIsolation(() =>
            {
                go.SetActive(visible);
            });

            if (visible)
            {
                if (go.activeInHierarchy && MainAnimator != null && MainAnimator.enabled)
                    MainAnimator.Update(0f);

                RewrapBoneScaleCompensators();
                UpdateBoneScaleCompensators();
            }

            if (visible && _hasReceivedPosition)
            {
                transform.position = _targetPosition;
                transform.rotation = Quaternion.Euler(0f, _targetRotationY, 0f);
            }
            else if (!visible)
            {
                _hasReceivedPosition = false;
            }
        }

        if (becameVisible && _needsActiveVisualRefresh)
            RefreshPendingActiveVisualsIfNeeded();

        return becameVisible;
    }

    public void RefreshPendingActiveVisualsIfNeeded()
    {
        var go = SafeGameObject;
        if (go == null || !go.activeInHierarchy || Pca == null || !_needsActiveVisualRefresh)
            return;

        _needsActiveVisualRefresh = false;
        WithPuppetContext(() =>
        {
            PuppetStripper.ExecuteWithEventIsolation(() =>
            {
                Pca.PlayerBodyCustomizeAdjuster?.OnChangeCostumeCosplayEvent(null);
                RefreshVisualBehavioursForEquipment();
                Pca.PlayerToeHeelController?.OnLateUpdate();
                Pca.PlayerBodyCustomizeAdjuster?.OnLateUpdate();
                UpdateBoneScaleCompensators();
                UpdatePuppetAvatarOffset();
                RefreshVisualLayers();
            });
        });
    }

    public void Update()
    {
        var go = SafeGameObject;
        if (go == null || Pca == null)
            return;

        if (_hasReceivedPosition)
        {
            var t = transform;
            float dist = Vector3.Distance(t.position, _targetPosition);
            if (dist > 8f)
            {
                t.position = _targetPosition;
                t.rotation = Quaternion.Euler(0f, _targetRotationY, 0f);
            }
            else
            {
                float dt = Time.unscaledDeltaTime * 18f;
                t.position = Vector3.Lerp(t.position, _targetPosition, dt);
                t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, _targetRotationY, 0f), dt);
            }
        }

        if (!go.activeInHierarchy)
            return;

        var opt = GameState.OptionData;
        if (opt != null &&
            (!_hasSyncedCensorOptions ||
             _lastIsBlackCensor != opt.IsBlackCensor ||
             _lastBlackCensorSize100 != opt.BlackCensorSize100))
        {
            RefreshBlackCensors();
        }

        WithPuppetContext(() =>
        {
            try
            {
                Pca.PlayerFaceController?.UpdateBlink();
                bool hasFutaRoot = Pca.PlayerAvatarObjectReferencer?.FutanariRoot != null &&
                                   Pca.PlayerAvatarObjectReferencer.FutanariRoot.localScale.sqrMagnitude > 0.0001f;
                if ((_isActiveFutanari || hasFutaRoot) && Pca.PlayerState?.CurrentAction != null)
                    Pca.FutanariController?.OnUpdate();

                if (_bodyPaintState != BodyPaintController.State.NoActiveNoMaterial ||
                    Pca.PlayerBodyMaterialController?.ClothesPaintMaterial != null)
                {
                    _currentBodyPaintAlpha = Mathf.Abs(_targetBodyPaintAlpha - _currentBodyPaintAlpha) < 0.001f
                        ? _targetBodyPaintAlpha
                        : Mathf.Lerp(_currentBodyPaintAlpha, _targetBodyPaintAlpha, Mathf.Clamp01(Time.unscaledDeltaTime * 15f));
                    ApplyBodyPaintTransparency(_currentBodyPaintAlpha);
                }
            }
            catch (Exception ex)
            {
                LogLateErrorOnce(ex);
            }
        });
    }

    public void LateUpdate()
    {
        var go = SafeGameObject;
        if (go == null || Pca == null || !go.activeInHierarchy)
            return;

        WithPuppetContext(() =>
        {
            try
            {
                Pca.PlayerBodyCustomizeAdjuster?.OnLateUpdate();
                Pca.PlayerFaceController?.OnLateUpdate();
                Pca.PlayerToeHeelController?.OnLateUpdate();
                Pca.PlayerKneeAdjuster?.OnLateUpdate();

                if (_isActiveFutanari && Pca.PlayerState?.CurrentAction != null)
                    Pca.FutanariController?.OnLateUpdate();

                UpdateBoneScaleCompensators();
                UpdatePuppetAvatarOffset();
            }
            catch (Exception ex)
            {
                LogLateErrorOnce(ex);
            }
        });
    }

    /// <summary>
    /// Runs PlayerAvatarOffsetManager.OnLateUpdate for heels, leg/height, and crouch offsets
    /// while isolating local SexManager.Offset and preventing CameraTarget.parent drift.
    /// </summary>
    private void UpdatePuppetAvatarOffset()
    {
        var offsetManager = Pca?.PlayerAvatarOffsetManager;
        if (offsetManager == null)
            return;

        var camTarget = Pca?.PlayerAvatarObjectReferencer?.CameraTarget;
        var camParent = camTarget != null ? camTarget.parent : null;
        bool restoreCamParent = camParent != null && camParent != Pca?.AvatorTransform;
        Vector3 savedCamParentPos = restoreCamParent ? camParent!.position : Vector3.zero;

        var sexMgr = SexManager.Instance;
        Vector3 savedSexOffset = Vector3.zero;
        bool restoreSexOffset = sexMgr != null;
        if (restoreSexOffset)
        {
            savedSexOffset = sexMgr!.Offset;
            sexMgr.Offset = Vector3.zero;
        }

        try
        {
            offsetManager.OnLateUpdate();
        }
        finally
        {
            if (restoreSexOffset && sexMgr != null)
                sexMgr.Offset = savedSexOffset;

            if (restoreCamParent && camParent != null)
                camParent.position = savedCamParentPos;
        }
    }

    public void ApplyContinuousAnimation(PacketPlayerAnimationContinuous packet)
    {
        var go = SafeGameObject;
        if (go == null || !go.activeInHierarchy)
            return;

        _targetPosition = packet.Position;
        _targetRotationY = packet.RotationY;

        if (!_hasReceivedPosition)
        {
            _hasReceivedPosition = true;
            transform.position = _targetPosition;
            transform.rotation = Quaternion.Euler(0f, _targetRotationY, 0f);
        }

        if (Pca?.PlayerState != null)
        {
            Pca.PlayerState.IsCrouch = packet.IsCrouch;
            Pca.PlayerState.IsGamanBaibu = packet.IsGamanBaibu;
        }

        var anim = MainAnimator ?? Pca?.Animator ?? GetComponentInChildren<Animator>();
        if (anim == null)
            return;

        anim.speed = 1.0f;
        anim.SetFloat(PlayerSyncManager.HashSpeed, packet.MoveSpeed);
        float motionSpeed = packet.LocomotionMotionSpeed > 0.01f ? packet.LocomotionMotionSpeed : 1.0f;
        anim.SetFloat(PlayerSyncManager.HashLocomotionMotionSpeed, motionSpeed);
        anim.SetFloat(PlayerSyncManager.HashMotionSpeedScale, 1.0f);
        anim.SetFloat(PlayerSyncManager.HashWalkSpeedScale, 1.0f);
        anim.SetFloat(PlayerSyncManager.HashMotionSpeedScaleWhenSlow,
            packet.MotionSpeedScaleWhenSlow > 0.01f ? packet.MotionSpeedScaleWhenSlow : 1.0f);
        anim.SetFloat(PlayerSyncManager.HashHeadHeight, packet.HeadHeight);
        anim.SetFloat(PlayerSyncManager.HashAnotherMotionIndex, packet.AnotherMotionIndex);

        anim.SetBool(PlayerSyncManager.HashIsStrafe, packet.IsStrafe);
        anim.SetFloat(PlayerSyncManager.HashStrafeX, packet.StrafeX);
        anim.SetFloat(PlayerSyncManager.HashStrafeY, packet.StrafeY);
        anim.SetBool(PlayerSyncManager.HashIsCrouch, packet.IsCrouch);

        anim.SetFloat(PlayerSyncManager.HashCoatState, packet.CoatState);
        anim.SetFloat(PlayerSyncManager.HashCoatStateB, packet.CoatStateB);
        anim.SetBool(PlayerSyncManager.HashHoldInHand, packet.HoldInHand);
        anim.SetBool(PlayerSyncManager.HashPreviewNakedArmPose, packet.PreviewNakedArmPose);

        anim.SetFloat(PlayerSyncManager.HashEcstasy, packet.Ecstasy);
        anim.SetFloat(PlayerSyncManager.HashPlayerEcstasy, packet.PlayerEcstasy);
        anim.SetBool(PlayerSyncManager.HashIsEcstasy, packet.IsEcstasy);
        anim.SetFloat(PlayerSyncManager.HashDokidoki, packet.Dokidoki);
        anim.SetBool(PlayerSyncManager.HashIsBareta, packet.IsBareta);
        anim.SetBool(PlayerSyncManager.HashBaretaFace, packet.BaretaFace);
        anim.SetBool(PlayerSyncManager.HashIsHandcuffs, packet.IsHandcuffs);
        anim.SetFloat(PlayerSyncManager.HashHandcuffsWeight, packet.HandcuffsWeight);
        anim.SetBool(PlayerSyncManager.HashIsGamanBaibu, packet.IsGamanBaibu);
        anim.SetBool(PlayerSyncManager.HashHadBasket, packet.HadBasket);
        anim.SetInteger(PlayerSyncManager.HashFaceId, packet.FaceId);

        if (packet.LayerWeights != null)
        {
            for (int i = 1; i < packet.LayerWeights.Length && i < anim.layerCount; i++)
                anim.SetLayerWeight(i, packet.LayerWeights[i]);
        }

        var coatObj = Pca?.PlayerAvatarObjectReferencer?.Coat;
        if (coatObj != null && coatObj.activeSelf && packet.CoatBlendShapes != null)
        {
            var coatMesh = coatObj.GetComponent<SkinnedMeshRenderer>();
            if (coatMesh != null && coatMesh.sharedMesh != null)
            {
                for (int i = 0; i < packet.CoatBlendShapes.Length && i < coatMesh.sharedMesh.blendShapeCount; i++)
                    coatMesh.SetBlendShapeWeight(i, packet.CoatBlendShapes[i]);
            }
        }

        UpdateBodyPaintFromContinuous(packet);
    }

    public void ApplyAction(PacketPlayerAnimationAction packet)
    {
        var go = SafeGameObject;
        if (go == null || !go.activeInHierarchy)
            return;

        if (packet.TriggerType == AnimatorTriggerType.Action && Pca?.PlayerState != null)
        {
            try
            {
                Pca.PlayerState.CurrentAction = MAction.Get(packet.ActionId);
            }
            catch
            {
                // Keep previous action if unknown ID
            }
        }

        try
        {
            var animManager = Pca?.PlayerAnimationManager;
            var anim = MainAnimator ?? Pca?.Animator ?? GetComponentInChildren<Animator>();

            switch (packet.TriggerType)
            {
                case AnimatorTriggerType.Action:
                    anim?.SetFloat(PlayerSyncManager.HashAnotherMotionIndex, packet.AnotherMotionIndex);
                    animManager?.TransAction(packet.ActionId);
                    break;
                case AnimatorTriggerType.OpenHip:
                    animManager?.SetHip(true);
                    break;
                case AnimatorTriggerType.DownHip:
                    animManager?.SetHip(false);
                    break;
                case AnimatorTriggerType.DirectDropClothes:
                    animManager?.DirectDropClothes();
                    break;
                case AnimatorTriggerType.DirectNoHip:
                    animManager?.DirectNoHip();
                    break;
                case AnimatorTriggerType.BaretaEscape:
                    animManager?.TransBaretaEscape();
                    break;
                case AnimatorTriggerType.DirectAfterPick:
                    anim?.SetTrigger(PlayerSyncManager.HashDirectAfterPick);
                    break;
                case AnimatorTriggerType.ChangeClothes:
                    anim?.SetTrigger(PlayerSyncManager.HashChangeClothes);
                    break;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PuppetAvatar] Error applying trigger {packet.TriggerType} ({packet.ActionId}): {ex}");
        }
    }

    public void ApplyCustomization(PacketPlayerCustomization packet)
    {
        if (!IsAlive)
            return;

        var targetAdjuster = Pca?.PlayerBodyCustomizeAdjuster;
        if (targetAdjuster == null)
            return;

        var customData = CreateEmptyCustomData();
        customData.CustomizeHeight = packet.Height;
        customData.CustomizeHead = packet.Head;
        customData.CustomizeNeck = packet.Neck;
        customData.CustomizeNeckThick = packet.NeckThick;
        customData.CustomizeBoobs = packet.Boobs;
        customData.CustomizeSuperBoobs = packet.SuperBoobs;
        customData.CustomizeHyperBoobs = packet.HyperBoobs;
        customData.CustomizeNipple = packet.Nipple;
        customData.CustomizeButt = packet.Butt;
        customData.CustomizeWaist = packet.Waist;
        customData.CustomizeLegInterval = packet.LegInterval;
        customData.CustomizeThighs = packet.Thighs;
        customData.CustomizeThighsLength = packet.ThighsLength;
        customData.CustomizeLowerLeg = packet.LowerLeg;
        customData.CustomizeLowerLegLength = packet.LowerLegLength;
        customData.CustomizeUpperBody = packet.UpperBody;
        customData.CustomizeUpperBody2 = packet.UpperBody2;
        customData.CustomizeUpperBodyLength = packet.UpperBodyLength;
        customData.CustomizeUpperBodyLength2 = packet.UpperBodyLength2;
        customData.CustomizeArm = packet.Arm;
        customData.CustomizeShoulder = packet.Shoulder;

        customData.CustomizeSkinColor = packet.SkinColor;
        customData.CustomizeSkinColorR = packet.SkinColorR;
        customData.CustomizeSkinColorG = packet.SkinColorG;
        customData.CustomizeSkinColorB = packet.SkinColorB;
        customData.CustomIsSkinColorFree = packet.CustomIsSkinColorFree;
        customData.CurrentHair = packet.CurrentHair;
        customData.CustomizeInmou1 = packet.Inmou1;
        customData.CustomizeInmou2 = packet.Inmou2;
        customData.CustomizeInmouColorR = packet.InmouColorR;
        customData.CustomizeInmouColorG = packet.InmouColorG;
        customData.CustomizeInmouColorB = packet.InmouColorB;

        customData.CustomizeEyeBlowColorR = packet.EyeBlowColorR;
        customData.CustomizeEyeBlowColorG = packet.EyeBlowColorG;
        customData.CustomizeEyeBlowColorB = packet.EyeBlowColorB;
        customData.CustomizeEyeLashColorR = packet.EyeLashColorR;
        customData.CustomizeEyeLashColorG = packet.EyeLashColorG;
        customData.CustomizeEyeLashColorB = packet.EyeLashColorB;
        customData.CustomizeLoliFace = packet.LoliFace;
        customData.CustomizeEyeOpenness = packet.EyeOpenness;
        customData.CustomizeEyeSize = packet.EyeSize;
        customData.CustomizeHitomiSize = packet.HitomiSize;
        customData.CustomizeTareme = packet.Tareme;
        customData.CustomizeEyeDist = packet.EyeDist;
        customData.CustomizeEyeHeight = packet.EyeHeight;
        customData.CustomizeEyeDark = packet.EyeDark;
        customData.CustomizeOddEye = packet.OddEye;
        customData.CustomizeMatsugeThick = packet.MatsugeThick;
        customData.CustomizeMatsugeLength = packet.MatsugeLength;
        customData.CustomizeMayuThick = packet.MayuThick;
        customData.CustomizeMayuDog = packet.MayuDog;
        customData.CustomizeCheekFat = packet.CheekFat;
        customData.CustomizeEarElf = packet.EarElf;
        customData.CustomizeChinLength = packet.ChinLength;
        customData.CustomizeEyePattern = packet.EyePattern;
        customData.CustomizeEyeLeftPattern = packet.EyeLeftPattern;
        customData.CustomizeYaeba = packet.Yaeba;
        customData.CustomizeAdjustHeight = packet.AdjustHeight;

        customData.CustomizeFutanariSaoSize = packet.FutanariSaoSize;
        customData.CustomizeFutanariTamaSize = packet.FutanariTamaSize;
        customData.CustomizeFutanariStraight = packet.FutanariStraight;
        customData.CustomizeFutanariKitouSize = packet.FutanariKitouSize;
        customData.CustomizeFutanariWidth = packet.FutanariWidth;
        customData.CustomizeFutanariTamaVisible = packet.FutanariTamaVisible;

        if (packet.HairOptions != null)
        {
            for (int i = 0; i < packet.HairOptions.Count; i++)
            {
                var src = packet.HairOptions[i];
                var dst = new MHairRecord.HairCustomizeData(src.HairType)
                {
                    TextureId = src.TextureId,
                    R = src.R,
                    G = src.G,
                    B = src.B,
                    ShadeColor = src.ShadeColor,
                };
                customData.HairCustomizeDataDict[src.HairType] = dst;
            }
        }

        for (int i = 0; i < 16; i++)
        {
            if ((packet.BodyPaintMask & (1 << i)) != 0)
                customData.BodyPaintTypeDict[(BodyPaintType)i] = true;
        }

        _puppetCustomData = customData;

        WithPuppetContext(() =>
        {
            PuppetStripper.ExecuteWithEventIsolation(() =>
            {
                if (Pca!.PlayerState != null && Pca.PlayerState.CurrentClothes == null)
                    Pca.PlayerState.CurrentClothes = MClothes.Get(ClothesType.Coat);

                if (Pca.PlayerAvatarObjectReferencer?.Hairs != null)
                {
                    var hairs = Pca.PlayerAvatarObjectReferencer.Hairs;
                    for (int i = 0; i < hairs.Length; i++)
                    {
                        if (hairs[i] != null)
                            hairs[i].SetActive(i == (int)packet.CurrentHair);
                    }
                }

                targetAdjuster.OnChangeBody(null);
                if (_hasAppliedEquipment)
                {
                    targetAdjuster.OnChangeCostumeCosplayEvent(null);
                    RefreshVisualBehavioursForEquipment();
                    if (SafeGameObject != null && !SafeGameObject.activeInHierarchy)
                        _needsActiveVisualRefresh = true;
                    Pca.PlayerToeHeelController?.OnLateUpdate();
                }
                targetAdjuster.OnLateUpdate();
                UpdateBoneScaleCompensators();
                UpdatePuppetAvatarOffset();
                Pca.PlayerFaceController?.OnChangeBody(null);
                if (_puppetStateData != null && _bodyPaintState != BodyPaintController.State.NoActiveNoMaterial && _lastBodyPaintRemainTime <= 0f)
                    _puppetStateData.PlayerRemainBodyPaintTime = 0.001f;
                Pca.PlayerBodyMaterialController?.OnChangeBody(null);
                if (_puppetStateData != null)
                    _puppetStateData.PlayerRemainBodyPaintTime = _lastBodyPaintRemainTime;
                ApplyBodyPaintTransparency(_currentBodyPaintAlpha);
                Pca.PlayerAvatarObjectReferencer?.InmouController?.Apply();
                Pca.FutanariController?._OnChangeBody_b__41_0();
                Pca.FutanariController?.SetupCosplayOption();

                RefreshVisualBehavioursForBody();
                RefreshVisualLayers();
            });
        });
    }

    public void ApplyEquipment(PacketPlayerEquipment packet)
    {
        if (!IsAlive || Pca == null)
            return;

        var stateData = CreateEmptyStateData();
        stateData.PlayerCurrentClothes = packet.Clothes;
        stateData.PlayerCurrentClothesAState = packet.ClothesAState;
        stateData.PlayerCurrentClothesBState = packet.ClothesBState;
        stateData.PlayerIsAttachHandcuffs = packet.IsAttachHandcuffs;
        stateData.AttachedHandcuffType = packet.AttachedHandcuffType;
        stateData.IsActiveFutanari = packet.IsActiveFutanari;
        _isActiveFutanari = packet.IsActiveFutanari;

        _bodyPaintState = packet.BodyPaintState;
        _lastBodyPaintRemainTime = packet.BodyPaintRemainTime;
        _isBodyPaintReusable = packet.IsBodyPaintReusable;
        _targetBodyPaintAlpha = packet.BodyPaintAlpha;
        _currentBodyPaintAlpha = packet.BodyPaintAlpha;

        bool paintHasMaterial = packet.BodyPaintState != BodyPaintController.State.NoActiveNoMaterial;
        stateData.PlayerRemainBodyPaintTime = paintHasMaterial && packet.BodyPaintRemainTime <= 0f
            ? 0.001f
            : packet.BodyPaintRemainTime;
        stateData.IsActiveBodyPaintReusable = packet.IsBodyPaintReusable;

        foreach (CostumeType ct in Enum.GetValues(typeof(CostumeType)))
        {
            int idx = (int)ct;
            if (idx >= 0 && idx < 16 && (packet.CostumeMask & (1 << idx)) != 0)
                stateData.PlayerCostumeDict[ct] = true;
        }

        foreach (MAdultGoodsType ag in Enum.GetValues(typeof(MAdultGoodsType)))
        {
            int idx = (int)ag;
            if (idx >= 0 && idx < 16 && (packet.AdultGoodsMask & (1 << idx)) != 0)
                stateData.MAdultGoodsDict[ag] = true;
        }

        if (packet.ActiveCosplayParts != null)
        {
            for (int i = 0; i < packet.ActiveCosplayParts.Count; i++)
                stateData.PlayerCosplayPartsDict[packet.ActiveCosplayParts[i]] = true;
        }

        if (packet.CosplayOptions != null)
        {
            for (int i = 0; i < packet.CosplayOptions.Count; i++)
            {
                var src = packet.CosplayOptions[i];
                stateData.CosplayPartsOptionDataDict[src.UniqueId] = new CosplayPartsOptionData(src.UniqueId)
                {
                    r = src.R,
                    g = src.G,
                    b = src.B,
                    shadeColor = src.ShadeColor,
                    materialIndex = src.MaterialIndex,
                    boolOption1 = src.BoolOption1,
                    boolOption2 = src.BoolOption2,
                    invisible = src.Invisible,
                };
            }
        }

        _puppetStateData = stateData;

        WithPuppetContext(() =>
        {
            PuppetStripper.ExecuteWithEventIsolation(() =>
            {
                bool hasClothes = packet.Clothes != ClothesType.None && (int)packet.Clothes != -1;
                if (Pca.PlayerAvatarObjectReferencer?.Coat != null)
                    Pca.PlayerAvatarObjectReferencer.Coat.SetActive(hasClothes);

                if (Pca.PlayerState != null)
                    Pca.PlayerState.CurrentClothes = MClothes.Get(packet.Clothes) ?? MClothes.Get(ClothesType.Coat);

                if (Pca.PlayerClothes != null)
                    Pca.PlayerClothes.TargetClothStateBBlend = packet.ClothesBState;

                if (hasClothes && Pca.PlayerAvatarObjectReferencer?.CoatController != null)
                    Pca.PlayerAvatarObjectReferencer.CoatController.ForceSetClothesStateBlend(packet.ClothesAState);

                Pca.PlayerAnimationManager?.ForceSetClothesStateBlend(packet.ClothesAState);

                float armWeight = (hasClothes && packet.ClothesAState == PlayerStateModel.ClothesState.CloseA) ? 1.0f : 0.0f;
                if (Pca.PlayerAnimationManager != null)
                    Pca.PlayerAnimationManager.TargetArmLayerWeight = armWeight;

                var anim = MainAnimator ?? Pca.Animator ?? GetComponentInChildren<Animator>();
                if (anim != null)
                {
                    anim.SetInteger(PlayerSyncManager.HashClothesId, hasClothes ? (int)packet.Clothes : -1);
                    if (anim.layerCount > 3)
                        anim.SetLayerWeight(3, armWeight);
                }

                if (Pca.PlayerAvatarObjectReferencer?.Handcuffs != null)
                    Pca.PlayerAvatarObjectReferencer.Handcuffs.SetActive(packet.IsAttachHandcuffs);

                Pca.PlayerAnimationManager?.SetHandcuffs(packet.IsAttachHandcuffs);
                if (anim != null && anim.layerCount > 8)
                    anim.SetLayerWeight(8, packet.IsAttachHandcuffs ? 1.0f : 0.0f);

                IShoesRecord? activeShoes = null;
                List<(string label, GameObject go)>? activatedShoeObjects = null;

                if (Pca.PlayerAvatarObjectReferencer?.Costumes != null)
                {
                    var costumes = Pca.PlayerAvatarObjectReferencer.Costumes;
                    for (int i = 0; i < costumes.Length; i++)
                    {
                        bool active = (packet.CostumeMask & (1 << i)) != 0;
                        if (costumes[i] != null)
                        {
                            costumes[i].SetActive(active);
                            if (active)
                                EnsureActivatedPartRenderersVisible(costumes[i]);
                        }

                        if (active)
                        {
                            try
                            {
                                var rec = MCostume.Get((CostumeType)i);
                                if (rec != null && (int)rec.CostumeCategory == 0)
                                {
                                    activeShoes = rec.TryCast<IShoesRecord>();
                                    if (costumes[i] != null)
                                    {
                                        activatedShoeObjects ??= new();
                                        activatedShoeObjects.Add(($"Costume:{(CostumeType)i}", costumes[i]));
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }

                if (Pca.PlayerAvatarObjectReferencer?.Accessorys != null)
                {
                    var accessories = Pca.PlayerAvatarObjectReferencer.Accessorys;
                    for (int i = 0; i < accessories.Length; i++)
                    {
                        if (accessories[i] != null)
                            accessories[i].SetActive((packet.AdultGoodsMask & (1 << i)) != 0);
                    }
                }

                if (Pca.PlayerAvatarObjectReferencer?.CosplayControllers != null)
                {
                    var controllers = Pca.PlayerAvatarObjectReferencer.CosplayControllers;
                    DeactivateAllCosplayParts(Pca.PlayerAvatarObjectReferencer);

                    if (packet.ActiveCosplayParts != null)
                    {
                        for (int i = 0; i < packet.ActiveCosplayParts.Count; i++)
                        {
                            int uniqueId = packet.ActiveCosplayParts[i];
                            int typeInt = uniqueId / 10000;
                            int id = uniqueId % 10000;
                            if (typeInt < 0 || typeInt >= controllers.Length || controllers[typeInt] == null)
                                continue;

                            bool visible = true;
                            bool isShoesPart = typeInt == (int)CosplayType.GeneralLeg;
                            try
                            {
                                var partsRec = MCosplay.GetParts(uniqueId);
                                if (partsRec != null)
                                {
                                    if ((int)partsRec.CostumeCategory == 0)
                                    {
                                        activeShoes = partsRec.TryCast<IShoesRecord>();
                                        isShoesPart = true;
                                    }

                                    if (partsRec.CanChangeInvisible)
                                    {
                                        var opt = GameStateFacade.GetCosplayPartsOptionData(uniqueId);
                                        if (opt != null)
                                            visible = !opt.invisible;
                                    }
                                }
                            }
                            catch { }

                            var ctrl = controllers[typeInt];
                            var partGo = GetCosplayPartGameObject(ctrl, id);
                            if (visible && partGo != null)
                                ActivateCosplayPartHierarchy(ctrl.transform, partGo);

                            ctrl.SetActiveParts(id, visible);

                            if (visible && partGo != null)
                            {
                                EnsureActivatedPartRenderersVisible(partGo);
                                if (isShoesPart)
                                {
                                    activatedShoeObjects ??= new();
                                    activatedShoeObjects.Add(($"Cosplay:{uniqueId}", partGo));
                                }
                            }
                        }
                    }
                }

                if (Pca.PlayerState != null)
                    Pca.PlayerState.CurrentShoesRecord = activeShoes;

                Pca.PlayerBodyMaterialController?.SetupBodyPaintFromGameState();
                Pca.PlayerBodyMaterialController?.ApplyFromGameState();
                stateData.PlayerRemainBodyPaintTime = packet.BodyPaintRemainTime;
                SyncPuppetBodyPaintController(_bodyPaintState, _currentBodyPaintAlpha);
                ApplyBodyPaintTransparency(_currentBodyPaintAlpha);
                Pca.PlayerBodyCustomizeAdjuster?.OnChangeCostumeCosplayEvent(null);

                if (Pca.FutanariController != null)
                {
                    Pca.FutanariController.ChangeActive(packet.IsActiveFutanari);
                    Pca.FutanariController.OnChangeCosplay();
                    Pca.FutanariController.SetupCosplayOption();
                }

                if (!packet.IsActiveFutanari && Pca.PlayerAvatarObjectReferencer?.FutanariRoot != null)
                    Pca.PlayerAvatarObjectReferencer.FutanariRoot.localScale = Vector3.zero;

                _hasAppliedEquipment = true;
                var go = SafeGameObject;
                _needsActiveVisualRefresh = go == null || !go.activeInHierarchy;

                RefreshVisualBehavioursForEquipment();
                Pca.PlayerToeHeelController?.OnLateUpdate();
                Pca.PlayerBodyCustomizeAdjuster?.OnLateUpdate();
                UpdateBoneScaleCompensators();
                UpdatePuppetAvatarOffset();
                RefreshVisualLayers();
                LogAppliedEquipmentDiagnostics(packet, activeShoes, activatedShoeObjects);
            });
        });
    }

    private static GameObject? GetCosplayPartGameObject(CosplayController? ctrl, int id)
    {
        var parts = ctrl?.parts;
        if (parts == null || id < 0 || id >= parts.Length)
            return null;

        return parts[id];
    }

    private static void ActivateCosplayPartHierarchy(Transform? ctrlTransform, GameObject? partGo)
    {
        if (partGo == null)
            return;

        Transform? cur = partGo.transform.parent;
        while (cur != null)
        {
            if (cur == ctrlTransform)
                break;

            if (!cur.gameObject.activeSelf)
                cur.gameObject.SetActive(true);

            cur = cur.parent;
        }
    }

    private static void EnsureActivatedPartRenderersVisible(GameObject? partGo)
    {
        if (partGo == null)
            return;

        foreach (var renderer in partGo.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;

            if (!renderer.enabled)
                renderer.enabled = true;

            var smr = renderer.TryCast<SkinnedMeshRenderer>();
            if (smr != null && !smr.updateWhenOffscreen)
                smr.updateWhenOffscreen = true;
        }
    }

    private void LogAppliedEquipmentDiagnostics(
        PacketPlayerEquipment packet,
        IShoesRecord? activeShoes,
        List<(string label, GameObject go)>? shoeObjects)
    {
        string cosplayList = packet.ActiveCosplayParts != null && packet.ActiveCosplayParts.Count > 0
            ? string.Join(",", packet.ActiveCosplayParts)
            : "none";
        string signature = $"{(int)packet.Clothes}:{packet.CostumeMask}:{cosplayList}:{(activeShoes != null ? "shoes" : "bare")}:{_needsActiveVisualRefresh}";
        if (signature == _lastLoggedEquipmentSignature)
            return;

        _lastLoggedEquipmentSignature = signature;
        string details = DescribeShoeRendererObjects(shoeObjects);
        Plugin.Log.LogInfo(
            $"[PuppetAvatar] Applied equipment on '{name}' (activeInHierarchy={SafeGameObject?.activeInHierarchy == true}): " +
            $"Clothes={packet.Clothes}, CostumeMask=0x{packet.CostumeMask:X4}, ActiveCosplay=[{cosplayList}], " +
            $"CurrentShoes={(activeShoes != null ? $"Heel={activeShoes.HeelSize:F3}" : "null")}" +
            (string.IsNullOrEmpty(details) ? "" : $", ShoesRenderers=[{details}]"));
    }

    internal static string DescribeShoeRendererObjects(List<(string label, GameObject go)>? shoeObjects)
    {
        if (shoeObjects == null || shoeObjects.Count == 0)
            return string.Empty;

        var entries = new List<string>(shoeObjects.Count);
        for (int i = 0; i < shoeObjects.Count; i++)
        {
            var (label, go) = shoeObjects[i];
            if (go == null)
                continue;

            var renderers = go.GetComponentsInChildren<Renderer>(true);
            var rSummaries = new List<string>(renderers.Length);
            for (int r = 0; r < renderers.Length; r++)
            {
                var rend = renderers[r];
                if (rend == null)
                    continue;

                var smr = rend.TryCast<SkinnedMeshRenderer>();
                string meshInfo = smr != null
                    ? $"smr(mesh={(smr.sharedMesh != null ? smr.sharedMesh.name : "null")},bones={smr.bones?.Length ?? 0},offscreen={smr.updateWhenOffscreen})"
                    : "mr";
                int matCount = rend.sharedMaterials?.Length ?? 0;
                Vector3 size = rend.bounds.size;
                rSummaries.Add($"{rend.name}(en={rend.enabled},actH={rend.gameObject.activeInHierarchy},layer={rend.gameObject.layer},mats={matCount},{meshInfo},bounds={size.x:F2}x{size.y:F2}x{size.z:F2})");
            }

            entries.Add($"{label}:{go.name}(self={go.activeSelf},inH={go.activeInHierarchy},[{string.Join("; ", rSummaries)}])");
        }

        return string.Join(" | ", entries);
    }

    internal static void DeactivateAllCosplayParts(PlayerAvatarObjectReferencer? referencer)
    {
        var controllers = referencer?.CosplayControllers;
        if (controllers == null)
            return;

        for (int c = 0; c < controllers.Length; c++)
        {
            var ctrl = controllers[c];
            if (ctrl == null)
                continue;

            var parts = ctrl.parts;
            if (parts != null)
            {
                for (int p = 0; p < parts.Length; p++)
                {
                    if (parts[p] != null)
                    {
                        ctrl.SetActiveParts(p, false);
                        if (parts[p].activeSelf)
                            parts[p].SetActive(false);
                    }
                }
            }

            for (int ch = 0; ch < ctrl.transform.childCount; ch++)
                ctrl.transform.GetChild(ch).gameObject.SetActive(false);
        }
    }

    private void WithPuppetContext(Action action)
    {
        var backupCustom = GameState.PlayerCustomData;
        var backupState = GameState.GameStateData;
        var backupController = PlayerController.Instance;
        var backupFacade = PlayerFacade.Instance;
        bool prevApplying = IsApplyingPuppetState;

        try
        {
            IsApplyingPuppetState = true;
            GameState.PlayerCustomData = _puppetCustomData;
            GameState.GameStateData = _puppetStateData;
            if (PlayerController != null)
                PlayerController.Instance = PlayerController;

            action();
        }
        finally
        {
            IsApplyingPuppetState = prevApplying;
            GameState.PlayerCustomData = backupCustom;
            GameState.GameStateData = backupState;
            PlayerController.Instance = backupController;
            PlayerFacade.Instance = backupFacade;
        }
    }

    private void RefreshVisualBehavioursForBody()
    {
        var go = SafeGameObject;
        if (go == null)
            return;

        foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null || !mb.gameObject.activeInHierarchy)
                continue;

            var hairAdj = mb.TryCast<HairCustomAdjuster>();
            if (hairAdj != null)
            {
                TryInvokeVisual(() => hairAdj.OnChangeBody(null), "HairCustomAdjuster", mb.name);
                continue;
            }

            var ninjaOmen = mb.TryCast<OptionApplyerNinjaOmen>();
            if (ninjaOmen != null)
            {
                TryInvokeVisual(() => ninjaOmen.OnChangeBody(null), "OptionApplyerNinjaOmen", mb.name);
                continue;
            }

            var longBoots = mb.TryCast<OptionApplyerLongBoots>();
            if (longBoots != null)
            {
                TryInvokeVisual(() => RefreshLongBootsBodyScale(longBoots), "OptionApplyerLongBoots", mb.name);
            }
        }
    }

    private void RefreshVisualBehavioursForEquipment()
    {
        var go = SafeGameObject;
        if (go == null)
            return;

        foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null)
                continue;

            var hairHat = mb.TryCast<HairHatApplyController>();
            if (hairHat != null)
            {
                TryInvokeVisual(() =>
                {
                    // Inactive cloned hairs may not have run Awake(), so resolve renderer before OnChangeEvent
                    if (hairHat.shapeKeyTarget != null && hairHat.renderer == null)
                        hairHat.renderer = hairHat.shapeKeyTarget.GetComponent<SkinnedMeshRenderer>();

                    if (hairHat.shapeKeyTarget != null && hairHat.renderer == null)
                        return;

                    hairHat.OnChangeEvent(null);
                }, "HairHatApplyController", mb.name);
                continue;
            }

            if (!mb.gameObject.activeInHierarchy)
                continue;

            var shrink = mb.TryCast<CostumeShrinkApplyer>();
            if (shrink != null)
            {
                TryInvokeVisual(() => shrink.OnChange(null), "CostumeShrinkApplyer", mb.name);
                continue;
            }

            var heel = mb.TryCast<FootHeelAdjuster>();
            if (heel != null)
            {
                TryInvokeVisual(() => heel.OnChangeShoes(null), "FootHeelAdjuster", mb.name);
                continue;
            }

            var censor = mb.TryCast<BlackCensorController>();
            if (censor != null)
            {
                TryInvokeVisual(() => ApplyBlackCensor(censor), "BlackCensorController", mb.name);
                continue;
            }

            TryInvokeVisual(() => InvokeOptionApplyer(mb), "OptionApplyer", mb.name);
        }

        RecordSyncedCensorOptions();
    }

    private void RefreshBlackCensors()
    {
        var go = SafeGameObject;
        if (go == null)
            return;

        foreach (var censor in go.GetComponentsInChildren<BlackCensorController>(true))
        {
            if (censor == null || !censor.gameObject.activeInHierarchy)
                continue;

            TryInvokeVisual(() => ApplyBlackCensor(censor), "BlackCensorController", censor.name);
        }

        RecordSyncedCensorOptions();
    }

    private void RecordSyncedCensorOptions()
    {
        var opt = GameState.OptionData;
        if (opt == null)
            return;

        _hasSyncedCensorOptions = true;
        _lastIsBlackCensor = opt.IsBlackCensor;
        _lastBlackCensorSize100 = opt.BlackCensorSize100;
    }

    private static void ApplyBlackCensor(BlackCensorController censor)
    {
        var opt = GameState.OptionData;
        if (opt == null || censor == null)
            return;

        var mr = censor.meshRenderer;
        if (mr == null)
        {
            mr = censor.GetComponent<MeshRenderer>();
            censor.meshRenderer = mr;
        }
        if (mr == null)
            return;

        mr.enabled = opt.IsBlackCensor;

        if (!censor.isNoResize)
        {
            if (censor.initScale <= 0f)
                censor.initScale = censor.transform.localScale.x;

            float initScale = censor.initScale;
            float scaleX = opt.BlackCensorSize100 * 0.01f * initScale;
            float scaleY = ((opt.BlackCensorSize100 - 100) * 0.5f + 100f) * 0.01f * initScale;
            censor.transform.localScale = censor.isCapsule
                ? new Vector3(scaleX, scaleY, scaleX)
                : Vector3.one * scaleX;
        }
    }

    private void TryInvokeVisual(Action action, string category, string objectName)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            string key = $"{category}:{objectName}";
            if (_loggedVisualErrors.Add(key))
                Plugin.Log.LogWarning($"[PuppetAvatar] Suppressing {category} refresh error on '{objectName}': {ex.Message}");
        }
    }

    private static void InvokeOptionApplyer(MonoBehaviour mb)
    {
        mb.TryCast<OptionApplyerAnalPlugLight>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerBoolToMatcapColor>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerChackBikiniBra>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerChackBikiniPants>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonHideHair>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonOnlyBool1ToShapeKey>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonOnlyBool2ToShapeKey>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonOnlyColor>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonOnlyFarColor>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerCommonTextureColor>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerJumpSuit>()?.ApplyFromGameState();
        var longBoots = mb.TryCast<OptionApplyerLongBoots>();
        if (longBoots != null)
        {
            if (longBoots.meshRenderer == null)
                longBoots.meshRenderer = longBoots.GetComponent<SkinnedMeshRenderer>();
            if (longBoots.meshRenderer != null)
            {
                longBoots.ApplyFromGameState();
                longBoots._Awake_b__4_0();
            }
        }
        mb.TryCast<OptionApplyerLzJailer>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerNinja>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerNinjaOmen>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerSuitChicShirt>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerType10Shoes>()?.ApplyFromGameState();
        mb.TryCast<OptionApplyerUltimatePants>()?.ApplyFromGameState();
    }

    private static void RefreshLongBootsBodyScale(OptionApplyerLongBoots longBoots)
    {
        if (longBoots.meshRenderer == null)
            longBoots.meshRenderer = longBoots.GetComponent<SkinnedMeshRenderer>();
        if (longBoots.meshRenderer != null)
            longBoots._Awake_b__4_0();
    }

    private void SetupBoneScaleCompensators()
    {
        _boneScaleCompensators.Clear();
        _isBoneScaleWrapped = false;

        var refObj = Pca?.PlayerAvatarObjectReferencer;
        if (refObj == null)
            return;

        TryAddBoneScaleCompensator(refObj.Hip);
        TryAddBoneScaleCompensator(refObj.LegL);
        TryAddBoneScaleCompensator(refObj.LegR);
        TryAddBoneScaleCompensator(refObj.LowerLegL);
        TryAddBoneScaleCompensator(refObj.LowerLegR);
        TryAddBoneScaleCompensator(refObj.UpperArmL);
        TryAddBoneScaleCompensator(refObj.UpperArmR);
        TryAddBoneScaleCompensator(refObj.LowerArmL);
        TryAddBoneScaleCompensator(refObj.LowerArmR);
        TryAddBoneScaleCompensator(refObj.Spine);
        TryAddBoneScaleCompensator(refObj.Chest);
        TryAddBoneScaleCompensator(refObj.Neck);

        RewrapBoneScaleCompensators();
        UpdateBoneScaleCompensators();
    }

    private void TryAddBoneScaleCompensator(Transform? targetBone)
    {
        if (targetBone == null)
            return;

        var compGo = new GameObject($"_SFM_ScaleComp_{targetBone.name}");
        compGo.layer = targetBone.gameObject.layer;

        var comp = compGo.transform;
        comp.SetParent(targetBone, false);
        comp.localPosition = Vector3.zero;
        comp.localRotation = Quaternion.identity;
        comp.localScale = Vector3.one;

        _boneScaleCompensators.Add(new BoneScaleCompensator
        {
            Target = targetBone,
            Compensator = comp,
        });
    }

    private bool IsBoneScaleCompensatorTransform(Transform t)
    {
        for (int i = 0; i < _boneScaleCompensators.Count; i++)
        {
            var comp = _boneScaleCompensators[i].Compensator;
            if (comp != null && comp.Pointer == t.Pointer)
                return true;
        }
        return false;
    }

    private void RewrapBoneScaleCompensators()
    {
        if (_boneScaleCompensators.Count == 0 || _isBoneScaleWrapped)
            return;

        for (int i = 0; i < _boneScaleCompensators.Count; i++)
        {
            var entry = _boneScaleCompensators[i];
            if (entry.Target == null || entry.Compensator == null)
                continue;

            if (entry.Compensator.parent != entry.Target)
                entry.Compensator.SetParent(entry.Target, false);

            entry.Compensator.localPosition = Vector3.zero;
            entry.Compensator.localRotation = Quaternion.identity;
            entry.Compensator.localScale = Vector3.one;

            ReparentChildren(entry.Target, entry.Compensator, skipCompensators: true);
        }

        _isBoneScaleWrapped = true;
    }

    private void UnwrapBoneScaleCompensators()
    {
        if (_boneScaleCompensators.Count == 0 || !_isBoneScaleWrapped)
            return;

        for (int i = 0; i < _boneScaleCompensators.Count; i++)
        {
            var entry = _boneScaleCompensators[i];
            if (entry.Target == null || entry.Compensator == null)
                continue;

            ReparentChildren(entry.Compensator, entry.Target, skipCompensators: false);
            entry.Compensator.localScale = Vector3.one;
        }

        _isBoneScaleWrapped = false;
    }

    private void ReparentChildren(Transform from, Transform to, bool skipCompensators)
    {
        _reparentScratch.Clear();
        int childCount = from.childCount;
        for (int c = 0; c < childCount; c++)
        {
            var child = from.GetChild(c);
            if (child == null)
                continue;
            if (skipCompensators && IsBoneScaleCompensatorTransform(child))
                continue;
            _reparentScratch.Add(child);
        }

        for (int c = 0; c < _reparentScratch.Count; c++)
            _reparentScratch[c].SetParent(to, false);

        _reparentScratch.Clear();
    }

    private void UpdateBoneScaleCompensators()
    {
        if (!_isBoneScaleWrapped || _boneScaleCompensators.Count == 0)
            return;

        for (int i = 0; i < _boneScaleCompensators.Count; i++)
        {
            var entry = _boneScaleCompensators[i];
            if (entry.Target == null || entry.Compensator == null)
                continue;

            Vector3 inv = ComputeInverseScale(entry.Target.localScale);
            if ((entry.Compensator.localScale - inv).sqrMagnitude > 1e-8f)
                entry.Compensator.localScale = inv;
        }
    }

    private static float SafeReciprocalScale(float value)
    {
        return Mathf.Abs(value) > 0.0001f ? 1f / value : 1f;
    }

    private static Vector3 ComputeInverseScale(Vector3 scale)
    {
        return new Vector3(
            SafeReciprocalScale(scale.x),
            SafeReciprocalScale(scale.y),
            SafeReciprocalScale(scale.z));
    }

    private static PlayerCustomData CreateEmptyCustomData()
    {
        var customData = new PlayerCustomData
        {
            BodyPaintTypeDict = new Il2CppSystem.Collections.Generic.Dictionary<BodyPaintType, bool>(),
            HairCustomizeDataDict = new Il2CppSystem.Collections.Generic.Dictionary<HairType, MHairRecord.HairCustomizeData>(),
        };

        foreach (HairType ht in Enum.GetValues(typeof(HairType)))
        {
            customData.HairCustomizeDataDict[ht] = new MHairRecord.HairCustomizeData(ht);
        }

        return customData;
    }

    private static GameStateData CreateEmptyStateData()
    {
        return new GameStateData
        {
            PlayerCosplayPartsDict = new Il2CppSystem.Collections.Generic.Dictionary<int, bool>(),
            CosplayPartsOptionDataDict = new Il2CppSystem.Collections.Generic.Dictionary<int, CosplayPartsOptionData>(),
            PlayerCostumeDict = new Il2CppSystem.Collections.Generic.Dictionary<CostumeType, bool>(),
            MAdultGoodsDict = new Il2CppSystem.Collections.Generic.Dictionary<MAdultGoodsType, bool>(),
        };
    }

    private void LogLateErrorOnce(Exception ex)
    {
        if (_loggedLateUpdateError)
            return;

        _loggedLateUpdateError = true;
        Plugin.Log.LogWarning($"[PuppetAvatar] Suppressing frame update exception on '{name}': {ex.Message}");
    }

    private void UpdateBodyPaintFromContinuous(PacketPlayerAnimationContinuous packet)
    {
        if (Pca == null || _puppetStateData == null)
            return;

        _lastBodyPaintRemainTime = packet.BodyPaintRemainTime;
        _isBodyPaintReusable = packet.IsBodyPaintReusable;
        _puppetStateData.PlayerRemainBodyPaintTime = packet.BodyPaintRemainTime;
        _puppetStateData.IsActiveBodyPaintReusable = packet.IsBodyPaintReusable;

        bool shouldHaveMaterial = packet.BodyPaintState != BodyPaintController.State.NoActiveNoMaterial;
        bool hasMaterial = Pca.PlayerBodyMaterialController?.ClothesPaintMaterial != null;

        if (packet.BodyPaintAlpha > _currentBodyPaintAlpha + 0.25f ||
            (_bodyPaintState == BodyPaintController.State.NoActiveNoMaterial && shouldHaveMaterial))
        {
            _currentBodyPaintAlpha = packet.BodyPaintAlpha;
        }

        _targetBodyPaintAlpha = packet.BodyPaintAlpha;
        _bodyPaintState = packet.BodyPaintState;

        if (shouldHaveMaterial != hasMaterial && Pca.PlayerBodyMaterialController != null)
        {
            WithPuppetContext(() =>
            {
                PuppetStripper.ExecuteWithEventIsolation(() =>
                {
                    _puppetStateData.PlayerRemainBodyPaintTime = shouldHaveMaterial
                        ? Mathf.Max(0.001f, _lastBodyPaintRemainTime)
                        : 0f;
                    Pca.PlayerBodyMaterialController.SetupBodyPaintFromGameState();
                    _puppetStateData.PlayerRemainBodyPaintTime = _lastBodyPaintRemainTime;
                    ApplyBodyPaintTransparency(_currentBodyPaintAlpha);
                });
            });
        }

        SyncPuppetBodyPaintController(_bodyPaintState, _currentBodyPaintAlpha);
    }

    private void SyncPuppetBodyPaintController(BodyPaintController.State state, float alpha)
    {
        var ctrl = Pca?.BodyPaintController;
        if (ctrl == null)
            return;

        ctrl.currentState = state;
        if (ctrl.alpha != null)
            ctrl.alpha.Current = alpha;
    }

    private void ApplyBodyPaintTransparency(float alpha)
    {
        if (_bodyPaintState == BodyPaintController.State.NoActiveNoMaterial)
            return;

        var bodyMat = Pca?.PlayerBodyMaterialController?.ClothesPaintMaterial;
        if (bodyMat != null)
            bodyMat.SetFloat(BodyPaintController.TweakTransparency, alpha);

        var futa = Pca?.FutanariController;
        if (futa != null)
        {
            var saoMat = futa.SaoClothesPaintMaterial;
            if (saoMat != null)
                saoMat.SetFloat(BodyPaintController.TweakTransparency, alpha);

            var tamaMat = futa.TamaClothesPaintMaterial;
            if (tamaMat != null)
                tamaMat.SetFloat(BodyPaintController.TweakTransparency, alpha);
        }
    }
}
