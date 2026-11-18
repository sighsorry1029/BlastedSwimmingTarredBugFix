# Bug repellent state for remote AI

Implemented 2026-11-07 against preserved original Valheim 1.0.21 Windows x64 client
build 26249040 and dedicated server build 26266951. The relevant original
`BaseAI`, `MonsterAI`, `SEMan`, `SE_Stats`, and `StatusEffect` C# extracts match
between those roles. No game assembly is publicized or rewritten on disk.

## Scope and authority

`MonsterAI.PheromoneFleeCheck` originally examines the target player's local
`SEMan` list. That list is ordinarily populated on the player's own peer, while
the Deathsquito AI can execute on another peer. The relevant owner is the
individual creature's AI/ZDO owner; there is no zone-owner test in this method.

Blasted now publishes the distinct creature `m_name` values targeted by the
local player's actual active `SE_Stats.m_pheromoneFlee` effects. It supplements
only an original false result for a remote Player. Original true results,
local-player results, non-player targets, and a foreign prefix that replaces
the original check remain unchanged. Flee distance, attack conditions, effect
duration, damage, and ownership are not changed.

The writer requires both `Player.m_localPlayer` identity and a valid owned
player view. A peer taking ownership of somebody else's Player ZDO does not
gain the authoritative status list and therefore must not publish its empty
replica. It can still read the last published value. If the actual local
player loses ownership, publication pauses and reconciles on the first
eligible mutation/update after ownership returns. Consequently an abnormal
player-ZDO takeover can delay publishing expiry during that interval; this
does not claim to solve arbitrary externally modified player ownership.
Ordinary creature-AI ownership changes require no new message or state copy.

This is always enabled when its contracts/install succeed, with no separate
configuration option. The drinker and the peer executing the creature AI need
this implementation. Blasted's existing required server/client installation
policy applies; server-only installation is insufficient. CommunityPatch is
not a dependency and mixed CommunityPatch/Blasted protocol interoperability is
not added.

## State and lifetime

- One namespaced ZDO string key,
  `sighsorry.blastedswimmingtarredbugfix.PheromoneFlee.v1`, replaces delta counters.
  Its payload is `1;` followed by decimal UTF-16 lengths, `:`, and exact names.
  Names are distinct and sorted ordinally. An empty value means no protection.
- The reader validates the entire bounded payload before accepting a match:
  unknown versions, missing lengths, oversized values, and malformed trailing
  data fall back to the original false result. There are at most 64 targets and
  8,192 UTF-16 characters. Bound violations stop this optional feature locally.
- Finalizers on the original `SEMan.Update`, both `AddStatusEffect` overloads,
  `RemoveStatusEffect(int,bool)` and `RemoveAllStatusEffects` reconcile the real
  remaining list. An original exception is returned unchanged. Refreshing one
  effect does not increment anything; removing one of two equivalent effects
  does not prematurely clear protection.
- Reconciliation scans only the existing local player's effects at these
  boundaries. It uses reusable lists and a cached ordinal comparison delegate;
  native prefab component lookup is cached while the target is active. There
  is no global player/AI scan, timer, custom RPC, or per-frame payload encoding.
- Encoding occurs only when the distinct set changes. Every eligible pass
  also compares the current stored string, so ownership recovery or a stale
  value is repaired even when the cached set did not change. An absent empty
  state creates no custom field and no revision increment. ZDO writes happen
  only when the desired value differs.
- `SEMan.OnDestroy`, `Player.OnDestroy`, scene teardown, and module Stop clear
  only the still-owned, exactly recorded publication and release all caches.
  Cleanup checks captured player/view/ZDO identity **and ZDO UID**, since ZDO
  object references can be pooled/reused. It does not clear a replacement ZDO
  or write after losing ownership. Network delivery uses ordinary ZDO timing.
- A module error disables only this correction, attempts to clear its owned
  publication, and logs once. It does not stop, remove, or synthesize effects,
  alter other mods' hooks, or replace an original exception.

## Verification

The linked fixture and the final merged DLL each passed 76 checks with the
preserved original client DLLs; the final merged DLL also passed the same 76
checks with the original dedicated-server DLLs. Both final runs used the x64
Unity Mono host and completed normal runtime cleanup with exit 0.

Final merged DLL SHA-256:
`0831950DE7FDD022A25D565569DB1F2863DBB1C413E66ECFE0D79764FEF303CB`.

The fixture installs/removes all nine production method hooks and exercises
the original SEMan add, refresh, remove, expiry, remove-all and OnDestroy bodies,
original ZDO string storage/revision logic, and original pheromone comparison
with a test-only native component adapter. Checks cover stacked effects,
multiple targets, unchanged revision, original exception identity and retained
list truth, source replacement, ownership loss/recovery, remote replica
ownership, pooled UID/view replacement, invalid payloads, and foreign original
replacement. Warmed 0/1/3-target cases each allocated **0 bytes per original
SEMan.Update** over 1,000 iterations, with no additional revision or component
lookup. This is managed fixture allocation evidence, not a game FPS benchmark.

The fixture substitutes Unity object-offset/animation-hash services, native
names, component lookup, and start/stop audiovisual work. Player/scene teardown
callbacks are exercised directly; native scene destruction is not run. Missing
native-call diagnostics for JIT-compiled but bypassed name/destruction paths
are expected in this isolated host. Actual multiplayer delivery, Deathsquito
behavior, player reconnection, and Unity teardown remain unverified in-game.

See [fixture instructions](../tests/BugRepellent/README.md),
[client output](../tests/BugRepellent/results/client-merged.log), and
[server output](../tests/BugRepellent/results/server-merged.log).
