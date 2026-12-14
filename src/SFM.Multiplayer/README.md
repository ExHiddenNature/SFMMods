# Multiplayer

Play with your friends!

If you're comfortable port-forwarding on your router, you can host a game directly over IP:PORT. Otherwise, just use Steam P2P. Steam automatically proxies all traffic and hides your IP, so Steam P2P is recommended.

The default hotkey to open the multiplayer UI is `F8` (configurable in the Settings tab - The UI will open **once** automatically when the mod is first installed).

> [!WARNING]
> Compatibility with other mods is not guaranteed. When in doubt, **remove every other mod**.

> [!NOTE]
> This mod automatically sets your running Steam client to appear as playing "Spacewar", a hidden free app every Steam account has access to. It is officially used for Steamworks testing, though it is also commonly associated with unofficial/pirated games.
>
> It also sets a custom Steam rich-presence key (`"sfm"`) so friends playing with the mod can see you are in Secret Flasher Manaka; it isn't human-readable in Steam itself, though anyone familiar with this mod could recognize it.
>
> If you prefer to keep this hidden, install "Spacewar" via `steam://install/480` in your browser's address bar, then right-click it in Steam -> Manage -> Mark as private. Alternatively, set Game Details to Private in your Steam privacy settings or close Steam before launching the game.

## Features

- Synchronized player customization, animations, and NPCs
- Working elevators, doors, washing machines, and shared stage state
- Cross-player interactions for placed objects: toys (floor, wall, and benches), wearables (`Wear` or `Store`), handcuff keys, vibrator/piston remotes, and a synchronized **Backpack** tab in Inventory

## Usage

### IP

1. Make sure your router forwards the chosen port to your PC.
2. Open the **IP** tab and start hosting (optionally set a password).
3. Friends enter your `IP:PORT` and click **Connect** (with the password, if set).

### Steam

1. Make sure Steam is running before launching the game.
2. Open the **Steam** tab and click **Host**.
3. Click **Invite** and select the friends you want to invite.
4. Your friends must launch **Secret Flasher Manaka** first and _then_ accept the Steam invite, otherwise the join will fail.

**Only clients that were explicitly invited are allowed to connect.**

## Notes

I will try to address the remaining issues over time, though there are no guarantees. Everything else should be solid and playable.

- Futanari pill does not work
- NPC doorbells can break when someone gets caught
- Visual particles are not synchronized
- A proper leashes mod is in the works (similar to the sample in [API](./API.md))

Almost everything else—elevators, NPCs, toilet doors, washing machines, body customization, clothing, and shared objects—should work as expected.
