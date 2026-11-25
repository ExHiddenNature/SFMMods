using System;

namespace SFM.Multiplayer.Networking;

public enum PacketType : ushort
{
    None = 0,

    //   1 -  99 Handshake & Connection Flow (Connections, Disconnects, etc)
    ClientJoinRequest = 1, // Client sends this when joining
    ClientJoinResponse = 2, // Host sends this when responding
    PeerJoined = 3, // Host notifies clients of a newly joined peer
    PeerLeft = 4, // Host notifies clients of a peer disconnection
    PeerStageChanged = 5, // Sent when any peer transitions to another stage
    PeerNameChanged = 6, // Sent when a peer updates their display name

    // 100 - 199 Player State (Clothing, Body Proportions, Toys, etc)
    PlayerCustomizationSync = 100,
    PlayerEquipmentSync = 101,
    PlayerAnimationContinuous = 102,
    PlayerAnimationActionTrigger = 103,

    // 200 - 299 Stage & World State (Area, Automatic Doors, Vending Machines, etc)
    PlacedObjectSpawn = 200,
    PlacedObjectRemove = 201,
    PlacedObjectsSync = 202,

    // 300 - 399 NPCs (Model, Color, Handling, Pathing, Detection, etc)
}

public enum PacketChannel
{
    Unreliable = 0,
    Reliable = 1,
}

[Flags]
public enum PacketTarget
{
    Client = 1 << 0,
    Host = 1 << 1,
    Both = Client | Host,
}

[Flags]
public enum PacketFlags
{
    None = 0,
    IgnoreSelf = 1 << 0, // If we are the sender of this packet ignore it
    Connectionless = 1 << 1, // If set we allow this packet to be sent only when the client did not handshake yet, if not set the client MUST have handshaken first
}
