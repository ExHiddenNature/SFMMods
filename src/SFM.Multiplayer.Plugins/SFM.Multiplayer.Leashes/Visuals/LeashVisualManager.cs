using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.Base;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Leashes.Core;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Visuals
{
    internal static class LeashVisualManager
    {
        private const float WallInteractRadius = 1.85f;
        private const float WallAnchorSphereScale = 0.08f;

        private sealed class WallAnchorEntry : IDisposable
        {
            public readonly ulong TargetPeerId;
            public readonly GameObject Root;
            public readonly InteractAreaController Controller;
            public readonly WallAnchorInteractMarker Marker;
            public StageType Stage;
            public Vector3 Position;
            public string TargetName;

            public WallAnchorEntry(
                ulong targetPeerId,
                GameObject root,
                InteractAreaController controller,
                WallAnchorInteractMarker marker,
                StageType stage,
                Vector3 position,
                string targetName)
            {
                TargetPeerId = targetPeerId;
                Root = root;
                Controller = controller;
                Marker = marker;
                Stage = stage;
                Position = position;
                TargetName = targetName;
            }

            public void Dispose()
            {
                if (Marker != null)
                    Marker.SetPromptRegistered(false);
                if (Root != null)
                    UnityEngine.Object.Destroy(Root);
            }
        }

        private static readonly Dictionary<ulong, ProceduralRopeMesh> _ropesByTarget = new();
        private static readonly Dictionary<ulong, WallAnchorEntry> _wallAnchorsByTarget = new();
        private static readonly List<ulong> _staleKeys = new();

        private static readonly Dictionary<string, Material> _wallAnchorMaterials = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Color> _parsedColors = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Color DefaultRopeColor = new(0.66f, 0.12f, 0.16f, 1f);

        public static void RefreshAll()
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
            {
                ClearAll();
                return;
            }

            var leashes = manager.LeashesByTarget;
            StageType localStage = MultiplayerApi.Instance.LocalStage;

            // Remove ropes no longer active
            _staleKeys.Clear();
            foreach (var targetPeerId in _ropesByTarget.Keys)
            {
                if (!leashes.ContainsKey(targetPeerId))
                    _staleKeys.Add(targetPeerId);
            }
            for (int i = 0; i < _staleKeys.Count; i++)
            {
                ulong key = _staleKeys[i];
                if (_ropesByTarget.TryGetValue(key, out var rope))
                {
                    rope.Dispose();
                    _ropesByTarget.Remove(key);
                }
            }

            // Remove stale or moved wall anchors
            _staleKeys.Clear();
            foreach (var (targetPeerId, anchor) in _wallAnchorsByTarget)
            {
                if (!leashes.TryGetValue(targetPeerId, out var record) ||
                    record.AnchorKind != LeashAnchorKind.Wall ||
                    record.WallStage != localStage ||
                    localStage == StageType.None)
                {
                    _staleKeys.Add(targetPeerId);
                }
                else
                {
                    if ((anchor.Position - record.WallPosition).sqrMagnitude > 0.0001f)
                    {
                        anchor.Position = record.WallPosition;
                        if (anchor.Root != null)
                            anchor.Root.transform.position = record.WallPosition;
                        anchor.Controller.position = record.WallPosition;
                    }

                    string resolvedName = LeashManager.ResolvePlayerName(targetPeerId);
                    if (!string.Equals(anchor.TargetName, resolvedName, StringComparison.Ordinal))
                    {
                        anchor.TargetName = resolvedName;
                        anchor.Controller.overrideInteractPanelText = $"Wall Leash ({resolvedName})";
                    }
                }
            }
            for (int i = 0; i < _staleKeys.Count; i++)
            {
                ulong key = _staleKeys[i];
                if (_wallAnchorsByTarget.TryGetValue(key, out var anchor))
                {
                    anchor.Dispose();
                    _wallAnchorsByTarget.Remove(key);
                }
            }

            // Spawn missing wall anchors in current stage
            if (localStage != StageType.None)
            {
                foreach (var (targetPeerId, record) in leashes)
                {
                    if (record.AnchorKind != LeashAnchorKind.Wall || record.WallStage != localStage)
                        continue;

                    if (!_wallAnchorsByTarget.ContainsKey(targetPeerId))
                        CreateWallAnchor(targetPeerId, record, LeashManager.ResolvePlayerName(targetPeerId));
                }
            }
        }

        public static void LateUpdate()
        {
            var manager = LeashManager.Instance;
            if (manager == null || !MultiplayerApi.Instance.IsHandshakeComplete)
                return;

            var leashes = manager.LeashesByTarget;
            if (leashes.Count == 0)
            {
                if (_ropesByTarget.Count > 0 || _wallAnchorsByTarget.Count > 0)
                    ClearAll();
                return;
            }

            StageType localStage = MultiplayerApi.Instance.LocalStage;
            if (localStage == StageType.None)
            {
                HideAllRopes();
                UnregisterAllWallPrompts();
                return;
            }

            foreach (var (targetPeerId, record) in leashes)
            {
                if (record.AnchorKind == LeashAnchorKind.Wall &&
                    record.WallStage == localStage &&
                    !_wallAnchorsByTarget.ContainsKey(targetPeerId))
                {
                    CreateWallAnchor(targetPeerId, record, LeashManager.ResolvePlayerName(targetPeerId));
                }

                if (!_ropesByTarget.TryGetValue(targetPeerId, out var rope))
                {
                    rope = new ProceduralRopeMesh($"_SFM_LeashRope_{targetPeerId}");
                    _ropesByTarget[targetPeerId] = rope;
                }

                if (TryResolveNeckWorldPosition(targetPeerId, localStage, out Vector3 neckPos) &&
                    TryResolveAnchorWorldPosition(record, localStage, out Vector3 anchorPos))
                {
                    Color ropeColor = ParseRopeColor(record.RopeColorHex);
                    float thickness = Mathf.Clamp(record.RopeThickness, 0.004f, 0.08f);
                    float sagAmount = Mathf.Clamp(record.RopeSagAmount, 0f, 1.5f);
                    rope.UpdateGeometry(neckPos, anchorPos, thickness, record.Radius, sagAmount, ropeColor);
                }
                else
                {
                    rope.SetActive(false);
                }
            }

            UpdateWallAnchorPrompts(localStage);
        }

        public static void ClearSceneVisuals()
        {
            foreach (var rope in _ropesByTarget.Values)
                rope.Dispose();
            _ropesByTarget.Clear();

            foreach (var anchor in _wallAnchorsByTarget.Values)
                anchor.Dispose();
            _wallAnchorsByTarget.Clear();
        }

        public static void ClearAll()
        {
            ClearSceneVisuals();

            foreach (var mat in _wallAnchorMaterials.Values)
            {
                if (mat != null)
                    UnityEngine.Object.Destroy(mat);
            }
            _wallAnchorMaterials.Clear();
            _parsedColors.Clear();
        }

        public static void HandleWallAnchorInteract(ulong targetPeerId)
        {
            var manager = LeashManager.Instance;
            if (manager == null)
                return;

            if (!manager.TryGetLeash(targetPeerId, out var record) ||
                record == null ||
                record.AnchorKind != LeashAnchorKind.Wall)
            {
                return;
            }

            ulong? localPeerId = MultiplayerApi.Instance.LocalPlayer?.PeerId;
            if (localPeerId.HasValue && localPeerId.Value == targetPeerId)
                return;

            var options = new List<InteractMenuOption>
            {
                new InteractMenuOption("Grab Leash", () => LeashManager.Instance?.GrabLeash(targetPeerId), priority: 10),
                new InteractMenuOption("Unleash", () => LeashManager.Instance?.DetachLeash(targetPeerId, DetachReason.Manual), priority: 5)
            };

            MultiplayerApi.Instance.OpenInteractMenu(options);
        }

        private static void UpdateWallAnchorPrompts(StageType localStage)
        {
            var localController = PlayerController.Instance;
            ulong? localPeerId = MultiplayerApi.Instance.LocalPlayer?.PeerId;

            if (localController == null || !localPeerId.HasValue)
            {
                UnregisterAllWallPrompts();
                return;
            }

            Vector3 localPos = localController.transform.position;
            float maxDistSq = WallInteractRadius * WallInteractRadius;

            ulong bestTargetPeerId = 0;
            float bestDistSq = float.MaxValue;
            WallAnchorEntry? bestEntry = null;

            foreach (var (targetPeerId, entry) in _wallAnchorsByTarget)
            {
                // Tied-to-wall players cannot untie themselves via world prompt (they use Emergency Escape).
                if (targetPeerId == localPeerId.Value || entry.Stage != localStage || entry.Root == null)
                    continue;

                float distSq = (entry.Position - localPos).sqrMagnitude;
                if (distSq <= maxDistSq && distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestTargetPeerId = targetPeerId;
                    bestEntry = entry;
                }
            }

            foreach (var (targetPeerId, entry) in _wallAnchorsByTarget)
            {
                bool shouldRegister = bestEntry != null && targetPeerId == bestTargetPeerId;
                entry.Marker.SetPromptRegistered(shouldRegister);
            }
        }

        private static void UnregisterAllWallPrompts()
        {
            foreach (var entry in _wallAnchorsByTarget.Values)
                entry.Marker.SetPromptRegistered(false);
        }

        private static void HideAllRopes()
        {
            foreach (var rope in _ropesByTarget.Values)
                rope.SetActive(false);
        }

        private static void CreateWallAnchor(ulong targetPeerId, LeashRecord record, string targetName)
        {
            var anchorGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            anchorGo.name = $"_SFM_LeashWallAnchor_{targetPeerId}";
            anchorGo.transform.position = record.WallPosition;
            anchorGo.transform.localScale = Vector3.one * WallAnchorSphereScale;

            var collider = anchorGo.GetComponent<Collider>();
            if (collider != null)
                UnityEngine.Object.Destroy(collider);

            var renderer = anchorGo.GetComponent<MeshRenderer>();
            if (renderer != null)
            {
                var mat = EnsureWallAnchorMaterial(record.RopeColorHex, renderer.sharedMaterial);
                if (mat != null)
                    renderer.sharedMaterial = mat;
            }

            var ringDummy = new GameObject("RingDummy");
            ringDummy.transform.SetParent(anchorGo.transform, false);
            ringDummy.SetActive(false);

            string promptLabel = $"Wall Leash ({targetName})";
            var controller = anchorGo.AddComponent<InteractAreaController>();
            controller.type = InteractType.HandcuffKey;
            controller.ringEffect = ringDummy;
            controller.position = record.WallPosition;
            controller.Initialize((Action)(() => HandleWallAnchorInteract(targetPeerId)), promptLabel);

            var marker = anchorGo.AddComponent<WallAnchorInteractMarker>();
            marker.TargetPeerId = targetPeerId;
            marker.Controller = controller;

            _wallAnchorsByTarget[targetPeerId] = new WallAnchorEntry(
                targetPeerId,
                anchorGo,
                controller,
                marker,
                record.WallStage,
                record.WallPosition,
                targetName);
        }

        private static Material? EnsureWallAnchorMaterial(string? colorHex, Material? fallbackSource)
        {
            string key = string.IsNullOrWhiteSpace(colorHex) ? "#A8202A" : colorHex;
            if (_wallAnchorMaterials.TryGetValue(key, out var existing) && existing != null)
                return existing;

            Color targetColor = ParseRopeColor(key);
            Material? mat = null;
            Shader? shader = Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Color");

            if (shader != null)
                mat = new Material(shader);
            else if (fallbackSource != null)
                mat = new Material(fallbackSource);

            if (mat != null)
            {
                mat.color = targetColor;
                if (mat.HasProperty("_BaseColor"))
                    mat.SetColor("_BaseColor", targetColor);
                _wallAnchorMaterials[key] = mat;
            }

            return mat;
        }

        private static Color ParseRopeColor(string? hex)
        {
            string key = string.IsNullOrWhiteSpace(hex) ? "#A8202A" : hex;
            if (_parsedColors.TryGetValue(key, out var cached))
                return cached;

            if (!ColorUtility.TryParseHtmlString(key, out Color parsed))
                parsed = DefaultRopeColor;

            _parsedColors[key] = parsed;
            return parsed;
        }

        private static bool TryResolveNeckWorldPosition(ulong targetPeerId, StageType localStage, out Vector3 worldPos)
        {
            worldPos = default;
            var localPlayer = MultiplayerApi.Instance.LocalPlayer;
            if (localPlayer != null && localPlayer.PeerId == targetPeerId)
            {
                var pc = PlayerController.Instance;
                if (pc == null || !pc.gameObject.activeInHierarchy)
                    return false;

                var refs = pc.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
                if (refs != null)
                {
                    if (refs.Neck != null)
                    {
                        worldPos = refs.Neck.position;
                        return true;
                    }
                    if (refs.Chest != null)
                    {
                        worldPos = refs.Chest.position;
                        return true;
                    }
                }

                worldPos = pc.transform.position + Vector3.up * 1.32f;
                return true;
            }

            var remote = MultiplayerApi.Instance.GetPlayer(targetPeerId);
            if (remote == null ||
                remote.CurrentStage != localStage ||
                !remote.HasSpawnedAvatar ||
                !remote.IsVisible ||
                remote.GameObject == null ||
                !remote.GameObject.activeInHierarchy)
            {
                return false;
            }

            var remoteRefs = remote.GameObject.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
            if (remoteRefs != null)
            {
                if (remoteRefs.Neck != null)
                {
                    worldPos = remoteRefs.Neck.position;
                    return true;
                }
                if (remoteRefs.Chest != null)
                {
                    worldPos = remoteRefs.Chest.position;
                    return true;
                }
            }

            worldPos = remote.GameObject.transform.position + Vector3.up * 1.32f;
            return true;
        }

        private static bool TryResolveAnchorWorldPosition(LeashRecord record, StageType localStage, out Vector3 worldPos)
        {
            worldPos = default;
            if (record.AnchorKind == LeashAnchorKind.Wall)
            {
                if (record.WallStage != localStage)
                    return false;
                worldPos = record.WallPosition;
                return true;
            }

            if (record.AnchorKind != LeashAnchorKind.Holder || record.HolderPeerId == 0)
                return false;

            var localPlayer = MultiplayerApi.Instance.LocalPlayer;
            if (localPlayer != null && localPlayer.PeerId == record.HolderPeerId)
            {
                var pc = PlayerController.Instance;
                if (pc == null || !pc.gameObject.activeInHierarchy)
                    return false;

                var refs = pc.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
                if (refs != null)
                {
                    if (refs.ThumbR != null)
                    {
                        worldPos = refs.ThumbR.position;
                        return true;
                    }
                    if (refs.LowerArmR != null)
                    {
                        worldPos = refs.LowerArmR.position;
                        return true;
                    }
                    if (refs.Chest != null)
                    {
                        worldPos = refs.Chest.position;
                        return true;
                    }
                }

                worldPos = pc.transform.position + Vector3.up * 0.95f;
                return true;
            }

            var remote = MultiplayerApi.Instance.GetPlayer(record.HolderPeerId);
            if (remote == null ||
                remote.CurrentStage != localStage ||
                !remote.HasSpawnedAvatar ||
                !remote.IsVisible ||
                remote.GameObject == null ||
                !remote.GameObject.activeInHierarchy)
            {
                return false;
            }

            var remoteRefs = remote.GameObject.GetComponentInChildren<PlayerAvatarObjectReferencer>(true);
            if (remoteRefs != null)
            {
                if (remoteRefs.ThumbR != null)
                {
                    worldPos = remoteRefs.ThumbR.position;
                    return true;
                }
                if (remoteRefs.LowerArmR != null)
                {
                    worldPos = remoteRefs.LowerArmR.position;
                    return true;
                }
                if (remoteRefs.Chest != null)
                {
                    worldPos = remoteRefs.Chest.position;
                    return true;
                }
            }

            worldPos = remote.GameObject.transform.position + Vector3.up * 0.95f;
            return true;
        }
    }
}
