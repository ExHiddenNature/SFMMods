using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.InteractMenuPanel;
using ExposureUnnoticed2.Scripts.Base;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Api.Internal;
using SFM.Multiplayer.Networking;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Manages sister-mod player interaction providers and drives the proximity [F] interact prompt
/// on nearby remote player puppets.
/// </summary>
public static class PlayerInteractionManager
{
    public const float InteractionRadius = 1.65f;

    private sealed class ProviderEntry
    {
        public readonly string Id;
        public readonly Func<PlayerInteractionContext, IReadOnlyList<InteractMenuOption>?> Provider;
        public readonly int Order;

        public ProviderEntry(string id, Func<PlayerInteractionContext, IReadOnlyList<InteractMenuOption>?> provider, int order)
        {
            Id = id;
            Provider = provider;
            Order = order;
        }
    }

    private sealed class RegistrationHandle : IDisposable
    {
        private readonly ProviderEntry _entry;
        private bool _disposed;

        public RegistrationHandle(ProviderEntry entry)
        {
            _entry = entry;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            UnregisterProvider(_entry);
        }
    }

    private static readonly List<ProviderEntry> _providers = new();
    private static int _nextOrder;

    private static InteractAreaController? _activeRegisteredController;
    private static ulong _activeRegisteredPeerId;

    public static bool HasAnyProviders => _providers.Count > 0;

    public static IDisposable RegisterProvider(
        string id,
        Func<PlayerInteractionContext, IReadOnlyList<InteractMenuOption>?> optionsProvider)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Interaction provider ID cannot be null or empty.", nameof(id));
        if (optionsProvider == null)
            throw new ArgumentNullException(nameof(optionsProvider));

        for (int i = 0; i < _providers.Count; i++)
        {
            if (string.Equals(_providers[i].Id, id, StringComparison.Ordinal))
                throw new InvalidOperationException($"Player interaction provider '{id}' is already registered.");
        }

