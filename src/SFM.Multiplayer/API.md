# SFM.Multiplayer Modding API (`SFM.Multiplayer.Api`)

`SFM.Multiplayer` exposes a read-only session/player directory and a namespaced **Plugin Channel** messaging system (similar to Minecraft plugin channels) so external BepInEx mods can build multiplayer features—such as player leashing, custom coop missions, or PvP minigames—without modifying `SFM.Multiplayer` itself.

---

## Project Setup

### 1. Reference `SFM.Multiplayer.dll`

In your mod's `.csproj`, reference `SFM.Multiplayer.dll` with `<Private>False</Private>` so it is not copied into your mod's output folder:

```xml
<ItemGroup>
  <Reference Include="SFM.Multiplayer">
    <HintPath>$(PluginsFolder)\SFM.Multiplayer.dll</HintPath>
    <Private>False</Private>
  </Reference>
</ItemGroup>
```

*(If your mod lives inside this monorepo, use `<ProjectReference Include="..\..\SFM.Multiplayer\SFM.Multiplayer.csproj"><Private>false</Private></ProjectReference>`.)*

### 2. Declare the BepInEx Dependency

For a multiplayer-only mod:

```csharp
[BepInPlugin("com.yourname.mymod", "My Multiplayer Mod", "1.0.0")]
[BepInDependency("SFM.Multiplayer")]
public class Plugin : BasePlugin
{
    public override void Load()
    {
        var api = SFM.Multiplayer.Api.MultiplayerApi.Instance;
        // ...
    }
}
```

> [!TIP]
> **Optional / Soft Dependency (Singleplayer-compatible mods)**:
> Use `[BepInDependency("SFM.Multiplayer", BepInDependency.DependencyFlags.SoftDependency)]`, check `BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("SFM.Multiplayer")`, and keep all references to `SFM.Multiplayer.Api` inside a separate helper class so .NET does not JIT-load `SFM.Multiplayer.dll` when it is absent.

---

## Cross-Assembly Binary Compatibility (ABI Stability)

`SFM.Multiplayer.Api` lives directly inside `SFM.Multiplayer.dll` and is consumed across assemblies by compiled external mods that may not be recompiled when `SFM.Multiplayer` updates.

For external mod authors:
- **Do not implement** `IMultiplayerApi`, `IMultiplayerPlayer`, `IPlayerSyncedState`, or `IPluginChannel` in your mod. Subscribe to events and consume the instances returned by `MultiplayerApi.Instance`.
- Use `api.ApiVersion` to feature-detect capabilities introduced in newer `SFM.Multiplayer` versions.

For `SFM.Multiplayer` maintainers:
- **Never** remove, rename, or change the signature/return type of existing members in `SFM.Multiplayer.Api`.
- **Never** add optional parameters to existing methods (add a new method overload instead).
- **Never** turn a property into a field or expose internal/packet classes (`NetworkPeer`, `BasePacket`, etc.) in `SFM.Multiplayer.Api`.
- Prefer sealed `EventArgs` / message classes so new read-only properties can be added safely.

---

## Core Concepts

### Entry Point & Session State (`IMultiplayerApi`)

Access the singleton via `MultiplayerApi.Instance` (safe to call during `BasePlugin.Load()`):

- `IsConnected`: `true` while hosting or connected to a host.
- `IsHandshakeComplete`: `true` after joining/hosting handshake finishes.
- `IsHost`: `true` if the local player is the session host.
- `IsLocalStageHost`: `true` if connected and the local player is the authoritative owner of `LocalStage`.
- `LocalStage`: current `StageType` (`StageType.None` when in menus/loading).
- `LocalPlayer`: `IMultiplayerPlayer?` for the local player (`null` when disconnected).
- `Players`: globally synced `IReadOnlyList<IMultiplayerPlayer>` across **all stages** (empty when disconnected).
- `RemotePlayers`: globally synced `IReadOnlyList<IMultiplayerPlayer>` excluding the local player (empty when disconnected).
- `GetPlayer(ulong peerId)` / `GetPlayersInStage(StageType stage)`.

### Read-Only Player Views (`IMultiplayerPlayer` & `IPlayerSyncedState`)

Every `IMultiplayerPlayer` is **strictly read-only**—there are no mutators like `EquipClothes(...)`. If your mod wants to affect the local player (e.g., pulling them with a leash or changing equipment), mutate the local `PlayerController` / `GameState` directly and `SFM.Multiplayer`'s existing hooks will replicate the result to everyone else.

Available properties on `IMultiplayerPlayer`:
- Identity & roles: `PeerId`, `Name`, `IsLocal`, `IsHost`, `IsStageHost` (globally synced across all stages), `IsConnected`.
- Stage & scene object: `CurrentStage` (`StageType`), `IsInLocalStage`, `GameObject`, `HasSpawnedAvatar`, `IsVisible`, `Position`, `RotationY`.
- Cached multiplayer state (`player.State`):
  - `HasEquipmentState`, `HasAnimationState`
  - `CurrentClothes`, `ClothesAState`, `ClothesBState`
  - `IsHandcuffed`, `AttachedHandcuffType`, `IsFutanari`
  - `IsCrouching`, `IsBareta`, `IsEcstasy`, `MoveSpeed`
  - `ActiveCosplayParts`, `HasCostume(CostumeType)`, `HasAdultGoods(MAdultGoodsType)`

> [!NOTE]
> `player.GameObject` may be `null` when a remote peer is in another stage, has not spawned yet, or during scene transitions. Subscribe to `PlayerAvatarSpawned` and `PlayerAvatarDespawning` (or check `player.HasSpawnedAvatar`) before attaching Unity components or renderers to a remote puppet.

