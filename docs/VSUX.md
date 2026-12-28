# VSUX password-gated mounting

VSUX keeps the disk contents unencrypted and blocks ordinary VHDX mounting while locked.
It is an experimental convenience barrier: someone who restores the published VHDX signature,
including with the supplied recovery tool, can bypass the password. It does not provide
BitLocker-equivalent protection.

## Create a VSUX image

1. Click **New** and select **VSUX (soft protected drive)**, the size and dynamic or fixed type.
2. Leave **Create one NTFS partition** checked for a ready-to-use data volume, or clear it for
   a blank disk and a custom partition layout. The checked option needs at least 64 MiB.
   Click **Create** and choose a new `.vsux` filename on a local physical drive.
3. Approve elevation if requested, then enter and confirm the password.

Creation produces one locked, detached image. The password salt, verifier and derivation
parameters are stored inside the VHDX container. The image travels as a single file.
With the default checkbox selected, creation initializes the new disk as GPT and formats one
NTFS data partition before applying its mount lock. Click **Attach** and enter the password to
use the drive. With the checkbox cleared, creation leaves the disk blank: after attaching, use
**Disk Manager** to initialize it and create and format a partition before storing files.
When finished, use **Detach & lock**. Creation never replaces an existing file, and Attach never
initializes or formats an existing image automatically.

If Attach succeeds but no drive appears in Explorer, open **Drive → Disk Manager…**
or **Disk Manager**. VHD Studio selects the attached VSUX disk. Verify its backing filename,
bring it online if needed, and initialize it only if its style is **Not initialized**. An
already initialized MBR or GPT disk with no partitions needs **Disk → Create partition…**;
choose a filesystem and drive letter there. For an existing formatted volume without a
letter, select the partition and use **Partition → Assign drive letter**. Initialization,
partition creation and formatting require explicit confirmation; Attach never performs them.
Volumes with a drive letter are available from **Drive → Open …**.

## Protect an existing VHDX

Start with a full backup and a detached standalone VHDX on a local physical drive. Open it
in VHD Studio, then open **Maintenance**, select **Soft protection** in the left sidebar and
click **Protect as VSUX…**. The command is also available from the main window's Maintenance
dropdown. Enter and confirm the password, approving elevation if requested. VHD Studio changes
the extension to `.vsux` in the same folder, using the same filename. If that destination already
exists, it reports **File already exists** and leaves both files unchanged.

Protection accepts dynamic or fixed standalone VHDX images without a pending log. It renames
the image without copying its payload and stores its password record in VHDX user metadata
through the Windows virtual-disk API before masking the signature. The main window then opens
the renamed VSUX image. Existing destinations are refused. Protection does not make a full
backup; an optional recovery file contains diagnostic information only.

## Upgrade an earlier VSUX image

An image created by an earlier release still uses its original `.vsux.json` recovery file. Keep both
files together, including when copying it to another PC, until you explicitly upgrade it.

With the disk detached, open it in VHD Studio, click **Soft protection** on the toolbar and choose
**Make self-contained…**. Enter the existing password. VHD Studio validates the recovery file and
the image, moves the password information into VHDX user metadata and leaves the image locked.
The original recovery file is kept; it is no longer required for Attach after a successful
upgrade. Make a full backup before upgrading. Opening or attaching an earlier image does not
silently upgrade its format.

## Convert back to VHDX

Make a full backup, detach the image, then open **Soft protection → Convert back to VHDX…**.
Enter the password and click **OK**. VHD Studio changes the extension to `.vhdx` in the same
folder, using the same filename. It restores the ordinary VHDX signature, removes its own
embedded password record through the Windows
virtual-disk API and renames the file without copying the payload. Existing target files are
never replaced. The result is an ordinary detached, unprotected VHDX; the password no longer
gates mounting. Any existing recovery files remain untouched. If the `.vhdx` destination already
exists, conversion stops without changing the image; rename the VSUX file first to use another name.

If the password is unavailable, use the standalone recovery tool described below. It restores
the signature without removing embedded metadata; after renaming, Windows can use the image
as an ordinary VHDX. This is why VSUX is a mounting deterrent rather than encryption.

## Optional recovery file

