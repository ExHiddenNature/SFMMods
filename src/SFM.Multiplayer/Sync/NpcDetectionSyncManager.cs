using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Camera;
using ExposureUnnoticed2.Object3D.NPC.Script;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.MissionFailedPanel;
using ExposureUnnoticed2.Scripts.InGame;
using ExposureUnnoticed2.Scripts.Sound;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Handles distributed per-peer detection and NPC reactions (LookAt arbitration,
/// TurnAround, BumpStagger, FoundStranger) alongside isolated per-player caught recovery.
/// </summary>
public static class NpcDetectionSyncManager
{
    private struct RemoteReactionState
    {
        public float Strangeness;
        public float ExpiryTime;
        public Vector3 TargetPosition;
    }

    private struct BroadcastLookAtState
    {
        public bool IsActive;
        public ulong TargetPeerId;
        public byte Layer;
        public float NextSendTime;
    }

    private struct LocalSentLookAtState
    {
        public bool IsActive;
        public float LastStrangeness;
        public float NextSendTime;
    }

    private const float LookAtRequestInterval = 0.14f;
    private const float LookAtBroadcastInterval = 0.12f;
    private const float LookAtRequestTtl = 0.45f;
    private const float TurnAroundCooldown = 1.25f;

    // Stage Owner tracking: NetId -> (PeerId -> remote reaction state)
    private static readonly Dictionary<int, Dictionary<ulong, RemoteReactionState>> _remoteLookAtRequests = new();
    private static readonly Dictionary<int, BroadcastLookAtState> _lastBroadcastLookAt = new();
    private static readonly Dictionary<int, (ulong PeerId, float Until)> _foundStrangerTarget = new();
    private static readonly Dictionary<int, float> _turnAroundCooldowns = new();

    // Non-owner tracking + fallback LookAt target GameObjects
    private static readonly Dictionary<int, LocalSentLookAtState> _localSentLookAt = new();
    private static readonly Dictionary<int, Transform> _fallbackLookAtTargets = new();
    private static readonly HashSet<IntPtr> _localFoundStrangerNpcs = new();

    public static bool IsSuppressingLocalCatch { get; private set; }
    public static bool IsApplyingRemoteLookAt { get; private set; }
    public static Vector3? ForcedTurnAroundTargetPos { get; private set; }

    public static void MarkLocalFoundStranger(NpcController? npc)
    {
        if (npc != null && npc.Pointer != IntPtr.Zero)
            _localFoundStrangerNpcs.Add(npc.Pointer);
    }

    public static void UnmarkLocalFoundStranger(NpcController? npc)
    {
        if (npc != null && npc.Pointer != IntPtr.Zero)
            _localFoundStrangerNpcs.Remove(npc.Pointer);
    }

    public static bool ConsumeLocalFoundStranger(NpcController? npc)
    {
        if (npc == null || npc.Pointer == IntPtr.Zero)
            return false;

        return _localFoundStrangerNpcs.Remove(npc.Pointer);
    }

    public static void ClearLocalFoundStrangerNpcs()
    {
        _localFoundStrangerNpcs.Clear();
    }

    public static void ClearStageState()
    {
        _remoteLookAtRequests.Clear();
        _lastBroadcastLookAt.Clear();
        _foundStrangerTarget.Clear();
        _turnAroundCooldowns.Clear();
        _localSentLookAt.Clear();
        _localFoundStrangerNpcs.Clear();

        foreach (var tr in _fallbackLookAtTargets.Values)
        {
            if (tr != null)
                UnityEngine.Object.Destroy(tr.gameObject);
        }
        _fallbackLookAtTargets.Clear();

        IsSuppressingLocalCatch = false;
        ForcedTurnAroundTargetPos = null;
    }

    public static void OnNpcRemoved(int netId)
    {
        _remoteLookAtRequests.Remove(netId);
        _lastBroadcastLookAt.Remove(netId);
        _foundStrangerTarget.Remove(netId);
        _turnAroundCooldowns.Remove(netId);
        _localSentLookAt.Remove(netId);

        if (_fallbackLookAtTargets.TryGetValue(netId, out var tr))
        {
            if (tr != null)
                UnityEngine.Object.Destroy(tr.gameObject);
            _fallbackLookAtTargets.Remove(netId);
        }
    }

    public static void UpdateStageOwner()
    {
        float now = Time.unscaledTime;
        var npcMgr = NpcManager.Instance;
        if (npcMgr?.ExistNpcList == null)
            return;

        for (int i = 0; i < npcMgr.ExistNpcList.Count; i++)
        {
            var npc = npcMgr.ExistNpcList[i];
            if (npc == null || !npc.IsAlive)
                continue;
            if (!NpcSyncManager.TryGetNetId(npc, out int netId))
                continue;

            ArbitrateAndSyncLookAt(npc, netId, now);
        }
    }

    public static void UpdateNonOwner()
    {
        float now = Time.unscaledTime;
        var npcMgr = NpcManager.Instance;
        if (npcMgr?.ExistNpcList == null)
            return;

        for (int i = 0; i < npcMgr.ExistNpcList.Count; i++)
        {
            var npc = npcMgr.ExistNpcList[i];
            if (npc == null || !npc.IsAlive)
                continue;
            if (!NpcSyncManager.TryGetNetId(npc, out int netId))
                continue;

            var nca = npc.Nca;
            var sm = nca?.StateModel;
            var strangenessMgr = nca?.StrangenessManager;
            if (sm == null || strangenessMgr?.Strangeness == null)
                continue;

            float val = strangenessMgr.Strangeness.val;
            bool shouldLook = val >= sm.StrangeLookAt && !sm.IsSkipUpdateStrangeness;

            _localSentLookAt.TryGetValue(netId, out var sent);
            bool edgeChanged = sent.IsActive != shouldLook;
            bool significantDelta = shouldLook && Math.Abs(val - sent.LastStrangeness) >= 0.08f && now >= sent.NextSendTime;

            if (edgeChanged || (shouldLook && now >= sent.NextSendTime && (significantDelta || !sent.IsActive)))
            {
                _localSentLookAt[netId] = new LocalSentLookAtState
                {
                    IsActive = shouldLook,
                    LastStrangeness = val,
                    NextSendTime = now + LookAtRequestInterval,
                };

                SendReactionRequest(
                    netId,
                    NpcReactionKind.LookAt,
                    strangeness: shouldLook ? val : 0f,
                    bumpX: 0f,
                    bumpY: 0f,
                    isFromFront: false,
                    targetPos: GetLocalHeadPosition());
            }
        }
    }

    public static void SendTurnAroundRequest(NpcController npc)
    {
        if (!NpcSyncManager.TryGetNetId(npc, out int netId))
            return;

        float now = Time.unscaledTime;
        if (_turnAroundCooldowns.TryGetValue(netId, out float nextAllowed) && now < nextAllowed)
            return;
        _turnAroundCooldowns[netId] = now + TurnAroundCooldown;

        var playerPos = PlayerController.Instance != null ? PlayerController.Instance.transform.position : Vector3.zero;
        SendReactionRequest(netId, NpcReactionKind.TurnAround, 0f, 0f, 0f, false, playerPos);
    }

    public static void SendBumpStaggerRequest(NpcController npc, Vector3 bumpDir)
    {
        if (!NpcSyncManager.TryGetNetId(npc, out int netId))
            return;

        var playerPos = PlayerController.Instance != null ? PlayerController.Instance.transform.position : Vector3.zero;
        SendReactionRequest(netId, NpcReactionKind.BumpStagger, 0.5f, bumpDir.x, bumpDir.z, true, playerPos);
    }

    public static void SendFoundStrangerRequest(NpcController npc)
    {
        if (!NpcSyncManager.TryGetNetId(npc, out int netId))
            return;

        var playerPos = PlayerController.Instance != null ? PlayerController.Instance.transform.position : Vector3.zero;
        SendReactionRequest(netId, NpcReactionKind.FoundStranger, 1f, 0f, 0f, true, playerPos);
    }

    public static void OnLocalGameOver()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        int netId = 0;
        var foundNpc = PlayerController.Instance?.Pca?.PlayerBaretaState?.FoundNpc;
        if (foundNpc != null)
            NpcSyncManager.TryGetNetId(foundNpc, out netId);

        var stage = StageOwnershipManager.CurrentStage;
        Plugin.Log.LogInfo($"[NpcDetection] Local player caught in stage {stage} by NPC {netId}; relinquishing stage ownership");

        if (NetworkManager.IsHost)
            StageOwnershipManager.HostRelinquishStageOwnership(NetworkManager.LocalPeerId, stage);

        new PacketNpcCaughtNotify
        {
            PeerId = NetworkManager.LocalPeerId,
            Stage = stage,
            NetId = netId,
            IsCleared = false,
        }.Send();
    }

    public static bool RecoverLocalPlayerToApart(MissionFailedPanelView panel)
    {
        var inGame = InGameManager.Instance;
        var player = PlayerController.Instance;
        if (inGame == null || inGame.StageTransController == null || player == null)
            return false;

        try
        {
            ClearLocalFoundStrangerNpcs();
            ResetGameOverControllerState();

            DroppedItemManager.Instance?.CollectAll();
            TemporaryInGameState.IsCollectDropItem = true;

            try
            {
                UiSoundPlayer.Instance?.FadeStop(0.5f);
            }
            catch
            {
                // Ignore optional audio helper mismatches cleanly
            }

            // Use Residence -> Apart portal metadata so StageController.GetSpawnPoint resolves cleanly
            inGame.StageTransController.LastPortalId = 0;

            Action onPureBlack = () =>
            {
                try
                {
                    ClearLocalFoundStrangerNpcs();
                    ResetGameOverControllerState();

                    if (inGame.TempInGameState != null)
                        inGame.TempInGameState.IsGameOver = false;

                    var gameData = GameState.GameStateData;
                    if (gameData != null)
                    {
                        if (gameData.PlayerLife <= 0)
                            gameData.PlayerLife = Math.Max(gameData.PlayerMaxLife, 1);
                        if (gameData.PlayerMental <= 0f)
                            gameData.PlayerMental = 100f;
                    }

                    ResetLocalPlayerAfterGameOver(player);

                    if (panel != null && panel.gameObject != null)
                        UnityEngine.Object.Destroy(panel.gameObject);

                    if (NetworkManager.IsConnected && NetworkManager.IsHandshakeComplete)
                    {
                        new PacketNpcCaughtNotify
                        {
                            PeerId = NetworkManager.LocalPeerId,
                            Stage = StageType.Apart,
                            NetId = 0,
                            IsCleared = true,
                        }.Send();
                    }
                }
                catch (Exception innerEx)
                {
                    Plugin.Log.LogError($"[NpcDetection] Error resetting caught state: {innerEx}");
                }
            };

            Action onStartFadeIn = () =>
            {
                try
                {
                    ResetGameOverControllerState();
                    WarpToApartSpawnPoint(inGame, player);
                    ResetLocalPlayerAfterGameOver(player);
                    UnityEngine.Object.FindObjectOfType<TPCameraController>()?.ResetToPlayerDirect();
                }
                catch (Exception fadeEx)
                {
                    Plugin.Log.LogError($"[NpcDetection] Error finalizing Apart spawn recovery: {fadeEx}");
                }
            };

            inGame.StageTransController.TransStage(
                StageType.Residence,
                StageType.Apart,
                onStartFadeIn,
                0.15f,
                onPureBlack);

            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NpcDetection] Failed recovering player to Apart: {ex}");
            return false;
        }
    }

    private static void ResetGameOverControllerState()
    {
        var gameOver = UnityEngine.Object.FindObjectOfType<GameOverController>();
        if (gameOver == null)
            return;

        gameOver.currentState = 0;
        gameOver.blend1 = 0f;
        if (gameOver.animator != null)
        {
            gameOver.animator.Rebind();
            gameOver.animator.Update(0f);
        }
    }

    private static void ResetLocalPlayerAfterGameOver(PlayerController player)
    {
        var pca = player.Pca;
        if (pca != null)
        {
            if (pca.PlayerBaretaState != null)
                pca.PlayerBaretaState.FoundNpc = null;

            if (pca.PlayerState != null)
                pca.PlayerState.TransAction = (ActionType)(-1);

            if (pca.PlayerAction != null)
            {
                pca.PlayerAction.IsAlreadyChangeActionThisFrame = false;
                pca.PlayerAction.ChangeAction((ActionType)(-1));
            }

            pca.LookAtController?.DisableAll();
            pca.PlayerAnimationManager?.SetStrafe(false, false, 0f, 0f);
            pca.PlayerAnimationManager?.SetBareta(false);
            pca.PlayerAnimationManager?.SetBaretaFace(false);

            if (pca.Animator != null)
            {
                pca.Animator.speed = 1f;
                pca.Animator.Rebind();
                pca.Animator.Update(0f);
            }
        }

        player.ChangeState(PlayerStateModel.PlayerState.Idle);
    }

    private static void WarpToApartSpawnPoint(InGameManager inGame, PlayerController player)
    {
        var portals = inGame.CurrentStageController?.PortalManager?.Portals;
        if (portals == null || portals.Length == 0)
            return;

        Transform? fallbackSpawn = null;
        for (int i = 0; i < portals.Length; i++)
        {
            var portal = portals[i];
            if (portal == null || portal.SpawnPoint == null)
                continue;

            if (portal.stageType == StageType.Residence)
            {
                player.Warp(portal.SpawnPoint.position, portal.SpawnPoint.rotation);
                return;
            }

            fallbackSpawn ??= portal.SpawnPoint;
        }

        if (fallbackSpawn != null)
            player.Warp(fallbackSpawn.position, fallbackSpawn.rotation);
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcReactionRequest(ulong senderPeerId, PacketNpcReactionRequest packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (!StageOwnershipManager.IsLocalStageOwner)
            return;
        if (!NpcSyncManager.TryGetNpc(packet.NetId, out var npc) || npc == null)
            return;

        ulong requester = packet.SenderPeerId != 0 ? packet.SenderPeerId : senderPeerId;
        if (requester == NetworkManager.LocalPeerId)
            return;

        switch (packet.Kind)
        {
            case NpcReactionKind.LookAt:
                if (!_remoteLookAtRequests.TryGetValue(packet.NetId, out var byPeer))
                {
                    byPeer = new Dictionary<ulong, RemoteReactionState>();
                    _remoteLookAtRequests[packet.NetId] = byPeer;
                }
                if (packet.Strangeness <= 0.001f)
                {
                    byPeer.Remove(requester);
                }
                else
                {
                    byPeer[requester] = new RemoteReactionState
                    {
                        Strangeness = packet.Strangeness,
                        ExpiryTime = Time.unscaledTime + LookAtRequestTtl,
                        TargetPosition = packet.TargetPosition,
                    };
                }
                break;

            case NpcReactionKind.TurnAround:
            {
                float now = Time.unscaledTime;
                if (_turnAroundCooldowns.TryGetValue(packet.NetId, out float nextAllowed) && now < nextAllowed)
                    return;
                _turnAroundCooldowns[packet.NetId] = now + TurnAroundCooldown;

                ForcedTurnAroundTargetPos = packet.TargetPosition;
                try
                {
                    npc.ChangeState(NpcStateModel.State.TurnAround);
                }
                finally
                {
                    ForcedTurnAroundTargetPos = null;
                }
                break;
            }

            case NpcReactionKind.BumpStagger:
            {
                var sm = npc.Nca?.StateModel;
                if (sm == null || sm.CurrentState == NpcStateModel.State.Stagger || sm.CurrentState == NpcStateModel.State.FoundStranger)
                    return;

                var dir = new Vector3(packet.BumpX, 0f, packet.BumpY);
                npc.Nca?.NpcAnimationManager?.SetStagger(dir);
                npc.ChangeState(NpcStateModel.State.Stagger);
                NpcSyncManager.OnNpcStaggerTriggered(npc, dir);
                break;
            }

            case NpcReactionKind.FoundStranger:
            {
                _foundStrangerTarget[packet.NetId] = (requester, Time.unscaledTime + 3.2f);
                UnmarkLocalFoundStranger(npc);
                var sm = npc.Nca?.StateModel;
                if (sm != null && sm.CurrentState != NpcStateModel.State.FoundStranger)
                {
                    IsSuppressingLocalCatch = true;
                    try
                    {
                        npc.ChangeState(NpcStateModel.State.FoundStranger);
                        sm.IsAlreadyFoundStranger = true;
                    }
                    finally
                    {
                        IsSuppressingLocalCatch = false;
                    }
                }
                break;
            }
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcLookAtSync(ulong senderPeerId, PacketNpcLookAtSync packet)
    {
        if (!StageOwnershipManager.IsValidStagePacket(packet.Stage, packet.Epoch))
            return;
        if (StageOwnershipManager.IsLocalStageOwner)
            return;
        if (!NpcSyncManager.TryGetNpc(packet.NetId, out var npc) || npc == null)
            return;

        var lookAt = npc.Nca?.LookAtController;
        if (lookAt == null)
            return;

        var layer = (LookAtController.LookAtLayer)packet.LookAtLayer;
        IsApplyingRemoteLookAt = true;
        try
        {
            if (!packet.IsActive)
            {
                lookAt.DisableLookAt(LookAtController.LookAtLayer.NpcLookPlayer);
                lookAt.DisableLookAt(LookAtController.LookAtLayer.FoundStranger);
                return;
            }

            Transform? target = ResolveTargetTransform(packet.NetId, packet.LookAtTargetPeerId, packet.FallbackWorldPos);
            if (target != null)
                lookAt.EnableLookAt(layer, target, isForceTarget: true);
        }
        finally
        {
            IsApplyingRemoteLookAt = false;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketNpcCaughtNotify(ulong senderPeerId, PacketNpcCaughtNotify packet)
    {
        if (!packet.IsCleared && NetworkManager.IsHost && packet.PeerId != 0)
            StageOwnershipManager.HostRelinquishStageOwnership(packet.PeerId, packet.Stage);

        Plugin.Log.LogInfo($"[NpcDetection] Peer {packet.PeerId} caught notify (stage={packet.Stage}, cleared={packet.IsCleared})");
    }

    private static void ArbitrateAndSyncLookAt(NpcController npc, int netId, float now)
    {
        var nca = npc.Nca;
        var sm = nca?.StateModel;
        var lookAt = nca?.LookAtController;
        if (sm == null || lookAt == null)
            return;

        ulong chosenPeer = 0;
        float bestStrangeness = 0f;
        byte chosenLayer = (byte)LookAtController.LookAtLayer.NpcLookPlayer;
        Vector3 fallbackPos = Vector3.zero;
        bool isActive = false;

        if (sm.CurrentState == NpcStateModel.State.FoundStranger)
        {
            chosenLayer = (byte)LookAtController.LookAtLayer.FoundStranger;
            if (_foundStrangerTarget.TryGetValue(netId, out var caught) && now <= caught.Until)
            {
                chosenPeer = caught.PeerId;
                isActive = true;
                var tr = ResolveTargetTransform(netId, chosenPeer, GetFallbackPeerPos(chosenPeer));
                if (tr != null)
                {
                    fallbackPos = tr.position;
                    lookAt.EnableLookAt(LookAtController.LookAtLayer.FoundStranger, tr, isForceTarget: true);
                }
            }
            else if (nca?.StrangenessManager?.Strangeness != null && nca.StrangenessManager.Strangeness.val >= 1.0f)
            {
                chosenPeer = NetworkManager.LocalPeerId;
                fallbackPos = GetLocalHeadPosition();
                isActive = true;
            }
        }
        else
        {
            // Local owner player candidate
            float localVal = nca?.StrangenessManager?.Strangeness != null ? nca.StrangenessManager.Strangeness.val : 0f;
            if (localVal >= sm.StrangeLookAt && !sm.IsSkipUpdateStrangeness)
            {
                chosenPeer = NetworkManager.LocalPeerId;
                bestStrangeness = localVal;
                fallbackPos = GetLocalHeadPosition();
                isActive = true;
            }

            // Remote peer candidates
            if (_remoteLookAtRequests.TryGetValue(netId, out var remoteMap) && remoteMap.Count > 0)
            {
                List<ulong>? expired = null;
                foreach (var kv in remoteMap)
                {
                    if (now > kv.Value.ExpiryTime)
                    {
                        expired ??= new List<ulong>();
                        expired.Add(kv.Key);
                        continue;
                    }

                    if (kv.Value.Strangeness >= sm.StrangeLookAt && kv.Value.Strangeness > bestStrangeness)
                    {
                        bestStrangeness = kv.Value.Strangeness;
                        chosenPeer = kv.Key;
                        fallbackPos = kv.Value.TargetPosition;
                        isActive = true;
                    }
                }

                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                        remoteMap.Remove(expired[i]);
                }
            }

            // If a remote peer won LookAt arbitration, override local LookAtController so Stage Owner sees the NPC look at them too
            if (isActive && chosenPeer != 0 && chosenPeer != NetworkManager.LocalPeerId)
            {
                var tr = ResolveTargetTransform(netId, chosenPeer, fallbackPos);
                if (tr != null)
                {
                    fallbackPos = tr.position;
                    lookAt.EnableLookAt(LookAtController.LookAtLayer.NpcLookPlayer, tr, isForceTarget: true);
                }
            }
            else if (!isActive && lookAt.IsEnable(LookAtController.LookAtLayer.NpcLookPlayer))
            {
                // Ensure remote stale override clears cleanly if nobody is triggering it
                lookAt.DisableLookAt(LookAtController.LookAtLayer.NpcLookPlayer);
            }
        }

        _lastBroadcastLookAt.TryGetValue(netId, out var prev);
        bool changed = prev.IsActive != isActive || prev.TargetPeerId != chosenPeer || prev.Layer != chosenLayer;
        if (changed || (isActive && now >= prev.NextSendTime))
        {
            _lastBroadcastLookAt[netId] = new BroadcastLookAtState
            {
                IsActive = isActive,
                TargetPeerId = chosenPeer,
                Layer = chosenLayer,
                NextSendTime = now + LookAtBroadcastInterval,
            };

            new PacketNpcLookAtSync
            {
                Stage = StageOwnershipManager.CurrentStage,
                Epoch = StageOwnershipManager.CurrentEpoch,
                NetId = netId,
                IsActive = isActive,
                LookAtTargetPeerId = chosenPeer,
                FallbackWorldPos = fallbackPos,
                LookAtLayer = chosenLayer,
            }.Send();
        }
    }

    private static Transform? ResolveTargetTransform(int netId, ulong targetPeerId, Vector3 fallbackWorldPos)
    {
        if (targetPeerId == NetworkManager.LocalPeerId)
        {
            var local = PlayerController.Instance;
            if (local != null)
                return local.FaceCameraTarget ?? local.StrangeSightPoint ?? local.transform;
        }
        else if (targetPeerId != 0 && RemotePlayerManager.Instances.TryGetValue(targetPeerId, out var remote) && remote.IsAlive)
        {
            return remote.Pca?.LookAtController?.Head
                ?? remote.Player?.FaceCameraTarget
                ?? remote.GameObject?.transform;
        }

        if (!_fallbackLookAtTargets.TryGetValue(netId, out var proxy) || proxy == null)
        {
            var go = new GameObject($"SFM_NpcLookTarget_{netId}");
            proxy = go.transform;
            _fallbackLookAtTargets[netId] = proxy;
        }

        proxy.position = fallbackWorldPos;
        return proxy;
    }

    private static Vector3 GetLocalHeadPosition()
    {
        var local = PlayerController.Instance;
        if (local == null)
            return Vector3.zero;
        var head = local.FaceCameraTarget ?? local.StrangeSightPoint ?? local.transform;
        return head.position;
    }

    private static Vector3 GetFallbackPeerPos(ulong peerId)
    {
        if (RemotePlayerManager.Instances.TryGetValue(peerId, out var remote) && remote.IsAlive && remote.GameObject != null)
            return remote.GameObject.transform.position + Vector3.up * 1.5f;
        return Vector3.zero;
    }

    private static void SendReactionRequest(
        int netId,
        NpcReactionKind kind,
        float strangeness,
        float bumpX,
        float bumpY,
        bool isFromFront,
        Vector3 targetPos)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        ulong ownerPeer = StageOwnershipManager.CurrentOwnerPeerId;
        if (ownerPeer == 0 || ownerPeer == NetworkManager.LocalPeerId)
            return;

        new PacketNpcReactionRequest
        {
            Stage = StageOwnershipManager.CurrentStage,
            TargetPeerId = ownerPeer,
            Epoch = StageOwnershipManager.CurrentEpoch,
            NetId = netId,
            Kind = kind,
            Strangeness = strangeness,
            BumpX = bumpX,
            BumpY = bumpY,
            IsFromFront = isFromFront,
            TargetPosition = targetPos,
        }.Send();
    }
}
