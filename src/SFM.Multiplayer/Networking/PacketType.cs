using System;

namespace SFM.Multiplayer.Networking;

public enum PacketType : ushort
{
    None = 0,

    //   1 -  99 Handshake & Connection Flow (Connections, Disconnects, etc)
    ClientJoinRequest = 1, // Client sends this when joining
    ClientJoinResponse = 2, // Host sends this when responding

    // 100 - 199 Player State (Clothing, Body Proportions, Toys, etc)
    // 200 - 299 Stage & World State (Area, Automatic Doors, Vending Machines, etc)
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