        var entry = new ProviderEntry(id, optionsProvider, _nextOrder++);
        _providers.Add(entry);
        Plugin.Log.LogInfo($"[PlayerInteraction] Registered provider '{id}'");
        return new RegistrationHandle(entry);
    }

    private static void UnregisterProvider(ProviderEntry entry)
    {
        if (_providers.Remove(entry))
        {
            Plugin.Log.LogInfo($"[PlayerInteraction] Unregistered provider '{entry.Id}'");
            if (_providers.Count == 0)
                UnregisterActivePrompt();
        }
    }

    public static void AttachToPuppet(PuppetAvatarController avatar, NetworkPeer peer)
    {
        if (avatar == null || avatar.SafeGameObject == null)
            return;

        var existing = avatar.GetComponentInChildren<PuppetInteractMarker>(true);
        if (existing != null)
        {
            existing.PeerId = peer.PeerId;
            if (existing.Controller != null)
                existing.Controller.overrideInteractPanelText = peer.PlayerName;
            return;
        }

        var interactGo = new GameObject("_SFM_PlayerInteract");
        interactGo.transform.SetParent(avatar.transform, false);
        interactGo.transform.localPosition = Vector3.zero;
        interactGo.transform.localRotation = Quaternion.identity;

        var ringDummy = new GameObject("RingDummy");
        ringDummy.transform.SetParent(interactGo.transform, false);
        ringDummy.SetActive(false);

        var controller = interactGo.AddComponent<InteractAreaController>();
        controller.type = InteractType.HandcuffKey;
        controller.ringEffect = ringDummy;
        controller.Initialize((Action)(() => HandlePlayerInteract(peer.PeerId)), peer.PlayerName);

        var marker = interactGo.AddComponent<PuppetInteractMarker>();
        marker.PeerId = peer.PeerId;
        marker.Controller = controller;
    }

    public static void Update()
    {
        if (!NetworkManager.IsHandshakeComplete ||
            PlayerController.Instance == null ||
            NetworkManager.LocalStage == StageType.None ||
            _providers.Count == 0)
        {
            UnregisterActivePrompt();
            return;
        }

        Vector3 localPos = PlayerController.Instance.transform.position;
        StageType localStage = NetworkManager.LocalStage;
        float maxDistSq = InteractionRadius * InteractionRadius;

        ulong bestPeerId = 0;
        float bestDistSq = float.MaxValue;
        PuppetInteractMarker? bestMarker = null;
        string bestLabel = string.Empty;

        foreach (var (peerId, instance) in RemotePlayerManager.Instances)
        {
            if (!instance.IsAlive)
                continue;

            var go = instance.GameObject;
            if (go == null || !go.activeInHierarchy)
                continue;

            if (!NetworkManager.Peers.TryGetValue(peerId, out var peer) || peer.CurrentStage != localStage)
                continue;

            Vector3 delta = go.transform.position - localPos;
            float distSq = delta.sqrMagnitude;
            if (distSq > maxDistSq || distSq >= bestDistSq)
                continue;

            var marker = go.GetComponentInChildren<PuppetInteractMarker>(true);
            if (marker == null || marker.Controller == null)
                continue;

            if (!HasAvailableOptions(peerId))
                continue;

            bestPeerId = peerId;
            bestDistSq = distSq;
            bestMarker = marker;
            bestLabel = peer.PlayerName;
        }

        if (bestMarker == null || bestMarker.Controller == null)
        {
            UnregisterActivePrompt();
            return;
        }

        bestMarker.Controller.overrideInteractPanelText = bestLabel;
        bestMarker.Controller.position = bestMarker.transform.position;

        if (_activeRegisteredController != bestMarker.Controller || _activeRegisteredPeerId != bestPeerId)
        {
            UnregisterActivePrompt();
            _activeRegisteredController = bestMarker.Controller;
            _activeRegisteredPeerId = bestPeerId;
            InteractManager.Register(bestMarker.Controller.Type, bestMarker.Controller);
        }
    }

    public static void HandlePlayerInteract(ulong targetPeerId)
    {
        if (targetPeerId == 0 || !NetworkManager.IsHandshakeComplete)
            return;

        var options = CollectOptions(targetPeerId);
        if (options.Count == 0)
            return;

        OpenInteractMenu(options);
    }

    public static void OpenInteractMenu(IReadOnlyList<InteractMenuOption> options)
    {
        if (options == null || options.Count == 0)
            return;

        var models = new InteractMenuItemModel[options.Count];
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            models[i] = new InteractMenuItemModel
            {
                NameKey = opt.Label,
                OnClick = (Action)(() => opt.OnSelect.Invoke()),
            };
        }

        BackpackManager.OpenInteractSelector(models);
    }

    private static bool HasAvailableOptions(ulong targetPeerId)
    {
        var api = MultiplayerApiImpl.Instance;
        var local = api.LocalPlayer;
        var target = api.GetPlayer(targetPeerId);
        if (local == null || target == null)
            return false;

        var ctx = new PlayerInteractionContext(target, local);
        for (int i = 0; i < _providers.Count; i++)
        {
            try
            {
                var provided = _providers[i].Provider(ctx);
                if (provided == null)
                    continue;

                for (int j = 0; j < provided.Count; j++)
                {
                    if (provided[j] != null && !string.IsNullOrWhiteSpace(provided[j].Label))
                        return true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[PlayerInteraction] Error evaluating provider '{_providers[i].Id}': {ex}");
            }
        }

        return false;
    }

    private static List<InteractMenuOption> CollectOptions(ulong targetPeerId)
    {
        var collected = new List<(InteractMenuOption Option, int ProviderOrder, int Index)>();

        var api = MultiplayerApiImpl.Instance;
        var local = api.LocalPlayer;
        var target = api.GetPlayer(targetPeerId);
        if (local == null || target == null)
            return new List<InteractMenuOption>();

        var ctx = new PlayerInteractionContext(target, local);
        for (int i = 0; i < _providers.Count; i++)
        {
            var entry = _providers[i];
            try
            {
                var provided = entry.Provider(ctx);
                if (provided == null)
                    continue;

                for (int j = 0; j < provided.Count; j++)
                {
                    var opt = provided[j];
                    if (opt != null && !string.IsNullOrWhiteSpace(opt.Label))
                        collected.Add((opt, entry.Order, j));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[PlayerInteraction] Error collecting options from '{entry.Id}': {ex}");
            }
        }

        collected.Sort((a, b) =>
        {
            int prio = b.Option.Priority.CompareTo(a.Option.Priority);
            if (prio != 0)
                return prio;

            int order = a.ProviderOrder.CompareTo(b.ProviderOrder);
            if (order != 0)
                return order;

            return a.Index.CompareTo(b.Index);
        });

        var result = new List<InteractMenuOption>(collected.Count);
        for (int i = 0; i < collected.Count; i++)
            result.Add(collected[i].Option);

        return result;
    }

    public static void OnControllerDisabled(InteractAreaController controller)
    {
        if (_activeRegisteredController == controller)
            UnregisterActivePrompt();
    }

    public static void UnregisterActivePrompt()
    {
        if (_activeRegisteredController == null)
        {
            _activeRegisteredPeerId = 0;
            return;
        }

        try
        {
            InteractManager.Unregister(_activeRegisteredController.Type, _activeRegisteredController);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[PlayerInteraction] Error unregistering prompt: {ex.Message}");
        }

        _activeRegisteredController = null;
        _activeRegisteredPeerId = 0;
    }

    public static void ClearAll()
    {
        UnregisterActivePrompt();
    }
}
