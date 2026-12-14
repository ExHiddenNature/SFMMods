using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Action;
using ExposureUnnoticed2.Master.AdultGoods;
using ExposureUnnoticed2.Master.Clothes;
using ExposureUnnoticed2.Master.Item;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.AdultGoods;
using ExposureUnnoticed2.Object3D.IngameManager;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.ObjectUI.ChooseDildoPanelView;
using ExposureUnnoticed2.ObjectUI.InGame.MessagePanel;
using ExposureUnnoticed2.ObjectUI.InteractMenuPanel;
using ExposureUnnoticed2.ObjectUI.InventoryPanel;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Attributes;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

public static class BackpackManager
{
    public sealed class BackpackItemEntry
    {
        public ulong OwnerPeerId;
        public string OwnerName = string.Empty;
        public DroppedItemManager.DropItemType OwnerItemType;
        public RemoteHoldMode HoldMode;
        public WearableSlot Slot;
        public string CustomWearableId = string.Empty;

        public string GetDisplayName()
        {
            string resolvedOwner = ResolvePeerName(OwnerPeerId, OwnerName);
            string itemLabel = GetItemLabel(OwnerItemType, Slot, CustomWearableId);
            return $"{resolvedOwner}'s {itemLabel}";
        }
    }

    public sealed class PendingPickupRequest
    {
        public ulong OwnerPeerId;
        public DroppedItemManager.DropItemType OwnerItemType;
        public RemoteHoldMode HoldMode;
        public WearableSlot Slot;
        public string CustomWearableId = string.Empty;
        public bool IsOwnReturnedItem;
    }

    public sealed class PendingDropRequest
    {
        public ulong OwnerPeerId;
        public DroppedItemManager.DropItemType OwnerItemType;
        public WearableSlot Slot;
        public string CustomWearableId = string.Empty;
        public bool RemoveFromBackpack;
        public bool UnequipWornSlot;
    }

    public sealed class DildoSourceSelection
    {
        public bool IsLocal;
        public ulong OwnerPeerId;
        public DroppedItemManager.DropItemType OwnerItemType;
    }

    public sealed class PendingDeviceSwitch
    {
        public ulong TargetPeerId;
        public RemoteDeviceKind DeviceKind;
    }

    // Stored non-worn items held by local player from other peers
    private static readonly List<BackpackItemEntry> _localBackpack = new();

    // Worn remote wearables held on local player (per slot, never mixed with own saved ClothesDict)
    private static readonly Dictionary<WearableSlot, BackpackItemEntry> _localWornWearables = new();

    // Authoritative session ledger mapping (OwnerPeerId, OwnerItemType) -> current holder state
    private static readonly Dictionary<(ulong OwnerPeerId, DroppedItemManager.DropItemType ItemType), BorrowedItemInfo> _networkLedger = new();

    // Guard to avoid re-sending drop/remove packets during synthetic return operations
    internal static bool SuppressNextLocalDropSync { get; set; }
    internal static bool SuppressNextLocalPickClothesBroadcast { get; set; }
    internal static bool SuppressNextCollect { get; set; }
    internal static bool IsCustomInteractMenuOpen { get; set; }

    public static PendingPickupRequest? PendingPickup { get; set; }
    public static PendingDropRequest? PendingDrop { get; set; }
    public static DildoSourceSelection? PendingDildoSource { get; set; }
    public static PendingDeviceSwitch? PendingDeviceToggle { get; set; }

    public static IReadOnlyList<BackpackItemEntry> LocalBackpack => _localBackpack;
    public static IReadOnlyDictionary<WearableSlot, BackpackItemEntry> LocalWornWearables => _localWornWearables;

    public static event Action? OnBackpackChanged;

    public static bool TryGetWornRemoteWearable(WearableSlot slot, out BackpackItemEntry? entry)
        => _localWornWearables.TryGetValue(slot, out entry);

    public static void ClearAll()
    {
        _localBackpack.Clear();
        _localWornWearables.Clear();
        _networkLedger.Clear();
        PendingPickup = null;
        PendingDrop = null;
        PendingDildoSource = null;
        PendingDeviceToggle = null;
        SuppressNextLocalDropSync = false;
        SuppressNextLocalPickClothesBroadcast = false;
        SuppressNextCollect = false;
        IsCustomInteractMenuOpen = false;
        NotifyChanged();
    }

    public static string ResolvePeerName(ulong peerId, string? fallback = null)
    {
        if (peerId == NetworkManager.LocalPeerId && peerId != 0)
            return NetworkManager.LocalPlayerName;

        if (NetworkManager.Peers.TryGetValue(peerId, out var peer) && !string.IsNullOrEmpty(peer.PlayerName))
            return peer.PlayerName;

        if (!string.IsNullOrEmpty(fallback))
            return fallback;

        return $"Player {peerId}";
    }

    public static void ShowLogToast(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;

        try
        {
            if (MessagePanelView.Instance == null)
                return;

            MessagePanelView.AddMessage(message, MessagePanelView.MessageType.Log);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[BackpackManager] Failed showing log toast '{message}': {ex.Message}");
        }
    }

    public static void ShowCautionToast(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;

        try
        {
            if (MessagePanelView.Instance == null)
                return;

            MessagePanelView.AddMessage(message, MessagePanelView.MessageType.Caution);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[BackpackManager] Failed showing caution toast '{message}': {ex.Message}");
        }
    }

    public static bool IsToyType(DroppedItemManager.DropItemType type) => (int)type >= 10000;

    public static bool IsKeyType(DroppedItemManager.DropItemType type) => type == DroppedItemManager.DropItemType.HandcuffKey;

    public static bool IsRemoteType(DroppedItemManager.DropItemType type) => type == DroppedItemManager.DropItemType.VibeRemocon;

