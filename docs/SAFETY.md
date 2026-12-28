# VHD Studio data-safety model

VHD Studio changes disks and disk images, so its design goal is that **no action in the tool loses
user data unless the user explicitly chose a destructive action and confirmed it**. This document
lists the safeguards and how they are tested. It is intended for administrators, security reviewers
and change-approval boards.

## Principles

1. **Never replace or delete what we didn't create.** New disks, conversions and backups use
   create-new semantics and refuse existing files. A resumable backup can continue its own
   partial file after checking the saved bytes. Recopying a damaged final portion requires
   confirmation and a verified separate copy of that portion first. Other operations can
   clean up their own incomplete output on failure or cancellation. Backup cleanup
   checks the destination's file identity. If cleanup cannot safely remove incomplete
   output, VHD Studio reports that a file may remain.
   On failed or cancelled fixed VHD creation, cleanup uses only the handle held on the
   newly created file. If Windows created a disk or converted it and VHD Studio cannot
   verify ownership of the output, the app leaves it in place and reports the destination.
   Never mount an incomplete image. Use a new name to retry.
2. **Never write to a mounted read-only disk.** A read-only VHD/VHDX/ISO attach never modifies
   the image, not even to replay a pending VHDX log. VSUX must restore its eight-byte signature
   before mounting and mask it after safe detach, including for read-only use; its payload stays read-only.
   Its separate protection, upgrade and conversion actions update VHDX container metadata.
3. **Back up before changing in place, and make sure the backup is usable.** Maintenance
   operations that modify an existing file offer a backup, enabled by default whenever there is
   enough free space. Full image backups must be uncompressed, unencrypted and non-sparse.
   Destinations that would inherit Windows Encrypting File System (EFS) encryption are refused.
   The copy is flushed and reread, bypassing the file cache where supported.
   Its SHA-256 hash must match the source. Ordinary Maintenance backups must also open as virtual disks.
   If Windows rejects a checksum-verified copy, VHD Studio stops and keeps the copy.
   **Replay log** preserves an exact copy with the pending log, which may prevent Windows
   from opening it. With backup selected, VHD Studio verifies the copy's attributes and
   matching pending header, blocks writers to the copy during replay and retains it even
   if replay fails. Windows replays only the original.
   VSUX soft protection skips the full backup. An optional diagnostics export is not a backup.
   Make a full backup before protecting, upgrading or converting an existing VSUX image.
   Outside strict mode, the separate pending-log repair after an interactive Attach failure can save a
   verified metadata snapshot after explicit confirmation. This modifies the original, and the
   snapshot is not a full backup or guaranteed undo. Maintenance's Replay log retains its full-backup option.
4. **Refuse rather than guess.** Operations stop when a disk is attached, in use, changed since it
   was selected, protected, or short of space. In every one of these cases nothing is changed.
5. **Only interrupt what is safe to interrupt.** Compact and convert can be cancelled.
   Pausing or cancelling a backup during copying or verification stops the following operation,
   even if the verified copy is already complete. Resize, merge and log replay cannot be
   interrupted once started.
6. **Explain, then confirm.** Every change shows a plain-language summary and, in Disk Manager, the
   equivalent PowerShell command. High-impact actions require typed confirmation.
7. **Record changes.** Privileged operations write to an append-only audit log. Manual and
   local Maintenance backups also save verification receipts in the user's profile.

## Safeguards by area

### Attach / detach (service, runs as Local System)
| Risk | Safeguard |
|---|---|
| Another user uses the service to read or modify disks they cannot access | The virtual disk is **opened with the caller's own token**, so Windows checks the caller's rights against the exact file being opened. Only the privileged attach or detach call on that handle runs as SYSTEM, which removes any check-then-use path race. Clients that refuse impersonation (identification-level tokens) are rejected, and any access that cannot be verified is denied. |
| Path tricks (junctions, symbolic links, hard links, 8.3 names) | Paths through junctions, links or mount points are refused, and the path must resolve to itself. Hard-linked files are refused for non-admins and for every auto-mount entry, which is re-checked at each boot. Network shares require an administrator, because a remote server cannot verify an impersonated user's access. |
| Rogue or remote pipe clients and servers | The pipe allows local authenticated users only to read and write data (no instance creation) and denies network logons. It rejects remote clients and must be the first instance, so it can't be squatted. Clients send commands only after verifying the pipe is served by the installed service process. |
| Forced detach of someone else's disk | Detaching a disk attached read/write requires write access to its file. Outside strict mode, "Detach anyway" (open files) requires an administrator. VHD Studio refuses forced detach while another attached disk's image is stored on it. |
| Detaching while files are open loses unsaved data | Safe detach flushes, locks and dismounts volumes first. If files are open, **Retry** is the default. **Cancel** leaves the disk attached. The desktop detach commands report cancellation with exit code 2, or 1 if any disk failed. |
| "Initialize" wipes an existing partition table | The service initializes only disks that are blank: no MBR signature, no GPT header, and an all-zero first MiB. |
| Mounting into an arbitrary folder as SYSTEM | Mount folders require an administrator, because mounting runs as SYSTEM and cannot be made race-free against folder swaps. The folder must already exist, be empty, not be a link, and contain no links in its path. The service never creates folders. |
| Read-only attach of a VHDX with a pending log | Refused with recovery guidance. Any repair is a separate explicitly confirmed operation; read-only attachment never silently replays the log or retries read/write. Attach retries read-only after its own recovery. For a repair completed separately in Maintenance, choose Attach read-only manually. |
| Another user changes what double-click does | The service requires an elevated administrator for changes to machine-wide Explorer defaults, menu entries and file registrations. Options checks the effective command for each extension in the interactive user's session and warns about mismatches. |
| Writing to the parent of differencing disks | Creating a child marks the parent read-only by default. A writable attach of a read-only file is refused with an explanation. |

