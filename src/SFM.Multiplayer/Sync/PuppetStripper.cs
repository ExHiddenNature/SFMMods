using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Object3D.Camera;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Object3D.Player.Scripts.Clothes;
using ExposureUnnoticed2.Object3D.Player.Scripts.Other;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.AI;

namespace SFM.Multiplayer.Sync;

[HarmonyPatch]
internal static class PuppetIsolationPatches
{
    [HarmonyPatch(typeof(Scheduler), nameof(Scheduler.DelayFlame))]
    [HarmonyPrefix]
    private static bool Scheduler_DelayFlame_Prefix(Il2CppSystem.Action action)
    {
        return !PuppetStripper.ShouldSuppressDelayFlame(action);
    }

    [HarmonyPatch(typeof(EventManager), nameof(EventManager.Broadcast))]
    [HarmonyPrefix]
    private static bool EventManager_Broadcast_Prefix()
    {
        return !PuppetAvatarController.IsApplyingPuppetState;
    }
}

public static class PuppetStripper
{
    private static int _isolationDepth;

    public static bool SuppressPuppetDelayFlame => _isolationDepth > 0;

    public static bool IsPuppetObject(GameObject? go)
    {
        return go != null && go.GetComponentInParent<PuppetAvatarController>(true) != null;
    }

    public static bool ShouldSuppressDelayFlame(Il2CppSystem.Action? action)
    {
        if (SuppressPuppetDelayFlame)
            return true;

        var target = action?.m_target;
        if (target == null)
            return false;

        var comp = target.TryCast<Component>();
        if (comp != null && comp.gameObject != null)
            return IsPuppetObject(comp.gameObject);

        var go = target.TryCast<GameObject>();
        return IsPuppetObject(go);
    }

    public static void ExecuteWithEventIsolation(Action action)
    {
        var baseline = SnapshotEventLookups();
        _isolationDepth++;
        try
        {
            action();
        }
        finally
        {
            _isolationDepth--;
            PruneNewEventListeners(baseline);
        }
    }

    public static PuppetAvatarController? CreatePuppet(
        string name,
        Vector3 position,
        Quaternion rotation,
        Transform? parent = null)
    {
        var localController = PlayerController.Instance;
        var localFacade = PlayerFacade.Instance;
        if (localController == null)
            return null;

        GameObject? tempStaging = null;
        GameObject? clone = null;
        var baseline = SnapshotEventLookups();
        _isolationDepth++;
        PuppetAvatarController.IsApplyingPuppetState = true;

        try
        {
            tempStaging = new GameObject("_SFM_PuppetStaging");
            tempStaging.SetActive(false);

            clone = UnityEngine.Object.Instantiate(localController.gameObject, position, rotation, tempStaging.transform);
            clone.name = name;

            InitializeClonedCensors(localController.gameObject, clone);
            DestroyClonedShadowOnlyObjects(localController, clone);

            var clonePlayer = clone.GetComponent<PlayerController>();
            if (clonePlayer == null)
            {
                UnityEngine.Object.DestroyImmediate(clone);
                return null;
            }

            var avatar = clone.GetComponent<PuppetAvatarController>() ?? clone.AddComponent<PuppetAvatarController>();

            StripInactiveCloneBeforeActivation(clone, clonePlayer);

            // Move onto requested root/parent so Awake/OnEnable run cleanly with Event/DelayFlame isolation
            clone.transform.SetParent(parent, true);
            UnityEngine.Object.DestroyImmediate(tempStaging);
            tempStaging = null;

            ResetCloneBaselineTransformsBeforeInit(localController, clone);

            var dummyPca = new PlayerClassAccessor(clonePlayer, DroppedItemManager.Instance);
            dummyPca.Initialize();
            dummyPca.Dispose();
            CopyUnscaledBaselinesToPuppet(localController, dummyPca);

            // Restore local player singletons immediately after PCA init/dispose
            PlayerFacade.Instance = localFacade;
            PlayerController.Instance = localController;

            var (mainAnim, futanariAnim) = FinalizeActivatedClone(clone);
            avatar.Initialize(clonePlayer, dummyPca, mainAnim, futanariAnim);

            return avatar;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[PuppetStripper] Failed to create puppet '{name}': {ex}");
            if (clone != null)
                UnityEngine.Object.Destroy(clone);
            return null;
        }
        finally
        {
            if (tempStaging != null)
                UnityEngine.Object.DestroyImmediate(tempStaging);

            PlayerFacade.Instance = localFacade;
            PlayerController.Instance = localController;
            PuppetAvatarController.IsApplyingPuppetState = false;
            _isolationDepth--;
            PruneNewEventListeners(baseline);
        }
    }

