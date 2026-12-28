---
type: index
title: Documentation change log
scope: VHD-Studio
specificity: general
credibility: verified
generated: {at: 2026-10-08, by: agent}
---

# Documentation change log

Read this when you want to know what changed in the documentation and when. Append-only, newest last.

## 2026-10-08
- Created the OKF entry points: `AGENTS.md`, `docs/index.md`, this log, `docs/operations/` and
  `docs/decisions/`. Existing files (`SAFETY.md`, `PROPOSAL.md`, `images/`) keep their paths.
- Added [operations/website.md](operations/website.md): how `site/` is deployed to GitHub Pages and
  registered with Google Search Console.
- Added [decisions/001-landing-page-via-github-actions.md](decisions/001-landing-page-via-github-actions.md).
- `LICENSE.md` rewritten in the canonical MIT layout (title, copyright lines, unbulleted conditions, no
  BOM). The previous layout matched GitHub's MIT template at 71.5% (licensee 10.1.0, threshold 98%), so
  GitHub reported the license as `NOASSERTION`. The new file matches at 99.5%. Both copyright notices
  and the VHD Attach attribution are kept. The installer still ships it as `License.txt`.

## 2026-10-09
- Merged to `master` (08e38e6). Website run #1 built and deployed successfully; GitHub now detects the
  license as MIT.
- Corrected [operations/website.md](operations/website.md) and decision 001: with the Pages source
  still on "Deploy from a branch", the `deploy` job does not fail. GitHub's Jekyll build deploys as
  well, and the later deploy wins.

## 2026-10-10
- Added [product/password-protection-design.md](product/password-protection-design.md) and
  `product/index.md`: proposal to password-protect disks with BitLocker inside the VHDX, with the
  options that were ruled out. Not built.
- Added [product/drive-letters.md](product/drive-letters.md): fix for attached disks getting a drive
  letter the user already uses for a network or subst drive, and for a refused letter change leaving a
  volume without a letter.
- Rewrote [product/drive-letters.md](product/drive-letters.md): the service now remembers each volume's
  last drive letter and restores it on every attach, or gives a free one; the user's network and subst
  letters are sent by the UI with each attach. Replaces the UI-side letter move from earlier today.

## 2026-10-11
- Merged the drive-letter changes to `master` (4ae993a). Build #14 on Windows passed, including the three
  new elevated `DriveLetterTest` tests (22 of 22 elevated tests); marked
  [product/drive-letters.md](product/drive-letters.md) as verified.

## 2026-10-22
- Version 5.0.3: the changelog's "Unreleased" section became 5.0.3.

## 2026-10-23
- Added [VSUX.md](VSUX.md) and its documentation/product index entries for the shipped experimental
  mount lock: password prompts, safe detach, companion portability, eight-byte writes, standalone
  recovery and disposable-image verification. Updated [SAFETY.md](SAFETY.md) with its safeguards and
  limits, including read-only signature writes and interrupted sessions; corrected a joined list line.
- Updated [product/password-protection-design.md](product/password-protection-design.md) to distinguish
  the revised unencrypted mount-deterrence requirement from the original confidentiality goal.
  The BitLocker integration remains a proposal; VSUX is shipped in 5.1.0.
- Added the 5.1.0 section to [CHANGELOG.md](../CHANGELOG.md), retaining the 5.0.3 drive-letter changes.
  Updated [README.md](../README.md) and [the website](../site/index.html) for VSUX, recovery, signed
  releases and the retained drive-letter behavior; aligned the visible FAQ with its JSON-LD.
- Updated [BUILD.md](../BUILD.md) for production staging, standalone recovery, `-SignFile` signing
  and manual GitHub releases. Corrected its earlier claim that pushing a tag creates a release.
  Updated [operations/website.md](operations/website.md) to avoid stale installer-size estimates.
- Updated the [prototype guide](../Research/VsuPrototype/README.md) to describe its shared production
  core and independent recovery checks rather than the earlier pre-integration state.
