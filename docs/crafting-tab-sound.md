# Crafting tab sound correction

Blasted includes the narrow correction previously supplied by
`CraftingTabSoundFix`. The module is enabled by default without a configuration
entry and runs only on graphical clients. The plugin installs it during `Start`.

Vanilla Craft and Upgrade callbacks create the group-change effect, while the
button's own callback can create another copy of the same sound or vibration.
Within one `Button.Press`, Blasted records effects actually created by the native
Craft/Upgrade callback. A later click effect is reused only when the button and
prefab references match. Button timers, listener order, UI state, hover and
selection effects remain in the original methods. Direct tab calls outside button
dispatch and unexpected effect return shapes keep the original behavior.

This is a vanilla UI correction. It does not patch VNEI or another mod's API.
Cloned tabs can benefit only when they use the same native callback path. It does
not extend to arbitrary Skills/Trophies buttons or suppress sounds globally for
the whole frame.

## Installation and cleanup

The standalone `sighsorry.CraftingTabSoundFix` registration or its ownership of
one of the six target methods makes Blasted yield this module. Chainloader's
registration is checked before installation, so the relative `Start` order does
not matter. No standalone file or foreign Harmony patch is removed by the module.
Runtime DLL hot swapping is unsupported.

The original private button field and method signatures are checked explicitly.
The two transpilers verify effect call counts, signatures and exception
boundaries. Failed installation disables effect reuse and removes only the exact
module patch methods already attempted. `Stop` also drops the current click
context. It does not remove unrelated methods sharing a Harmony owner ID.

## Validation

Original Windows x64 Valheim 1.0.21 client build 26249040 was used without
publicizing its managed assemblies. The relevant `ButtonSfx`, `Button`,
`EffectList`, `SetActiveGroup` and native Craft/Upgrade bodies were unchanged from
the standalone module's 1.0.20 analysis target.

The [fixture](../tests/CraftingTabSound/README.md) checks matching effect reuse,
original timers, unrelated/direct input, different prefabs, nested and exceptional
callback cleanup, disabled fallback, malformed IL rejection, standalone yield,
headless skip and isolated rollback. It also installs and removes all six hooks
from the final merged DLL by reflection. Recorded 2026-11-07: **60 assertions
passed**, followed by normal Mono cleanup with exit 0.

The common native x64 host uses Unity 6000.0.46f1 Editor Mono with the preserved
original game DLLs. The fixture substitutes native object creation, frame clock,
graphics/headless queries and a BepInEx managed initialization queue; it does not
launch the game or validate actual audio playback, controller input or VNEI.
