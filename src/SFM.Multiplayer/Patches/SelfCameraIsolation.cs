using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using Il2CppInterop.Runtime;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Patches;

/// <summary>
/// Hides remote and dummy puppets from the local player's HUD FaceCamera and BodyCamera
/// during culling without modifying scene lighting or mirror culling masks.
/// </summary>
[HarmonyPatch]
public static class SelfCameraIsolation
{
    private static readonly List<(GameObject Go, int OriginalLayer)> _hiddenObjects = new();

    private static Camera.CameraCallback? _preCullCallback;
    private static Camera.CameraCallback? _postRenderCallback;
    private static Camera? _faceCamera;
    private static Camera? _bodyCamera;
    private static int _hideDepth;
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        _preCullCallback = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera?>(OnCameraPreCull));
        _postRenderCallback = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera?>(OnCameraPostRender));

        Camera.onPreCull = CombineCallback(Camera.onPreCull, _preCullCallback);
        Camera.onPostRender = CombineCallback(Camera.onPostRender, _postRenderCallback);
    }

    [HarmonyPatch(typeof(InGameManager), nameof(InGameManager.OnDestroy))]
    [HarmonyPostfix]
    private static void InGameManager_OnDestroy_Postfix()
    {
        ResetSceneState();
    }

    public static void ResetSceneState()
    {
        RestoreHiddenObjects();
        _faceCamera = null;
        _bodyCamera = null;
    }

    private static Camera.CameraCallback? CombineCallback(Camera.CameraCallback? existing, Camera.CameraCallback? addition)
    {
        if (addition == null)
            return existing;

        if (existing == null)
            return addition;

        return Il2CppSystem.Delegate.Combine(existing, addition)?.Cast<Camera.CameraCallback>();
    }

    private static void OnCameraPreCull(Camera? cam)
    {
        if (cam == null)
            return;

        if (IsTargetSelfCamera(cam))
        {
            if (_hideDepth == 0)
                HidePuppetsForCamera(cam);
            _hideDepth++;
            return;
        }

        // Guard against an earlier self-camera aborting before onPostRender.
        if (_hideDepth > 0)
            RestoreHiddenObjects();
    }

    private static void OnCameraPostRender(Camera? cam)
    {
        if (_hideDepth <= 0 || cam == null || !IsTargetSelfCamera(cam))
            return;

        _hideDepth--;
        if (_hideDepth == 0)
            RestoreHiddenObjects();
    }

    private static bool IsTargetSelfCamera(Camera cam)
    {
        RefreshSelfCameraReferences();
        return (_faceCamera != null && cam == _faceCamera) ||
               (_bodyCamera != null && cam == _bodyCamera);
    }

    private static void RefreshSelfCameraReferences()
    {
        if (_faceCamera != null && _bodyCamera != null)
            return;

        var referencer = InGameManager.Instance?.InGameReferencer;
        if (referencer == null)
            return;

        if (_faceCamera == null && referencer.FaceCameraController != null)
            _faceCamera = referencer.FaceCameraController.GetComponent<Camera>();

        if (_bodyCamera == null && referencer.BodyCameraObject != null)
        {
            _bodyCamera = referencer.BodyCameraObject.GetComponent<Camera>() ??
                          referencer.BodyCameraObject.GetComponentInChildren<Camera>(true);
        }
    }

    private static void HidePuppetsForCamera(Camera cam)
    {
        int mask = cam.cullingMask;
        int hiddenLayer = FindUnusedLayer(mask);
        if (hiddenLayer < 0)
            return;

        var puppets = PuppetAvatarController.ActivePuppets;
        for (int i = puppets.Count - 1; i >= 0; i--)
        {
            var puppet = puppets[i];
            if (puppet == null || !puppet.gameObject.activeInHierarchy)
                continue;

            var renderers = puppet.VisualRendererObjects;
            for (int r = 0; r < renderers.Count; r++)
            {
                var go = renderers[r];
                if (go == null || !go.activeInHierarchy)
                    continue;

                int layer = go.layer;
                if ((mask & (1 << layer)) != 0)
                {
                    _hiddenObjects.Add((go, layer));
                    go.layer = hiddenLayer;
                }
            }
        }
    }

    private static void RestoreHiddenObjects()
    {
        for (int i = _hiddenObjects.Count - 1; i >= 0; i--)
        {
            var (go, originalLayer) = _hiddenObjects[i];
            if (go != null)
                go.layer = originalLayer;
        }

        _hiddenObjects.Clear();
        _hideDepth = 0;
    }

    private static int FindUnusedLayer(int cullingMask)
    {
        for (int layer = 31; layer >= 0; layer--)
        {
            if ((cullingMask & (1 << layer)) == 0)
                return layer;
        }

        return -1;
    }
}
