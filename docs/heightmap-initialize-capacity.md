# Heightmap initialization capacity

`HeightmapInitializeCapacity` reserves the known `(width + 1)²` height-list capacity before the original `Heightmap.Initialize` fills it. It does not replace the fill loop, count, stored heights, texture/material creation, rebuild scheduling, or terrain save policy.

Already initialized lists and sufficient capacity do nothing; existing capacity is never reduced. Malformed negative/overflowing dimensions and null lists retain the original path. Harmony field injection uses the original private list, and a preceding prefix's `__runOriginal=false` is respected. Failure to match the target/field contract skips only this module. Stop disables the helper before its own Harmony owner is removed.

This is always applied after successful installation, with no configuration option. It is unrelated to the removed terrain ready-queue capacity feature.

The idea was reviewed against FiresFixes 0.1.97 and the original game; this implementation retains the original loop rather than importing its bulk-copy/pooling machinery. [Original client/server test scope](../tests/HeightmapCapacity/README.md).
