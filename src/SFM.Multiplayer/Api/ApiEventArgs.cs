using System;
using ExposureUnnoticed2.Master.Stage;
using UnityEngine;

namespace SFM.Multiplayer.Api;

// Sealed event-arg classes allow adding new properties in future SFM.Multiplayer releases
// without changing delegate signatures or breaking previously compiled external mods.

public sealed class SessionConnectedEventArgs : EventArgs
{
    public bool IsHost { get; }
    public IMultiplayerPlayer LocalPlayer { get; }

    internal SessionConnectedEventArgs(bool isHost, IMultiplayerPlayer localPlayer)
    {
        IsHost = isHost;
        LocalPlayer = localPlayer;
    }
}

public sealed class SessionDisconnectedEventArgs : EventArgs
{
    public string Reason { get; }

    internal SessionDisconnectedEventArgs(string reason)
    {
        Reason = reason;
    }
}

public sealed class PlayerEventArgs : EventArgs
{
    public IMultiplayerPlayer Player { get; }

    internal PlayerEventArgs(IMultiplayerPlayer player)
    {
        Player = player;
    }
}

public sealed class PlayerLeftEventArgs : EventArgs
{
    public IMultiplayerPlayer Player { get; }
    public string Reason { get; }

    internal PlayerLeftEventArgs(IMultiplayerPlayer player, string reason)
    {
        Player = player;
        Reason = reason;
    }
}

public sealed class PlayerStageChangedEventArgs : EventArgs
{
    public IMultiplayerPlayer Player { get; }
    public StageType OldStage { get; }
    public StageType NewStage { get; }

    internal PlayerStageChangedEventArgs(IMultiplayerPlayer player, StageType oldStage, StageType newStage)
    {
        Player = player;
        OldStage = oldStage;
        NewStage = newStage;
    }
}

public sealed class LocalStageChangedEventArgs : EventArgs
{
    public StageType OldStage { get; }
    public StageType NewStage { get; }

    internal LocalStageChangedEventArgs(StageType oldStage, StageType newStage)
    {
        OldStage = oldStage;
        NewStage = newStage;
    }
}

public sealed class StageHostChangedEventArgs : EventArgs
{
    public StageType Stage { get; }
    public ulong OwnerPeerId { get; }
    public IMultiplayerPlayer? Owner { get; }

    internal StageHostChangedEventArgs(StageType stage, ulong ownerPeerId, IMultiplayerPlayer? owner)
    {
        Stage = stage;
        OwnerPeerId = ownerPeerId;
        Owner = owner;
    }
}

public sealed class PlayerAvatarEventArgs : EventArgs
{
    public IMultiplayerPlayer Player { get; }
    public GameObject GameObject { get; }

    internal PlayerAvatarEventArgs(IMultiplayerPlayer player, GameObject gameObject)
    {
        Player = player;
        GameObject = gameObject;
    }
}