### Startup auto-mount

The service checks the volume and file identity saved for each local image. VHD and VHDX
entries also use the virtual disk identifier. ISO entries use the file identity alone.
This prevents a different image from inheriting the startup selection when another drive
receives the same letter. Network entries do not have this local identity check. Matching
identifiers cannot establish an image's health or verify its contents.

Startup skips a local entry with no saved identity or a mismatch. Open **Options →
Auto-mount at startup** or click **Check auto-mount** on the toolbar when prompted.

* **Paused · Confirm image** means the entry has no saved identity, as can happen after
  an upgrade. **Paused · Image changed** means the current image no longer matches.
  Check the drive and file at the saved path before accepting a replacement. Select
  the entry, choose **Confirm image…** and review the image ID and read/write setting.
  **No** is the default. Choose **Yes** only for the image you intend to mount, then
  click **OK** to save. The service checks the identity again when saving and at startup.
* For **Unavailable** or **Cannot verify**, check the drive, file access and any error
  shown, then reopen Options. Confirmation cannot bypass a pending VHDX log. Review
  recovery separately first.

Changing read-only mode on the toolbar or in Options preserves the folder mount,
drive-letter setting, saved identity and startup order. Use the matching VHD Studio
service to save changes. An older service cannot verify the image IDs, so the app
stops the save and asks you to update it.

In Options, edit the access mode, drive-letter choice, mount folder and retry delay.
The service attempts each entry up to five times. Automatic retries wait 1, 3, 5 and
7 seconds. A custom delay of 1–300 seconds applies between attempts. The service
rechecks the saved selection before attaching. Changed or removed entries are skipped.
After attachment, a failed folder check is reported separately and never queues a
second attachment. Check the last startup result before retrying manually. Malformed
entries generate a warning and block overwriting the saved list.

Setup waits for active service work to finish or defers the update. A stop during a
retry delay marks unfinished entries interrupted. Restarting the service within the
same boot does not repeat startup mounts. Earlier services lack the startup activity
signal. Finish any pending work before upgrading them.

The service skips any entry with a detected pending VHDX log, even if configured for
writable attachment. It records **Auto-attach skipped** with the reason in the audit log
and omits skipped entries from the retry list for this boot. A busy file can still be retried
if the service could not check its log. Skipped entries stay configured. Open the disk in
VHD Studio to review recovery or use **Disable auto-mount**. VSUX remains excluded from
startup attachment. Outside strict mode, a legacy client can still trigger service replay
for an untracked image by requesting writable attachment without refusing log replay.

### USB removal and interrupted sessions

**Safety → Safely disconnect external drive…** covers supported single-disk USB devices.
Windows must identify the device, its volumes and the images that depend on it. System,
boot and multi-disk devices are excluded. Detach any image hosted on a volume without a
direct drive letter first. For a differencing chain with a parent on this drive, detach
the child before retrying.

Save work and close files. Review the physical disk identity, volumes and attached images
before confirming removal of the entire disk. VHD Studio rechecks the selection, requests
graceful detach, relocks attached VSUX images and verifies the results. It also checks known
VSUX files that could still be unlocked after a failed detach. If the filesystem supports
lookup by file ID, it can find a renamed or moved `.vsux` file on the same volume. An
unresolved VSUX session stops removal. The check cannot inventory every detached VSUX file.
Windows makes the final decision on physical removal.

If a volume is busy, the selected device or image changes, a required check fails or Windows
refuses removal, keep the drive connected. A failure can leave some images detached. Refresh
and check the listed images before retrying. The assistant never forces a detach or ejects a
parent device. Wait for Windows to confirm removal. On unsupported devices, detach images
individually and use **Safely Remove Hardware** in Windows.

