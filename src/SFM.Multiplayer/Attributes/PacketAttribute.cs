using System;
using SFM.Multiplayer.Networking;

namespace SFM.Multiplayer.Attributes;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public class PacketAttribute : Attribute
{
    public PacketType Type { get; private set; }
    public PacketChannel Channel { get; private set; }
    public PacketTarget Target { get; private set; }

    public PacketAttribute(PacketType type, PacketChannel channel, PacketTarget target)
    {
        Type = type;
        Channel = channel;
        Target = target;
    }
}
