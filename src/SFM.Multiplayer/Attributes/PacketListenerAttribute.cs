using System;
using SFM.Multiplayer.Networking;

namespace SFM.Multiplayer.Attributes;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PacketListenerAttribute : Attribute
{
    public PacketTarget Target { get; private set; }
    public PacketFlags Flags { get; private set; }

    public PacketListenerAttribute(PacketTarget target, PacketFlags flags)
    {
        Target = target;
        Flags = flags;
    }
}