- Updated [VSUX.md](VSUX.md) with successful 5.1.0 installer compilation using the official portable
  Inno Setup compiler, valid timestamped xGND signatures through `sign-file`, signed uninstallers,
  the recovery executable's help smoke check and matching uploaded installer hashes. Kept the original
  80 product tests and 19 VSUX checks identified as the initial integration verification.
- Added the 5.1.1 changelog for service-stop hangs during upgrades and incorrect runtime lookup after
  switching installer types. Updated [README.md](../README.md) and [the website](../site/index.html)
  to explain switching packages and the shared-runtime lookup policy.
- Updated [BUILD.md](../BUILD.md) with the disposable installer regression suite and its guarded
  `installerOnly` CI mode, covering upgrades from 5.1.0, stuck services, runtime switching and uninstall.
- Updated the build requirements to Inno Setup 7.1 or newer and documented the pinned, verified CI
  compiler, preventing an older compiler from retaining 5.1.0's previous uninstall callback.
- Added the 5.1.2 changelog and updated [README.md](../README.md), [VSUX.md](VSUX.md) and
  [the website](../site/index.html) for **New → VSUX (soft protected drive)** and the visible
  **Maintenance → Soft protection → Protect as VSUX…** action. Documented the blank locked
  creation result, first Attach and Disk Manager initialization, same-folder protection of an
  existing image, and the distinction between VSUX recovery diagnostics and a full backup.
- Updated [SAFETY.md](SAFETY.md) for the visible Soft protection Maintenance page, its full-backup
  exception, and new VSUX creation's locked detached result, destination-collision refusal and
  preservation of partial artifacts. Clarified that protected containers remain excluded from
  standard Maintenance operations.
- Added the 5.2.0 section to [CHANGELOG.md](../CHANGELOG.md) and updated
  [README.md](../README.md), [VSUX.md](VSUX.md) and [the website](../site/index.html) for
  single-file VSUX password records, explicit migration of earlier companion-based images,
  password-based conversion back to VHDX and optional recovery-information JSON exports.
  Explained that earlier JSON is retained as a backup, exports contain no password verifier,
  and standalone recovery still requires neither a password nor JSON. Kept the visible FAQ
  identical to its JSON-LD answer.
- Updated [SAFETY.md](SAFETY.md) to distinguish the raw writer's eight-byte signature boundary
  from the additional Windows VHDX metadata/header/log updates during initial protection,
  legacy upgrades and conversion back. Documented detached clean-image/password checks,
  refusal of existing destinations, preservation of unrelated metadata and adjacent JSON, and
  the need for a full backup before changing an existing image.
- Updated [VSUX.md](VSUX.md)'s disposable verification instructions to distinguish synthetic
  legacy-companion fixtures from native single-file protection checks and their byte-preservation
  baseline after initial metadata creation. Updated the prototype UI and CLI help to describe
  single-file VSUX and the expanded metadata write boundary. Updated the
  [prototype guide](../Research/VsuPrototype/README.md) for the same behavior, legacy migration,
  standalone recovery retaining embedded metadata and the historical scope of its original results.
- Clarified that independent recovery ignores invalid private password records while validating
  generic VHDX structures, and documented conversion's no-overwrite file-handle rename order
  and preservation of the original lock state during legacy upgrades.
- Documented VSUX drive access and explicit setup in [VSUX.md](VSUX.md), [README.md](../README.md),
  [the website](../site/index.html) and the 5.2.1 [changelog](../CHANGELOG.md): attached-volume
  Open controls, Disk Manager selection, and partition/format/letter steps when Explorer has no
  drive to show. Attach continues to leave initialization and formatting to confirmed actions.
- Documented the default-checked **Create one NTFS partition** option for new VHD, VHDX and VSUX
  in the [changelog](../CHANGELOG.md), [README](../README.md), [website](../site/index.html) and
  [VSUX guide](VSUX.md): one prepared data volume by default, an unchecked blank/custom-layout
  alternative, 64 MiB minimum, administrator approval, and creation-only formatting followed by
  safe detach and VSUX locking. Existing-image Attach remains separate from layout changes.