    private static void StripInactiveCloneBeforeActivation(GameObject puppetObj, PlayerController clonePlayer)
    {
        clonePlayer.enabled = false;

        var charController = puppetObj.GetComponent<CharacterController>();
        if (charController != null)
            charController.enabled = false;

        var navAgent = puppetObj.GetComponent<NavMeshAgent>();
        if (navAgent != null)
            navAgent.enabled = false;

        var rb = puppetObj.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.isKinematic = true;
            rb.detectCollisions = false;
        }

        foreach (var audioSource in puppetObj.GetComponentsInChildren<AudioSource>(true))
        {
            if (audioSource == null) continue;
            audioSource.Stop();
            audioSource.mute = true;
            audioSource.enabled = false;
        }

        foreach (var col in puppetObj.GetComponentsInChildren<Collider>(true))
        {
            if (col != null)
                col.enabled = false;
        }

        DestroyComponentsImmediate<InteractAreaController>(puppetObj);
        DestroyComponentsImmediate<HandcuffsMapChecker>(puppetObj);
        DestroyComponentsImmediate<FaceCameraController>(puppetObj);
        DestroyComponentsImmediate<BodyCameraController>(puppetObj);
        DestroyComponentsImmediate<FPCameraController>(puppetObj);
        DestroyComponentsImmediate<Camera>(puppetObj);
        DestroyComponentsImmediate<AudioListener>(puppetObj);

        if (clonePlayer.BodyCameraObject != null)
        {
            UnityEngine.Object.DestroyImmediate(clonePlayer.BodyCameraObject);
            clonePlayer.BodyCameraObject = null;
        }

        var referencer = clonePlayer.PlayerAvatarObjectReferencer
            ?? puppetObj.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
        if (referencer != null)
        {
            if (referencer.Handcuffs != null)
                referencer.Handcuffs.SetActive(false);

            if (referencer.Costumes != null)
            {
                for (int i = 0; i < referencer.Costumes.Length; i++)
                {
                    if (referencer.Costumes[i] != null)
                        referencer.Costumes[i].SetActive(false);
                }
            }

            if (referencer.Accessorys != null)
            {
                for (int i = 0; i < referencer.Accessorys.Length; i++)
                {
                    if (referencer.Accessorys[i] != null)
                        referencer.Accessorys[i].SetActive(false);
                }
            }

            PuppetAvatarController.DeactivateAllCosplayParts(referencer);
        }

