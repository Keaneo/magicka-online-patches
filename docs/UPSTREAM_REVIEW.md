# Upstream review, 6 December 2026

Community Patch is a mandatory, separately installed dependency. This project adds a small multiplayer layer; it does not replace the maintainer's stability work. The initial local candidate was reviewed before publication and reduced where the evidence did not justify its behavior.

## Baseline and comparison

Current upstream `main` and latest release 0.0.60 resolve to commit `a519c05f2e965458d100efbb654d08a3fd2d2bf7`. Its `Magicka.exe` Git blob is `22eac3884a9e51762d8126aaa7187c6730f710b7`, matching the independently calculated blob identity of the locally inspected payload. Its SHA-256 is `f9457611b5407f40a21548c979c7856d8bc4ef43c9fddcf5c4570494029e347d`. The comparison therefore covers the current published binary, not a presumed older implementation. [Pinned commit](https://github.com/Alexander-Aue-Johr/magicka-patch/commit/a519c05f2e965458d100efbb654d08a3fd2d2bf7).

Review included the changelog, added-source inventory and network lifecycle sources, focused issue searches, and metadata/IL inspection of the pinned binary. Absence of an issue search hit alone is not proof of a new defect. Where original game classes are not published as source, method names and original IL offsets below identify the inspected contract; full proprietary IL dumps are not committed.

## Quick Join retry: retained and narrowed

The initial `SubMenuOnline.ControllerA` search uses `playing == 0`. Its wider-distance retry in `OnRequestedLobbyList_QuickJoin` instead uses `joinable == 0` at IL `0053..005a`. `NetworkServer.OnCreatedLobby` publishes `joinable = "1"` at IL `0086..0090`, while `set_Playing` dynamically updates the `playing` key. No other literal-key writer of `joinable` was found. The original Steam executable and CP 0.0.60 contain identical Quick Join logic.

The reviewed correction changes the retry key to `playing`, retaining equality with zero. The first candidate changed the value to one; that would remove the initial search's pre-game restriction. That candidate was corrected. Valve documents that filters reset per request and nonjoinable lobbies are excluded through the native lobby flag. [Steam matchmaking API](https://partner.steamgames.com/doc/api/ISteamMatchmaking#RequestLobbyList).

This is a demonstrated contradiction in the current binary. The pinned-binary regression checks the new key and comparison. Actual Steam discovery remains untested.

## Quick Join candidate scan: retained as a bounded improvement

The callback requests up to ten results but checks only index zero at IL `0094`. If that entry has no game-server association, later available entries are ignored. The helper checks at most ten candidates in Steam's order and preserves native connection and fallback handling. Authored wrapper fixtures reproduce an unavailable first entry followed by an available later entry. They do not prove that a Steam server is reachable.

No upstream Quick Join correction was found in the reviewed sources/issues, and the published binary retains the original behavior. A disappearing association can still race the native recheck; automatic connection retry is not claimed.

## Packet boundaries and allocations: retained as defensive hardening

Both native network update methods reset a reusable reader and compare its cursor with the received byte count only after `ReadMessage`. The original reader's stream spans the entire receive buffer, so truncated fields can consume stale bytes beyond their packet. Current upstream retains this structure. The replacement stream exposes only the received bytes, with no length-growth clearing of newly received data.

The client checkpoint path reads an integer at `NetworkClient.ReadMessage` IL `1e3f`, then allocates at `1e48` before validating the remaining packet. The replacement uses the bounded byte decoder before allocation. String and byte counts are also bounded. Malformed length failures invalidate the rest of the packet before raising, since the native server can catch an I/O exception internally. Narrow dispatch recovery handles truncated/invalid-length fields and no-progress decoders.

These are structural gaps with authored malformed-packet regressions and actual-binary rewrite/readback checks. They have not been tied to the reported Reddit/Steam crashes or reproduced via live Steam. They must be described as defensive hardening, not proven cures for those reports.

Upstream's entity lifecycle, cached-template, authority and null-reference protections are distinct and remain intact. Issue 148 documents the reusable receive streams; issue 275 concerns zero-length checkpoint sending rather than this receive allocation. [Network lifecycle source](https://github.com/Alexander-Aue-Johr/magicka-patch/blob/a519c05f2e965458d100efbb654d08a3fd2d2bf7/docs/injected-source/Magicka.CommunityPatch/NetworkLifecycleCompatibility.cs), [network guard notes](https://github.com/Alexander-Aue-Johr/magicka-patch/blob/a519c05f2e965458d100efbb654d08a3fd2d2bf7/docs/reverse-engineering-notes/network-guard-telemetry.md), [issue 148](https://github.com/Alexander-Aue-Johr/magicka-patch/issues/148), [issue 275](https://github.com/Alexander-Aue-Johr/magicka-patch/issues/275).

## General action allowlist: retired

The initial helper assumed that actions without an implemented receiver handler were malformed. Native `Etherealize.Execute` itself emits action 16 / effect 38, which that allowlist rejects. General `ISpellCaster` paths for RandomMine/NorthPole also challenge its non-avatar restrictions. The original tests validated the policy's own assumptions, not all legitimate native senders.

The default runtime and patcher now exclude this guard. Its source and policy fixture are preserved under `research/`, outside the default solution and CI. No anti-cheat protection is claimed by the current package. A narrower equipment-index safeguard remains a candidate for native-method reproduction, not an enabled fix.

## Receive budget: removed

The first candidate capped receive attempts at 256 per update. No traffic capture, overload reproduction, or frame-time evidence justifies that threshold. It could delay normal loading traffic, so it was removed. Packet bounds still limit individual decode reads; no bandwidth, fairness or FPS claim follows from that.

## Existing upstream fixes: do not duplicate

Upstream already handles resource retention and disposal, scene transitions, excessive asset loading, obsolete service activity, stale pickups, host-owned spawns, status identity, syncing-player broadcasts and borderless loading/focus work. Preserve those mechanisms and reproduce any remaining problem before changing them. [Pinned changelog](https://github.com/Alexander-Aue-Johr/magicka-patch/blob/a519c05f2e965458d100efbb654d08a3fd2d2bf7/CHANGELOG.md), [borderless loading notes](https://github.com/Alexander-Aue-Johr/magicka-patch/blob/a519c05f2e965458d100efbb654d08a3fd2d2bf7/docs/reverse-engineering-notes/borderless-fullscreen-loading.md), [pickup issue 20](https://github.com/Alexander-Aue-Johr/magicka-patch/issues/20).

The upstream added-code snapshots are documentation, not a complete buildable game source tree. No repository-wide licence was found in the reviewed tree; component licences do not establish terms for unrelated implementations. This repository uses independently authored transformations and references upstream instead of copying its fixes or distributing game binaries. [Source snapshot policy](https://github.com/Alexander-Aue-Johr/magicka-patch/blob/a519c05f2e965458d100efbb654d08a3fd2d2bf7/docs/injected-source/README.md).

## Gate for future changes

Before enabling a change: identify its upstream baseline and overlap, show a concrete reproduction or native invariant, add a meaningful regression and normal-behavior control, review the smallest implementation, then collect the appropriate live evidence. Record whether a result came from an authored fixture, static native inspection, loopback processes, or real Steam gameplay. File hashes establish compatibility, not trustworthy peer execution.
