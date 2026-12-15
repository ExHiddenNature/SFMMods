using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Api;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Core;

public sealed class LeashNetworkSync : IDisposable
{
    public const string ChannelId = "sfm.multiplayer.leashes:main";

    private const byte MsgAttachOrUpdate = 1;
    private const byte MsgDetach = 2;
    private const byte MsgSyncSnapshot = 3;
    private const byte MsgHolderStageTransition = 4;
    private const byte MsgHolderWarpPosition = 5;

    private readonly IPluginChannel _channel;
    private readonly LeashManager _manager;
    private bool _disposed;

    public LeashNetworkSync(LeashManager manager)
    {
        _manager = manager;
        _channel = MultiplayerApi.Instance.RegisterChannel(ChannelId);
        _channel.MessageReceived += OnMessageReceived;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _channel.MessageReceived -= OnMessageReceived;
        _channel.Dispose();
    }

    public void SendAttachOrUpdate(LeashRecord record)
    {
        if (_disposed || !MultiplayerApi.Instance.IsHandshakeComplete)
            return;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgAttachOrUpdate);
            WriteRecord(w, record);
        }

        _channel.SendToAll(ms.ToArray(), ChannelDelivery.Reliable);
    }

    public void SendDetach(ulong targetPeerId, ulong revision, DetachReason reason)
    {
        if (_disposed || !MultiplayerApi.Instance.IsHandshakeComplete)
            return;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgDetach);
            w.Write(targetPeerId);
            w.Write(revision);
            w.Write((byte)reason);
        }

        _channel.SendToAll(ms.ToArray(), ChannelDelivery.Reliable);
    }

    public void SendSnapshotToPeer(ulong peerId, IReadOnlyList<LeashRecord> records)
    {
        if (_disposed || !MultiplayerApi.Instance.IsHandshakeComplete || records.Count == 0)
            return;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgSyncSnapshot);
            w.Write(records.Count);
            for (int i = 0; i < records.Count; i++)
                WriteRecord(w, records[i]);
        }

        _channel.SendToPeer(peerId, ms.ToArray(), ChannelDelivery.Reliable);
    }

    public void SendHolderStageTransition(ulong targetPeerId, StageType targetStage)
    {
        if (_disposed || !MultiplayerApi.Instance.IsHandshakeComplete)
            return;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgHolderStageTransition);
            w.Write((int)targetStage);
        }

        _channel.SendToPeer(targetPeerId, ms.ToArray(), ChannelDelivery.Reliable);
    }

    public void SendHolderWarpPosition(ulong targetPeerId, StageType stage, Vector3 position, float rotationY)
    {
        if (_disposed || !MultiplayerApi.Instance.IsHandshakeComplete)
            return;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgHolderWarpPosition);
            w.Write((int)stage);
            w.Write(position.x);
            w.Write(position.y);
            w.Write(position.z);
            w.Write(rotationY);
        }

        _channel.SendToPeer(targetPeerId, ms.ToArray(), ChannelDelivery.Reliable);
    }

    private void OnMessageReceived(PluginMessage msg)
    {
        try
        {
            using var r = msg.CreateReader();
            byte kind = r.ReadByte();

            switch (kind)
            {
                case MsgAttachOrUpdate:
                {
                    var record = ReadRecord(r);
                    _manager.ApplyRemoteAttachOrUpdate(msg.SenderPeerId, record);
                    break;
                }
                case MsgDetach:
                {
                    ulong targetPeerId = r.ReadUInt64();
                    ulong revision = r.ReadUInt64();
                    var reason = (DetachReason)r.ReadByte();
                    _manager.ApplyRemoteDetach(msg.SenderPeerId, targetPeerId, revision, reason);
                    break;
                }
                case MsgSyncSnapshot:
                {
                    int count = r.ReadInt32();
                    if (count < 0 || count > 256)
                        return;

                    var list = new List<LeashRecord>(count);
                    for (int i = 0; i < count; i++)
                        list.Add(ReadRecord(r));

                    _manager.ApplyRemoteSnapshot(msg.SenderPeerId, list);
                    break;
                }
                case MsgHolderStageTransition:
                {
                    var targetStage = (StageType)r.ReadInt32();
                    _manager.OnRemoteHolderStageTransition(msg.SenderPeerId, targetStage);
                    break;
                }
                case MsgHolderWarpPosition:
                {
                    var stage = (StageType)r.ReadInt32();
                    var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    float rotY = r.ReadSingle();
                    _manager.OnRemoteHolderWarpPosition(msg.SenderPeerId, stage, pos, rotY);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[LeashNetworkSync] Failed processing message from {msg.SenderPeerId}: {ex}");
        }
    }

    private static void WriteRecord(BinaryWriter w, LeashRecord record)
    {
        w.Write(record.TargetPeerId);
        w.Write((byte)record.AnchorKind);
        w.Write(record.HolderPeerId);
        w.Write((int)record.WallStage);
        w.Write(record.WallPosition.x);
        w.Write(record.WallPosition.y);
        w.Write(record.WallPosition.z);
        w.Write(record.WallNormal.x);
        w.Write(record.WallNormal.y);
        w.Write(record.WallNormal.z);
        w.Write(record.Radius);
        w.Write(record.RopeThickness);
        w.Write(record.RopeSagAmount);
        w.Write(record.RopeColorHex ?? "#A8202A");
        w.Write(record.Revision);
    }

    private static LeashRecord ReadRecord(BinaryReader r)
    {
        return new LeashRecord
        {
            TargetPeerId = r.ReadUInt64(),
            AnchorKind = (LeashAnchorKind)r.ReadByte(),
            HolderPeerId = r.ReadUInt64(),
            WallStage = (StageType)r.ReadInt32(),
            WallPosition = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            WallNormal = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            Radius = r.ReadSingle(),
            RopeThickness = r.ReadSingle(),
            RopeSagAmount = r.ReadSingle(),
            RopeColorHex = r.ReadString(),
            Revision = r.ReadUInt64(),
        };
    }
}