    public static WearableSlot ClassifyWearableSlot(
        DroppedItemManager.DropItemType type,
        ExposureUnnoticed2.Scripts.Base.InteractType interactType = ExposureUnnoticed2.Scripts.Base.InteractType.None)
    {
        switch (type)
        {
            case DroppedItemManager.DropItemType.Coat:
            case DroppedItemManager.DropItemType.Hoodie:
                return WearableSlot.Outer;
            case DroppedItemManager.DropItemType.Pants:
                return WearableSlot.Bottom;
            case DroppedItemManager.DropItemType.Bra:
                return WearableSlot.Top;
        }

        if (interactType == ExposureUnnoticed2.Scripts.Base.InteractType.DroppedClothes)
            return WearableSlot.Outer;
        if (interactType == ExposureUnnoticed2.Scripts.Base.InteractType.Underwear)
            return WearableSlot.Custom;

        int id = (int)type;
        if (id >= 0 && type != DroppedItemManager.DropItemType.Basket && !IsKeyType(type) && !IsRemoteType(type) && !IsToyType(type))
            return WearableSlot.Custom;

        return WearableSlot.None;
    }

    public static bool IsWearableType(
        DroppedItemManager.DropItemType type,
        ExposureUnnoticed2.Scripts.Base.InteractType interactType = ExposureUnnoticed2.Scripts.Base.InteractType.None)
        => ClassifyWearableSlot(type, interactType) != WearableSlot.None;

    public static string GetItemLabel(
        DroppedItemManager.DropItemType type,
        WearableSlot slot = WearableSlot.None,
        string customWearableId = "")
    {
        if (!string.IsNullOrEmpty(customWearableId))
            return customWearableId;

        if ((int)type >= 10100)
            return "Wall Dildo";
        if ((int)type >= 10000)
            return "Dildo";

        return type switch
        {
            DroppedItemManager.DropItemType.Coat => "Coat",
            DroppedItemManager.DropItemType.Hoodie => "Hoodie",
            DroppedItemManager.DropItemType.Pants => "Pants",
            DroppedItemManager.DropItemType.Bra => "Bra",
            DroppedItemManager.DropItemType.HandcuffKey => "Handcuff Key",
            DroppedItemManager.DropItemType.VibeRemocon => "Vibrator Remote",
            _ => slot != WearableSlot.None ? $"Wearable ({(int)type})" : $"Item ({(int)type})",
        };
    }

    public static bool IsSlotOccupiedByLocalPlayer(WearableSlot slot)
    {
        if (slot == WearableSlot.None)
            return false;

        if (_localWornWearables.ContainsKey(slot))
            return true;

        var data = GameState.GameStateData;
        var referencer = PlayerController.Instance?.Pca?.PlayerAvatarObjectReferencer;

        return slot switch
        {
            WearableSlot.Outer => data != null && data.PlayerCurrentClothes != ClothesType.None,
            WearableSlot.Bottom => referencer?.PantsParent != null && referencer.PantsParent.activeInHierarchy,
            WearableSlot.Top => referencer?.BraParent != null && referencer.BraParent.activeInHierarchy,
            WearableSlot.Custom => _localWornWearables.ContainsKey(WearableSlot.Custom),
            _ => false,
        };
    }

    public static bool TryGetBorrowedEntry(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        out BackpackItemEntry? entry)
    {
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            if (_localBackpack[i].OwnerPeerId == ownerPeerId && _localBackpack[i].OwnerItemType == ownerItemType)
            {
                entry = _localBackpack[i];
                return true;
            }
        }

        foreach (var kv in _localWornWearables)
        {
            if (kv.Value.OwnerPeerId == ownerPeerId && kv.Value.OwnerItemType == ownerItemType)
            {
                entry = kv.Value;
                return true;
            }
        }