VHD Studio tracks local VHD, VHDX, AVHD, AVHDX and VSUX attachments on USB and removable
drives. If Windows cannot identify a fixed drive's transport, VHD Studio also tracks it
unless it holds the Windows system directory. The service or elevated VSUX helper records
the volume, file identity, relative path and a session ID in
`HKLM\Software\xGND Software\VHD Studio\ImageSessions`. The record contains no password
or disk contents. It is separate from the per-user VSUX unlock receipt. In-place log
recovery on a tracked drive also records a session before changing the image, since
replay can leave a VSUX file unlocked even if no disk was attached.

For every normal detach, VHD Studio must identify the disk and
its volumes, lock the volumes, flush writable volumes, dismount them and verify detachment.
A failed check or forced detach leaves the session unconfirmed. If a check fails, keep
the drive connected and inspect the state before retrying. Some volumes may already have
been dismounted.

When a lock fails, Windows may provide process IDs from the volume handle. VHD Studio
shows up to five possible programs in your session. Some drivers provide no usable list.
The list is advisory. VHD Studio never closes another application's files. Retry checks
the locks again. A provider error during inspection means attachment is unknown and
blocks actions that require a confirmed detached disk.

On startup or reconnection, the app can offer to inspect an image whose previous session
ended without a confirmed detach. Use **Safety → Check interrupted sessions…** for a
manual check. A failed attach, shutdown or detachment by another program can also leave
an unconfirmed session. The service blocks writable auto-mount. Check the files read-only
and detach cleanly through VHD Studio before requesting write access or making offline
Maintenance changes. Explicit pending-log recovery remains available. The session check
never repairs a disk.

For a tracked VSUX image, VHD Studio must both detach the mounted disk and verify the
lock to clear the interrupted-session record. Relocking an already detached VSUX can
clear the user's unlock receipt while the machine still records an interrupted session.
Attach read-only, inspect the files and use **Detach & lock** on the mounted disk.

### Resumable backups and inspection

**Safety → Back up or resume…** copies a single detached VHD, VHDX, AVHD, AVHDX or VSUX file.
Choose a new name with the original extension on a local drive with room for the remaining
bytes plus 256 MiB. Use a different physical drive to protect against device failure.
Copy any parents and legacy VSUX recovery files separately. This standalone copy retains
pending logs and can preserve existing damage. Keep incomplete and complete copies private.

Manual backups, Maintenance backups and recovery working copies warn if the destination is
on the same physical disk or VHD Studio cannot tell whether the disks are separate.
**No** is the default. Choose a different physical device to protect against drive failure.
Two drive letters can refer to partitions on the same disk. For copy recovery, Windows
must also confirm the destination is a local drive outside mounted disk images. If this
check fails, recovery stops before creating or resuming the copy.

Local Maintenance backups and **Recover a VHDX copy…** for VHDX or VSUX use the same resumable copy
process. Choose **New copy** to start. Network Maintenance backups must start over after
an interruption.

1. During copying or verification, select **Pause** for a manual backup, **Pause backup**
   in Maintenance or **Pause copy** during recovery. Wait for confirmation.
   Leave the original, `.partial` and `.partial.resume` files in place. Never mount a
   partial file. A restart does not automatically resume copying, maintenance or replay.
2. On the same PC and Windows account, select the original and repeat the operation.
   Choose **Open partial…** for a manual backup or **Resume partial** for Maintenance
   or copy recovery. Select the `.partial` file and review the operation again.
   A new drive letter is acceptable if the original files remain on the same volumes
   with the same names and relative paths.
3. VHD Studio excludes writers to the source. It checks file identities, source attributes
   and the Windows-protected resume record, then compares saved bytes with the original.
   A large partial copy can take time to check, even if little remains to copy.
4. VHD Studio flushes and rereads the completed copy, compares SHA-256 hashes and renames
   the checked file by handle without replacing the destination. This verifies the copy's
   contents. Windows may still require repair or a complete differencing chain to open it.
   Only after verification can the confirmed Maintenance operation or copy replay proceed.
   A previously completed backup cannot satisfy a new Maintenance operation's backup
   requirement.

