# Blasted Swimming Tarred Bug Fix

Blasted clears stuck swimming and tarred effects after you leave water or a tar pit, including when you teleport out. It also merges compatible meshes on nearby buildings and ruins.

![Side-by-side views of a Viking overlooking a dense field of wooden structures](https://i.ibb.co/TB3r6sSw/blastedmeshfpsincrease.png)

*In this densely built area, the FPS counter rose from 48 to 104 with building mesh merging enabled.*

![A Viking suspended above rocky ground in a forest](https://i.ibb.co/V0SWV6Cv/blasted.gif)

*The swimming bug can follow your character onto dry land.*

## Other fixes

### Water and tar

- If the game misses the moment you leave water or tar, your character rechecks contact and clears the old liquid state on dry land. A successful teleport also clears contact with the liquid you left behind.
- Water and tar stop updating characters, carts and other floating objects that have left their bounds. Leaving one water volume still lets another overlapping volume keep you afloat. Repeated exit events can no longer drive the contact count below zero.
- Prevents cleanup errors when a partly initialized liquid volume unloads. The game releases only the buffers that volume actually created.

### Creatures and multiplayer

- Deathsquitos recognize your active bug repellent even when another client or the server controls their AI. Their usual detection rules apply again when the effect expires.
- When a creature despawns, broken status-effect visuals are cleaned up even if their network object is already gone. If creature removal stops partway through, Blasted clears the leftover character entry and enemy health bar.
- Area effects drop destroyed characters from their contact lists before applying the next effect.

### World loading and terrain

- Cleans up stale links to destroyed or unloaded network objects that can leave the game waiting for an area that has already loaded.
- Keeps a temporary object marked for removal while its owner's network deletion is pending, preventing it from being recreated in the meantime.
- When a zone has duplicate terrain-edit records, Blasted keeps the one with the most recorded edits after checking ownership and snow data. If the live and saved snow records conflict or cannot be verified, it leaves the records in place.
- In the Deep North, cultivating already modified ground can skip a terrain rebuild when the ground paint and settled snow are unchanged. Edits at tile edges still rebuild normally. Terrain saves and grass updates follow the game's usual rules.
- Reserves space for terrain heights when a tile initializes and checks for nearby queued rebuilds in one pass. When zones are due to unload, repeated occupancy checks can share one scan within that update.

### Crafting, sound and interface

- A single click on **Craft** or **Upgrade** no longer plays the same sound or controller vibration twice. Distinct effects on the same click still play.
- Cooking stations reuse the keys for each slot's item, cooking time and cooking state when reading or saving them.
- A looping sound source can register only once with the audio manager.
- The F2 player list can display Korean character names even when the game interface uses another language.
- Unlock summaries wait for the local player to return if the HUD tries to show one during respawn.
- Signs skip late text updates once their network data is gone.
- Destroying the settings window disconnects its graphics controls from future settings updates.

### Equipment, physics and rendering

- Reads current equipment bonuses directly from supported fields across all eight equipped slots, including trinkets. Changes to equipped items still take effect normally.
- Reuses the names for regular and alternate hotbar inputs across frames.
- Avoids temporary arrays in three-axis distance checks and when reading contact points for characters, impact effects and floating terrain.
- Building support checks reuse the piece's transform and search its own colliders directly. Support strength and collapse rules stay the same.
- Skips rewriting a building material when its snow level is already correct. A completed material fade also stops reapplying its final values to the same renderers.
- On merged buildings and ruins, hammer highlights use the original renderers. When a piece breaks, the game can still choose debris from the parts that were visible.

### Building rendering

**Building render mode** is on by default for new configurations. Building support, damage and drops still follow the game's rules. Wood grain and stone shading can look different up close. Turn merging off if you prefer the original appearance. Updates keep your saved choice.

## Compatibility

ESP structure tooltips and hammer highlighting still work on merged pieces. If Valheim Community Patch or another recognized building renderer is installed, Blasted leaves building rendering to it.

MagicPlugin fixes are maintained in InteropFixes.

Blasted includes liquid cleanup from MyPitsDontLeak by AzumattDev and scene cleanup from Scenic by ComfyMods. Installing either original gives it priority for its own fix. [MyPitsDontLeak (MIT-0)](https://github.com/AzumattDev/MyPitsDontLeak) · [Scenic (GPL-3.0)](https://github.com/redseiko/ComfyMods/tree/main/Scenic)

[GitHub repository](https://github.com/sighsorry1029/BlastedSwimmingTarredBugFix)