        SanitizeAccessoryArmatures(puppetObj);
        RemoveBoneScaleAdjusters(puppetObj);
    }

    private static (Animator? mainAnim, Animator? futanariAnim) FinalizeActivatedClone(GameObject puppetObj)
    {
        // Destroy PlayerAnimationReceiver immediately so Unity never sends AnimationEvents to it even when disabled
        DestroyComponentsImmediate<PlayerAnimationReceiver>(puppetObj);

        foreach (var mb in puppetObj.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null) continue;

            var typeName = mb.GetIl2CppType()?.FullName;
            if (string.IsNullOrEmpty(typeName)) continue;

            if (IsAllowedVisualBehaviour(typeName))
                continue;

            mb.enabled = false;
        }

        var (mainAnim, futanariAnim) = SetupHumanoidAnimator(puppetObj);

        // Ensure remote heads stay visible when the local player hides PlayerFace in first-person view.
        RemapPuppetLayers(puppetObj);

        foreach (var smr in puppetObj.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr != null)
                smr.updateWhenOffscreen = true;
        }

        // Attach DummyAnimationReceiver onto Animator GameObjects (where Unity routes AnimationEvents)
        if (mainAnim != null && mainAnim.gameObject.GetComponent<DummyAnimationReceiver>() == null)
            mainAnim.gameObject.AddComponent<DummyAnimationReceiver>();

        if (futanariAnim != null && futanariAnim.gameObject.GetComponent<DummyAnimationReceiver>() == null)
            futanariAnim.gameObject.AddComponent<DummyAnimationReceiver>();

        return (mainAnim, futanariAnim);
    }

    private static bool IsAllowedVisualBehaviour(string fullTypeName)
    {
        return fullTypeName == typeof(PuppetAvatarController).FullName ||
               fullTypeName == typeof(DummyAnimationReceiver).FullName ||
               fullTypeName.Contains("PlayerAvatarObjectReferencer") ||
               fullTypeName.Contains("CosplayPartsOptionApplyer") ||
               fullTypeName.Contains("CostumeShrinkApplyer") ||
               fullTypeName.Contains("FootHeelAdjuster") ||
               fullTypeName.Contains("InmouController") ||
               fullTypeName.Contains("CoatController") ||
               fullTypeName.Contains("DynamicBone");
    }

    private static void InitializeClonedCensors(GameObject localRoot, GameObject cloneRoot)
    {
        // Cache renderer and unscaled initScale before Unity defers Start() or scaling alters localScale
        var localCensors = localRoot.GetComponentsInChildren<BlackCensorController>(true);
        var cloneCensors = cloneRoot.GetComponentsInChildren<BlackCensorController>(true);
        int count = Math.Min(localCensors.Length, cloneCensors.Length);
        for (int i = 0; i < count; i++)
        {
            var src = localCensors[i];
            var dst = cloneCensors[i];
            if (dst == null)
                continue;

            if (dst.meshRenderer == null)
                dst.meshRenderer = dst.GetComponent<MeshRenderer>();

            if (src != null && src.initScale > 0f)
                dst.initScale = src.initScale;
            else if (dst.initScale <= 0f)
                dst.initScale = dst.transform.localScale.x;
        }
    }

    public static void RemapPuppetLayers(GameObject? puppetRoot)
    {
        if (puppetRoot == null)
            return;

        int playerLayer = LayerMask.NameToLayer("Player");
        int playerFaceLayer = LayerMask.NameToLayer("PlayerFace");
        if (playerLayer < 0 || playerFaceLayer < 0 || playerLayer == playerFaceLayer)
            return;

        foreach (var t in puppetRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t != null && t.gameObject != null && t.gameObject.layer == playerFaceLayer)
                t.gameObject.layer = playerLayer;
        }
    }

    private static void DestroyClonedShadowOnlyObjects(PlayerController localController, GameObject cloneRoot)
    {
        // First-person ShadowOnly duplicates are instantiated on the local player at runtime;
        // strip their cloned copies before reparenting transforms so puppets don't freeze extra shadows.
        var shadowController = localController.Pca?.PlayerFaceShadowOnlyController;
        var models = shadowController?.list;
        if (models == null || models.Count == 0)
            return;

        var localRootTransform = localController.transform;
        var cloneRootTransform = cloneRoot.transform;
        var toDestroy = new List<GameObject>();

        for (int i = 0; i < models.Count; i++)
        {
            var shadowObj = models[i]?.GameObject;
            if (shadowObj == null)
                continue;

            if (TryBuildRelativeSiblingPath(localRootTransform, shadowObj.transform, out var path) &&
                TryResolveRelativeSiblingPath(cloneRootTransform, path, out var cloneMatch) &&
                cloneMatch != null)
            {
                toDestroy.Add(cloneMatch.gameObject);
            }
        }

        for (int i = 0; i < toDestroy.Count; i++)
        {
            if (toDestroy[i] != null)
                UnityEngine.Object.DestroyImmediate(toDestroy[i]);
        }
    }

    private static bool TryBuildRelativeSiblingPath(Transform root, Transform target, out List<int> path)
    {
        path = new List<int>();
        var cur = target;
        while (cur != null && cur != root)
        {
            path.Add(cur.GetSiblingIndex());
            cur = cur.parent;
        }

        if (cur != root || path.Count == 0)
            return false;

        path.Reverse();
        return true;
    }

    private static bool TryResolveRelativeSiblingPath(Transform root, List<int> path, out Transform? resolved)
    {
        resolved = root;
        for (int i = 0; i < path.Count; i++)
        {
            int idx = path[i];
            if (resolved == null || idx < 0 || idx >= resolved.childCount)
            {
                resolved = null;
                return false;
            }
            resolved = resolved.GetChild(idx);
        }
        return resolved != null;
    }

    private static void DestroyComponentsImmediate<T>(GameObject root) where T : Component
    {
        foreach (var comp in root.GetComponentsInChildren<T>(true))
        {
            if (comp != null)
                UnityEngine.Object.DestroyImmediate(comp);
        }
    }

    private static HashSet<IntPtr> SnapshotEventLookups()
    {
        var keys = new HashSet<IntPtr>();
        var lookups = EventManager.s_EventLookups;
        if (lookups == null)
            return keys;

        var enumerator = lookups.GetEnumerator();
        while (enumerator.MoveNext())
        {
            var kvp = enumerator.Current;
            if (kvp.Key != null)
                keys.Add(kvp.Key.Pointer);
        }
        return keys;
    }

    private static void PruneNewEventListeners(HashSet<IntPtr> baseline)
    {
        var lookups = EventManager.s_EventLookups;
        var events = EventManager.s_Events;
        if (lookups == null || events == null)
            return;

        var addedEntries = new List<(Il2CppSystem.Delegate origEvt, Il2CppSystem.Action<GameEvent> wrappedEvt)>();
        var enumerator = lookups.GetEnumerator();
        while (enumerator.MoveNext())
        {
            var kvp = enumerator.Current;
            if (kvp.Key != null && !baseline.Contains(kvp.Key.Pointer))
                addedEntries.Add((kvp.Key, kvp.Value));
        }

        if (addedEntries.Count == 0)
            return;

        var eventTypes = new List<Il2CppSystem.Type>();
        var eventsEnum = events.GetEnumerator();
        while (eventsEnum.MoveNext())
        {
            if (eventsEnum.Current.Key != null)
                eventTypes.Add(eventsEnum.Current.Key);
        }

        foreach (var (origEvt, wrappedEvt) in addedEntries)
        {
            if (wrappedEvt != null)
            {
                for (int i = 0; i < eventTypes.Count; i++)
                {
                    var evtType = eventTypes[i];
                    if (!events.TryGetValue(evtType, out var combined) || combined == null)
                        continue;

                    var updated = Il2CppSystem.Delegate.Remove(combined, wrappedEvt);
                    if (updated == null)
                    {
                        events.Remove(evtType);
                    }
                    else if (updated.Pointer != combined.Pointer)
                    {
                        events[evtType] = updated.Cast<Il2CppSystem.Action<GameEvent>>();
                    }
                }
            }

            lookups.Remove(origEvt);
        }
    }

    public static void SanitizeAccessoryArmatures(GameObject puppetObj)
    {
        var referencer = puppetObj.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
        Transform? realHips = referencer?.Hip;
        Transform? realHead = referencer?.Head;

        var realBodyBones = new HashSet<int>();
        if (realHips != null)
            CollectRealBodyBones(realHips, realBodyBones, realHead);

        int renamedCount = 0;
        foreach (var t in puppetObj.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || realBodyBones.Contains(t.GetInstanceID()))
                continue;

            string name = t.name;
            if (name.StartsWith("_acc_"))
                continue;

            if (name.Equals("Hips", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Spine", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Chest", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Neck", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Head", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Shoulder", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("UpperArm", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("LowerArm", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Hand_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("UpperLeg", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("LowerLeg", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Foot_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Toe_", StringComparison.OrdinalIgnoreCase))
            {
                t.name = "_acc_" + name;
                renamedCount++;
            }
        }

        Plugin.Log.LogInfo($"[PuppetStripper] Sanitized {renamedCount} duplicate accessory humanoid bones.");
    }

    private static void CollectRealBodyBones(Transform current, HashSet<int> set, Transform? realHead)
    {
        if (current == null)
            return;
        set.Add(current.GetInstanceID());

        if (current == realHead)
        {
            for (int i = 0; i < current.childCount; i++)
            {
                var child = current.GetChild(i);
                string cName = child.name;
                if (cName.Equals("Hair", StringComparison.OrdinalIgnoreCase) ||
                    cName.Equals("HeadAccessory", StringComparison.OrdinalIgnoreCase) ||
                    cName.Equals("HatOffsetApplier", StringComparison.OrdinalIgnoreCase) ||
                    cName.Contains("hair", StringComparison.OrdinalIgnoreCase) ||
                    cName.Contains("bob") ||
                    cName.Contains("pony") ||
                    cName.Contains("Twin") ||
                    cName.Contains("Cosplay"))
                {
                    continue;
                }
                CollectRealBodyBones(child, set, realHead);
            }
            return;
        }

        for (int i = 0; i < current.childCount; i++)
        {
            var child = current.GetChild(i);
            string cName = child.name;
            if (cName.Equals("PiasPosition", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("PiasPositoin", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("Parent", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("RotateTarget", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("CosplayCultist", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("CosplayLzPolice", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("CosplayParent", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("AdultGoodsParent", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("DynamicBoneContainerParent", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("DynamicBoneParent", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            CollectRealBodyBones(child, set, realHead);
        }
    }

    private static void RemoveBoneScaleAdjusters(GameObject puppetObj)
    {
        var adjusters = puppetObj.GetComponentsInChildren<PlayerBoneScaleAdjuster>(true);
        var allSmrs = puppetObj.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var adj in adjusters)
        {
            if (adj == null || adj.gameObject == null)
                continue;

            var adjTransform = adj.transform;
            if (adjTransform.parent != null)
            {
                var parentBone = adjTransform.parent;
                while (adjTransform.childCount > 0)
                    adjTransform.GetChild(0).SetParent(parentBone, true);

                foreach (var smr in allSmrs)
                {
                    if (smr == null) continue;

                    if (smr.rootBone != null && smr.rootBone == adjTransform)
                        smr.rootBone = parentBone;

                    var bones = smr.bones;
                    if (bones != null && bones.Length > 0)
                    {
                        bool modified = false;
                        for (int i = 0; i < bones.Length; i++)
                        {
                            if (bones[i] != null && bones[i] == adjTransform)
                            {
                                bones[i] = parentBone;
                                modified = true;
                            }
                        }
                        if (modified)
                            smr.bones = bones;
                    }
                }
            }

            adjTransform.SetParent(puppetObj.transform, true);
            adj.gameObject.SetActive(false);
        }
    }

    private static (Animator? mainAnim, Animator? futanariAnim) SetupHumanoidAnimator(GameObject puppetObj)
    {
        var referencer = puppetObj.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
        Animator? mainAnim = null;

        var allAnims = puppetObj.GetComponentsInChildren<Animator>(true);
        if (referencer != null)
        {
            mainAnim = referencer.GetComponent<Animator>();
            if (mainAnim == null)
                mainAnim = referencer.GetComponentInParent<Animator>();
            if (mainAnim == null && referencer.bodyMeshRenderer != null)
                mainAnim = referencer.bodyMeshRenderer.GetComponentInParent<Animator>();
        }

        if (mainAnim == null)
        {
            foreach (var anim in allAnims)
            {
                if (anim == null) continue;
                if (anim.isHuman || (anim.avatar != null && anim.avatar.isValid && anim.avatar.isHuman) || anim.layerCount > 2)
                {
                    mainAnim = anim;
                    break;
                }
            }
        }

        if (mainAnim == null && allAnims.Length > 0)
        {
            int maxLayers = -1;
            foreach (var anim in allAnims)
            {
                if (anim == null) continue;
                if (anim.layerCount > maxLayers)
                {
                    maxLayers = anim.layerCount;
                    mainAnim = anim;
                }
            }
        }

        if (mainAnim != null)
        {
            mainAnim.applyRootMotion = false;
            mainAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            mainAnim.enabled = true;
            mainAnim.speed = 1.0f;

            var avatar = mainAnim.avatar;
            mainAnim.avatar = null;
            mainAnim.avatar = avatar;
            mainAnim.Rebind();

            mainAnim.SetFloat(PlayerSyncManager.HashLocomotionMotionSpeed, 1.0f);
            mainAnim.SetFloat(PlayerSyncManager.HashMotionSpeedScale, 1.0f);
            mainAnim.SetFloat(PlayerSyncManager.HashWalkSpeedScale, 1.0f);
            mainAnim.SetFloat(PlayerSyncManager.HashMotionSpeedScaleWhenSlow, 1.0f);
            mainAnim.Update(0f);
        }

        Animator? futanariAnim = null;
        if (referencer != null && referencer.FutanariObject != null && referencer.FutanariObject.Pointer != IntPtr.Zero)
        {
            futanariAnim = referencer.FutanariObject.GetComponent<Animator>();
            if (futanariAnim != null)
            {
                futanariAnim.enabled = true;
                futanariAnim.Update(0f);
            }
        }

        foreach (var anim in allAnims)
        {
            if (anim != null && anim != mainAnim && anim != futanariAnim)
                anim.enabled = false;
        }

        return (mainAnim, futanariAnim);
    }

    /// <summary>
    /// Restores the cloned avatar transforms to the local controller's unscaled baselines
    /// before dummyPca.Initialize() runs, so active local height, head scale, breast rotation,
    /// heels, and vertical avatar offset do not bake into the puppet's 1.0x reference values.
    /// </summary>
    private static void ResetCloneBaselineTransformsBeforeInit(PlayerController localController, GameObject clone)
    {
        var srcPca = localController.Pca;
        var srcAdjuster = srcPca?.PlayerBodyCustomizeAdjuster;
        var cloneRef = clone.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
        var cloneAnimReceiver = clone.GetComponentInChildren<PlayerAnimationReceiver>(true);
        var cloneAvatarTransform = cloneAnimReceiver != null ? cloneAnimReceiver.transform : null;

        if (cloneAvatarTransform != null)
        {
            cloneAvatarTransform.localPosition = Vector3.zero;
            if (srcAdjuster != null && srcAdjuster.defaultBaseScale > 0.0001f)
                cloneAvatarTransform.localScale = Vector3.one * srcAdjuster.defaultBaseScale;
        }

        if (cloneRef != null && srcAdjuster != null)
        {
            ResetTransformScaleIfPresent(cloneRef.Hip);
            ResetTransformScaleIfPresent(cloneRef.ButtL);
            ResetTransformScaleIfPresent(cloneRef.ButtR);
            ResetTransformScaleIfPresent(cloneRef.LegL);
            ResetTransformScaleIfPresent(cloneRef.LegR);
            ResetTransformScaleIfPresent(cloneRef.LowerLegL);
            ResetTransformScaleIfPresent(cloneRef.LowerLegR);
            ResetTransformScaleIfPresent(cloneRef.FootL);
            ResetTransformScaleIfPresent(cloneRef.FootR);
            ResetTransformScaleIfPresent(cloneRef.ToeL);
            ResetTransformScaleIfPresent(cloneRef.ToeR);
            ResetTransformScaleIfPresent(cloneRef.Spine);
            ResetTransformScaleIfPresent(cloneRef.Chest);
            ResetTransformScaleIfPresent(cloneRef.ShoulderL);
            ResetTransformScaleIfPresent(cloneRef.ShoulderR);
            ResetTransformScaleIfPresent(cloneRef.UpperArmL);
            ResetTransformScaleIfPresent(cloneRef.UpperArmR);
            ResetTransformScaleIfPresent(cloneRef.LowerArmL);
            ResetTransformScaleIfPresent(cloneRef.LowerArmR);
            ResetTransformScaleIfPresent(cloneRef.Neck);

            if (cloneRef.Head != null && srcAdjuster.defaultHeadScale > 0.0001f)
                cloneRef.Head.localScale = Vector3.one * srcAdjuster.defaultHeadScale;

            if (cloneRef.BreastRotateL != null)
                cloneRef.BreastRotateL.localRotation = srcAdjuster.initBreastRotateL;

            if (cloneRef.BreastRotateR != null)
                cloneRef.BreastRotateR.localRotation = srcAdjuster.initBreastRotateR;
        }
    }

    private static void ResetTransformScaleIfPresent(Transform? t)
    {
        if (t != null)
            t.localScale = Vector3.one;
    }

    private static void CopyUnscaledBaselinesToPuppet(PlayerController localController, PlayerClassAccessor puppetPca)
    {
        var srcPca = localController.Pca;
        if (srcPca == null || puppetPca == null)
            return;

        var srcAdjuster = srcPca.PlayerBodyCustomizeAdjuster;
        var dstAdjuster = puppetPca.PlayerBodyCustomizeAdjuster;
        if (srcAdjuster != null && dstAdjuster != null)
        {
            dstAdjuster.defaultBaseScale = srcAdjuster.defaultBaseScale;
            dstAdjuster.defaultHeadScale = srcAdjuster.defaultHeadScale;
            dstAdjuster.initBreastRotateL = srcAdjuster.initBreastRotateL;
            dstAdjuster.initBreastRotateR = srcAdjuster.initBreastRotateR;
        }

        var srcToe = srcPca.PlayerToeHeelController;
        var dstToe = puppetPca.PlayerToeHeelController;
        if (srcToe != null && dstToe != null)
        {
            dstToe.initToeRotateXL = srcToe.initToeRotateXL;
            dstToe.initToeRotateXR = srcToe.initToeRotateXR;
        }
    }
}
