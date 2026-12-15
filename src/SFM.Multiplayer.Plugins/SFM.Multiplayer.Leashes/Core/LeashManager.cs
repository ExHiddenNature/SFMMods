using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.InGame.MessagePanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Leashes.Visuals;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Core;

public sealed class LeashManager : IDisposable
{
    public static LeashManager? Instance { get; private set; }

    private const string PlayerInteractionId = "sfm.multiplayer.leashes:player";
    private const float PendingTeleportTimeoutSeconds = 15.0f;

    private readonly Dictionary<ulong, LeashRecord> _leashesByTarget = new();
    private readonly Dictionary<ulong, ulong> _highestRevisionByTarget = new();
    private readonly LeashNetworkSync _sync;
    private readonly IDisposable _playerInteractionHandle;

    private PendingHolderTeleport? _pendingTeleport;
    private float _lastPortalBlockToastAt = -10f;
    private bool _disposed;

    public bool IsExecutingHolderTeleport { get; private set; }

    public IReadOnlyDictionary<ulong, LeashRecord> LeashesByTarget => _leashesByTarget;

    public bool IsLocalPlayerLeashed
    {
        get
        {
            var local = MultiplayerApi.Instance.LocalPlayer;
            return local != null && _leashesByTarget.ContainsKey(local.PeerId);
        }
    }

    public LeashRecord? LocalLeash
    {
        get
        {
            var local = MultiplayerApi.Instance.LocalPlayer;
            if (local == null)
                return null;
            return _leashesByTarget.TryGetValue(local.PeerId, out var record) ? record : null;
        }
    }

    public LeashManager()
    {
        Instance = this;
        _sync = new LeashNetworkSync(this);

        var api = MultiplayerApi.Instance;
        _playerInteractionHandle = api.RegisterPlayerInteraction(PlayerInteractionId, BuildPlayerInteractions);

        api.Disconnected += OnDisconnected;
        api.PlayerLeft += OnPlayerLeft;
        api.PlayerJoined += OnPlayerJoined;
        api.LocalStageChanged += OnLocalStageChanged;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        var api = MultiplayerApi.Instance;
        api.Disconnected -= OnDisconnected;
        api.PlayerLeft -= OnPlayerLeft;
        api.PlayerJoined -= OnPlayerJoined;
        api.LocalStageChanged -= OnLocalStageChanged;

        _playerInteractionHandle.Dispose();
        _sync.Dispose();

        _leashesByTarget.Clear();
        _highestRevisionByTarget.Clear();
        _pendingTeleport = null;
        LeashVisualManager.ClearAll();

        if (ReferenceEquals(Instance, this))
            Instance = null;
    }

    public void Update()
    {
        if (!MultiplayerApi.Instance.IsHandshakeComplete)
            return;

        if (_pendingTeleport != null)
        {
            if (Time.unscaledTime - _pendingTeleport.CreatedAtUnscaledTime > PendingTeleportTimeoutSeconds)
            {
                _pendingTeleport = null;
            }
            else if (_pendingTeleport.HasWarpCoordinates &&
                     MultiplayerApi.Instance.LocalStage == _pendingTeleport.TargetStage &&
                     PlayerController.Instance != null)
            {
                ApplyPendingWarp();
            }
        }
    }

    public List<LeashRecord> GetHeldLeashes(ulong holderPeerId)
    {
        var result = new List<LeashRecord>();
        if (holderPeerId == 0)
            return result;

        foreach (var record in _leashesByTarget.Values)
        {
            if (record.AnchorKind == LeashAnchorKind.Holder && record.HolderPeerId == holderPeerId)
                result.Add(record);
        }

        return result;
    }

    public bool TryGetLeash(ulong targetPeerId, out LeashRecord? record)
        => _leashesByTarget.TryGetValue(targetPeerId, out record);