**Soft protection → Export recovery file…** saves diagnostics to a new `.json` file. This
export contains no password verifier and is optional: normal use of a single-file VSUX and
standalone recovery need neither the export nor a saved header snapshot. It is not a copy of
your disk data or a substitute for a full backup. No recovery command writes a saved snapshot
over current VHDX metadata.

## Attach and detach

A single-file VSUX needs only `disk.vsux`, including on another PC. Earlier images still need
their original recovery file until upgraded as described above. The lock lives in the image, so
renaming a locked `.vsux` to `.vhdx` does not unlock it.

1. Open the `.vsux` file in VHD Studio.
2. Click **Attach**, approve Windows administrator elevation if requested, then enter the
   password in the masked prompt. Read-only mounting is available.
3. When finished, click **Detach & lock**. After a successful Attach, VHD Studio remembers
   your unlock session so this action does not ask for the password again. If that session
   is unavailable, the usual password prompt appears. VHD Studio locks the volumes, flushes
   writable volumes and dismounts them. It verifies detachment before restoring the mount lock.
   If a file is open, close it and retry. VSUX has no force-detach option.

The temporary unlock-session record is stored in your Windows user registry and protected
with Windows user data protection. It contains a disk identity and a fingerprint of the disk's
password information, not your password. It is bound to the exact backing file and can only
authorize locking that file; Attach and conversion still require the password. Closing and
reopening VHD Studio does not discard a session while the disk remains unlocked. If safe
relock fails, the record remains so you can retry, including after a partial detach. It is
removed once the image is confirmed locked or successfully converted back to VHDX. The record
does not travel with the VSUX file.

Explorer's VSUX context menu offers Open, Attach, Attach read-only and Detach and lock after
installation. The same interactive flows are available with:

```powershell
VhdStudio.exe /attach "D:\Disks\disk.vsux"
VhdStudio.exe /readonly /attach "D:\Disks\disk.vsux"
VhdStudio.exe /detach "D:\Disks\disk.vsux"
```

Passwords are never command-line arguments. VSUX operations use a dedicated elevated helper,
outside the attach/auto-mount service. Auto-mount, folder-mount automation and ordinary
Maintenance operations are unavailable for VSUX; use its dedicated **Soft protection** actions.
Network paths, linked files, compressed/encrypted/sparse backing files and differencing disks
are refused by the VSUX engine. Normal VSUX operations also refuse pending logs; an Attach
failure caused by a pending log offers the separate recovery flow below.

Closing VHD Studio does not detach or relock a disk. A crash after unlock or during an attached
session can leave the normal VHDX signature available. After any interrupted or failed action,
check the state and use **Detach & lock**. Never assume that an image is locked because it
has a `.vsux` filename.

### Recover after an interrupted session

Unplugging the physical drive while its virtual disk is mounted, a crash or a power loss can
leave a pending VHDX log. Being unlocked alone does not mean the disk is mounted or has pending
writes. A pending log does not by itself prove that files are lost, but it must be replayed before
the disk can be used normally.

For tracked images on USB or removable drives, open **Safety → Check interrupted sessions…**
after reconnecting. A shutdown or detachment outside VHD Studio can also leave an
unconfirmed session. Relocking an already detached VSUX leaves that warning in place.
To clear it, attach read-only, check your files, then use **Detach & lock** on the mounted
disk and wait for confirmation. Even read-only VSUX attachment restores the eight-byte
signature before mounting.
An unconfirmed session blocks protection, **Make self-contained** and conversion back to
VHDX. Backup and explicit pending-log recovery remain available.

Interactive **Attach** stops when it detects a pending log, even if you requested read-only
attachment. For a local standalone VSUX or VHDX image, **Recover a VHDX copy…** is the
default choice. It leaves the original unchanged. Review the destination and confirm recovery.
After a successful replay, Attach tries once to mount the recovered copy read-only.

Repairing the original requires separate consent. For an ordinary VHDX, **Maintenance →
Repair → Replay log** offers a full backup and requires one in strict mode. After a repair
in Maintenance, choose **Attach read-only** yourself. Use Maintenance for network images
and `.avhdx` files.

