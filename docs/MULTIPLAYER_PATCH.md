# Magicka Revival multiplayer patch

Revival 0.1.0 is a development candidate for the original Magicka's ordinary online campaign and challenge modes. It adds narrow, independently authored multiplayer changes to Community Patch 0.0.60. Its own `Magicka.Revival.sln`, runtime, patcher, tests and staged package require no Endless components. Endless is a separate optional game mode. Offline verification and local staging are available; live Steam, rendering, and multiplayer results are pending.

## Build and prepare

From the workspace, using the .NET 8 SDK:

```powershell
./scripts/Build-RevivalPatch.ps1
./scripts/Test-RevivalPatch.ps1
./scripts/Stage-RevivalPatch.ps1
```

For a subsequent candidate, pass a fresh `-StagingDirectory` beneath `artifacts/revival/`. The default is `artifacts/revival/multiplayer-0.1.0`. `-WhatIf` previews staging. Staging never installs files or starts the game. It creates a locally transformed executable, the CLR 2 / .NET 3.5 runtime, a patch report, and a manifest with hashes and explicit unvalidated status. Source inputs remain unchanged. The patcher refuses vanilla, Endless, unknown, and already transformed executables and refuses to overwrite output files.

The supported executable is exactly SHA-256 `f9457611b5407f40a21548c979c7856d8bc4ef43c9fddcf5c4570494029e347d`. All game-facing code targets `net35` with C# 3 syntax. The `net8.0` runtime target is only for authored offline fixtures. The runtime has no dependency on Endless, XNA, a new Steam client, or a separately initialized Steam session.

Keep transformed game binaries under ignored `artifacts/`. A public distribution should contain authored code/tools that transform the player's own supported installation. Do not redistribute the transformed game executable. Existing local Endless installations and backups are not changed by this work. A separate transactional install/restore route is still needed before an installed Revival playtest; do not use the Endless installer for this payload.

## Implemented behavior

**Quick Join:** native code requests up to ten Steam results but checks only result zero. The new helper scans at most ten candidates in Steam's order and selects the first lobby that currently publishes a nonzero game-server ID. The original callback still rechecks the server and performs the connection or LAN fallback. This skips missing server advertisements; it does not prove a server is reachable or retry failed connections automatically. The wider-distance retry also changes its numerical filter from `joinable == 0` to `joinable == 1`, matching the host's published value. Password, version, slot, and native privacy rules retain their existing handling.

**Packet boundaries:** both native receive paths originally decode using a stream with the entire reusable buffer as its length. They compare the cursor with the actual received count only after decoding a message. The replacement stream exposes only current packet bytes, preventing a short packet from consuming stale bytes from an earlier packet. Its logical length can grow without clearing newly received bytes, copying the packet, or allocating another reader. String and byte-array lengths are checked against the remaining packet before allocation. Each string uses an independent UTF-8 decode. A narrow dispatcher discards the remaining packet on truncated reads, malformed string lengths, or a decoder that fails to advance. Other game exceptions keep their normal behavior. This is not transactional rollback of any game mutation that preceded a decode failure.

**Receive work:** each native network update performs at most 256 receive attempts. Additional queued packets remain for a later update. The server still follows its native flush/maintenance path. This bounds queue draining during a burst; it is not a wall-clock frame deadline, bandwidth limit, per-peer fairness policy, or measured FPS improvement. The threshold is provisional until combat and loading traffic are captured.

**Basic defensive validation:** server and client CharacterAction paths check the transport-provided sender before native action dispatch and server relay. Attached avatar input actions must belong to that native gamer; clients retain trusted host relay behavior and ordinary mesh delivery. Guards also reject invalid actions, unimplemented target/effect combinations whose native defaults throw, invalid conjure/cast enums, nonfinite timestamps, and invalid equipment indices or missing items. Drop and deferred-check counts stay in memory; there is no per-packet file logging or upload.

This is limited input-spoofing and crash hardening. Native effects can legitimately target another player's avatar, so those operations retain existing authority handling. Native actions queued before a Player is attached also retain their initialization behavior. Other packet types, movement/damage authority, arbitrary float and handle validation, malicious hosts, peer attestation, and cheat detection remain open work. There are no bans or process scans. Matching file hashes establish compatibility, not trustworthy peer execution.

