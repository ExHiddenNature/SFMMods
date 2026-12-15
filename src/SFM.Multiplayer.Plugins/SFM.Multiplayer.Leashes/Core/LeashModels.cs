using ExposureUnnoticed2.Master.Stage;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Core;

public enum LeashAnchorKind : byte
{
    None = 0,
    Holder = 1,
    Wall = 2,
}

public enum DetachReason : byte
{
    Manual = 0,
    EmergencyEscape = 1,
    GameOver = 2,
    HolderLeft = 3,
    Disconnected = 4,
}

public sealed class LeashRecord
{
    public ulong TargetPeerId { get; set; }
    public LeashAnchorKind AnchorKind { get; set; }
    public ulong HolderPeerId { get; set; }
    public StageType WallStage { get; set; }
    public Vector3 WallPosition { get; set; }
    public Vector3 WallNormal { get; set; }
    public float Radius { get; set; }
    public ulong Revision { get; set; }

    public LeashRecord Clone()
    {
        return new LeashRecord
        {
            TargetPeerId = TargetPeerId,
            AnchorKind = AnchorKind,
            HolderPeerId = HolderPeerId,
            WallStage = WallStage,
            WallPosition = WallPosition,
            WallNormal = WallNormal,
            Radius = Radius,
            Revision = Revision,
        };
    }
}

public sealed class PendingHolderTeleport
{
    public ulong HolderPeerId { get; set; }
    public StageType TargetStage { get; set; }
    public bool HasWarpCoordinates { get; set; }
    public Vector3 Position { get; set; }
    public float RotationY { get; set; }
    public float CreatedAtUnscaledTime { get; set; }
}
