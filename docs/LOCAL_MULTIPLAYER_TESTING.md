# Two-client automated testing

Two isolated local game clients are a feasible development target, but they are not currently implemented or validated. Copying the executable twice does not give Magicka two independent online players. No game or Steam process was launched during this investigation.

## What the inspected build actually does

The pinned Community Patch 0.0.60 executable still requires `SteamAPI.Init` in `Program.Main` and AppID 42910. Its LAN discovery calls Steam matchmaking-server APIs. `DirectConnect(ulong)` is a Steam lobby lookup followed by a Steam server ID; the uint address overload uses Steam server ping/query APIs. The `+connect` command-line address is consumed and discarded in the inspected build. `+connect_lobby`, `+password` and `-window` do not supply a separate local transport.

Gameplay packets use client `SteamNetworking` and host `SteamGameServerNetworking` P2P calls. Admission calls `SteamUser.InitiateGameConnection`, `SteamGameServer.SendUserConnectAndAuthenticate`, and waits for genuine approval. Two processes logged into the same local Steam user do not obtain separate user identities. Valve defines `GetSteamID` as the current logged-in user's identity. [Steam user API](https://partner.steamgames.com/doc/api/ISteamUser#GetSteamID).

No managed process-name or mutex singleton check was found. This is not evidence that Steam, the native wrapper, graphics, or audio support two concurrent instances.

## Why a test backend needs explicit engine support

`NetworkManager.get_State()` and several loader/world/menu paths recognize the concrete native `NetworkServer` and `NetworkClient` types. An arbitrary new `NetworkInterface` implementation would be treated as offline or fail native casts. Those types are internal and unsealed; an injected in-assembly subclass is possible, but normal base constructors immediately call Steam. A development transport therefore needs explicit local-mode construction, role and peer identity handling, admission, and packet routing. It is not a switch to an existing independent LAN mode.

Profile and settings files are relative to the game directory (`SaveData/Profile.sav`, `SaveData/Settings.sav`). Startup changes the current directory itself. A different launcher working directory alone does not isolate profiles. Separate physical test roots or an explicit profile-path adapter are required. Steam auto-cloud effects have not been assessed.

## Implemented offline process fixture

The standalone test command now runs `tools/Magicka.Revival.Lab`: twelve loopback scenarios plus an independent owned-process timeout/cleanup probe. Both peers are actual child processes using the production net8 packet reader. Each run records process IDs, exit codes, exact milestones and stdout/stderr under ignored `artifacts/lab/`. The parent checks acknowledgements and recovery, and attempts each child's cleanup independently even when another cleanup fails.

This completes the first process-fixture foundation, not in-game testing. The transport is a custom 4,096-byte TCP fixture protocol; it is not Magicka's native packet format or Steam discovery. See [fixture usage and limits](../tools/Magicka.Revival.Lab/README.md) and [the inspected native integration contract](NATIVE_LAB_CONTRACT.md).

## Development milestones

1. Completed the first independent two-process fixture with local peer IDs, a per-run session token, bounded framing, a parent-distributed endpoint, delay/fragment/burst/malformed/disconnect cases and isolated output. It tests packet handling; it does not yet test game-state synchronization, packet loss, in-game multiplayer or Steam matchmaking.
2. Prototype an explicit development-only game transport while preserving native client/server role expectations. Keep its local IDs and admission separate from real Steam authentication. Do not synthesize Steam approval callbacks or weaken production admission checks.
3. Add a test driver using native game hooks to select a level, ready participants, cast known actions and record state milestones. Use bounded run durations, process ownership, isolated profiles, deterministic seeds where available, timeouts, frame-time/memory samples and local result files. Detect initialization failure, stale state, disconnect, divergence and timeout explicitly.
4. Run repeated local joins, loading, revival, restart/disconnect and level changes. Compare upstream-only and patched configurations. Replay controlled delay/loss/burst cases without treating altered transport as proof of production behavior.
5. Validate real Steam discovery, authentication, callback timing and transport with two independent real accounts in isolated environments. This can be two PCs or a separately validated VM/session arrangement on one PC; no such environment is configured here.

Existing offline suites continue in CI while this work proceeds. They do not launch the game, download it, or upload its binaries. Live launches remain subject to the workspace's per-launch approval until the user authorizes a concrete automated run scope. The continuous testing goal remains active; no indefinite launch loop is armed.