The main window checks for pending logs even on locked images and earlier VSUX images
missing their original recovery file. The **Soft protection** drop-down and window offer
recovery actions for a pending log. With **Safety → Strict data safety…** enabled, use
**Recover a VHDX copy…**. Strict mode blocks metadata-only repair of the original.
If a program has the image open for writing, VHD Studio reports it as in use and disables
recovery. Close files and use **Detach & lock** for a mounted VSUX before checking again.

**Repair original with metadata backup…** saves a metadata snapshot instead of copying the
disk's entire payload:

1. VHD Studio checks the metadata and journal in the background and shows a progress window.
   Select the snapshot folder. The default is `%LOCALAPPDATA%\VHD Studio\Recovery`. The chosen
   folder is preserved through elevation, including a drive root such as `C:\`.
   After elevation, review the confirmation that this option modifies the original image, has no
   full backup or guaranteed undo, and cannot be cancelled once replay starts. Type **REPLAY** to
   confirm. A new unique snapshot subfolder is created; existing files are never overwritten.
2. VHD Studio saves the metadata ranges determined from the validated image layout and journal.
   The required size varies by image; it is not a fixed first-four-megabytes copy. The snapshot is
   flushed, reread and checked with SHA-256. Saved range hashes and the source identity and
   metadata are rechecked before any image write.
3. Recovery restores the ordinary eight-byte signature if needed and asks Windows to validate
   and replay the log offline, without mounting the disk. Replay cannot be cancelled once
   started. A VSUX image may remain unlocked even if a later step fails.
4. Recovery requires a clean post-replay header, saves the metadata after repair and a report,
   then retries attachment once, read-only. VSUX still uses its password flow. Ordinary VHDX uses the
   service's read-only attachment. The completed snapshot folder is shown on success. Keep the
   snapshots and report, check important files, and copy them to separate storage before writable use.

Cancelling the password prompt after successful repair does not undo the repair or relock
the image. If attachment is cancelled or fails, VHD Studio checks the image's current state.
When it confirms the image is unlocked and password information is available, it offers
**Detach & lock**. The default is **No**. If the state cannot be verified, check it again
before disconnecting the drive.

**The metadata snapshot is not a full backup and does not guarantee undo.** It contains no full
copy of the disk payload. Recovery never writes the saved metadata back automatically, formats
or initializes the disk, deletes files, or runs filesystem repair. If native replay or a later
check fails, keep the image, snapshots and report for diagnosis; do not keep retrying writable
operations.

This conservative in-place route refuses differencing disks, invalid structures, journals larger
than 16 MiB, metadata snapshots larger than 128 MiB, journal write targets outside the captured
declared regions, and replay that would require extending the source file.

**Recover a VHDX copy…** preserves the original VSUX or VHDX. Use a detached standalone
image. Copy recovery refuses differencing disks.

1. Choose **New copy** and select a new local `.vhdx` destination. Allow room for the full
   file plus 256 MiB. Choose a folder on a separate physical disk without Windows Encrypting
   File System (EFS) encryption. Before starting or resuming, Windows must confirm the
   folder is outside mounted virtual disks. If the two locations share a physical disk
   or VHD Studio cannot tell, it asks whether to continue. **No** is the default.
2. During copying or verification, **Pause copy** stops before replay. Wait for confirmation
   and keep both `.vhdx.partial` and `.vhdx.partial.resume` in place. Never mount a partial file.
3. VHD Studio flushes and rereads the entire copy to verify SHA-256. Only then does it restore
   the copy's ordinary signature if needed and ask Windows to replay the log offline.
   Replay cannot be paused. A clean header is required before read-only attachment.
   VHD Studio retains a completed copy if replay fails.

After an interruption, reopen the original image on the same PC and Windows account,
click **Attach**, choose **Recover a VHDX copy…** and check which files remain. Both images must be
detached. Keep the original, the copy and its `.vhdx.partial.resume` record in place.
Restarting never starts replay.

* Choose **Resume partial** and select the unfinished `.vhdx.partial` file. VHD Studio
  blocks writers to the original and compares the saved bytes with it. See
  [how to handle a mismatch](SAFETY.md#resumable-backups-and-inspection).
* If copying finished before replay began, choose **Continue verified copy** and select
  the `.vhdx`. VHD Studio rereads both images and verifies SHA-256. This can take
  time even though the copy is complete. Review the prompt and choose **Yes** to replay
  the copy. **No** is the default and leaves the verified copy available for later.
* Once replay has started, VHD Studio cannot resume it or replay that working copy again
  through this action. Keep the files for inspection. To retry recovery, use **New copy**
  with the original image and a fresh destination.

**A copy recovered from VSUX has no mount lock.** Keep it private. Recovery Center can
show completed copy replays for both formats. Replay changes the working copy, so Recovery
Center does not save its pre-replay hash as a backup receipt.

Copy recovery needs no password or recovery file, just as standalone recovery can bypass the
experimental mount lock. It does not remove embedded VSUX password metadata. A copy on another
physical drive also protects against failure of the source drive. Neither recovery path can
restore writes that never reached the drive. Stop if Windows asks to initialize or format an
existing data disk, and recover important files before filesystem repair, compact, resize or
reapplying protection. The app cannot prevent an unexpected unplug.

**Safety → Back up or resume…** saves a detached VSUX file byte for byte, including its
current lock state and any pending log. It does not relock or replay the copy. Save the
original `.vsux.json` separately for earlier images. **Safety → Recovery Center…** can
verify that manual backup against its saved SHA-256 receipt or inspect a snapshot or
report without mounting or restoring a disk.

Before unplugging, close files and use **Safety → Safely disconnect external drive…** for
a supported USB disk. Check the selected disk and all listed images. VSUX relocking can
require the password. Where supported, VHD Studio looks up a moved or renamed `.vsux`
on the same volume by file ID. An unresolved VSUX session stops removal. If a step
fails, keep the drive connected and check the image's status. If you changed the extension
of the tracked VSUX, confirm the file is detached and restore its `.vsux` extension before
using **Detach & lock**.
For other devices, use **Detach & lock**, wait for success, then use Windows **Safely Remove
Hardware**. Always wait for removal confirmation. Closing VHD Studio alone does not detach
the disk.

### Detach refuses even after files are closed

If Windows cannot lock a volume, VHD Studio can show up to five programs in your session
that may still be using it. Save your work, close the relevant programs and Explorer windows,
then retry **Detach & lock**. The list can be incomplete or unavailable. VHD Studio never
closes other programs for you. Keep the drive connected until detachment and locking succeed.

VHD Studio 5.2.2 and earlier could retain volume-inspection handles during main-window
refreshes and block its own safe detach. Version 5.2.3 closes those inspection handles
immediately. This fixes one possible blocker; "Access denied" alone does not identify its cause.

As a diagnostic retry on an earlier build, close the VHD Studio main window completely to
release that process's handles. Without reopening it, right-click the `.vsux` backing file in
Explorer and try **Detach and lock**. Close programs and Explorer windows using the mounted
drive. If the refusal persists, other Windows volume blockers need investigation; closing
VHD Studio does not guarantee that the drive can be detached. Wait for confirmed successful
detach and lock before treating the image as locked.

Do not force detach or unplug the physical backing drive while the virtual disk is mounted.
Before disconnecting that physical drive, use Windows **Safely Remove Hardware** and wait for
confirmation. If Windows cannot safely remove it, fully shut down Windows and wait until the
computer is off before disconnecting it. Shutdown does not automatically relock VSUX: the file
may remain unlocked, so check its state and use **Detach & lock** when next available.

## Format and write boundary

The mount lock replaces bytes 0–7 with ASCII `vsuxlock` when locked. Unlock restores ASCII
`vhdxfile`. The raw signature writer never overwrites other image bytes or changes the file
length. This eight-byte boundary does **not** apply to every VSUX action: initial protection and
an explicit upgrade store a password record in VHDX user metadata, and conversion back removes
that record through Windows. Those API calls can also change ordinary VHDX header and log
bookkeeping. Windows performs its ordinary virtual-disk and filesystem I/O while attached.
For read-only use, the mounted payload is read-only, but unlocking and relocking still require
write access to the eight signature bytes.

The embedded password record contains a unique random salt, a PBKDF2-HMAC-SHA256 verifier
(600,000 iterations) and the derivation parameters. The salt is public, not an application secret;
storing it per image keeps the file portable. The disk identifier is read from VHDX structures.
The disk payload stays unencrypted.

An earlier recovery file additionally contains a SHA256-checked snapshot of the original first
MiB. That snapshot and optional recovery exports are diagnostic information, not a full backup;
no command writes them back over current disk metadata. Preserve a full backup before adopting
the experimental format or changing an existing image.

Masking the VHDX file signature violates the normal VHDX writing rules. Eight-byte writes are not
guaranteed atomic during power loss. Metadata updates can also be interrupted, and no software
check makes this design risk-free.

## Standalone recovery

Setup includes `Recovery\VsuRecover.exe`. It is a self-contained single-file Windows x64 tool
that can be copied to another PC and run without VHD Studio, a shared .NET runtime, a password
or a recovery file:

```powershell
& "$env:ProgramFiles\VHD Studio\Recovery\VsuRecover.exe" --restore "D:\Disks\disk.vsux"
```

Recovery requires exclusive access to a detached image. It validates the remaining VHDX
structures, restores only bytes 0–7, flushes and verifies the write, and leaves the name and all
other bytes unchanged. It accepts partially written signatures but refuses pending logs,
differencing disks and invalid metadata. For pending logs, use the Attach failure's
recovery choices instead. Standalone recovery does not repair disk contents or restore a header
snapshot. After successful recovery, rename the detached `.vsux` to `.vhdx` to use it normally.
An empty, oversized or damaged VSUX password record does not block recovery when the generic
VHDX structures remain valid. Embedded VSUX metadata may remain; recovery deliberately changes only the eight signature
bytes. Use the password-based **Convert back to VHDX…** action for normal removal of that record.

## Disposable-image verification

The original prototype and independent recovery checks remain available:

```powershell
dotnet build Research\VsuPrototype\VsuPrototype.csproj
dotnet build Research\VsuPrototype\Recovery\VsuRecover.csproj
dotnet Research\VsuPrototype\bin\Debug\net10.0-windows\VsuPrototype.dll --self-test
powershell -NoProfile -File Research\VsuPrototype\Run-NativeChecks.ps1
```

The structural checks build the earlier recovery-file format locally in disposable synthetic
fixtures. They retain password, malformed/missing-recovery-file and independent eight-byte recovery
coverage without treating incomplete fixtures as native VHDX images. The native checks use the
current public protection API to create self-contained VSUX images.

The native script requests elevation and creates uniquely named temporary VHDX files. Only a
disk verified as this run's newly created 64 MiB file-backed image may be formatted. It checks
Windows mounting/rejection, wrong passwords, safe detach with an open file, payload integrity,
byte preservation and independent recovery. Its native byte-preservation baseline is captured
after the initial Windows metadata update; subsequent raw signature changes and read-only
mounting must preserve all other bytes. No existing disk is selected.
Successful runs clean only their own files; failed runs retain diagnostics. The prototype
check suite alone does not verify VHD Studio's UI or installer integration.

### Initial integration verification, 23 October 2026

The complete elevated product suite passed: 80 tests succeeded, no failures, and
two opt-in diagnostic/benchmark tests were skipped. The new integration tests cover
ordinary service-route refusal, exact-byte public-core password round trips,
locked/unlocked toolbar states, and the real Attach button opening a masked
password dialog whose cancellation preserves the complete locked image.

All 19 additional VSUX checks passed, including Windows/7-Zip rejection while
locked, safe NTFS busy-file refusal, payload integrity and the independent published
recovery executable. The final check found no attached disposable test disks.
The application, service and self-contained recovery binaries were published to
`Publish\VhdStudio`.

### 5.1.0 packaging verification, 23 October 2026

Both the shared-runtime and standalone installers compiled successfully with the official
portable Inno Setup 7.1.0 compiler. The application, service, VSUX library, recovery tool and
both installers have valid timestamped Authenticode signatures from xGND (`CN=xGND, O=xGND`),
applied using `sign-file`. The installers' uninstallers were signed through `sign-file` too.
The self-contained recovery executable reports version 5.1.0 and its `--help` smoke check passed.
The uploaded installer hashes matched the local signed files.
