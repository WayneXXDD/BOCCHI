# BOCCHI Carrot Hunt 4.3.0.0 port

Upstream: [OhKannaDuh/BOCCHI](https://github.com/OhKannaDuh/BOCCHI/tree/5fd7e13f95b37022177a2f8a757062277991fb1e), commit `5fd7e13f95b37022177a2f8a757062277991fb1e`, AGPL-3.0-or-later. Original attribution and repository license remain in effect.

The complete 2,088-line CarrotHunterService is compiled and runs North Horn hunts through Carrot43Runtime. Its routing, phase machine, item confirmation/retries, double-spawn handling, bunny interaction, region ordering, hop-cost selection, empty-pad confirmation and bounded stuck recovery are retained. South Horn and all non-carrot modes retain their existing implementation.

`port.json` records every import/namespace conversion and explicit engine adaptation. CI verifies exact pinned upstream Git blob hashes and reproduces every compiled source from its reference. North Horn pad/crystal data are extracted from the same upstream commit. Small host adapters retain the old Ocelot 1.1.5 Return/Lifestream and combat integrations; this is not a wholesale BOCCHI 4.x upgrade. The local pad adapter retains verified runtime observations through upstream CarrotPadCatalog correction/deduplication; upstream crowdsourcing HTTP uploads and the 4.x config/UI are intentionally not introduced.

Documented engine adaptations: measured west-wall checkpoint (map 3.5, 34.9), do not bypass it when a carrot loads, native action-lock/item-cast checks, movement progress/remount pacing, cancellation before local diversions, testable native-call dependency, and host death/recalculate entry points. Phantom job, gearset, Ninja Hide, Pandora auto-open hold and release, mount/dismount helpers use the pinned upstream behavior with legacy API adapters. Self-defence keeps the original 10-second outrun grace and this fork's existing BossMod/BMR/Prome integrations.

Settings remain `BOCCHI.Config` in assembly/InternalName `BOCCHI`, with all existing config classes, commands and migration logic unchanged. No replacement 4.x configuration is written. Tests cover persisted values and the actual core phase machine. These checks do not substitute for in-game navigation testing.
