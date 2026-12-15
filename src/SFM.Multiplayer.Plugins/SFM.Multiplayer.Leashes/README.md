# Multiplayer Leashes

A sister mod for [**SFM.Multiplayer**](../../SFM.Multiplayer/README.md) that lets players leash each other, hold multiple leashes, chain leashes together, and tie leashes to walls.

## Requirements

- **SFM.Multiplayer >= 2.2.0** (uses the `[F]` player interaction registry and hosted `Plugins` tab API)

## Opening the Menu (`F8` → `Plugins` → `Leashes`)

- Press **`F8`** to open the Multiplayer menu and select **`Plugins`** → **`Leashes`**.
- Settings are stored in `BepInEx/config/SFM.Multiplayer.Leashes.json`.

### What You Can Do in the Leashes Tab

- **Status Banner**: Shows whether you are free, leashed by another player, or tied to a wall.
- **Leash & Visual Rope Settings**:
  - **Default Radius**: Adjusts the default tether circle radius (`2.0 m` default, `1.0 m` – `10.0 m`).
  - **Rope Sag**: Adjusts how much the visual rope dangles when slack (`0.15 m` default; set to `Straight` / `0` for a straight line).
  - **Rope Thickness**: Adjusts the thickness of the 3D rope (`0.018` default).
  - **Rope Color**: Enter a `#RRGGBB` hex color or click **Pick** to choose via quick presets and R/G/B sliders (`#A8202A` default).
  - These settings only apply to newly created leashes and are saved automatically to `BepInEx/config/SFM.Multiplayer.Leashes.json`.
- **Held Leashes**: View everyone whose leash you are holding, **Wall** / **Tie All to Wall** (when standing near a valid wall anchor surface), or **Unleash** / **Release All**.
- **Players in Stage**: Quickly **Attach**, **Grab**, **Wall**, or **Unleash** players in your current stage.

## Basic Usage

### Leashing, Grabbing & Unleashing

1. Walk close to another player (`1.65 m` proximity) until the **`<PlayerName> [F]`** prompt appears.
2. Press **`F`** to open the interaction menu and choose:
   - **Attach Leash**: Attaches a leash held by you (you can hold multiple leashes at once, and chains like `A -> B -> C` are allowed without loops).
   - **Tie Leash to Wall** *(when holding that player near a valid wall)*: Anchors their leash to the nearby wall surface.
   - **Grab Leash** *(when someone else holds them or they are tied to a wall)*: Transfers the leash holder to you.
   - **Unleash**: Removes the leash.
3. Alternatively, open **`F8` → `Plugins` → `Leashes`** and use the buttons for any player in the same stage.

### Wall Anchors

- Wall-anchored leashes show a small anchor marker on the wall.
- Other players can walk up to a wall anchor (`1.85 m` proximity) and press **`F`** to **Grab Leash** or **Unleash** it.
- Players tied to a wall cannot untie themselves from the wall prompt.

### Movement, Portals, Fast Travel & Escaping

- **Movement Radius**: While leashed, you can move freely inside the leash radius around your holder or wall anchor and are smoothly pulled behind your holder if they walk farther away.
- **Fast Travel & Portals**: Both **Fast Travel** and portals are disabled while you are leashed:
  - If held by another player, you automatically follow them whenever they travel through a portal or use Fast Travel (both cross-stage and same-stage).
  - If tied to a wall, you stay anchored in place.
- **Breaking Free**: Open the pause menu (**`ESC`**) and use **Emergency Escape** to immediately free yourself (for example, if tied to a wall or if a holder leaves you behind). Active leashes also break automatically on **Game Over** or disconnect.
