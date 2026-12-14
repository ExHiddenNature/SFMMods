# Window Resize

Lets you freely resize the game window in windowed mode, and adds launch options to set the window size and position at startup.

## Launch Options

Useful if you launch multiple game instances via a script or frequently switch layouts.

- `-x`: X position of the window on screen.
- `-y`: Y position of the window on screen.
- `-w`: Width of the window.
- `-h`: Height of the window.
- `-windowed`: Forces the game to launch in windowed mode.

If a console window is open, you can also use `-cx`, `-cy`, `-cw`, and `-ch` to set its position and size.

Both `-arg value` and `-arg=value` formats are supported.
