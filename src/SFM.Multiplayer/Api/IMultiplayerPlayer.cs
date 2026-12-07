using System.Collections.Generic;
using ExposureUnnoticed2.Master.AdultGoods;
using ExposureUnnoticed2.Master.Clothes;
using ExposureUnnoticed2.Master.Costume;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using UnityEngine;

namespace SFM.Multiplayer.Api;

/// <summary>
/// Read-only view of a connected multiplayer player (local or remote, across any stage).
/// Implemented exclusively by <c>SFM.Multiplayer</c>; external mods must not implement this interface.
/// </summary>
/// <remarks>
/// Cross-assembly ABI contract: do not remove, rename, or alter existing member signatures.
/// </remarks>
public interface IMultiplayerPlayer
{
    ulong PeerId { get; }
    string Name { get; }
    bool IsLocal { get; }
    bool IsHost { get; }

    /// <summary>
    /// True if this player is the authoritative stage host for <see cref="CurrentStage"/>.
    /// Synced globally by the session host across all stages.
    /// </summary>
    bool IsStageHost { get; }

    /// <summary>False once this peer has disconnected or the local session ended.</summary>
    bool IsConnected { get; }

    StageType CurrentStage { get; }
    bool IsInLocalStage { get; }

    /// <summary>
    /// Player <see cref="UnityEngine.GameObject"/> in the active scene (local <c>PlayerController</c> or remote puppet).
    /// May be <c>null</c> when not yet spawned, in menus, or destroyed during scene transitions.
    /// </summary>
    GameObject? GameObject { get; }

    bool HasSpawnedAvatar { get; }
    bool IsVisible { get; }

    Vector3 Position { get; }
    float RotationY { get; }

    /// <summary>Read-only synced equipment, status, and locomotion state.</summary>
    IPlayerSyncedState State { get; }
}

/// <summary>
/// Read-only snapshot of synced multiplayer player state.
/// Implemented exclusively by <c>SFM.Multiplayer</c>; external mods must not implement this interface.
/// </summary>
/// <remarks>
/// Cross-assembly ABI contract: do not remove, rename, or alter existing member signatures.
/// </remarks>
public interface IPlayerSyncedState
{
    bool HasEquipmentState { get; }
    bool HasAnimationState { get; }

    ClothesType CurrentClothes { get; }
    PlayerStateModel.ClothesState ClothesAState { get; }
    PlayerStateModel.ClothesState ClothesBState { get; }

    bool IsHandcuffed { get; }
    MAdultGoodsType AttachedHandcuffType { get; }
    bool IsFutanari { get; }

    bool IsCrouching { get; }
    bool IsBareta { get; }
    bool IsEcstasy { get; }
    float MoveSpeed { get; }

    IReadOnlyList<int> ActiveCosplayParts { get; }
    bool HasCostume(CostumeType costume);
    bool HasAdultGoods(MAdultGoodsType goods);
}