Copy recovery can continue after a completed copy if replay has yet to start. Keep the
finished `.vhdx` and its matching `.vhdx.partial.resume` in place. **Continue verified copy**
requires both images to be detached. VHD Studio compares both files byte for byte and
checks the saved SHA-256 hash before asking for permission to replay the copy. **No** is
the default. Before the first replay attempt, VHD Studio marks the resume record as
used so a later interruption cannot cause a second attempt. See
[VSUX recovery](VSUX.md#recover-after-an-interrupted-session).

For new resumable copies, VHD Studio alternates between two authenticated checkpoints in
`.partial.resume` after flushing every 64 MiB and when pausing. It checks the SHA-256 hash
through the last valid checkpoint. A mismatch in that range stops the operation. If only
the bytes beyond that checkpoint differ, a write may have been interrupted or the source
may have changed. **No** leaves the files unchanged. If you trust the source, **Yes** saves
and verifies the suspect portion in a new file ending in `.partial.unverified-<offset>-<GUID>`
beside the partial file before recopying that portion. This needs additional free space.
VHD Studio never truncates the partial file. If the original changed, start a new backup
under a new name.

**Safety → Recovery Center…** lists recent metadata snapshots, repair records and backups
from the default recovery folder, local audit logs and the current user's receipts. Manual
and local Maintenance backups save a Windows-protected receipt under
`%LOCALAPPDATA%\VHD Studio\Recovery\Receipts`. It records the date, paths, SHA-256 hash
and file identity when available. If saving the receipt fails, keep the displayed hash
separately. The user's registry also caches up to 32 recent entries. **Browse…** can
match older receipts by path or file identity, including after a rename or drive letter
change. A recovery working copy changes during replay, so VHD Studio does not record its
pre-replay hash as a backup receipt.

Use **Browse…** for other local images, manifests and replay reports.
**Inspect recovery backup** checks saved metadata ranges and hashes against the manifest
and any success report. For a full image, it compares the entire file with a saved SHA-256
when available. Otherwise it provides the calculated hash for independent comparison.
Inspection can be cancelled and never mounts, restores or replays a disk. A matching hash
cannot establish the health of the original or guarantee the integrity of files inside it.

### Strict data safety

An administrator can turn on **Safety → Strict data safety…** for all users. It defaults to
off. If the saved setting cannot be read reliably, VHD Studio applies the stricter checks.
Use the matching desktop app and service. This setting blocks forced detach and unattended
log replay, including replay requests from older clients. Startup already skips detected
pending logs with either setting.

Maintenance requires a verified full backup before Compact, Resize, Merge, Fix parent path,
Reset identifier or Replay log. Choose a local folder, including another drive, when prompted.
Merge backs up the parent. VHD Studio keeps the verified copy protected through the change.
The separate manual backup command does not waive this check. Maintenance also blocks online
extension and in-place storage attribute repair. Disk Manager, new disk creation and VSUX
format changes have separate safeguards.

For a pending local standalone VHDX, recover a separate copy or use
**Maintenance → Repair → Replay log** and then explicitly attach
read-only to check the result. For VSUX, recover a separate VHDX copy. Strict mode disables
repairing the original with a metadata snapshot alone.

### Tools

**Attached images…** lists images Windows can identify. Review the path and access
mode before a safe detach. The dashboard rechecks the device, Windows file identity
and persistent disk ID before detaching a virtual hard disk. ISO images have no disk ID.
An unknown attachment state blocks disk changes.

**Temporary writable disk…** creates a differencing image and protects the parent
as read-only. Closing the window leaves the files and session intact. Detach before
choosing **Keep files…**, **Review merge…** or **Discard changes…**. Discard checks
the recorded child and requires typed confirmation. It permanently deletes the child.
Keep the parent unchanged while any child still depends on it. A merge changes the
parent and can invalidate siblings. Review the dependency list in Maintenance first.

**WSL / Docker cleanup…** leaves filesystem trimming to the user. Save work and quit
Docker Desktop before approving a shutdown of all WSL distributions. The wizard
requires a verified backup before each zeroed-blocks-only compaction, retains backups
and stops the batch on failure.

### Maintenance (image files)
For Compact, Resize, Merge, Fix parent path and Reset identifier, Maintenance protects the
selected files against writers and replacement during backup verification. It rechecks their
identities before handing the operation to Windows. Merge also checks that the child still
resolves to the parent you confirmed. A different parent stops the merge.

For Merge and Reset identifier, check the dependency list. The scan covers direct files
in the image and parent folders, local folders of recent and startup images, and folders
added with **Include another folder…**. It cannot rule out children in subfolders,
on disconnected media or in unreadable locations. A known child of the target blocks
the change. Check any listed siblings or unreadable paths before deciding to continue.
An unknown attachment state or unavailable required free-space measurement stops the
operation. A resumed backup also needs space for any interrupted tail it must preserve.

An unconfirmed session on the image or a parent being changed blocks offline changes,
including VSUX protection, upgrade and conversion back. Use a read-only attachment and
a clean detach first. Inspection, backup and explicit log recovery remain available.
A temporary writable attach to extend a partition after growing an image also checks for
a pending log and an interrupted session. On a tracked drive it records the attachment
and verifies detach. If extension fails, the image may already have grown. Check both
the image and the partition size before retrying.

| Operation | Preconditions | Interruptible | After |
|---|---|---|---|
| Soft protection (VSUX) | detached standalone dynamic or fixed VHDX, no pending log, new image destination in the same folder | no | password record stored in VHDX user metadata through Windows, image renamed to `.vsux`, signature masked and locked state verified; no full backup is made |
| Make VSUX self-contained | detached clean image in the earlier recovery-file format, valid original recovery file and password | no | password record stored in VHDX user metadata through Windows, original lock state preserved, original recovery file retained |
| Convert VSUX back to VHDX | detached clean image, valid password, corresponding `.vhdx` destination absent | no | own embedded password record removed through Windows, ordinary signature restored, file extension changed without copying the payload; recovery files retained |
| In-place pending-log repair for VHDX or VSUX | strict mode off, explicit separate repair consent after Attach fails for a pending log, detached image, new metadata snapshot destination, validated layout and journal, verified saved range hashes and unchanged source identity/metadata before writes | not once replay starts | metadata snapshot before repair; ordinary signature restored if needed; native Windows replay offline; clean header and post-repair snapshot/report required; read-only attachment afterward; original modified, VSUX may remain unlocked; no full backup or guaranteed undo |
| Recover a local standalone VHDX or VSUX with a pending log to a full copy | explicit recovery, new local `.vhdx` destination or matching partial or verified copy awaiting replay, source writers excluded during copying | pause copy/verification only | VHD Studio rereads the copy and verifies SHA-256. Windows replays only the copy after any required signature restoration. A clean header is required before read-only attachment. The source stays unchanged. The working copy is unprotected. |
| Compact | detached, no pending log, dynamic or differencing | yes (documented safe) | file never grows |
| Resize | detached, no pending log, ≥ smallest safe size, free space for fixed growth | no | size verified |
| Convert | source detached, chain complete, destination new, free space for the full copy, sector size unchanged | yes | result size, type and sector size verified, source never modified. A partial destination may remain if interrupted. |
| Differencing | parent detached, no pending log, child new | no | parent protected (read-only) |
| Merge | child and parent detached, child has no children of its own, parent found, parent not protected, free space; sibling disks it would invalidate are listed | no | the child goes to the **Recycle Bin**, never a permanent delete; nothing is deleted on network shares |
| Fix parent path | child detached, candidate parent detached, backup **mandatory** | no | checked before writing (VHD: identifier; VHDX: the child's `parent_linkage` must equal the parent's DataWriteGuid, which also detects a parent modified after the child was created); Windows then re-validates the chain; on rejection the previous path is restored, or the user is told to restore the backup |
| Reset identifier | detached, typed confirmation | no | none |
| Replay log | detached, valid pending header, original protected against writers through backup verification | backup only | only the original is replayed and must have a clean header afterwards. A verified full backup retains the pending log. |

### VSUX mount lock (elevated helper)

VSUX is an experimental application password gate over an unencrypted VHDX, not encryption or
an access-control boundary against specialists. Only bytes 0–7 are changed by its raw writer:
`vsuxlock` when locked, `vhdxfile` when unlocked. Native read/write mounting can naturally change
the rest of the image. New VSUX images store a per-image password salt, verifier and derivation
parameters in VHDX user metadata through the Windows virtual-disk API. Initial protection,
explicit migration from the earlier format and conversion back change additional container
metadata, including Windows' normal header/log bookkeeping. The eight-byte boundary describes
the raw signature writer, not the total writes made by every action. No VSUX action encrypts
the disk payload. Protection, migration and conversion back do not make a full backup. By default,
pending-log recovery offers **Repair original with metadata backup…** for in-place native replay after a
verified metadata snapshot, or a full verified working copy that preserves the VSUX source.
A metadata snapshot is not a full backup or guaranteed undo.

Earlier VSUX images still need their original `.vsux.json` recovery file for password-based use
until explicitly upgraded through **Soft protection → Make self-contained…**. The upgrade
requires the password, a clean detached image and a valid original recovery file; that file is
retained. Normal Attach never silently migrates an image. New single-file images can move
between PCs by themselves. The optional **Export recovery file…** contains
diagnostics, not password-verifier information, and is not required for normal use or recovery.

**New → Create one NTFS partition** is checked by default for VHD, VHDX and VSUX. Only the newly
created file is attached for setup: its exact backing-file identity and virtual-disk location are
checked, and the disk must be RAW, without partitions and with an all-zero first MiB. It is
initialized as GPT and one NTFS data partition is created, then safely detached. A VSUX image
is protected only after successful detach and finishes locked. Clearing the checkbox skips
initialization and formatting, leaving a blank disk for manual setup. The prepared option needs
at least 64 MiB and administrator approval. Ordinary Attach never invokes this creation step.
Existing image destinations, including directories with those names, are refused;
an existing recovery file is ignored and left unchanged. If creation fails after files have
been created, the error identifies the possible temporary VHDX and container paths. They are
retained for inspection and recovery; the user must not assume the partial result is locked.

| Risk | Safeguard or limit |
|---|---|
| Masking a disk while files remain open | Volumes must flush, lock and dismount before detach. Masking needs exclusive file access and validates the VHDX structures. VSUX has no force-detach path. |
| VHD Studio's own inspection handles block safe detach | Volume extent queries close their handles before returning, including error paths. Volume enumeration also closes its search handle on errors. This removes one possible blocker from earlier builds; other Windows volume blockers can still prevent safe detach. |
| Wrong password, missing or invalid credential record | Password operations validate the embedded record, or the original recovery file for the earlier format, against the image's stable identifier before changing the signature. An earlier image with a missing recovery file requires standalone recovery. |
| First protection or migration loses the password metadata | Windows writes the VHDX user-metadata item, which is read back and verified before the image is masked and reported locked. Existing image destinations are never overwritten. Keep a full backup before the operation. |
| Password exposure through service IPC, process arguments or logs | VSUX prompts in its elevated process and does not send passwords to the attach service or put them on the command line or in audit details. |
| Reusing an unlock session for the wrong file or action | A successful password-based Attach stores a per-user, Windows-protected registry receipt bound to disk identifier, backing-file identity and a credential fingerprint. It authorizes only safe relock of that file. Identity and credentials are checked again after detach before masking. Failed relock retains the receipt for retry; confirmed lock or successful conversion back to VHDX removes it. No password is cached, and the receipt cannot authorize Attach or conversion. |
| An unattended path bypasses the prompt or changes locked-image metadata | Protected VSUX containers are excluded from service attach/auto-mount and standard Maintenance operations. Use their dedicated Attach, Detach and lock, and Soft protection actions. Initial protection of an ordinary VHDX is available on Maintenance's Soft protection page. |
| Conversion back damages or overwrites a different file | Conversion requires a detached clean source and password verification. It changes the extension to `.vhdx` in the same folder; an exclusive file-handle rename refuses existing destinations before any signature write. The signature is then restored and Windows removes only VHD Studio's own metadata item without copying the payload. Unrelated metadata is preserved; recovery files are not deleted. |
| Lost password or original recovery file, or an interrupted signature write | Independent `Recovery\VsuRecover.exe --restore <path>` validates the remaining structures, requires exclusive access and restores only the public eight-byte identifier. It requires no password, recovery file or saved header snapshot. |
| Attach fails because a VSUX image has a pending VHDX log | Recovery requires a separate choice and confirmation, including after a read-only Attach attempt. Outside strict mode, **Repair original with metadata backup…** requires typing **REPLAY**, saves and verifies a metadata snapshot before modifying the original, warns that it is not a full backup or undo guarantee, and may leave VSUX unlocked. **Recover a VHDX copy…** instead verifies a full working copy and changes only that copy. Successful repair is followed by read-only attachment, never an automatic read/write retry. |
| Metadata snapshot misses payload or is mistaken for rollback | Snapshot ranges and required size are derived from the validated image layout and journal, not a fixed first 4 MiB. Saved range hashes and source file identity/metadata are verified before image writes. Snapshots omit the full payload and are diagnostic recovery artifacts, not a full backup. No automatic metadata rollback, formatting, initialization, file deletion or filesystem repair is performed. |
| Recovery is interrupted or fails | Once native log replay starts it cannot be cancelled. In-place repair retains its snapshots/report and does not promise an unchanged or relocked source on failure. Full-copy recovery can pause during copying and verification. A replay failure leaves the working copy in place and the source unchanged. Only **Continue verified copy** can reuse a completed copy before its first replay attempt. |
| Application exit, crash or Windows shutdown while unlocked | Closing VHD Studio does not promise automatic relocking. An interrupted session can leave the normal signature available; check the state and use Detach and lock. |
| Power loss during a signature or metadata write | Eight-byte writes are not guaranteed atomic. Masking the VHDX file signature violates the normal VHDX writing rules; Windows metadata updates also make changes beyond those bytes. Structural checks and recovery reduce mistakes but cannot promise zero corruption risk. Keep a full backup. |

The first-MiB snapshot in an earlier recovery file or an exported recovery file is diagnostic
data. Neither the normal lock path nor standalone recovery writes it back over current VHDX
metadata. Standalone recovery leaves any embedded password item intact and restores only bytes 0–7.
It ignores private password-record contents and format constraints, including empty or oversized
records, while still validating the generic VHDX metadata table, entry bounds and overlaps.
Standalone recovery refuses pending logs, differencing disks and invalid structures; it never
repairs a filesystem or rolls back disk data.
See [VSUX usage and recovery](VSUX.md).

The separate recovery offered after a pending-log Attach failure lets Windows validate and replay
the journal offline; it never manually clears `LogGuid`. Native replay can change additional
container metadata beyond the public eight-byte signature. The user chooses either to modify the
original after a verified metadata snapshot, or to preserve it and repair a full verified copy.
The latter is the default for local VHDX and VSUX. For a network VHDX, use Maintenance.
A clean post-replay header is required. In-place repair also saves a post-repair metadata snapshot
and report. Snapshot storage defaults to `%LOCALAPPDATA%\VHD Studio\Recovery` (usually on C:)
with a new unique subfolder and can be changed; its required size
depends on the validated metadata and journal layout. No saved metadata is automatically written
back. These operations do not repair a filesystem or guarantee that all payload writes reached
storage.

Metadata snapshots are flushed, reread through the file cache and checked with SHA-256. In-place
repair refuses differencing disks, invalid structures, journals over 16 MiB, snapshots over 128 MiB,
journal write targets outside the captured declared regions, and replay requiring source-file
growth. The typed **REPLAY** confirmation runs in the elevated helper, including private CLI
entry points. The completed snapshot folder is displayed on success.

The main window checks for a pending log before asking Windows to open a VHDX. For a pending
`.vhdx`, Attach can offer repair even when Windows would deny that open. A pending `.avhdx`
uses **Maintenance → Repair**. VSUX inspection excludes writers so an active session cannot
be mistaken for an interrupted one. Interactive Attach requires separate repair confirmation
and makes at most one read-only retry after successful recovery.

If read-only attachment is cancelled or fails after in-place VSUX repair, VHD Studio checks the
current state. It can offer **Detach & lock** when it confirms an unlocked image with password
information. Relocking requires a separate choice. See [VSUX recovery](VSUX.md#recover-after-an-interrupted-session).

Surprise removal while mounted can leave a pending log and lose unflushed writes. Unlocked and
mounted are different states; simply being unlocked does not establish that writes are pending.
Close files and use **Safety → Safely disconnect external drive…** on supported USB disks.
Otherwise, use **Detach & lock**, wait for success, then safely eject the physical
drive through Windows. Closing the application alone is insufficient. The app cannot prevent
an unexpected unplug or reconstruct data that never reached the drive.

If an earlier build refuses **Detach & lock** after files are closed, a diagnostic retry is to
close the VHD Studio main window completely and release that process's inspection handles.
Without reopening it, try the `.vsux` file's Explorer context-menu **Detach and lock** action.
If it still fails, other Windows volume blockers need investigation. A failed relock must not be
bypassed by forcing detach or unplugging the physical backing drive while the virtual disk is mounted.
For physical removal, use Windows **Safely Remove Hardware** and wait for confirmation; if
Windows cannot safely remove the device, fully shut down and wait until the computer is off.
Shutdown does not automatically relock a VSUX image. Check its state and relock it when next
available. The [VSUX troubleshooting steps](VSUX.md#detach-refuses-even-after-files-are-closed)
describe this diagnostic retry; it does not guarantee that the drive can be detached.

### Disk Manager (partitions and volumes)
| Risk | Safeguard |
|---|---|
| Changing the running system | System, boot and cluster disks are always read-only. Partitions that hold the page file or the image file of an attached virtual disk are protected, and so are their disks. Dynamic-disk (LDM) and Storage Spaces members are protected too, because their volumes can span other disks. |
| Changing a physical disk by mistake | Physical disks are locked until "Allow changes to physical disks" is enabled with typed confirmation. Every change on a physical disk then needs the disk number typed, and shows the model and serial number. |
| Acting on an outdated list (disks renumbered, detached or replaced) | Before every change the disk and partition are re-read and compared (object ID, number, size, location, serial, offset). Any difference aborts the operation. |
| Formatting, deleting or cleaning a volume with open files | Volumes must be lockable (no open handles) first. Format never uses `Force`. |
| Concurrent or interrupted operations | One operation at a time, and the window cannot be closed while one runs. |

## Headless automation

The JSON CLI and local stdio MCP tools share operation checks. A user must explicitly grant a
local image root and `--allow-write` for create, attach (including read-only attach) and safe
detach. This bounded startup grant replaces repeated interactive confirmations for those actions
only. Arbitrary partition and physical-disk operations remain outside automation.
The root and capacity limits are API guardrails, not OS isolation for another process under the
same account. Reparse paths, hard-linked images and out-of-root paths are refused.

The service creates new files under the caller's Windows token and retains the exact create-new
handle for optional GPT/NTFS preparation. The existing blankness and identity checks apply before
formatting. Existing destinations are never overwritten. Safe detach has no force option.
Attachment-state queries fail closed; an access/provider error is never interpreted as detached.
The service rechecks the inspected persistent VHDX metadata ID on the opened handle before
attach/detach; normal writable use does not invalidate the selection. It refuses pending-log replay
for automation requests. A protocol handshake refuses older services
that cannot enforce those checks. Failed creation retains partial images for inspection; a failed
reply never proves a disk is detached.
VSUX remains on its interactive password path.

Backup, Compact, Resize and Convert default to dry runs. Execution requires a separate
`--allow-maintenance` grant alongside `--allow-write`, a matching persistent image ID,
explicit execution and an elevated Windows user. Inputs must be detached, clean standalone
VHDX images within the capacity limit. Compact and Resize require a verified, protected
full backup, even when strict mode is off. Outputs must be new. A separate local backup
root can be authorized. Shared or unknown physical placement needs an additional grant.
Daily task registration is explicit and uses the signed-in administrator's account.
Each run checks the disk ID and Windows identities of the workspace, source file and
folders, then creates a fresh backup. Older backups are never pruned.

Mutation intent and results are stored under `.vhdstudio-operations` in the configured root.
Automation reserves the workspace by volume and directory ID across Windows accounts.
Reconciliation cannot clear a running operation while it holds that reservation.
Repeating a request ID does not rerun the operation. Interrupted or timed-out requests remain
unknown and block further mutations of that image until operator recovery; status includes a
separate fresh inspection. Unresolved maintenance requests also block the recorded output
path in that workspace. Operators can look up pending requests by path and reconcile
checked files through the CLI without removing history or rerunning the request.
Agent disconnection never forces detach or cancels unsafe work.
Status readers permit atomic journal replacement and retain complete snapshots. Saved and incoming
path spellings are normalized before checking unresolved requests, including 8.3 directory aliases.
The service records caller-attributed creation, attachment and detachment in its audit log.
See [the automation guide](product/automation.md) for policy, limitations and recovery.

## Audit log

The service restricts audit folder writes to Administrators and SYSTEM. Local users can read the log. A folder
that is a link, or one pre-created by another user, is never written to.

`%ProgramData%\xGND Software\VHD Studio\Logs\audit-YYYY-MM.log` holds one JSON object per line with the time,
result (`started`/`succeeded`/`failed`), operation, target, details, user, machine and process.
The service records attach, detach and auto-mount changes on behalf of the calling user.
Maintenance and Disk Manager record their own actions, and these always run elevated.
The log may omit desktop operations performed without administrator rights. Recovery Center
can list a backup from the current user's saved receipts even when it has no audit
entry. Losing history does not remove backups.

## Verification

`Source/VhdAttach-Test/DataSafetyTest.cs` contains end-to-end tests on real virtual disks. Each test
writes random files, runs an operation and verifies every byte with SHA-256. Covered:
- Compact, cancelled compact, resize (grow, shrink, refused shrink), and operations on attached disks.
- Convert (VHD and fixed, cancelled, never overwriting an existing file) and differencing + merge with
  parent protection.
- Wrong-parent refusal with restore, safe detach with open files, the initialize guard, and Disk
  Manager in-use and stale-selection refusals.
- Verified backups, and read-only attach leaving the file bit-identical.

The tests need administrator rights and only touch scratch disks they create under
`%TEMP%\VhdStudioSafetyTests`; every storage call first checks that the target disk is backed by such
a file. Run them with:

```powershell
Setup\Test-DataSafety.ps1
```

GitHub Actions runs them on every build, because the hosted Windows runners are elevated.

## Residual risks

* An independent review of the data-loss surface (October 2026) found one critical issue, two high,
  eight medium and six low. All were fixed except the spanned-volume limitation above, and each fix
  has a regression test.
* Power loss during a non-interruptible operation (resize, merge) can damage the image. Keep the
  backup option enabled; it exists for exactly this case.
* Windows itself may need to replay a VHDX log after a crash. VHD Studio never does this silently for
  read-only use.
* Outside strict mode, "Detach anyway" lets an administrator force detach. It and the
  separate physical-disk unlock require explicit confirmation and administrator rights,
  and are audit-logged.
* Some filesystems and multi-disk layouts prevent Windows from confirming the complete
  volume inventory. Normal detach refuses an unverified layout. Disk Manager protects LDM members.
* Files inside OneDrive (cloud-file reparse points) and other linked folders cannot be attached
  through the service. Copy them to a normal folder first.
* VHD (not VHDX) parents are matched by identifier only. A modified copy of a VHD parent with the same
  identifier cannot be told apart, so keep VHD parents read-only (the default).
