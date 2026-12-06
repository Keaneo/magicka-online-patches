# Retired action policy experiment

This directory is excluded from the shipped runtime, default solution, staging, and CI. It preserves the first action-ownership experiment for investigation and history. Do not enable these rules in a game patch.

The upstream review found that native `Etherealize.Execute` emits action 16 / effect 38, which this allowlist rejects. General native spell-caster paths also challenge its non-avatar restrictions. The original fixture validates invented policy rules; its passing assertions do not prove compatibility with native gameplay. These rules were therefore retired from the default patch rather than labeled as anti-cheat protection.

Future authority checks need actual native send/receive reproductions, normal-action controls, and CLR 2/in-game validation. See [the upstream review](../docs/UPSTREAM_REVIEW.md).
