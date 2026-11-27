# BlastedSwimmingTarredBugFix

![](https://i.ibb.co/V0SWV6Cv/blasted.gif) <br>
Fixes stuck swimming and tarred states, with additional fixes and optimizations for vanilla Valheim. <br>

## Features

- **Water and tar:** Fixes stuck swimming or tarred states, including after teleports and missed trigger exits.
- **Object cleanup:** Handles invalid scene objects, incomplete creature cleanup and stale references in effect areas.
- **Terrain:** Keeps the most-modified terrain compiler in each zone when duplicates agree on snow state. Conflicting records stay in place. Skips unchanged snow rebuilds.
- **Runtime optimizations:** Reduces repeated allocations and lookups in equipment modifiers, collision handling, hotbars, cooking, building support and terrain initialization.
- **Effects and audio:** Skips completed fades and redundant building snow material updates, and prevents duplicate looping-sound registration.
- **Crafting:** Prevents duplicate sound and vibration effects from Craft / Upgrade tab clicks.
- **Bug repellent:** Lets remote creature AI recognize each player's active repellent.
- **Player list:** Adds Korean font support for names in the F2 panel.
- **UI cleanup:** Releases graphics settings handlers when a window is destroyed and guards sign and unlock-message updates during teardown or respawn.

Mod-specific integrations, including MagicPlugin fixes, are maintained in InteropFixes.

## Credits

- [MyPitsDontLeak](https://github.com/AzumattDev/MyPitsDontLeak) by AzumattDev (MIT-0)
- [Scenic](https://github.com/redseiko/ComfyMods/tree/main/Scenic) by ComfyMods (GPL-3.0)

[Source code](https://github.com/sighsorry1029/BlastedSwimmingTarredBugFix)