- Updated [SAFETY.md](SAFETY.md) for creation-only NTFS setup, exact backing-file checks,
  RAW/empty/zero-probe guards, safe detach before VSUX protection, and the blank opt-out.
- Replaced VSUX external-password-file terminology in [README.md](../README.md),
  [the website](../site/index.html), [VSUX.md](VSUX.md), [SAFETY.md](SAFETY.md),
  [product/password-protection-design.md](product/password-protection-design.md), the
  [prototype guide](../Research/VsuPrototype/README.md) and release history with recovery-file
  wording. Current images store password information inside the image; an optional exported
  recovery file contains diagnostics and is not a full backup. Earlier images still need their
  original recovery file until an explicit upgrade. Kept the visible FAQ identical to its JSON-LD.
- Documented automatic same-folder extension changes for **Protect as VSUX…** and
  **Convert back to VHDX…**: set or enter the password without a destination picker or extra
  confirmation, and report **File already exists** before the password prompt if the destination
  is taken. Existing files remain protected by the engine's no-overwrite checks.
- Updated [VSUX.md](VSUX.md), [SAFETY.md](SAFETY.md), [README.md](../README.md),
  [the website](../site/index.html) and the 5.2.2 [changelog](../CHANGELOG.md) for a temporary,
  per-user Windows-protected unlock-session record. Successful Attach enables password-free
  safe relock of the exact file; confirmed lock removes the record and failed relock keeps it
  for retry. Passwords are not cached and sessions cannot authorize Attach or conversion.
- Documented consolidated operation windows and removal of temporary drive letters during
  new-disk preparation in the 5.2.2 [changelog](../CHANGELOG.md).
- Clarified in [VSUX.md](VSUX.md), [SAFETY.md](SAFETY.md), [README.md](../README.md),
  [the website](../site/index.html) and the [changelog](../CHANGELOG.md) that successfully
  converting back to VHDX also removes that file's unlock-session record.

## 2026-10-26
- Added the 5.2.3 [changelog](../CHANGELOG.md) for volume-inspection handles retained during
  refreshes, which could prevent safe detach even after user files were closed. Updated
  [SAFETY.md](SAFETY.md) for immediate query-handle disposal and enumeration cleanup on errors.
- Added troubleshooting to [VSUX.md](VSUX.md) and [SAFETY.md](SAFETY.md): close the affected
  main-window process, then use Explorer's **Detach and lock** action without reopening it.
  Documented safe physical-device removal, full shutdown if Windows cannot safely eject, and
  that shutdown does not automatically relock VSUX. No force-detach or mounted-device unplug
  workaround is offered.
- Clarified the 5.2.3 [changelog](../CHANGELOG.md), [VSUX troubleshooting](VSUX.md) and
  [SAFETY.md](SAFETY.md) after a refusal persisted with the main window closed: the inspection
  leak is one possible blocker, and the Explorer retry is diagnostic rather than a guaranteed
  workaround. Other Windows volume blockers still need investigation when safe detach fails.

## 2026-10-28
- Added [product/automation.md](product/automation.md) and its product-index entry for the headless
  JSON CLI and local stdio MCP server: directory/write delegation, capacity limits, VHDX operations,
  configuration, durable request outcomes, operator recovery, portable handoff and verification.
- Updated [SAFETY.md](SAFETY.md) for explicit automation grants, caller-bound creation, exact-handle
  identity checks, strict attachment-state queries, pending-log refusal and unknown-outcome guards.
- Recorded safe-detach refusal of unexpected native device-path query errors in the Unreleased
  [changelog](../CHANGELOG.md); such failures must never bypass volume flushing and locking.
- Updated [README.md](../README.md), [the website](../site/index.html), [BUILD.md](../BUILD.md),
  [PROPOSAL.md](PROPOSAL.md) and the Unreleased [changelog](../CHANGELOG.md) for the first automation
  increment and installer inclusion. Existing visible FAQ and JSON-LD text remain identical.