    public bool IsHeldByLocalPlayer(ulong targetPeerId)
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        return local != null &&
               _leashesByTarget.TryGetValue(targetPeerId, out var record) &&
               record.AnchorKind == LeashAnchorKind.Holder &&
               record.HolderPeerId == local.PeerId;
    }

    public bool TryGetLocalAnchorPosition(out Vector3 anchorPos, out float radius, out bool isHolderAnchor)
    {
        anchorPos = Vector3.zero;
        radius = 0f;
        isHolderAnchor = false;

        var api = MultiplayerApi.Instance;
        var local = api.LocalPlayer;
        if (!api.IsHandshakeComplete || local == null || api.LocalStage == StageType.None)
            return false;

        if (!_leashesByTarget.TryGetValue(local.PeerId, out var record))
            return false;

        radius = Mathf.Max(0.5f, record.Radius);

        if (record.AnchorKind == LeashAnchorKind.Wall)
        {
            if (record.WallStage != api.LocalStage)
                return false;

            anchorPos = record.WallPosition;
            return true;
        }

        if (record.AnchorKind == LeashAnchorKind.Holder)
        {
            var holder = api.GetPlayer(record.HolderPeerId);
            if (holder == null || !holder.IsConnected || holder.CurrentStage != api.LocalStage)
                return false;

            isHolderAnchor = true;
            anchorPos = holder.GameObject != null
                ? holder.GameObject.transform.position
                : holder.Position;
            return true;
        }

        return false;
    }

    public bool AttachLeash(ulong targetPeerId)
    {
        var api = MultiplayerApi.Instance;
        var local = api.LocalPlayer;
        if (!api.IsHandshakeComplete || local == null || targetPeerId == 0 || targetPeerId == local.PeerId)
            return false;

        var target = api.GetPlayer(targetPeerId);
        if (target == null || !target.IsConnected)
            return false;

        if (WouldCreateCycle(local.PeerId, targetPeerId))
        {
            ShowToast("Cannot create a leash loop");
            return false;
        }

        ulong nextRev = NextRevisionFor(targetPeerId);
        bool hasExisting = _leashesByTarget.TryGetValue(targetPeerId, out var existing) && existing != null;
        var cfg = Plugin.ConfigService.Config;

        float radius = hasExisting ? existing!.Radius : cfg.DefaultLeashRadius;
        float thickness = hasExisting ? existing!.RopeThickness : cfg.RopeThickness;
        float sag = hasExisting ? existing!.RopeSagAmount : cfg.RopeSagAmount;
        string colorHex = hasExisting && !string.IsNullOrWhiteSpace(existing!.RopeColorHex)
            ? existing.RopeColorHex
            : (string.IsNullOrWhiteSpace(cfg.RopeColorHex) ? "#A8202A" : cfg.RopeColorHex);

        var record = new LeashRecord
        {
            TargetPeerId = targetPeerId,
            AnchorKind = LeashAnchorKind.Holder,
            HolderPeerId = local.PeerId,
            WallStage = StageType.None,
            WallPosition = Vector3.zero,
            WallNormal = Vector3.up,
            Radius = radius,
            RopeThickness = thickness,
            RopeSagAmount = sag,
            RopeColorHex = colorHex,
            Revision = nextRev,
        };

        ApplyLocalRecord(record);
        _sync.SendAttachOrUpdate(record);
        ShowToast($"Leashed {target.Name}");
        return true;
    }

    public bool GrabLeash(ulong targetPeerId)
        => AttachLeash(targetPeerId);

    public bool AttachToWall(ulong targetPeerId)
    {
        var api = MultiplayerApi.Instance;
        var local = api.LocalPlayer;
        if (!api.IsHandshakeComplete || local == null || api.LocalStage == StageType.None)
            return false;

        if (!_leashesByTarget.TryGetValue(targetPeerId, out var existing) ||
            existing.AnchorKind != LeashAnchorKind.Holder ||
            existing.HolderPeerId != local.PeerId)
        {
            return false;
        }

        var facade = PlayerFacade.Instance;
        if (facade != null && !facade.CanPutHandcuffsToMap())
        {
            ShowToast("Move closer to a wall to tie the leash");
            return false;
        }

        if (!TryResolveWallSurface(out var wallPos, out var wallNormal))
        {
            ShowToast("Move closer to a wall to tie the leash");
            return false;
        }

        var record = new LeashRecord
        {
            TargetPeerId = targetPeerId,
            AnchorKind = LeashAnchorKind.Wall,
            HolderPeerId = 0,
            WallStage = api.LocalStage,
            WallPosition = wallPos,
            WallNormal = wallNormal,
            Radius = existing.Radius,
            RopeThickness = existing.RopeThickness,
            RopeSagAmount = existing.RopeSagAmount,
            RopeColorHex = existing.RopeColorHex,
            Revision = NextRevisionFor(targetPeerId),
        };

        ApplyLocalRecord(record);
        _sync.SendAttachOrUpdate(record);

        string targetName = ResolvePlayerName(targetPeerId);
        ShowToast($"Tied {targetName}'s leash to the wall");
        return true;
    }

    public int AttachAllHeldToWall()
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        if (local == null)
            return 0;

        var held = GetHeldLeashes(local.PeerId);
        if (held.Count == 0)
            return 0;

        var facade = PlayerFacade.Instance;
        if (facade != null && !facade.CanPutHandcuffsToMap())
        {
            ShowToast("Move closer to a wall to tie leashes");
            return 0;
        }

        int count = 0;
        for (int i = 0; i < held.Count; i++)
        {
            if (AttachToWall(held[i].TargetPeerId))
                count++;
        }

        return count;
    }

    public bool DetachLeash(ulong targetPeerId, DetachReason reason = DetachReason.Manual)
    {
        if (!_leashesByTarget.TryGetValue(targetPeerId, out var existing))
            return false;

        ulong rev = NextRevisionFor(targetPeerId);
        RemoveLocalRecord(targetPeerId);
        _sync.SendDetach(targetPeerId, rev, reason);

        if (reason == DetachReason.Manual)
        {
            string targetName = ResolvePlayerName(targetPeerId);
            ShowToast($"Unleashed {targetName}");
        }

        return true;
    }

    public void ReleaseAllHeldByLocal()
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        if (local == null)
            return;

        var held = GetHeldLeashes(local.PeerId);
        for (int i = 0; i < held.Count; i++)
            DetachLeash(held[i].TargetPeerId, DetachReason.Manual);
    }

    public void OnEmergencyEscape()
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        _pendingTeleport = null;
        IsExecutingHolderTeleport = false;

        if (local != null)
        {
            if (_leashesByTarget.ContainsKey(local.PeerId))
                DetachLeash(local.PeerId, DetachReason.EmergencyEscape);

            ReleaseAllHeldByLocal();
        }
        else
        {
            _leashesByTarget.Clear();
            LeashVisualManager.ClearAll();
        }
    }

    public void OnLocalGameOver()
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        _pendingTeleport = null;
        IsExecutingHolderTeleport = false;

        if (local != null)
        {
            if (_leashesByTarget.ContainsKey(local.PeerId))
                DetachLeash(local.PeerId, DetachReason.GameOver);

            ReleaseAllHeldByLocal();
        }
    }

    public void OnLocalHolderStageTransitionStarted(StageType targetStage)
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        if (!MultiplayerApi.Instance.IsHandshakeComplete || local == null || targetStage == StageType.None)
            return;

        var held = GetHeldLeashes(local.PeerId);
        for (int i = 0; i < held.Count; i++)
            _sync.SendHolderStageTransition(held[i].TargetPeerId, targetStage);
    }

    public void OnLocalHolderArrivedOrWarped(StageType stage, Vector3 position, float rotationY)
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        if (!MultiplayerApi.Instance.IsHandshakeComplete || local == null || stage == StageType.None)
            return;

        var held = GetHeldLeashes(local.PeerId);
        for (int i = 0; i < held.Count; i++)
            _sync.SendHolderWarpPosition(held[i].TargetPeerId, stage, position, rotationY);
    }

    public void NotifyPortalBlocked()
    {
        if (Time.unscaledTime - _lastPortalBlockToastAt < 2.0f)
            return;

        _lastPortalBlockToastAt = Time.unscaledTime;
        ShowToast("Cannot use portals while leashed!");
    }

    internal void ApplyRemoteAttachOrUpdate(ulong senderPeerId, LeashRecord incoming)
    {
        if (incoming.TargetPeerId == 0 || incoming.AnchorKind == LeashAnchorKind.None)
            return;

        if (!AcceptRevision(incoming.TargetPeerId, incoming.Revision))
            return;

        var local = MultiplayerApi.Instance.LocalPlayer;
        bool wasLocalLeashed = local != null && incoming.TargetPeerId == local.PeerId;
        bool hadPrevious = _leashesByTarget.TryGetValue(incoming.TargetPeerId, out var prev);

        ApplyLocalRecord(incoming);

        if (wasLocalLeashed)
        {
            if (incoming.AnchorKind == LeashAnchorKind.Wall)
            {
                _pendingTeleport = null;
                ShowToast("Your leash was tied to a wall");
            }
            else if (!hadPrevious || prev?.HolderPeerId != incoming.HolderPeerId)
            {
                ShowToast($"{ResolvePlayerName(incoming.HolderPeerId)} is holding your leash");
            }
        }
    }

    internal void ApplyRemoteDetach(ulong senderPeerId, ulong targetPeerId, ulong revision, DetachReason reason)
    {
        if (!AcceptRevision(targetPeerId, revision))
            return;

        var local = MultiplayerApi.Instance.LocalPlayer;
        bool wasLocal = local != null && targetPeerId == local.PeerId;

        if (RemoveLocalRecord(targetPeerId) && wasLocal)
        {
            _pendingTeleport = null;
            if (reason == DetachReason.GameOver)
                ShowToast("Your leash broke");
            else if (reason == DetachReason.EmergencyEscape)
                ShowToast("Freed from leash");
            else
                ShowToast($"{ResolvePlayerName(senderPeerId)} unleashed you");
        }
    }

    internal void ApplyRemoteSnapshot(ulong senderPeerId, List<LeashRecord> records)
    {
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.TargetPeerId == 0 || r.AnchorKind == LeashAnchorKind.None)
                continue;

            if (MultiplayerApi.Instance.GetPlayer(r.TargetPeerId) == null)
                continue;

            if (r.AnchorKind == LeashAnchorKind.Holder && MultiplayerApi.Instance.GetPlayer(r.HolderPeerId) == null)
                continue;

            if (!AcceptRevision(r.TargetPeerId, r.Revision))
                continue;

            ApplyLocalRecord(r);
        }
    }

    internal void OnRemoteHolderStageTransition(ulong senderPeerId, StageType targetStage)
    {
        var api = MultiplayerApi.Instance;
        var local = api.LocalPlayer;
        if (local == null || targetStage == StageType.None)
            return;

        if (!_leashesByTarget.TryGetValue(local.PeerId, out var leash) ||
            leash.AnchorKind != LeashAnchorKind.Holder ||
            leash.HolderPeerId != senderPeerId)
        {
            return;
        }

        _pendingTeleport = new PendingHolderTeleport
        {
            HolderPeerId = senderPeerId,
            TargetStage = targetStage,
            HasWarpCoordinates = false,
            CreatedAtUnscaledTime = Time.unscaledTime,
        };

        if (api.LocalStage == targetStage)
            return;

        var transCtrl = InGameManager.Instance?.StageTransController;
        if (transCtrl == null)
            return;

        try
        {
            IsExecutingHolderTeleport = true;
            StageType fromStage = api.LocalStage != StageType.None ? api.LocalStage : StageType.Apart;
            transCtrl.TransStage(fromStage, targetStage, null, 0f, null);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[LeashManager] Failed to transition stage to follow holder: {ex}");
        }
        finally
        {
            IsExecutingHolderTeleport = false;
        }
    }

    internal void OnRemoteHolderWarpPosition(ulong senderPeerId, StageType stage, Vector3 pos, float rotY)
    {
        var api = MultiplayerApi.Instance;
        var local = api.LocalPlayer;
        if (local == null || stage == StageType.None)
            return;

        if (!_leashesByTarget.TryGetValue(local.PeerId, out var leash) ||
            leash.AnchorKind != LeashAnchorKind.Holder ||
            leash.HolderPeerId != senderPeerId)
        {
            return;
        }

        _pendingTeleport = new PendingHolderTeleport
        {
            HolderPeerId = senderPeerId,
            TargetStage = stage,
            HasWarpCoordinates = true,
            Position = pos,
            RotationY = rotY,
            CreatedAtUnscaledTime = Time.unscaledTime,
        };

        if (api.LocalStage == stage && PlayerController.Instance != null)
        {
            ApplyPendingWarp();
        }
        else if (api.LocalStage != stage && api.LocalStage != StageType.None)
        {
            var transCtrl = InGameManager.Instance?.StageTransController;
            if (transCtrl != null)
            {
                try
                {
                    IsExecutingHolderTeleport = true;
                    transCtrl.TransStage(api.LocalStage, stage, null, 0f, null);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"[LeashManager] Failed cross-stage catchup transition: {ex}");
                }
                finally
                {
                    IsExecutingHolderTeleport = false;
                }
            }
        }
    }

    private void ApplyPendingWarp()
    {
        if (_pendingTeleport == null || !_pendingTeleport.HasWarpCoordinates)
            return;

        var pc = PlayerController.Instance;
        if (pc == null || MultiplayerApi.Instance.LocalStage != _pendingTeleport.TargetStage)
            return;

        var teleport = _pendingTeleport;
        _pendingTeleport = null;

        try
        {
            IsExecutingHolderTeleport = true;

            var rot = Quaternion.Euler(0f, teleport.RotationY, 0f);
            Vector3 safePos = ResolveSafeArrivalPosition(teleport.Position, rot);
            pc.Warp(safePos, rot);

            // Propagate downstream to anyone chained under the local player
            OnLocalHolderArrivedOrWarped(teleport.TargetStage, safePos, teleport.RotationY);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[LeashManager] Failed to warp to holder position: {ex}");
        }
        finally
        {
            IsExecutingHolderTeleport = false;
        }
    }

    private IReadOnlyList<InteractMenuOption>? BuildPlayerInteractions(PlayerInteractionContext ctx)
    {
        if (GameStateFacade.IsAttachSomeHandcuffs())
            return null;

        ulong localPeerId = ctx.LocalPlayer.PeerId;
        ulong targetPeerId = ctx.Target.PeerId;
        if (targetPeerId == 0 || targetPeerId == localPeerId)
            return null;

        var options = new List<InteractMenuOption>(2);

        if (_leashesByTarget.TryGetValue(targetPeerId, out var existing))
        {
            if (existing.AnchorKind == LeashAnchorKind.Holder && existing.HolderPeerId == localPeerId)
            {
                options.Add(new InteractMenuOption("Unleash", () => DetachLeash(targetPeerId, DetachReason.Manual), priority: 20));
                if (PlayerFacade.Instance != null && PlayerFacade.Instance.CanPutHandcuffsToMap())
                    options.Add(new InteractMenuOption("Tie Leash to Wall", () => AttachToWall(targetPeerId), priority: 15));
            }
            else
            {
                options.Add(new InteractMenuOption("Grab Leash", () => GrabLeash(targetPeerId), priority: 20));
                options.Add(new InteractMenuOption("Unleash", () => DetachLeash(targetPeerId, DetachReason.Manual), priority: 15));
            }
        }
        else
        {
            options.Add(new InteractMenuOption("Attach Leash", () => AttachLeash(targetPeerId), priority: 10));
        }

        return options;
    }

    private void OnPlayerJoined(PlayerEventArgs e)
    {
        var local = MultiplayerApi.Instance.LocalPlayer;
        if (local == null || e.Player.IsLocal)
            return;

        // Share any leash where we are the target, or any wall leash when we're in the session
        var toSend = new List<LeashRecord>();
        foreach (var record in _leashesByTarget.Values)
        {
            if (record.TargetPeerId == local.PeerId ||
                (record.AnchorKind == LeashAnchorKind.Holder && record.HolderPeerId == local.PeerId) ||
                (record.AnchorKind == LeashAnchorKind.Wall && MultiplayerApi.Instance.IsHost))
            {
                toSend.Add(record);
            }
        }

        if (toSend.Count > 0)
            _sync.SendSnapshotToPeer(e.Player.PeerId, toSend);
    }

    private void OnPlayerLeft(PlayerLeftEventArgs e)
    {
        ulong leftPeerId = e.Player.PeerId;

        if (RemoveLocalRecord(leftPeerId))
            _highestRevisionByTarget.Remove(leftPeerId);

        var local = MultiplayerApi.Instance.LocalPlayer;
        var heldByLeft = GetHeldLeashes(leftPeerId);
        for (int i = 0; i < heldByLeft.Count; i++)
        {
            var r = heldByLeft[i];
            RemoveLocalRecord(r.TargetPeerId);
            if (local != null && r.TargetPeerId == local.PeerId)
            {
                _pendingTeleport = null;
                ShowToast($"{e.Player.Name} disconnected — leash released");
            }
        }
    }

    private void OnDisconnected(SessionDisconnectedEventArgs e)
    {
        _leashesByTarget.Clear();
        _highestRevisionByTarget.Clear();
        _pendingTeleport = null;
        IsExecutingHolderTeleport = false;
        LeashVisualManager.ClearAll();
    }

    private void OnLocalStageChanged(LocalStageChangedEventArgs e)
    {
        if (e.NewStage == StageType.None)
        {
            LeashVisualManager.ClearSceneVisuals();
            return;
        }

        LeashVisualManager.RefreshAll();

        var pc = PlayerController.Instance;
        if (pc != null)
        {
            if (_pendingTeleport != null && _pendingTeleport.HasWarpCoordinates && _pendingTeleport.TargetStage == e.NewStage)
                ApplyPendingWarp();

            // Notify anyone we are holding of our exact spawn coordinates in the new stage
            OnLocalHolderArrivedOrWarped(e.NewStage, pc.transform.position, pc.transform.eulerAngles.y);
        }
    }

    private void ApplyLocalRecord(LeashRecord record)
    {
        _leashesByTarget[record.TargetPeerId] = record.Clone();
        if (!_highestRevisionByTarget.TryGetValue(record.TargetPeerId, out ulong cur) || record.Revision > cur)
            _highestRevisionByTarget[record.TargetPeerId] = record.Revision;

        LeashVisualManager.RefreshAll();
    }

    private bool RemoveLocalRecord(ulong targetPeerId)
    {
        bool removed = _leashesByTarget.Remove(targetPeerId);
        if (removed)
            LeashVisualManager.RefreshAll();
        return removed;
    }

    private ulong NextRevisionFor(ulong targetPeerId)
    {
        ulong current = _highestRevisionByTarget.TryGetValue(targetPeerId, out ulong rev) ? rev : 0;
        ulong next = current + 1;
        _highestRevisionByTarget[targetPeerId] = next;
        return next;
    }

    private bool AcceptRevision(ulong targetPeerId, ulong revision)
    {
        if (_highestRevisionByTarget.TryGetValue(targetPeerId, out ulong current) && revision <= current)
            return false;

        _highestRevisionByTarget[targetPeerId] = revision;
        return true;
    }

    private bool WouldCreateCycle(ulong newHolderPeerId, ulong targetPeerId)
    {
        ulong cursor = newHolderPeerId;
        int guard = 0;
        while (cursor != 0 && guard++ < 64)
        {
            if (cursor == targetPeerId)
                return true;

            if (!_leashesByTarget.TryGetValue(cursor, out var parent) ||
                parent.AnchorKind != LeashAnchorKind.Holder)
            {
                break;
            }

            cursor = parent.HolderPeerId;
        }

        return false;
    }

    public static Vector3 ResolveSafeArrivalPosition(Vector3 holderPos, Quaternion holderRot)
    {
        Vector3 back = -(holderRot * Vector3.forward);
        back.y = 0f;
        if (back.sqrMagnitude < 0.001f)
            back = Vector3.back;
        back.Normalize();

        Vector3 origin = holderPos + Vector3.up * 0.9f;
        int mask = GetSolidLevelLayerMask();

        if (!Physics.Raycast(origin, back, out _, 0.85f, mask, QueryTriggerInteraction.Ignore))
        {
            Vector3 candidate = holderPos + back * 0.7f;
            if (Physics.Raycast(candidate + Vector3.up * 0.8f, Vector3.down, out var groundHit, 2.5f, mask, QueryTriggerInteraction.Ignore))
                return groundHit.point + Vector3.up * 0.05f;
            return candidate;
        }

        return holderPos;
    }

    private static bool TryResolveWallSurface(out Vector3 wallPos, out Vector3 wallNormal)
    {
        wallPos = Vector3.zero;
        wallNormal = Vector3.up;

        var pc = PlayerController.Instance;
        if (pc == null)
            return false;

        Vector3 origin = pc.transform.position + Vector3.up * 1.0f;
        int mask = GetSolidLevelLayerMask();

        float bestDist = float.MaxValue;
        bool found = false;

        Vector3 fwd = pc.transform.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.001f)
            fwd = Vector3.forward;
        fwd.Normalize();

        for (int i = 0; i < 8; i++)
        {
            float angle = i * 45f;
            Vector3 dir = Quaternion.Euler(0f, angle, 0f) * fwd;
            if (Physics.Raycast(origin, dir, out var hit, 1.5f, mask, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    wallNormal = hit.normal;
                    wallPos = hit.point + hit.normal * 0.04f;
                    found = true;
                }
            }
        }

        if (!found)
        {
            wallPos = origin;
            wallNormal = -fwd;
        }

        return true;
    }

    public static int GetSolidLevelLayerMask()
    {
        int ignoreMask = 0;
        ignoreMask |= 1 << LayerAccessor.PlayerLayer;
        ignoreMask |= 1 << LayerAccessor.NpcLayer;
        ignoreMask |= 1 << LayerAccessor.CameraVisible;
        ignoreMask |= 1 << LayerAccessor.PlayerBlocker;
        ignoreMask |= 1 << LayerAccessor.SpermBullet;
        ignoreMask |= 1 << LayerAccessor.SpermCollider;
        ignoreMask |= 1 << LayerAccessor.IgnorePeeParticle;
        ignoreMask |= 1 << LayerAccessor.CensorFaceCamera;
        return ~ignoreMask;
    }

    public static string ResolvePlayerName(ulong peerId)
    {
        if (peerId == 0)
            return "Wall";
        var p = MultiplayerApi.Instance.GetPlayer(peerId);
        return p != null ? p.Name : $"Peer {peerId}";
    }

    public static void ShowToast(string message)
    {
        try
        {
            MessagePanelView.AddMessage(message, MessagePanelView.MessageType.Log);
        }
        catch
        {
            Plugin.Log.LogInfo($"[Toast] {message}");
        }
    }
}
