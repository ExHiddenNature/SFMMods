using System;
using System.IO;
using System.Text;
using ExposureUnnoticed2.Master.Stage;

namespace SFM.Multiplayer.Api;

public enum ChannelDelivery : byte
{
    Unreliable = 0,
    Reliable = 1,
}

/// <summary>
/// Handle to a namespaced plugin messaging channel, similar to Minecraft plugin channels.
/// Implemented exclusively by <c>SFM.Multiplayer</c>; external mods must not implement this interface.
/// </summary>
/// <remarks>
/// Cross-assembly ABI contract: never add optional parameters to existing methods (add overloads instead).
/// </remarks>
public interface IPluginChannel : IDisposable
{
    string ChannelId { get; }
    bool IsDisposed { get; }

    /// <summary>Sends a payload to all connected remote peers across all stages.</summary>
    void SendToAll(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable);

    /// <summary>Sends a payload to all connected remote peers currently in the local player's stage.</summary>
    void SendToStage(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable);

    /// <summary>Sends a payload to all connected remote peers currently in the specified stage.</summary>
    void SendToStage(StageType stage, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable);

    /// <summary>Sends a payload to a single remote peer by <see cref="IMultiplayerPlayer.PeerId"/>.</summary>
    void SendToPeer(ulong targetPeerId, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable);

    /// <summary>Raised on the Unity main thread when a message arrives on this channel.</summary>
    event Action<PluginMessage>? MessageReceived;
}

/// <summary>
/// Incoming plugin channel message payload and metadata.
/// Sealed class so future versions can add properties without breaking existing event subscribers.
/// </summary>
public sealed class PluginMessage
{
    public string ChannelId { get; }
    public ulong SenderPeerId { get; }
    public IMultiplayerPlayer? Sender { get; }
    public ChannelDelivery Delivery { get; }
    public bool IsStageScoped { get; }
    public StageType Stage { get; }
    public byte[] Data { get; }

    internal PluginMessage(
        string channelId,
        ulong senderPeerId,
        IMultiplayerPlayer? sender,
        ChannelDelivery delivery,
        bool isStageScoped,
        StageType stage,
        byte[] data)
    {
        ChannelId = channelId;
        SenderPeerId = senderPeerId;
        Sender = sender;
        Delivery = delivery;
        IsStageScoped = isStageScoped;
        Stage = stage;
        Data = data;
    }

    /// <summary>Creates a read-only <see cref="BinaryReader"/> over <see cref="Data"/>.</summary>
    public BinaryReader CreateReader()
    {
        return new BinaryReader(new MemoryStream(Data, writable: false), Encoding.UTF8, leaveOpen: false);
    }
}