- Documented CI's native automation workflow against the matching service on a disposable hosted
  runner in [BUILD.md](../BUILD.md); the step refuses existing services and cleans up its own.
- Updated [product/automation.md](product/automation.md), [SAFETY.md](SAFETY.md), and the Unreleased
  [changelog](../CHANGELOG.md) for journal reads that permit atomic replacement and normalized
  saved-path comparisons, with regression coverage for status snapshots and 8.3 directory aliases.
- Documented the persistent VHDX image ID in [product/automation.md](product/automation.md),
  [SAFETY.md](SAFETY.md) and the Unreleased [changelog](../CHANGELOG.md). The first service-backed
  CI run exposed that the content-change ID becomes stale after writable use; automation now uses
  the metadata disk ID while preserving maintenance/differencing identifiers.

## 2026-10-30
- Added [product/explorer.md](product/explorer.md) and its product-index entry for independent
  default double-click actions, explicit Open, ISO read-only attachment, upgrade preservation,
  Windows 11 menu placement and the scope of service-applied Explorer registrations.
- Updated [README.md](../README.md), [the website](../site/index.html) and the Unreleased
  [changelog](../CHANGELOG.md) for configurable defaults and the Maintenance menu checkbox.
  The visible FAQ and its JSON-LD are unchanged.
- Documented the disposable-runner installer checks for default-action preservation in
  [product/explorer.md](product/explorer.md).
- Updated [product/explorer.md](product/explorer.md), [BUILD.md](../BUILD.md),
  [README.md](../README.md), [the website](../site/index.html), and the Unreleased
  [changelog](../CHANGELOG.md) for directory-changing upgrades, verification of the recorded
  previous service path, and independent uninstall cleanup of VHD/VHDX and ISO default verbs.
  Documented the regression that upgrades into a new directory and uninstalls using its own log.

## 2026-10-31
- Updated [VSUX.md](VSUX.md), [SAFETY.md](SAFETY.md), [README.md](../README.md),
  [the website](../site/index.html) and the Unreleased [changelog](../CHANGELOG.md) for recovery
  offered when VSUX Attach fails because of a pending VHDX log. Recovery creates and verifies
  a full new VHDX copy, preserves the source, replays only the copy through Windows offline,
  and attaches the recovered copy read-only. Documented copy space, cancellation boundaries,
  preserved completed copies after replay failure, and the standalone tool's continued pending-log refusal.
- Clarified safe physical-drive removal, the difference between unlocked and mounted, and
  recovery limits for writes that never reached storage. The visible FAQ and its JSON-LD are unchanged.
- Extended [VSUX recovery](VSUX.md), [SAFETY.md](SAFETY.md), [README.md](../README.md),
  [the website](../site/index.html) and the Unreleased [changelog](../CHANGELOG.md) for the explicit
  in-place native replay after a verified metadata snapshot when Attach fails for a pending log
  on VSUX or ordinary VHDX, retaining source-preserving full verified copy recovery for VSUX. Documented variable
  snapshot coverage and size, source identity/hash checks before writes, post-repair snapshots/report,
  read-only attachment after repair, no automatic metadata rollback, and that a metadata snapshot
  is not a full backup or guaranteed undo.
- Updated the visible pending-log FAQ and its matching JSON-LD for explicitly confirmed repair
  after interactive ordinary VHDX Attach stops before service replay. Documented the **REPLAY**
  confirmation, configurable `%LOCALAPPDATA%\VHD Studio\Recovery` snapshot root, and unchanged
  full-backup Maintenance route and boot-time/noninteractive service policy.
- Matched [README.md](../README.md), [the website](../site/index.html), [VSUX.md](VSUX.md)
  and [SAFETY.md](SAFETY.md) to the final Soft protection recovery actions and elevated **REPLAY**
  confirmation. Recorded SHA-256 snapshot reread verification without claiming cache bypass,
  the displayed completed snapshot folder, and conservative in-place limits for journal/snapshot
  sizes, differencing disks, source growth and write targets outside captured declared regions.

