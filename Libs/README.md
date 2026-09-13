# Embedded ServerSync

`ServerSync.dll` is the reviewed `valheim-1.0.7-r1` common build and is merged
into this mod by ILRepack. It remains assembly version 1.0.0.0; its file version
is 1.0.0.1.

Source, license, build inputs, and verification are preserved under:
`C:\Users\blizz\.codex\references\valheim\integrations\serversync\versions\valheim-1.0.7-r1`.
The source is based on upstream commit
`c57c2aa54e07cdcc7630d6068699ea781622323e` and references the original Valheim
1.0.7 client and dedicated-server assemblies without publicizing them.

| Binary | SHA-256 |
| --- | --- |
| Original | `166956302A294E224474B26F4C7D58409084AD3F48BD0AF1FEB7551F229C8F60` |
| `valheim-1.0.7-r1` | `B4DD786997F4E90D770F09EF3E9D64154754FE7E8EDFB4841795751895B35846` |

The common build recompiles the three `ZRoutedRpc.Everybody` uses as the new
`const long = 0`, uses public `ZNet.IsAdmin(string)` for administrator checks,
and buffers the player, history, administrator, and time messages introduced or
reordered around the Valheim 1.0.7 peer handshake. Configuration keys, RPC
identifiers, version checks, FIFO flush order, and settings serialization remain
compatible with the previous embedded API.

The common build passed its recorded client/server builds, static checks, and
isolated socket-buffer tests. Actual host/client configuration synchronization,
reconnect, dedicated-server operation, and Steam/PlayFab crossplay still require
a game runtime test for this consuming mod.
