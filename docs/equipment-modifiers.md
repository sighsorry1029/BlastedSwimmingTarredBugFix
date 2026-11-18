# Equipment modifier float reads

2026-11-10. `EquipmentModifierOptimization` removes float boxing from the eight
reflection reads inside `Player.UpdateModifiers`. It preserves the original method,
slot branches, right/left/chest/legs/helmet/shoulder/utility/trinket summation order,
field-array indexing and partial updates when the original throws.

The narrow transpiler requires all eight supported `FieldInfo.GetValue` / float
unbox sites with their live source-field array and slot/shared-data inputs. It
changes only those call/unbox pairs. It does not replace the method, cache equipment
values, change update frequency, add options or alter stats/network/save policy.

Typed field accessors are cached by **FieldInfo reference identity**, not array
index or field name. Replacing/reordering the source array or changing an entry
therefore takes effect immediately. The bounded cache holds at most 128 accessors;
unsupported fields, custom FieldInfo implementations, static fields, unrelated/null
targets and accessor-generation failures retain the original reflection/unbox
behavior. Values are always read live. The accessor uses Harmony's explicit field
access API against the original, unpublicized game assembly.

Installation failure removes only this transpiler and leaves existing patches
alone. `Stop()` disables fast reads and clears the cache before the dedicated
Harmony owner is removed. Reinstallation does not duplicate a surviving hook.
Ordinary foreign prefixes/postfixes and unrelated IL are retained; an earlier
transpiler that changes a required read causes this feature to decline installation.

The idea was reviewed against FiresFixes 0.1.97, but this implementation retains
the original loop rather than copying its whole-method replacement or diagnostic
counters. [Review](../../OverallPerformance/refer/reviews/firesfixes-runtime-20261110.md).

## Validation

The isolated harness passed **196 checks for each original Valheim 1.0.21 client
and dedicated-server input against the final merged DLL**, with x64 Unity Mono
normal cleanup and exit 0. Test builds completed with zero warnings/errors.
Both original game DLL hashes are recorded in the test output.

The warmed helper benchmark allocated **240,000 B through reflection versus 0 B
through the typed reader for 10,000 float reads** on this host. This is an isolated
allocation comparison, not a game FPS or end-to-end player update benchmark.

The fixtures substitute engine object-offset/hash services and provide BepInEx's
threading helper for merged ServerSync initialization. No game DLL was publicized.
Actual game/client/host/server behavior and interaction with arbitrary external
patches have not been run. See [test procedure and scope](../tests/EquipmentModifiers/README.md).