        entry = null;
        return false;
    }

    public static void AddOrUpdateStoredItem(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        WearableSlot slot,
        string customWearableId = "")
    {
        if (ownerPeerId == 0 || ownerPeerId == NetworkManager.LocalPeerId)
            return;

        // If it was previously worn on local player, remove from worn dictionary
        if (slot != WearableSlot.None && _localWornWearables.TryGetValue(slot, out var worn) &&
            worn.OwnerPeerId == ownerPeerId && worn.OwnerItemType == ownerItemType)
        {
            _localWornWearables.Remove(slot);
        }

        for (int i = 0; i < _localBackpack.Count; i++)
        {
            if (_localBackpack[i].OwnerPeerId == ownerPeerId && _localBackpack[i].OwnerItemType == ownerItemType)
            {
                _localBackpack[i].HoldMode = RemoteHoldMode.Stored;
                _localBackpack[i].Slot = slot;
                if (!string.IsNullOrEmpty(customWearableId))
                    _localBackpack[i].CustomWearableId = customWearableId;
                _localBackpack[i].OwnerName = ResolvePeerName(ownerPeerId, _localBackpack[i].OwnerName);
                UpdateNetworkLedger(ownerPeerId, ownerItemType, NetworkManager.LocalPeerId, RemoteHoldMode.Stored, slot, customWearableId);
                BroadcastBorrowedStateSync();
                NotifyChanged();
                return;
            }
        }

        var entry = new BackpackItemEntry
        {
            OwnerPeerId = ownerPeerId,
            OwnerName = ResolvePeerName(ownerPeerId),
            OwnerItemType = ownerItemType,
            HoldMode = RemoteHoldMode.Stored,
            Slot = slot,
            CustomWearableId = customWearableId ?? string.Empty,
        };
        _localBackpack.Add(entry);
        UpdateNetworkLedger(ownerPeerId, ownerItemType, NetworkManager.LocalPeerId, RemoteHoldMode.Stored, slot, entry.CustomWearableId);
        BroadcastBorrowedStateSync();
        NotifyChanged();
    }

    public static void SetWornRemoteWearable(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        WearableSlot slot,
        string customWearableId = "")
    {
        if (ownerPeerId == 0 || ownerPeerId == NetworkManager.LocalPeerId || slot == WearableSlot.None)
            return;

        RemoveFromBackpackOnly(ownerPeerId, ownerItemType);

        var entry = new BackpackItemEntry
        {
            OwnerPeerId = ownerPeerId,
            OwnerName = ResolvePeerName(ownerPeerId),
            OwnerItemType = ownerItemType,
            HoldMode = RemoteHoldMode.Worn,
            Slot = slot,
            CustomWearableId = customWearableId ?? string.Empty,
        };
        _localWornWearables[slot] = entry;
        UpdateNetworkLedger(ownerPeerId, ownerItemType, NetworkManager.LocalPeerId, RemoteHoldMode.Worn, slot, entry.CustomWearableId);
        BroadcastBorrowedStateSync();
        NotifyChanged();
    }

    public static bool RemoveLocalItem(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType, bool syncToPeers = true)
    {
        bool removed = RemoveFromBackpackOnly(ownerPeerId, ownerItemType);

        WearableSlot? wornKey = null;
        foreach (var kv in _localWornWearables)
        {
            if (kv.Value.OwnerPeerId == ownerPeerId && kv.Value.OwnerItemType == ownerItemType)
            {
                wornKey = kv.Key;
                break;
            }
        }

        if (wornKey.HasValue)
        {
            _localWornWearables.Remove(wornKey.Value);
            removed = true;
        }

        if (_networkLedger.TryGetValue((ownerPeerId, ownerItemType), out var ledgerInfo) &&
            ledgerInfo.HolderPeerId == NetworkManager.LocalPeerId)
        {
            _networkLedger.Remove((ownerPeerId, ownerItemType));
        }

        if (removed)
        {
            if (syncToPeers)
                BroadcastBorrowedStateSync();
            NotifyChanged();
        }

        return removed;
    }

    private static bool RemoveFromBackpackOnly(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType)
    {
        for (int i = _localBackpack.Count - 1; i >= 0; i--)
        {
            if (_localBackpack[i].OwnerPeerId == ownerPeerId && _localBackpack[i].OwnerItemType == ownerItemType)
            {
                _localBackpack.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    public static bool IsItemHeldBySomeone(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType, out BorrowedItemInfo info)
        => _networkLedger.TryGetValue((ownerPeerId, ownerItemType), out info);

    public static void UpdateNetworkLedger(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        ulong holderPeerId,
        RemoteHoldMode holdMode,
        WearableSlot slot,
        string customWearableId = "")
    {
        if (ownerPeerId == 0 || holderPeerId == 0)
            return;

        _networkLedger[(ownerPeerId, ownerItemType)] = new BorrowedItemInfo
        {
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            HolderPeerId = holderPeerId,
            HoldMode = holdMode,
            Slot = slot,
            CustomWearableId = customWearableId ?? string.Empty,
        };
    }

    public static void ClearNetworkLedgerEntry(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType)
    {
        _networkLedger.Remove((ownerPeerId, ownerItemType));
    }

    public static void BroadcastBorrowedStateSync(ulong targetPeerId = 0)
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        var items = new List<BorrowedItemInfo>(_localBackpack.Count + _localWornWearables.Count);
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            var e = _localBackpack[i];
            items.Add(new BorrowedItemInfo
            {
                OwnerPeerId = e.OwnerPeerId,
                OwnerItemType = e.OwnerItemType,
                HolderPeerId = NetworkManager.LocalPeerId,
                HoldMode = RemoteHoldMode.Stored,
                Slot = e.Slot,
                CustomWearableId = e.CustomWearableId,
            });
        }
        foreach (var kv in _localWornWearables)
        {
            var e = kv.Value;
            items.Add(new BorrowedItemInfo
            {
                OwnerPeerId = e.OwnerPeerId,
                OwnerItemType = e.OwnerItemType,
                HolderPeerId = NetworkManager.LocalPeerId,
                HoldMode = RemoteHoldMode.Worn,
                Slot = e.Slot,
                CustomWearableId = e.CustomWearableId,
            });
        }

        new PacketPeerBorrowedStateSync
        {
            PeerId = NetworkManager.LocalPeerId,
            Items = items,
        }.Send(targetPeerId);
    }

    public static int GetTotalAvailableKeyCount()
    {
        int count = GetLocalOwnItemCount(ItemType.HandcuffKey) > 0 ? 1 : 0;
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            if (IsKeyType(_localBackpack[i].OwnerItemType))
                count++;
        }
        return count;
    }

    public static int GetTotalAvailableRemoteCount(RemoteDeviceKind kind)
    {
        int count = 0;
        if (kind == RemoteDeviceKind.Vibrator && HasLocalUsableOwnVibratorRemote())
            count++;
        else if (kind == RemoteDeviceKind.Piston && HasLocalUsableOwnPistonRemote())
            count++;

        for (int i = 0; i < _localBackpack.Count; i++)
        {
            if (kind == RemoteDeviceKind.Vibrator && IsRemoteType(_localBackpack[i].OwnerItemType))
                count++;
        }
        return count;
    }

    public static int GetTotalAvailableDildoCount()
    {
        int count = GetLocalOwnItemCount(ItemType.Dildo);
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            if (IsToyType(_localBackpack[i].OwnerItemType))
                count++;
        }
        return count;
    }

    public static int GetLocalOwnItemCount(ItemType type)
    {
        var itemDict = GameState.GameStateData?.ItemDict;
        if (itemDict == null || !itemDict.ContainsKey(type))
            return 0;
        return Math.Max(0, itemDict[type]);
    }

    public static bool HasLocalUsableOwnVibratorRemote()
    {
        if (GetLocalOwnItemCount(ItemType.VibeRemocon) <= 0)
            return false;

        var ps = PlayerController.Instance?.Pca?.PlayerState;
        return ps != null && ps.EcstasyRiseByVibratorPerSecond > 0f;
    }

    public static bool HasLocalUsableOwnPistonRemote()
    {
        return GameStateFacade.IsBringAdultGoods(MAdultGoodsType.PistonFuta)
            || GameStateFacade.IsBringAdultGoods(MAdultGoodsType.PistonAnal)
            || GameStateFacade.IsBringAdultGoods(MAdultGoodsType.PistonPussy);
    }

    public static void BeginDropRemoteItem(BackpackItemEntry entry)
    {
        if (!TryCanUseHand(sendMessage: true))
            return;

        if (IsToyType(entry.OwnerItemType))
        {
            BeginPlaceRemoteDildoViaChooser(entry.OwnerPeerId, entry.OwnerItemType);
            return;
        }

        var player = PlayerController.Instance;
        var playerAction = player?.Pca?.PlayerAction;
        var playerState = player?.Pca?.PlayerState;
        if (player == null || playerAction == null || playerState == null)
            return;

        PendingDrop = new PendingDropRequest
        {
            OwnerPeerId = entry.OwnerPeerId,
            OwnerItemType = entry.OwnerItemType,
            Slot = entry.Slot,
            CustomWearableId = entry.CustomWearableId,
            RemoveFromBackpack = entry.HoldMode == RemoteHoldMode.Stored,
            UnequipWornSlot = entry.HoldMode == RemoteHoldMode.Worn,
        };

        // PlayerAnimationReceiver.OnAnimDrop executes when LastDropItemType is valid
        playerState.LastDropItemType = IsKeyType(entry.OwnerItemType)
            ? DroppedItemManager.DropItemType.HandcuffKey
            : IsRemoteType(entry.OwnerItemType)
                ? DroppedItemManager.DropItemType.VibeRemocon
                : entry.OwnerItemType;

        if (entry.HoldMode == RemoteHoldMode.Worn && entry.Slot == WearableSlot.Outer)
        {
            // Trigger regular cloth drop or item drop animation cleanly
            playerAction.ChangeAction(ActionType.Drop);
        }
        else
        {
            playerAction.ChangeAction(ActionType.Drop);
        }
    }

    public static void BeginWearRemoteFromBackpack(BackpackItemEntry entry)
    {
        if (!TryCanUseHand(sendMessage: true))
            return;

        if (IsSlotOccupiedByLocalPlayer(entry.Slot))
        {
            ShowLogToast("Already wearing something in this slot");
            return;
        }

        StartWearRemoteAnimation(
            entry.OwnerPeerId,
            entry.OwnerItemType,
            entry.Slot,
            entry.CustomWearableId);
    }

    public static void StartWearRemoteAnimation(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        WearableSlot slot,
        string customWearableId = "")
    {
        var playerState = PlayerController.Instance?.Pca?.PlayerState;
        if (playerState == null)
            return;

        PendingPickup = new PendingPickupRequest
        {
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            HoldMode = RemoteHoldMode.Worn,
            Slot = slot,
            CustomWearableId = customWearableId,
            IsOwnReturnedItem = ownerPeerId == NetworkManager.LocalPeerId,
        };

        if (ownerItemType == DroppedItemManager.DropItemType.Coat || ownerItemType == DroppedItemManager.DropItemType.Hoodie)
        {
            playerState.LastPickClothesType = ownerItemType == DroppedItemManager.DropItemType.Hoodie
                ? ClothesType.Hoodie
                : ClothesType.Coat;
            playerState.TransPickClothes = true;
        }
        else if (ownerItemType == DroppedItemManager.DropItemType.Pants)
        {
            playerState.TransAction = ActionType.TakeOnPants;
        }
        else if (ownerItemType == DroppedItemManager.DropItemType.Bra)
        {
            playerState.TransAction = ActionType.TakeOnBra;
        }
        else
        {
            // Generic custom wearable pickup animation
            playerState.LastPickUpItemType = ownerItemType;
            playerState.ForceSkipHandcuffCheckTransAction = true;
            playerState.TransAction = ActionType.PickUpItem;
        }
    }

    public static void StartStoreRemoteAnimation(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        WearableSlot slot,
        string customWearableId = "")
    {
        var playerState = PlayerController.Instance?.Pca?.PlayerState;
        if (playerState == null)
            return;

        PendingPickup = new PendingPickupRequest
        {
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
            HoldMode = RemoteHoldMode.Stored,
            Slot = slot,
            CustomWearableId = customWearableId,
            IsOwnReturnedItem = ownerPeerId == NetworkManager.LocalPeerId,
        };

        playerState.LastPickUpItemType = IsKeyType(ownerItemType)
            ? DroppedItemManager.DropItemType.HandcuffKey
            : IsRemoteType(ownerItemType)
                ? DroppedItemManager.DropItemType.VibeRemocon
                : DroppedItemManager.DropItemType.HandcuffKey; // triggers ActionType.PickUpItem reliably
        playerState.ForceSkipHandcuffCheckTransAction = true;
        playerState.TransAction = ActionType.PickUpItem;
    }

    public static void BeginPlaceRemoteDildoViaChooser(ulong ownerPeerId, DroppedItemManager.DropItemType ownerItemType)
    {
        PendingDildoSource = new DildoSourceSelection
        {
            IsLocal = false,
            OwnerPeerId = ownerPeerId,
            OwnerItemType = ownerItemType,
        };

        OpenChooseDildoPanel();
    }

    public static void OpenChooseDildoPanel()
    {
        try
        {
            if (AssetReferencer.Instance == null || InGameUiManager.Instance == null)
                return;

            var panel = InGameUiManager.Instance.Open(AssetReferencer.Instance.ChooseDildoPanel, isFront: false);
            var choosePanel = panel?.TryCast<ChooseDildoPanelView>();
            choosePanel?.ToPadModeIfNeed();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[BackpackManager] Failed opening ChooseDildoPanelView: {ex}");
        }
    }

    public static void TriggerRemoteVibratorSwitch(ulong targetPeerId, RemoteDeviceKind deviceKind)
    {
        var playerAction = PlayerController.Instance?.Pca?.PlayerAction;
        if (playerAction == null || !TryCanUseHand(sendMessage: true))
            return;

        PendingDeviceToggle = new PendingDeviceSwitch
        {
            TargetPeerId = targetPeerId,
            DeviceKind = deviceKind,
        };

        playerAction.ChangeAction(deviceKind == RemoteDeviceKind.Piston
            ? ActionType.SwitchPistonMachine
            : ActionType.SwitchVibrator);
    }

    public static void OpenInteractSelector(InteractMenuItemModel[] models)
    {
        try
        {
            if (models == null || models.Length == 0)
                return;

            IsCustomInteractMenuOpen = true;
            bool isInventoryOpen = InventoryPanelView.Instance != null && InventoryPanelView.Instance.gameObject.activeInHierarchy;

            if (isInventoryOpen && InGameUiManager.Instance != null && AssetReferencer.Instance?.InteractMenuPanel != null)
            {
                var opened = InGameUiManager.Instance.Open(AssetReferencer.Instance.InteractMenuPanel, isFront: true);
                var menu = opened?.TryCast<InteractMenuPanelView>();
                if (menu != null)
                {
                    menu.Initialize(models);
                    menu.transform.SetAsLastSibling();
                    return;
                }
            }

            InteractMenuPanelView.Open(models);
            if (InteractMenuPanelView.Instance != null)
                InteractMenuPanelView.Instance.transform.SetAsLastSibling();
        }
        catch (Exception ex)
        {
            IsCustomInteractMenuOpen = false;
            Plugin.Log.LogError($"[BackpackManager] Failed opening InteractMenuPanelView: {ex}");
        }
    }

    public static bool TryCanUseHand(bool sendMessage)
    {
        var facade = PlayerFacade.Instance;
        if (facade == null)
            return true;

        return facade.CanUseHand(sendMessage, false, false, false, false);
    }

    public static void NotifyChanged()
    {
        OnBackpackChanged?.Invoke();
    }

    #region Return & Cleanup Flows

    public static void HandlePeerDisconnectedCleanup(ulong peerId, string peerName)
    {
        if (peerId == 0)
            return;

        var returned = new List<BorrowedItemInfo>();

        // Collect all items held by the leaving peer (regardless of who owns them)
        var toRemove = new List<(ulong OwnerPeerId, DroppedItemManager.DropItemType ItemType)>();
        foreach (var kv in _networkLedger)
        {
            if (kv.Value.HolderPeerId == peerId || kv.Value.OwnerPeerId == peerId)
            {
                returned.Add(kv.Value);
                toRemove.Add(kv.Key);
            }
        }
        for (int i = 0; i < toRemove.Count; i++)
            _networkLedger.Remove(toRemove[i]);

        bool localLostAnyItemToPeer = false;
        bool localRemovedPeersItem = false;

        // Apply locally
        for (int i = 0; i < returned.Count; i++)
        {
            var info = returned[i];
            if (info.HolderPeerId == peerId && info.OwnerPeerId == NetworkManager.LocalPeerId)
            {
                RestoreOwnedItemToLocalPlayer(info);
                localLostAnyItemToPeer = true;
            }
            else if (info.OwnerPeerId == peerId && info.HolderPeerId == NetworkManager.LocalPeerId)
            {
                StripBorrowedItemFromLocalPlayer(info);
                localRemovedPeersItem = true;
            }
        }

        // Also scan local backpack & worn slots directly in case ledger hadn't synced yet
        for (int i = _localBackpack.Count - 1; i >= 0; i--)
        {
            if (_localBackpack[i].OwnerPeerId == peerId)
            {
                _localBackpack.RemoveAt(i);
                localRemovedPeersItem = true;
            }
        }

        var wornSlotsToClear = new List<WearableSlot>();
        foreach (var kv in _localWornWearables)
        {
            if (kv.Value.OwnerPeerId == peerId)
                wornSlotsToClear.Add(kv.Key);
        }
        for (int i = 0; i < wornSlotsToClear.Count; i++)
        {
            var slot = wornSlotsToClear[i];
            var worn = _localWornWearables[slot];
            _localWornWearables.Remove(slot);
            HideWornSlotVisualOnLocalPlayer(slot, worn.OwnerItemType);
            localRemovedPeersItem = true;
        }

        if (localRemovedPeersItem)
            NotifyChanged();

        if (localLostAnyItemToPeer)
        {
            string resolvedName = string.IsNullOrEmpty(peerName) ? ResolvePeerName(peerId) : peerName;
            ShowLogToast($"{resolvedName} left, your items were returned");
        }
    }

    public static void OnLocalDisconnectedCleanup()
    {
        // Restore any of our own items currently held by other peers in this session
        foreach (var kv in _networkLedger)
        {
            var info = kv.Value;
            if (info.OwnerPeerId == NetworkManager.LocalPeerId && info.HolderPeerId != NetworkManager.LocalPeerId)
                RestoreOwnedItemToLocalPlayer(info);
        }

        // Clean up any worn/stored visuals locally without saving someone else's coat
        var wornCopy = new List<(WearableSlot Slot, BackpackItemEntry Entry)>();
        foreach (var kv in _localWornWearables)
            wornCopy.Add((kv.Key, kv.Value));

        _localWornWearables.Clear();
        for (int i = 0; i < wornCopy.Count; i++)
            HideWornSlotVisualOnLocalPlayer(wornCopy[i].Slot, wornCopy[i].Entry.OwnerItemType);

        _localBackpack.Clear();
        _networkLedger.Clear();
        PendingPickup = null;
        PendingDrop = null;
        PendingDildoSource = null;
        PendingDeviceToggle = null;
        NotifyChanged();
    }

    public static void OnLocalPlayerCaught()
    {
        if (!NetworkManager.IsConnected || !NetworkManager.IsHandshakeComplete)
            return;

        ResolveCaughtReturnsForPeer(
            NetworkManager.LocalPeerId,
            NetworkManager.LocalPlayerName,
            broadcastPacket: true);
    }

    public static void HandleRemotePlayerCaught(ulong caughtPeerId)
    {
        if (caughtPeerId == 0 || caughtPeerId == NetworkManager.LocalPeerId)
            return;

        ResolveCaughtReturnsForPeer(
            caughtPeerId,
            ResolvePeerName(caughtPeerId),
            broadcastPacket: false);
    }

    private static void ResolveCaughtReturnsForPeer(ulong actorPeerId, string actorName, bool broadcastPacket)
    {
        var returned = new List<BorrowedItemInfo>();
        var toRemove = new List<(ulong OwnerPeerId, DroppedItemManager.DropItemType ItemType)>();

        foreach (var kv in _networkLedger)
        {
            if (kv.Value.OwnerPeerId == actorPeerId || kv.Value.HolderPeerId == actorPeerId)
            {
                returned.Add(kv.Value);
                toRemove.Add(kv.Key);
            }
        }
        for (int i = 0; i < toRemove.Count; i++)
            _networkLedger.Remove(toRemove[i]);

        // Ensure all locally held items owned by actorPeerId are included even if ledger wasn't updated
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            var e = _localBackpack[i];
            if (e.OwnerPeerId == actorPeerId || actorPeerId == NetworkManager.LocalPeerId)
            {
                var info = new BorrowedItemInfo
                {
                    OwnerPeerId = e.OwnerPeerId,
                    OwnerItemType = e.OwnerItemType,
                    HolderPeerId = NetworkManager.LocalPeerId,
                    HoldMode = RemoteHoldMode.Stored,
                    Slot = e.Slot,
                    CustomWearableId = e.CustomWearableId,
                };
                if (!ContainsItem(returned, info.OwnerPeerId, info.OwnerItemType))
                    returned.Add(info);
            }
        }
        foreach (var kv in _localWornWearables)
        {
            var e = kv.Value;
            if (e.OwnerPeerId == actorPeerId || actorPeerId == NetworkManager.LocalPeerId)
            {
                var info = new BorrowedItemInfo
                {
                    OwnerPeerId = e.OwnerPeerId,
                    OwnerItemType = e.OwnerItemType,
                    HolderPeerId = NetworkManager.LocalPeerId,
                    HoldMode = RemoteHoldMode.Worn,
                    Slot = e.Slot,
                    CustomWearableId = e.CustomWearableId,
                };
                if (!ContainsItem(returned, info.OwnerPeerId, info.OwnerItemType))
                    returned.Add(info);
            }
        }

        if (returned.Count > 0)
        {
            ApplyItemsReturnedList(returned, ItemsReturnReason.PeerCaught, actorPeerId, actorName);

            if (broadcastPacket)
            {
                new PacketItemsReturnedNotify
                {
                    PeerId = NetworkManager.LocalPeerId,
                    Reason = ItemsReturnReason.PeerCaught,
                    ActorPeerId = actorPeerId,
                    ActorName = actorName,
                    ReturnedItems = returned,
                }.Send();
            }
        }
        else if (actorPeerId == NetworkManager.LocalPeerId && NetworkManager.IsConnected)
        {
            // Still notify peers in case another player held items we weren't aware of via ledger
            new PacketItemsReturnedNotify
            {
                PeerId = NetworkManager.LocalPeerId,
                Reason = ItemsReturnReason.PeerCaught,
                ActorPeerId = actorPeerId,
                ActorName = actorName,
                ReturnedItems = returned,
            }.Send();
        }
    }

    private static bool ContainsItem(List<BorrowedItemInfo> list, ulong ownerPeerId, DroppedItemManager.DropItemType itemType)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].OwnerPeerId == ownerPeerId && list[i].OwnerItemType == itemType)
                return true;
        }
        return false;
    }

    private static void ApplyItemsReturnedList(
        List<BorrowedItemInfo> items,
        ItemsReturnReason reason,
        ulong actorPeerId,
        string actorName)
    {
        bool anyLocalChange = false;
        bool anyBorrowedRemoved = false;
        bool anyOwnReturned = false;

        for (int i = 0; i < items.Count; i++)
        {
            var info = items[i];
            _networkLedger.Remove((info.OwnerPeerId, info.OwnerItemType));

            if (info.HolderPeerId == NetworkManager.LocalPeerId)
            {
                if (StripBorrowedItemFromLocalPlayer(info))
                {
                    anyLocalChange = true;
                    anyBorrowedRemoved = true;
                }
            }

            if (info.OwnerPeerId == NetworkManager.LocalPeerId)
            {
                RestoreOwnedItemToLocalPlayer(info);
                anyLocalChange = true;
                anyOwnReturned = true;
            }
        }

        if (anyBorrowedRemoved)
            BroadcastBorrowedStateSync();

        if (anyLocalChange)
            NotifyChanged();

        string resolvedActor = string.IsNullOrEmpty(actorName) ? ResolvePeerName(actorPeerId) : actorName;
        if (reason == ItemsReturnReason.PeerCaught && (items.Count > 0 || anyLocalChange))
        {
            ShowLogToast($"{resolvedActor} was caught, their items were returned");
        }
        else if (reason == ItemsReturnReason.PeerLeft && anyOwnReturned)
        {
            ShowLogToast($"{resolvedActor} left, your items were returned");
        }
    }

    private static bool StripBorrowedItemFromLocalPlayer(BorrowedItemInfo info)
    {
        bool changed = RemoveFromBackpackOnly(info.OwnerPeerId, info.OwnerItemType);

        if (_localWornWearables.TryGetValue(info.Slot, out var worn) &&
            worn.OwnerPeerId == info.OwnerPeerId && worn.OwnerItemType == info.OwnerItemType)
        {
            _localWornWearables.Remove(info.Slot);
            HideWornSlotVisualOnLocalPlayer(info.Slot, info.OwnerItemType);
            changed = true;
        }

        return changed;
    }

    private static void RestoreOwnedItemToLocalPlayer(BorrowedItemInfo info)
    {
        var type = info.OwnerItemType;

        if (IsKeyType(type))
        {
            GameStateFacade.ChangeItemNum(ItemType.HandcuffKey, 1);
            DroppedItemManager.Instance?.Collect(DroppedItemManager.DropItemType.HandcuffKey);
        }
        else if (IsRemoteType(type))
        {
            GameStateFacade.ChangeItemNum(ItemType.VibeRemocon, 1);
            DroppedItemManager.Instance?.Collect(DroppedItemManager.DropItemType.VibeRemocon);
        }
        else if (IsToyType(type))
        {
            GameStateFacade.ChangeItemNum(ItemType.Dildo, 1);
            DroppedItemManager.Instance?.Collect(type);
        }
        else
        {
            RestoreOwnedWearable(type);
        }

        try
        {
            if (InventoryPanelView.Instance != null && InventoryPanelView.Instance.gameObject.activeInHierarchy)
                InventoryPanelView.Instance.RefreshItemCategory();
        }
        catch { }
    }

    private static void RestoreOwnedWearable(DroppedItemManager.DropItemType type)
    {
        var player = PlayerController.Instance;
        var pca = player?.Pca;
        var data = GameState.GameStateData;

        if (type == DroppedItemManager.DropItemType.Coat || type == DroppedItemManager.DropItemType.Hoodie)
        {
            var clothesType = type == DroppedItemManager.DropItemType.Hoodie ? ClothesType.Hoodie : ClothesType.Coat;
            bool slotFree = (data == null || data.PlayerCurrentClothes == ClothesType.None)
                && !_localWornWearables.ContainsKey(WearableSlot.Outer);

            DroppedItemManager.Instance?.Collect(type);

            if (slotFree && pca?.PlayerClothes != null && pca.PlayerState != null)
            {
                try
                {
                    SuppressNextLocalPickClothesBroadcast = true;
                    pca.PlayerState.LastPickClothesType = clothesType;
                    pca.PlayerClothes.PickClothes();
                    PlayerSyncManager.FlushPendingCustomization();
                }
                finally
                {
                    SuppressNextLocalPickClothesBroadcast = false;
                }
            }
            else if (DroppedItemManager.Instance != null && pca?.Transform != null)
            {
                // Local player already put on other clothes; re-drop owned coat at owner's feet so it is not lost
                var tr = pca.Transform;
                DroppedItemManager.Instance.Drop(tr.position, tr.rotation, type);
            }
        }
        else if (type == DroppedItemManager.DropItemType.Pants)
        {
            DroppedItemManager.Instance?.Collect(type);
            var pantsObj = pca?.PlayerAvatarObjectReferencer?.PantsParent;
            if (pantsObj != null && !pantsObj.activeInHierarchy && !_localWornWearables.ContainsKey(WearableSlot.Bottom))
                pantsObj.SetActive(true);
            else if (DroppedItemManager.Instance != null && pca?.Transform != null)
                DroppedItemManager.Instance.Drop(pca.Transform.position, pca.Transform.rotation, type);
        }
        else if (type == DroppedItemManager.DropItemType.Bra)
        {
            DroppedItemManager.Instance?.Collect(type);
            var braObj = pca?.PlayerAvatarObjectReferencer?.BraParent;
            if (braObj != null && !braObj.activeInHierarchy && !_localWornWearables.ContainsKey(WearableSlot.Top))
                braObj.SetActive(true);
            else if (DroppedItemManager.Instance != null && pca?.Transform != null)
                DroppedItemManager.Instance.Drop(pca.Transform.position, pca.Transform.rotation, type);
        }
        else if (DroppedItemManager.Instance != null && pca?.Transform != null)
        {
            DroppedItemManager.Instance.Drop(pca.Transform.position, pca.Transform.rotation, type);
        }
    }

    public static void HideWornSlotVisualOnLocalPlayer(WearableSlot slot, DroppedItemManager.DropItemType itemType)
    {
        var pca = PlayerController.Instance?.Pca;
        var data = GameState.GameStateData;
        if (pca == null)
            return;

        if (slot == WearableSlot.Outer || itemType == DroppedItemManager.DropItemType.Coat || itemType == DroppedItemManager.DropItemType.Hoodie)
        {
            try
            {
                if (pca.PlayerClothes != null && pca.PlayerState != null)
                {
                    var currentClothes = pca.PlayerState.CurrentClothes;
                    if (currentClothes != null && currentClothes.ClothesType != ClothesType.None)
                    {
                        var mesh = pca.PlayerClothes.TransMeshReference(currentClothes.ClothesType);
                        if (mesh != null)
                            mesh.SetActive(false);
                    }
                    pca.PlayerState.CurrentClothes = MClothes.Get(ClothesType.None);
                    if (data != null)
                        data.PlayerCurrentClothes = ClothesType.None;
                    if (pca.PlayerAnimationManager != null)
                        pca.PlayerAnimationManager.TargetArmLayerWeight = 0f;
                    PlayerSyncManager.FlushPendingCustomization();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[BackpackManager] Failed hiding worn outer clothes: {ex.Message}");
            }
        }
        else if (slot == WearableSlot.Bottom || itemType == DroppedItemManager.DropItemType.Pants)
        {
            if (pca.PlayerAvatarObjectReferencer?.PantsParent != null)
                pca.PlayerAvatarObjectReferencer.PantsParent.SetActive(false);
        }
        else if (slot == WearableSlot.Top || itemType == DroppedItemManager.DropItemType.Bra)
        {
            if (pca.PlayerAvatarObjectReferencer?.BraParent != null)
                pca.PlayerAvatarObjectReferencer.BraParent.SetActive(false);
        }
    }

    #endregion

    #region Packet Listeners

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketPeerBorrowedStateSync(ulong senderPeerId, PacketPeerBorrowedStateSync packet)
    {
        ulong holderPeerId = packet.PeerId != 0 ? packet.PeerId : senderPeerId;
        if (holderPeerId == 0 || holderPeerId == NetworkManager.LocalPeerId)
            return;

        // Replace this holder's previous entries cleanly
        var toRemove = new List<(ulong OwnerPeerId, DroppedItemManager.DropItemType ItemType)>();
        foreach (var kv in _networkLedger)
        {
            if (kv.Value.HolderPeerId == holderPeerId)
                toRemove.Add(kv.Key);
        }
        for (int i = 0; i < toRemove.Count; i++)
            _networkLedger.Remove(toRemove[i]);

        for (int i = 0; i < packet.Items.Count; i++)
        {
            var item = packet.Items[i];
            item.HolderPeerId = holderPeerId;
            _networkLedger[(item.OwnerPeerId, item.OwnerItemType)] = item;
        }
    }

    [PacketListener(PacketTarget.Both, PacketFlags.IgnoreSelf)]
    private static void HandlePacketItemsReturnedNotify(ulong senderPeerId, PacketItemsReturnedNotify packet)
    {
        var itemsToApply = new List<BorrowedItemInfo>(packet.ReturnedItems);
        bool anyPeerHadOurItems = false;

        // Also include any ledger items associated with actorPeerId that sender might not have tracked
        if (packet.ActorPeerId != 0)
        {
            foreach (var kv in _networkLedger)
            {
                if (kv.Value.OwnerPeerId == packet.ActorPeerId || kv.Value.HolderPeerId == packet.ActorPeerId)
                {
                    if (!ContainsItem(itemsToApply, kv.Value.OwnerPeerId, kv.Value.OwnerItemType))
                        itemsToApply.Add(kv.Value);
                }
            }
        }

        // Check local backpack/worn for actorPeerId
        for (int i = 0; i < _localBackpack.Count; i++)
        {
            var e = _localBackpack[i];
            if (e.OwnerPeerId == packet.ActorPeerId)
            {
                var info = new BorrowedItemInfo
                {
                    OwnerPeerId = e.OwnerPeerId,
                    OwnerItemType = e.OwnerItemType,
                    HolderPeerId = NetworkManager.LocalPeerId,
                    HoldMode = RemoteHoldMode.Stored,
                    Slot = e.Slot,
                    CustomWearableId = e.CustomWearableId,
                };
                if (!ContainsItem(itemsToApply, info.OwnerPeerId, info.OwnerItemType))
                    itemsToApply.Add(info);
            }
        }
        foreach (var kv in _localWornWearables)
        {
            var e = kv.Value;
            if (e.OwnerPeerId == packet.ActorPeerId)
            {
                var info = new BorrowedItemInfo
                {
                    OwnerPeerId = e.OwnerPeerId,
                    OwnerItemType = e.OwnerItemType,
                    HolderPeerId = NetworkManager.LocalPeerId,
                    HoldMode = RemoteHoldMode.Worn,
                    Slot = e.Slot,
                    CustomWearableId = e.CustomWearableId,
                };
                if (!ContainsItem(itemsToApply, info.OwnerPeerId, info.OwnerItemType))
                    itemsToApply.Add(info);
            }
        }

        for (int i = 0; i < itemsToApply.Count; i++)
        {
            if (itemsToApply[i].OwnerPeerId == NetworkManager.LocalPeerId && itemsToApply[i].HolderPeerId == packet.ActorPeerId)
                anyPeerHadOurItems = true;
        }

        ApplyItemsReturnedList(
            itemsToApply,
            packet.Reason,
            packet.ActorPeerId,
            packet.ActorName);

        if (packet.Reason == ItemsReturnReason.PeerLeft && anyPeerHadOurItems && itemsToApply.Count == 0)
            ShowLogToast($"{ResolvePeerName(packet.ActorPeerId, packet.ActorName)} left, your items were returned");
    }

    [PacketListener(PacketTarget.Both, PacketFlags.None)]
    private static void HandlePacketRemoteDeviceToggle(ulong senderPeerId, PacketRemoteDeviceToggle packet)
    {
        if (packet.TargetPeerId != NetworkManager.LocalPeerId)
            return;

        if (packet.IsResult)
        {
            string targetName = ResolvePeerName(packet.SenderPeerId);
            string deviceLabel = packet.DeviceKind == RemoteDeviceKind.Piston ? "Piston Machine" : "Vibrator";
            string suffix = string.IsNullOrEmpty(packet.StatusText) ? "Toggled" : packet.StatusText;
            ShowLogToast($"{targetName}'s {deviceLabel}: {suffix}");
            return;
        }

        string triggererName = ResolvePeerName(packet.SenderPeerId);
        var stateData = GameState.GameStateData;
        if (stateData == null)
            return;

        string statusText = "";
        int newMode = 0;

        if (packet.DeviceKind == RemoteDeviceKind.Piston)
        {
            bool hasPiston = HasLocalUsableOwnPistonRemote();
            if (!hasPiston)
            {
                new PacketRemoteDeviceToggle
                {
                    SenderPeerId = NetworkManager.LocalPeerId,
                    TargetPeerId = packet.SenderPeerId,
                    Stage = NetworkManager.LocalStage,
                    DeviceKind = RemoteDeviceKind.Piston,
                    IsResult = true,
                    ResultMode = -1,
                    StatusText = "Not equipped",
                }.Send();
                return;
            }

            stateData.PistonMachineModeType = (stateData.PistonMachineModeType + 1) % 5;
            newMode = stateData.PistonMachineModeType;
            PlayerController.Instance?.Pca?.PistonMachineController?.Apply();
            statusText = newMode switch
            {
                0 => "Off",
                1 => "Slow",
                2 => "Normal",
                3 => "Fast",
                _ => "Random",
            };
            ShowLogToast($"Piston Machine: {statusText} (by {triggererName})");
        }
        else
        {
            var ps = PlayerController.Instance?.Pca?.PlayerState;
            bool hasVib = ps != null && ps.EcstasyRiseByVibratorPerSecond > 0f;
            if (!hasVib)
            {
                new PacketRemoteDeviceToggle
                {
                    SenderPeerId = NetworkManager.LocalPeerId,
                    TargetPeerId = packet.SenderPeerId,
                    Stage = NetworkManager.LocalStage,
                    DeviceKind = RemoteDeviceKind.Vibrator,
                    IsResult = true,
                    ResultMode = -1,
                    StatusText = "Not wearing vibrator",
                }.Send();
                return;
            }

            int denom = Math.Max(1, stateData.VibeRemoconLevel + 1);
            int nextModeVal = ((int)stateData.PlayerVibrationModeType + 1) % denom;
            stateData.PlayerVibrationModeType = (ExposureUnnoticed2.Master.AdultGoods.VibrationModeType)nextModeVal;
            newMode = nextModeVal;
            statusText = stateData.PlayerVibrationModeType.ToString();
            ShowLogToast($"Vibrator: {statusText} (by {triggererName})");
        }

        new PacketRemoteDeviceToggle
        {
            SenderPeerId = NetworkManager.LocalPeerId,
            TargetPeerId = packet.SenderPeerId,
            Stage = NetworkManager.LocalStage,
            DeviceKind = packet.DeviceKind,
            IsResult = true,
            ResultMode = newMode,
            StatusText = statusText,
        }.Send();
    }

    #endregion
}
