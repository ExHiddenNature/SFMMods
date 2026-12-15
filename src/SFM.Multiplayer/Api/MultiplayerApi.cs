using System;
using System.Collections.Generic;
using ExposureUnnoticed2.Master.Stage;
using SFM.Multiplayer.Api.Internal;

namespace SFM.Multiplayer.Api;

/// <summary>
/// Public modding entry point for SFM.Multiplayer.
/// </summary>
/// <remarks>
/// IMPORTANT — CROSS-ASSEMBLY ABI STABILITY CONTRACT:
/// Types in the <c>SFM.Multiplayer.Api</c> namespace are referenced across assemblies by external BepInEx plugins
/// that may not be recompiled when <c>SFM.Multiplayer</c> updates. To preserve binary compatibility with old mods:
/// 1. NEVER remove, rename, or change the namespace/signature/return type of existing public types or members.
/// 2. NEVER add optional parameters to existing methods (add a new overload instead).
/// 3. NEVER change a public property into a field (or vice versa), or expose internal/packet types here.
/// 4. NEVER require external mods to implement interfaces from this namespace; use delegates/events and sealed EventArgs.
/// 5. Only append new members, overloads, or new properties on sealed EventArgs/message classes.
/// </remarks>
public static class MultiplayerApi
{
    public const int CurrentApiVersion = 3;

    /// <summary>
    /// Singleton modding API instance. Safe to access during <c>BasePlugin.Load()</c>.
    /// </summary>
    public static IMultiplayerApi Instance => MultiplayerApiImpl.Instance;
}

/// <summary>
/// Read-only session view, player directory, lifecycle events, and plugin channel registry.
/// Implemented exclusively by <c>SFM.Multiplayer</c>; external mods must not implement this interface.
/// </summary>
public interface IMultiplayerApi
{
    /// <summary>Monotonically increasing API contract version for runtime feature checks.</summary>
    int ApiVersion { get; }

    /// <summary>Semantic version string of the loaded <c>SFM.Multiplayer</c> plugin.</summary>
    string ModVersion { get; }

    /// <summary>True when a multiplayer transport is active (hosting or connected to a host).</summary>
    bool IsConnected { get; }

    /// <summary>True when connected and the join handshake has completed.</summary>
    bool IsHandshakeComplete { get; }

    /// <summary>True when connected as the session host.</summary>
    bool IsHost { get; }

    /// <summary>True when connected and the local peer is the authoritative stage host for <see cref="LocalStage"/>.</summary>
    bool IsLocalStageHost { get; }

    /// <summary>Current stage loaded by the local player, or <see cref="StageType.None"/> if in menus/loading.</summary>
    StageType LocalStage { get; }

    /// <summary>
    /// Local player representation while connected and handshaken; returns <c>null</c> when disconnected.
    /// </summary>
    IMultiplayerPlayer? LocalPlayer { get; }

    /// <summary>
    /// All connected players globally across all stages (including the local player). Empty when disconnected.
    /// </summary>
    IReadOnlyList<IMultiplayerPlayer> Players { get; }

    /// <summary>
    /// All connected remote players globally across all stages (excluding the local player). Empty when disconnected.
    /// </summary>
    IReadOnlyList<IMultiplayerPlayer> RemotePlayers { get; }

    /// <summary>Looks up a connected player globally by peer ID, or <c>null</c> if not connected.</summary>
    IMultiplayerPlayer? GetPlayer(ulong peerId);

    /// <summary>Returns all connected players currently in the specified stage.</summary>
    IReadOnlyList<IMultiplayerPlayer> GetPlayersInStage(StageType stage);

    /// <summary>
    /// Registers an exclusive namespaced plugin channel (e.g. <c>"com.author.mod:channel"</c> or plugin GUID).
    /// Throws <see cref="InvalidOperationException"/> if the channel ID is already registered.
    /// </summary>
    IPluginChannel RegisterChannel(string channelId);

    /// <summary>Returns true if a plugin channel with the given ID is currently registered locally.</summary>
    bool IsChannelRegistered(string channelId);

    event Action<SessionConnectedEventArgs>? Connected;
    event Action<SessionDisconnectedEventArgs>? Disconnected;
    event Action<PlayerEventArgs>? PlayerJoined;
    event Action<PlayerLeftEventArgs>? PlayerLeft;
    event Action<PlayerStageChangedEventArgs>? PlayerStageChanged;
    event Action<LocalStageChangedEventArgs>? LocalStageChanged;
    event Action<StageHostChangedEventArgs>? StageHostChanged;
    event Action<PlayerAvatarEventArgs>? PlayerAvatarSpawned;
    event Action<PlayerAvatarEventArgs>? PlayerAvatarDespawning;

    /// <summary>
    /// Registers a dynamic interaction provider evaluated when the local player approaches a remote player.
    /// Pressing Interact (F) opens the native interact menu with options from all registered providers.
    /// Dispose the returned handle (e.g. in <c>BasePlugin.Unload()</c>) to remove the options immediately.
    /// </summary>
    IDisposable RegisterPlayerInteraction(
        string id,
        Func<PlayerInteractionContext, IReadOnlyList<InteractMenuOption>?> optionsProvider);

    /// <summary>
    /// Opens the game's native <c>InteractMenuPanelView</c> populated with custom options.
    /// </summary>
    void OpenInteractMenu(IReadOnlyList<InteractMenuOption> options);

    /// <summary>
    /// Registers a sub-tab UI inside <c>SFM.Multiplayer</c>'s <c>Plugins</c> tab.
    /// Dispose the returned handle (e.g. in <c>BasePlugin.Unload()</c>) to remove the tab immediately.
    /// </summary>
    IDisposable RegisterPluginTab(PluginTabRegistration registration);
}