## 2026-12-13
- Updated [Explorer actions](product/explorer.md), [safety](SAFETY.md), [README](../README.md),
  [the website](../site/index.html) and the [Unreleased changelog](../CHANGELOG.md) for
  administrator approval, per-extension command checks and the registered Open with handler.
- Documented pending-log detection before Windows opens a VHDX, retention of the verified
  pre-replay copy and its pending log, and the single read-only retry. Updated the matching FAQ
  and JSON-LD. [VSUX recovery](VSUX.md) also covers busy images, background inspection and
  preserving the selected backup folder through elevation.
- Clarified in [safety](SAFETY.md) that a checksum-verified full copy is retained even
  when Windows cannot open it as a virtual disk.
- Updated [safety](SAFETY.md), [README](../README.md), [the website](../site/index.html)
  and the [Unreleased changelog](../CHANGELOG.md) for startup skips on pending logs,
  backup identity checks, cancellation and detach outcomes. Matched the startup FAQ and
  JSON-LD. Updated [VSUX recovery](VSUX.md) for lock status after repair and
  [Explorer actions](product/explorer.md) for registration repair, legacy migration and
  preserved associations.
  Documented the EFS folder restriction and clarified that full-copy verification bypasses
  the file cache where supported. The changelog also covers Options save failures and
  startup from long installation paths.

## 2026-12-14
- Updated [safety](SAFETY.md), [VSUX recovery](VSUX.md), [Explorer actions](product/explorer.md),
  [README](../README.md), [the website](../site/index.html) and the [Unreleased changelog](../CHANGELOG.md)
  for USB removal, interrupted sessions, resumable backups, Recovery Center, strict data safety
  and Explorer diagnostics. Updated the visible startup and recovery FAQs and their JSON-LD.
- Clarified when in-place recovery creates an interrupted-session record and how Recovery
  Center finds saved hashes after a drive letter or filename changes in [safety](SAFETY.md).
- Updated [safety](SAFETY.md), [VSUX recovery](VSUX.md), [README](../README.md),
  [the website](../site/index.html) and the [Unreleased changelog](../CHANGELOG.md)
  for verified detach, session checks before offline changes, renamed VSUX files,
  resumable Maintenance backups and VSUX copies, and protected verification receipts.
  Matched the visible recovery FAQ and JSON-LD.
- Updated [safety](SAFETY.md), [VSUX recovery](VSUX.md), [README](../README.md),
  [the website](../site/index.html) and the [Unreleased changelog](../CHANGELOG.md)
  for VSUX relocking after an interruption, startup image identity checks, incomplete
  creation and conversion output, continuing a verified copy before replay and checking
  backup destinations. Synchronized the startup and upgrade FAQs with their JSON-LD.
- Documented the service compatibility check for saving startup image identities in
  [safety](SAFETY.md#startup-auto-mount).

## 2026-12-16
- Published the [5.3.0 changelog](../CHANGELOG.md#530) covering recovery and resumable
  backups, external drives, startup image checks, Explorer actions, installer fixes
  and VHDX automation.

## 2026-12-28
- Updated the [safety model](SAFETY.md), [VSUX guide](VSUX.md) and
  [automation guide](product/automation.md) for verified detach, copy recovery,
  startup retries, maintenance safeguards, scheduling and interrupted operations.
- Updated the [proposal](PROPOSAL.md), [README](../README.md), [website and FAQ](../site/index.html)
  and [5.4.0 changes](../CHANGELOG.md#540) for the desktop tools, storage
  checks, startup editor, installer behavior and automation commands.
- Documented the fast regression filter and hosted installer checks in [BUILD.md](../BUILD.md).
- Clarified dashboard identity checks and workspace reservations in [data safety](SAFETY.md).
  Updated the [automation guide](product/automation.md) for pending requests across roots,
  dependency scans after relocation and the FAT32 backup limit.
- Prepared the [5.4.0 release notes](../CHANGELOG.md#540), including how to verify
  a completed backup after an interrupted maintenance operation.
