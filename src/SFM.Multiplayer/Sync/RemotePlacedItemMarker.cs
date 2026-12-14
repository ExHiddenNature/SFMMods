using System;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Networking.Serialization.Packets;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Attached to spawned remote placed objects so interaction, pickup, drop, and lock
/// patches can distinguish another peer's item from the local player's DropDataDict slots.
/// </summary>
public class RemotePlacedItemMarker : MonoBehaviour
{
    public ulong OwnerPeerId;
    public DroppedItemManager.DropItemType OwnerItemType;
    public InteractType InteractType;
    public WearableSlot WearableSlot;
    public string CustomWearableId = string.Empty;

    public RemotePlacedItemMarker(IntPtr ptr) : base(ptr) { }

    public void Configure(
        ulong ownerPeerId,
        DroppedItemManager.DropItemType ownerItemType,
        InteractType interactType,
        WearableSlot wearableSlot,
        string customWearableId = "")
    {
        OwnerPeerId = ownerPeerId;
        OwnerItemType = ownerItemType;
        InteractType = interactType;
        WearableSlot = wearableSlot;
        CustomWearableId = customWearableId ?? string.Empty;
    }
}
