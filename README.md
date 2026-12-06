# Magicka Online Patches

An experimental, standalone multiplayer layer for the original Magicka, built on the existing [Magicka Community Patch](https://github.com/Alexander-Aue-Johr/magicka-patch). The immediate aim is dependable online co-op for an optional Endless mod; the multiplayer fixes belong here so other mods can use the same base. This repository does not require Endless.

**Install both layers:** players must first install the supported Community Patch from its maintainer, then apply our compatible multiplayer additions. Community Patch is a mandatory external dependency, not code or game binaries bundled by this repository. Version 0.0.60 is the currently pinned baseline; other versions need an explicit compatibility review. See [patch-dependencies.json](patch-dependencies.json).

This is development source, not a supported release. The reviewed default candidate covers Quick Join selection/filtering and packet decoding. The upstream audit retired the first action allowlist and an unmeasured receive limit; they are not shipped as anti-cheat or performance fixes. Each new change must be checked against upstream and supported by a regression or reproduction. Offline tests do not establish online gameplay, matchmaking success, or performance gains. The next acceptance milestone is reproducible two-client game testing.

## Build and test

Requires the .NET 8 SDK. Building the authored runtime and tools does not require the game or XNA.

```powershell
./scripts/Build-RevivalPatch.ps1
./scripts/Test-RevivalPatch.ps1 -SkipPinnedBinary
```

The test script includes an isolated two-process loopback fixture: twelve transport/packet scenarios plus an owned-process timeout/cleanup probe. It exercises the net8 packet reader across real IPC, while game execution and Steam remain untouched. Local JSON evidence stays under ignored `artifacts/lab/`. See [the fixture](tools/Magicka.Revival.Lab/README.md).

For local metadata/rewrite checks, obtain the pinned prerequisite payload with `./scripts/Get-CommunityPatch.ps1`, then run `./scripts/Test-RevivalPatch.ps1`. The downloader verifies the maintainer's files-only release; it does not install or run it. `./scripts/Stage-RevivalPatch.ps1` prepares local transformed files under ignored `artifacts/revival/`. Do not distribute those game files.

- [Implementation and live acceptance](docs/MULTIPLAYER_PATCH.md)
- [Upstream review](docs/UPSTREAM_REVIEW.md)
- [Two-client testing](docs/LOCAL_MULTIPLAYER_TESTING.md)

## History and contributions

Git history begins with the existing experimental candidate. Earlier development is not reconstructed as invented commits. Keep changes small, record the upstream baseline, add a meaningful reproduction or regression, and include what was actually tested. Check the upstream project before proposing a fix already handled there. Report core stability issues upstream where appropriate.

Game executables, DLLs, assets, save files, credentials, downloaded packages, and local logs stay out of version control. The original game and Community Patch remain their respective authors' work. No rights to their code or assets are granted by this repository.