**Existing stability and performance work:** upstream 0.0.60 remains the prerequisite for its resource lifetime, memory pressure, scene transition, asset loading, and obsolete-service fixes. Its release includes a delayed EnterSync/disconnected-sender correction. Revival does not duplicate or claim authorship of those fixes. [Upstream project](https://github.com/Alexander-Aue-Johr/magicka-patch), [pinned release](https://github.com/Alexander-Aue-Johr/magicka-patch/releases/tag/0.0.60).

The client checkpoint path also reads through the bounded byte-array decoder before allocation. Malformed length failures invalidate the rest of the packet before raising an exception, because the native server can catch an I/O exception internally. This prevents a malformed field's leftover bytes from being reinterpreted as subsequent messages.

## Verification

The solution includes independent Revival action, matchmaking, packet, and patcher harnesses. They use authored inert objects and wrapper fixtures; no game code or Steam service executes. Packet fixtures cover valid binary/string decoding, Unicode, malformed/truncated length prefixes, bounds, stale tails, disposal, and repeated long/short/long packets. Matchmaking fixtures cover missing advertisements, disappearing lobbies, result order, fallback, and hostile result counts. Action fixtures cover ownership, host relay, native effects, invalid values and unavailable bindings.

The patcher also rewrites the actual pinned executable and reads it back with Cecil. It checks the original instruction contracts, exact injected signatures, assembly-reference preservation, branch targets, and evaluation-stack depths. This verifies preparation, not CLR type verification or live gameplay. Test counts and hashes are emitted by the commands and staged report; no gameplay or performance success is inferred from them.

On 6 December 2026 the standalone solution built with zero warnings/errors. All four harnesses passed: 128 action checks, 16 matchmaking checks, 135,438 packet checks, and 38 patcher checks. The staged candidate has 13 semantic hooks. Its three manifest entries were rehashed successfully; local verification is recorded at `artifacts/revival/multiplayer-0.1.0/verification.json`. The executable SHA-256 is `b47db95fd38e286643f5663981548e6bb82bd437f49b412ece1c6fd53e3eed6c`. It was not installed or launched, and Steam delivery and live performance remain unmeasured.

## Live acceptance before release

Use the same candidate and Community Patch baseline on two PCs, then four. Each game launch requires the user's explicit approval under this workspace's established playtest policy. No launch authorization is inferred from a successful build or stage.

1. Establish an upstream-only comparison: repeated joins and campaign transitions, one challenge session, reconnect after a disconnected peer, and at least one extended session. Record host/client crash reports, build hashes, elapsed time, working set, and frame-time median/p95/p99 under the same settings and workload.
2. Verify Quick Join with unavailable first results and a later advertised server; verify wider-distance searches, full/passworded/private lobbies, cancellation and host disappearance. Confirm actual connection success separately from server advertisement selection.
3. Exercise normal campaign/challenge combat, all cast forms, weapon/staff actions, revival, possession/effects, loading queues, hot join and mixed local/remote players. A valid input rejected by a guard is a release blocker. Exercise Chapter/DLC selection after late arrivals and network pumping during focus loss as separate reproduction leads.
4. On an isolated test session, exercise short/malformed packets and traffic bursts, confirming clean packet recovery and subsequent valid traffic. Check checkpoint synchronization and large native message batching. Ensure the 256-attempt budget does not starve loading or trigger normal-session timeouts.
5. Repeat long sessions and level changes while comparing frame times, memory, disconnects, and join success to upstream-only results. Claim performance or stability improvement only for reproduced, measured differences. A partial failure followed by silence must not be counted as success.

No dedicated server, relay replacement, complete authoritative simulation, or broad networking rewrite is included. Those require substantially more protocol work and separate acceptance tests.

## Player reports informing this work

Reports are reproduction leads, not proof of a shared cause. Original-game sources reviewed on 6 December 2026:

- A returning co-op player reports crashes across levels and across old and newer PCs; comments mention transitions and cutscenes. [Reddit crash report](https://www.reddit.com/r/magicka/comments/1t9n96n/magicka_keeps_crashing_how_to_fix/).
- The original game's Steam review feed includes BR1LL14NC3's 10 May 2025 multiplayer complaint and Exostin's 12 January 2024 recommendation to use a fix. [Steam reviews](https://steamcommunity.com/app/42910/reviews/?browsefilter=toprated).
- A 23 December 2020 discussion reports friends unable to see each other's online lobbies. A moderator's focus-loss explanation needs controlled reproduction. [Steam lobby discussion](https://steamcommunity.com/app/42910/discussions/0/2998799976090665945/).
- The partly outdated pinned FAQ describes non-host crashes when selecting Challenge/PvP/DLC content, with reselecting the level after everyone joins as its workaround. [Steam FAQ](https://steamcommunity.com/app/42910/discussions/0/305509857558338401/).

Prominent cheating reports concerning Magicka 2 were excluded from the original-game evidence. Basic defensive checks are useful without claiming evidence of widespread cheating in this title.
