using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using SFM.Multiplayer.Api;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SFM.Multiplayer.Test;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency("SFM.Multiplayer")]
public class Plugin : BasePlugin
{
    public const string TestChannelId = "sfm.multiplayer.test:ping";

    public static new ManualLogSource Log = null!;
    private static IPluginChannel? _channel;
    private static int _pingCounter;

    public override void Load()
    {
        Log = base.Log;

        var api = MultiplayerApi.Instance;
        Log.LogInfo($"[SFM.Multiplayer.Test] Loaded! Using SFM.Multiplayer API v{api.ApiVersion} (Mod v{api.ModVersion}).");

        _channel = api.RegisterChannel(TestChannelId);
        _channel.MessageReceived += OnPluginMessageReceived;

        api.Connected += OnConnected;
        api.Disconnected += OnDisconnected;
        api.PlayerJoined += OnPlayerJoined;
        api.PlayerLeft += OnPlayerLeft;
        api.PlayerStageChanged += OnPlayerStageChanged;
        api.StageHostChanged += OnStageHostChanged;
        api.PlayerAvatarSpawned += OnPlayerAvatarSpawned;

        ClassInjector.RegisterTypeInIl2Cpp<TestPluginBehaviour>();
        AddComponent<TestPluginBehaviour>();

        Log.LogInfo($"[SFM.Multiplayer.Test] Press F7 to broadcast a test message to all players (Shift+F7 for stage-scoped unreliable).");
    }

    public override bool Unload()
    {
        var api = MultiplayerApi.Instance;
        api.Connected -= OnConnected;
        api.Disconnected -= OnDisconnected;
        api.PlayerJoined -= OnPlayerJoined;
        api.PlayerLeft -= OnPlayerLeft;
        api.PlayerStageChanged -= OnPlayerStageChanged;
        api.StageHostChanged -= OnStageHostChanged;
        api.PlayerAvatarSpawned -= OnPlayerAvatarSpawned;

        _channel?.Dispose();
        _channel = null;

        return base.Unload();
    }

    internal static void SendTestPing(bool stageScopedUnreliable)
    {
        var api = MultiplayerApi.Instance;
        if (!api.IsHandshakeComplete || _channel == null)
        {
            Log.LogWarning("[SFM.Multiplayer.Test] Cannot send test message: not connected to a multiplayer session.");
            return;
        }

        _pingCounter++;
        var local = api.LocalPlayer;

        Log.LogInfo(
            $"[SFM.Multiplayer.Test] Session snapshot: IsHost={api.IsHost}, IsLocalStageHost={api.IsLocalStageHost}, " +
            $"LocalStage={api.LocalStage}, TotalPlayers={api.Players.Count}");

        foreach (var player in api.Players)
        {
            Log.LogInfo(
                $"  - Peer={player.PeerId} Name='{player.Name}' Stage={player.CurrentStage} " +
                $"IsLocal={player.IsLocal} IsHost={player.IsHost} IsStageHost={player.IsStageHost} " +
                $"HasAvatar={player.HasSpawnedAvatar} Pos={player.Position} Clothes={player.State.CurrentClothes}");
        }

        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(_pingCounter);
            writer.Write(local?.Name ?? "Unknown");
            writer.Write($"Hello from {local?.Name ?? "Unknown"} (#{_pingCounter})!");
        }

        byte[] data = ms.ToArray();
        if (stageScopedUnreliable)
        {
            _channel.SendToStage(data, ChannelDelivery.Unreliable);
            Log.LogInfo($"[SFM.Multiplayer.Test] Sent stage-scoped unreliable ping #{_pingCounter} ({data.Length} bytes) to stage {api.LocalStage}.");
        }
        else
        {
            _channel.SendToAll(data, ChannelDelivery.Reliable);
            Log.LogInfo($"[SFM.Multiplayer.Test] Sent global reliable ping #{_pingCounter} ({data.Length} bytes) to {api.RemotePlayers.Count} remote peer(s).");
        }
    }

    private static void OnPluginMessageReceived(PluginMessage msg)
    {
        using var reader = msg.CreateReader();
        int seq = reader.ReadInt32();
        string senderName = reader.ReadString();
        string text = reader.ReadString();

        Log.LogInfo(
            $"[SFM.Multiplayer.Test] Received '{text}' (seq={seq}, from='{senderName}', peer={msg.SenderPeerId}, " +
            $"host={msg.Sender?.IsHost}, stageHost={msg.Sender?.IsStageHost}, senderStage={msg.Sender?.CurrentStage}, " +
            $"delivery={msg.Delivery}, stageScoped={msg.IsStageScoped}, targetStage={msg.Stage}, bytes={msg.Data.Length})");
    }

    private static void OnConnected(SessionConnectedEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] Connected! IsHost={e.IsHost}, LocalPeer={e.LocalPlayer.PeerId} ('{e.LocalPlayer.Name}')");

    private static void OnDisconnected(SessionDisconnectedEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] Disconnected. Reason: {e.Reason}");

    private static void OnPlayerJoined(PlayerEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] PlayerJoined: {e.Player.Name} ({e.Player.PeerId}) Stage={e.Player.CurrentStage} IsStageHost={e.Player.IsStageHost}");

    private static void OnPlayerLeft(PlayerLeftEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] PlayerLeft: {e.Player.Name} ({e.Player.PeerId}) Reason={e.Reason}");

    private static void OnPlayerStageChanged(PlayerStageChangedEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] PlayerStageChanged: {e.Player.Name} {e.OldStage} -> {e.NewStage} (IsStageHost={e.Player.IsStageHost})");

    private static void OnStageHostChanged(StageHostChangedEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] StageHostChanged: Stage={e.Stage} OwnerPeerId={e.OwnerPeerId} Owner='{e.Owner?.Name ?? "None"}'");

    private static void OnPlayerAvatarSpawned(PlayerAvatarEventArgs e)
        => Log.LogInfo($"[SFM.Multiplayer.Test] PlayerAvatarSpawned: {e.Player.Name} ({e.Player.PeerId}) GameObject='{e.GameObject.name}'");
}

public class TestPluginBehaviour : MonoBehaviour
{
    public TestPluginBehaviour(IntPtr ptr) : base(ptr) { }

    private void Update()
    {
        var kb = Keyboard.current;
        if (kb == null)
            return;

        if (kb.f7Key.wasPressedThisFrame)
        {
            bool shiftHeld = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            Plugin.SendTestPing(stageScopedUnreliable: shiftHeld);
        }
    }
}