### Namespaced Plugin Channels (`IPluginChannel`)

Register a unique channel namespace—use your BepInEx plugin GUID or `"author.mod:subchannel"`:

```csharp
IPluginChannel channel = MultiplayerApi.Instance.RegisterChannel("com.author.leash:state");
channel.MessageReceived += msg =>
{
    using var reader = msg.CreateReader();
    // read custom binary payload...
};
```

- **Collision check**: `RegisterChannel` throws `InvalidOperationException` if another mod already registered the exact same channel ID locally.
- **Host relay**: `SFM.Multiplayer` relays plugin channel messages through the host even if the host does **not** have your external mod installed.
- **Anti-spoofing**: The host overwrites `SenderPeerId` with the true sending peer ID before relaying, and messages never echo back to the sender.
- **Routing scopes**:
  - `SendToAll(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)`
  - `SendToStage(byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)`
  - `SendToStage(StageType stage, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)`
  - `SendToPeer(ulong targetPeerId, byte[] data, ChannelDelivery delivery = ChannelDelivery.Reliable)`
- **Payload limits**:
  - Hard maximum: **65,536 bytes (64 KB)** per message.
  - Recommended maximum for `ChannelDelivery.Unreliable`: **<= 1,100 bytes** to fit within UDP/relay MTU without fragmentation or drops.
- **Main-thread execution**: All `MessageReceived` and lifecycle events run on the Unity main thread during `Update()`.

### Player Interaction Registry (`[F]` Prompt & Native Menu — API v2+)

Multiple sister mods can register proximity `[F]` interactions on remote players without colliding over hotkeys or `InteractMenuPanelView` patches:

```csharp
IDisposable handle = MultiplayerApi.Instance.RegisterPlayerInteraction(
    "com.author.mymod:actions",
    ctx =>
    {
        // Return null or empty to hide options for ctx.Target
        return new[]
        {
            new InteractMenuOption("Wave", () => WaveAt(ctx.Target), priority: 10),
        };
    });

// Dispose on plugin unload so options disappear immediately:
handle.Dispose();
```

- When `LocalPlayer` approaches a remote puppet for which at least one registered provider returns an option, `SFM.Multiplayer` displays `<PlayerName> [F]` and opens the native `InteractMenuPanelView` when pressed.
- Sister mods can also open the same native menu for custom world interactables (such as wall anchors) via `MultiplayerApi.Instance.OpenInteractMenu(options)`.

### Hosted `Plugins` Sub-Tabs (API v3+)

Instead of registering separate UniverseLib windows, hotkeys, and camera/input blockers, sister mods can mount their UI directly under **`F8` → `Plugins` → `<Title>`**:

```csharp
private IDisposable? _tabHandle;
private MyPluginTab? _tabView;

_tabHandle = MultiplayerApi.Instance.RegisterPluginTab(
    new PluginTabRegistration("com.author.mymod", "My Mod", parent =>
    {
        _tabView = new MyPluginTab(parent);
    })
    {
        OnRefresh = () => _tabView?.Refresh(),
        OnUpdate = () => _tabView?.Update(),
        Order = 0,
    });

// Dispose on plugin unload so the sub-tab and its UI are removed immediately:
_tabHandle.Dispose();
```

- `SFM.Multiplayer` handles the `F8` toggle hotkey, cursor visibility/lock state, and camera/input blocking automatically while the menu is open.
- When no sister mods are registered, the **Plugins** tab displays a `"No plugins installed."` placeholder.

---

## Example: Leash Mod Pattern

```csharp
using System.IO;
using System.Text;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using SFM.Multiplayer.Api;
using UnityEngine;

public sealed class LeashModController
{
    private const byte MsgPullToward = 1;
    private readonly IPluginChannel _channel;

    public LeashModController()
    {
        var api = MultiplayerApi.Instance;
        _channel = api.RegisterChannel("sfm.leash:main");
        _channel.MessageReceived += OnMessageReceived;
        api.PlayerLeft += e => DetachLeashFor(e.Player.PeerId);
        api.PlayerStageChanged += e => DetachLeashFor(e.Player.PeerId);
    }

    // Called by holder's local simulation when the leashed peer is too far away
    public void SendPull(ulong targetPeerId, Vector3 anchorPos, float maxDistance)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(MsgPullToward);
            w.Write(anchorPos.x);
            w.Write(anchorPos.y);
            w.Write(anchorPos.z);
            w.Write(maxDistance);
        }

        // Fast, stage-targeted peer message; no need for reliable ordering on per-frame tug
        _channel.SendToPeer(targetPeerId, ms.ToArray(), ChannelDelivery.Unreliable);
    }

    private void OnMessageReceived(PluginMessage msg)
    {
        using var r = msg.CreateReader();
        byte kind = r.ReadByte();
        if (kind == MsgPullToward)
        {
            var anchor = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float maxDist = r.ReadSingle();

            // Mutate ONLY the local player; SFM.Multiplayer syncs the new position automatically
            var pc = PlayerController.Instance;
            if (pc != null)
            {
                Vector3 delta = pc.transform.position - anchor;
                if (delta.magnitude > maxDist)
                {
                    pc.transform.position = anchor + delta.normalized * maxDist;
                }
            }
        }
    }

    private void DetachLeashFor(ulong peerId) { /* cleanup rope visuals */ }
}
```

---

## Reference Sample

See [src/SFM.Multiplayer.Plugins/SFM.Multiplayer.Test](../SFM.Multiplayer.Plugins/SFM.Multiplayer.Test/Plugin.cs) for a minimal working addon mod that logs lifecycle events and broadcasts test payloads on `F7` (`Shift+F7` for stage-scoped unreliable).
