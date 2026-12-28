<p align="center">
  <img src="docs/images/logo.png" width="96" alt="VHD Studio logo">
</p>

<h1 align="center">VHD Studio</h1>

<p align="center">
  <b>Attach, maintain and partition VHD, VHDX and ISO images on any Windows edition. No Hyper-V and no scripts needed.</b>
</p>

<p align="center">
  <a href="https://tgundhus.github.io/VHD-Studio/">Website</a> ·
  <a href="https://github.com/tgundhus/VHD-Studio/releases/latest">Download</a> ·
  <a href="docs/SAFETY.md">Data safety</a>
</p>

<p align="center">
  <img src="docs/images/main-window.png" alt="VHD Studio main window" width="720">
</p>

VHD Studio is a free, open-source Windows utility for working with virtual disk
files. It adds **Attach / Detach** to the Explorer right-click menu, re-attaches
your disks automatically at startup, and includes a **Maintenance** window and a
DiskPart-style **Disk Manager**. Together they cover the jobs that otherwise need
the Hyper-V PowerShell module (missing on Windows Home), `diskpart` scripts or
Disk Management.

VHD Studio is developed by **Tobias Gundhus ([xGND Software](https://github.com/tgundhus))**.

> **Credits:** VHD Studio is based on **[VHD Attach](https://github.com/medo64/VhdAttach)** by
> **Josip Medved ([@medo64](https://github.com/medo64))**, who created it and maintained versions
> 1.0 to 4.22 from 2009 to 2020. The attach/detach engine, auto-mount service and much of the
> code are his work, released under the MIT license. Thank you, Josip! For the classic tool,
> visit [medo64.com/vhdattach](https://www.medo64.com/vhdattach/).


## Features

### Tools

* **Attached images…** lists attached VHD, VHDX, ISO and VSUX images with their size,
  access mode, mount paths and startup settings. Open the selected image or safely
  detach a verified local image. Check an unavailable status again before taking action.
* **Temporary writable disk…** creates a differencing disk beside a detached local
  VHD or VHDX and attaches the child. The parent stays read-only. After a safe detach,
  keep both files, explicitly discard the changes or review a merge in Maintenance.
  Closing the window keeps the session. Reopen it as the same administrator to continue.
  Check all other children before deliberately clearing the parent's read-only attribute
  for a merge. Changes to that parent can invalidate other children.
* **WSL / Docker cleanup…** finds registered WSL 2 images and common Docker Desktop
  locations. Add a moved image manually. Run `sudo fstrim -v /` inside each selected
  Linux distribution where supported. Save work and quit Docker Desktop. Optional
  `wsl --shutdown` stops all distributions. Choose a separate drive for the verified
  backups. The wizard compacts detached dynamic VHDX files in sequence and reports
  space reclaimed. It keeps the backups and stops on a failure.

### Attach & auto-mount
* Attach / detach from Explorer's context menu (VHD, VHDX, ISO, VSUX), read-only if you like.
* In **Options**, choose whether double-clicking a VHD or VHDX opens VHD Studio, attaches the
  disk, attaches it read-only, or opens Maintenance. ISO has its own open or read-only attach
  setting. Explorer changes apply to all users and require administrator approval.
  **Options → Explorer diagnostics…** shows the saved action and the command Windows resolves
  for each extension under your account. **Refresh** checks again without opening an image.
  **Repair Explorer integration** restores missing or stale VHD Studio commands for the
  saved settings. Setup preserves file associations belonging to other applications.
  **Open in VHD Studio** always opens the main window. On Windows 11, look under **Show more
  options**. Upgrades preserve defaults, including when changing the install directory.
  Uninstall removes VHD Studio-owned defaults. See [Explorer settings](docs/product/explorer.md).
* **Auto-mount at startup** supports read-only attachment, no drive letter and mounting into
  an empty folder. Folder mounts require an administrator. For each local entry, the
  service checks the volume and file IDs, plus the disk ID for VHD and VHDX. Startup
  skips an entry if the saved identity is missing or no longer matches. Check
  the file at the saved path. If it is the image you want, select the paused entry in
  **Options → Auto-mount at startup**, choose **Confirm image…** and click **OK**.
  The toolbar's **Check auto-mount** opens the same entry. Changing read-only mode keeps
  the mount folder, drive-letter setting and order. See [startup checks](docs/SAFETY.md#startup-auto-mount).
  If the service detects a pending VHDX log, it skips the disk and records the reason in the
  audit log. An interrupted session on a tracked external drive blocks writable auto-mount.
  Open the image in VHD Studio to review recovery or turn off auto-mount.
  Double-click an entry in Options to edit the access mode, mount location or retry delay
  and review the last startup result. Choose automatic retries (0) or 1–300 seconds.
  Use **Run as administrator…** before configuring folder or network mounts.
* Users without admin rights can attach ordinary disks, because the service does the privileged work.
  The service checks the user's own permissions first, so nobody can attach a file they couldn't open themselves.
* **VHDX log recovery.** When Windows reports “Access denied” after an interrupted session,
  the main window checks for a pending log before opening the disk. Select **Attach** to
  review recovery options. **Recover a VHDX copy…** is selected first for local standalone
  VHDX and VSUX images. It verifies a full working copy and repairs only the copy.
  Outside strict mode, **Repair original with metadata backup…** changes the original.
  The snapshot omits file contents and cannot guarantee undo. Both choices require
  confirmation and allow one read-only attach attempt after recovery. For network VHDX
  files, use **Maintenance → Repair**. Close programs writing to the image before recovery.
* **Safe detach.** If files are open, retry or cancel. Cancelling leaves that disk attached.
  Normal detach requires Windows to confirm volume locks, flushes of writable volumes,
  dismounts and detachment. Where available, the prompt lists programs that may still
  be using the volume. Save work and close them yourself. Keep the drive
  connected if any check fails. A forced detach leaves the session warning in place.
* Mapped network drives are translated to UNC paths so the service can reach them.
* Each ordinary disk remembers its last drive letter. Attach restores it when available and avoids
  letters used by network and `subst` drives, including remembered network connections.

### Safety

* **Safely disconnect external drive…** Save your work and close files first. Review the
  selected USB disk, all its volumes and the attached images. After confirmation, VHD Studio
  detaches the listed images, checks that VSUX images are locked and asks Windows to eject
  the disk. Where supported, it can find renamed VSUX files on the same volume by file ID.
  An unresolved VSUX session stops removal. Wait for confirmation before unplugging.
  If removal stops, leave the drive connected and refresh. Images already detached stay
  detached. For unsupported hardware, detach each image first and use Windows
  **Safely Remove Hardware**.
* **Check interrupted sessions…** Review tracked images on reconnected USB or removable
  drives. If VHD Studio missed a clean detach, attach read-only to check your files.
  Detach cleanly through VHD Studio before requesting write access, starting offline
  Maintenance changes or changing VSUX protection. A pending log still has a separate
  recovery path. An unconfirmed session can also follow shutdown or detachment in another tool.
* **Back up or resume…** Copy one detached VHD, VHDX, AVHD, AVHDX or VSUX file to a new
  local path, including another physical drive. Watch speed and estimated time for each
  phase. A manual copy retains any pending log. Save parent images and legacy VSUX recovery
  files separately. See [how to resume a copy](#resume-a-copy).
* **Recovery Center…** Choose a recent backup or browse to an image, snapshot manifest or
  replay report. **Inspect recovery backup** reads the selected files without mounting or
  restoring anything. VHD Studio saves SHA-256 receipts for manual and local Maintenance
  backups. **Browse…** can find a receipt for an older or renamed backup by file identity.
  Without a saved hash, the calculated value is for reference only.
* **Strict data safety…** An administrator can enable this for all users. It requires a
  verified full backup before in-place Maintenance changes, disables forced detach and
  blocks unattended log replay. Recover a separate copy or use **Maintenance → Repair → Replay log**
  on the original VHDX and attach read-only afterwards. For VSUX, use **Recover a VHDX copy…**.
  Disk Manager and VSUX format changes keep their own safeguards. See the
  [safety model](docs/SAFETY.md#strict-data-safety).

### Resume a copy

You can pause during copying or verification. Wait for confirmation. Keep the original,
copy and `.partial.resume` file in place. Never mount a partial file. On the same PC and
Windows account, reopen the original and repeat the operation.

| Operation | Pause control | To continue |
|---|---|---|
| **Safety → Back up or resume…** | **Pause** | **Open partial…** and select the `.partial` file |
| Local Maintenance backup | **Pause backup** | **Resume partial** and select the `.partial` file |
| VHDX or VSUX **Recover a VHDX copy…** | **Pause copy** | **Resume partial** and select the `.vhdx.partial` file |
| Recovery copy finished but replay never started | Copy complete | **Continue verified copy** and select the finished `.vhdx` |

Confirm the operation again. VHD Studio compares saved data with the original and verifies
the full copy with SHA-256. **New copy** starts over with a fresh destination.
If power failed, it may offer to save the unverified final bytes separately before recopying
them. A mismatch within a saved checkpoint stops the operation. Network Maintenance backups
must start over. See [backup checks and inspection](docs/SAFETY.md#resumable-backups-and-inspection).

For a completed recovery copy, keep the `.vhdx.partial.resume` record beside the `.vhdx`.
VHD Studio rereads both detached images and asks you to confirm one replay attempt.
**No** is the default. A restart never triggers repair on its own.
Replay cannot be paused or resumed. See [VSUX recovery](docs/VSUX.md#recover-after-an-interrupted-session).

### VSUX password prompt (experimental)

**New → Create one NTFS partition** is enabled by default for VHD, VHDX and VSUX. It prepares
one data volume on the newly created disk; clear the checkbox for a blank disk and a custom
layout. The prepared option needs at least 64 MiB and administrator approval.
Choose **VSUX (soft protected drive)** to set a password and finish with a locked image.
Click **Attach** and enter the password to use its prepared volume. If Attach succeeds but
Explorer shows no drive, **Drive → Disk Manager…**
opens the attached disk in Disk Manager for explicit partition, format and drive-letter actions.
To protect an existing detached standalone VHDX, open **Maintenance**, select
**Soft protection**, then click **Protect as VSUX…** and set a password. It changes the extension to
`.vsux` in the same folder without copying the payload. New VSUX images store their password
information inside the file, including when you move it to another PC.

Open a `.vsux` file and click **Attach** to enter its password. **Detach & lock** safely
flushes, locks and dismounts its volumes before restoring the mount lock; open files make it stop.
After a successful Attach, a temporary Windows-protected unlock session lets you relock without
entering the password again. It is removed after confirmed lock or successful conversion back to
VHDX, and kept if safe relock fails.
Relocking an already detached VSUX leaves any interrupted-session warning in place. Attach
read-only to check your files, then use **Detach & lock** on the mounted disk to clear it.
These actions request administrator approval and run outside the auto-mount service.

When Attach detects a pending log on local VSUX or ordinary VHDX, **Repair original
with metadata backup…** saves and verifies a snapshot before Windows replays the log offline.
The snapshot size follows the validated image layout and journal; it is not a full backup or
guaranteed undo. This option requires typing **REPLAY**, modifies the original image and may
leave VSUX unlocked. The default **Recover a VHDX copy…** creates and verifies a full working
copy and replays only that copy, preserving the source. The recovered VHDX is unprotected.
Both paths show what will change and continue with read-only attachment after successful
recovery.
The main window also reports pending logs on locked VSUX images. If you cancel attachment
after an in-place repair, check the lock status. VHD Studio can offer **Detach & lock** when
it confirms the image is unlocked and password information is available.

For supported USB disks, use **Safety → Safely disconnect external drive…**. Otherwise,
close files on the mounted disk, use **Detach & lock**, wait for success, then use
Windows **Safely Remove Hardware** and wait for confirmation.
Closing VHD Studio alone does not detach the disk.

For an existing VSUX, open **Soft protection** from the toolbar to convert a legacy image to the
single-file format, **Export recovery file…**, or **Convert back to VHDX…**. The same window offers
**Recover a VHDX copy…** and, outside strict mode, **Repair original with metadata backup…**.
To convert a detached disk, enter the password and click **OK**. This removes the VSUX password metadata and
changes the file's extension to `.vhdx` in the same folder without copying its payload. Existing
destination files are never replaced: protection and conversion report **File already exists**
when the corresponding filename is taken. Older VSUX images still need their original recovery file
until explicitly upgraded; that file is kept after the upgrade. Optional recovery files contain
diagnostics, without a password verifier. Existing recovery files are left untouched when protecting
a new image.

VSUX keeps the data **unencrypted**. Its lock changes only the eight-byte VHDX signature, so
ordinary VHDX mounting is blocked while locked, including on another PC. This is a convenience
barrier that a specialist can bypass. An interrupted session can leave the disk unlocked, and
power loss during a write still carries risk.
Initial protection, a legacy upgrade and conversion back also update VHDX metadata through
Windows; the eight-byte rule applies only to the raw signature writer. Auto-mount and ordinary
Maintenance operations remain disabled for VSUX. See [VSUX usage and recovery](docs/VSUX.md).

Setup includes an independent, self-contained recovery tool:

```powershell
& "$env:ProgramFiles\VHD Studio\Recovery\VsuRecover.exe" --restore "D:\Disks\disk.vsux"
```

Standalone recovery needs no password or recovery file. It refuses pending logs and restores only
the eight signature bytes after validation and an exclusive-access check; rename the detached
file to `.vhdx` to use it normally.
Use **Convert back to VHDX…** when the password is available to remove the embedded VSUX
metadata too. An exported recovery file is optional and is not a full backup.

### Maintenance (no Hyper-V required)

<img src="docs/images/maintenance.png" alt="Maintenance window" width="640">

| Task | What it does |
|---|---|
| **Soft protection** | Protect a detached standalone VHDX as a single-file VSUX. Stores password information in VHDX metadata and masks eight signature bytes; the data stays unencrypted. Keep a full backup separately. |
| **Compact** | Returns free space to the host. Full (NTFS/ReFS-aware) or zeroed-blocks-only mode for WSL / Docker `ext4.vhdx`, with optional `wsl --shutdown`. Shows the before/after size. |
| **Resize** | Grow VHD/VHDX, or shrink VHDX down to the smallest safe size. |
| **Convert** | VHD ↔ VHDX, dynamic ↔ fixed. Preserves logical sector size and leaves the source unchanged. |
| **Differencing disk** | Create a child disk to experiment safely. Merge it back later, or delete it to discard the changes. |
| **Merge** | Merge a differencing (child) disk into its parent. |
| **Repair** | Replay the VHDX log, fix a broken parent path (`Set-VHD -ParentPath` equivalent), or reset a duplicate disk identifier. |
| **Details** | Type, virtual / on-disk size, fragmentation, sector sizes, smallest safe size, parent chain. |

Maintenance shows what will change and offers a **verified backup**, enabled by default when
there is room. **Maintenance → Repair → Replay log** can keep a full, checksum-verified copy
of the original even if Windows refuses to open it. The backup retains the pending log and
may need its own replay. Only the original is repaired.

Maintenance refuses disks that are attached or in use. It checks the selected files before
making changes and checks the result afterwards. Merge verifies the parent disk against the
one you confirmed. Pausing or cancelling a backup stops the subsequent operation,
even if the copy has just finished. Keep any verified copy. VSUX soft protection and conversion
back skip the full backup. Make one separately before proceeding.

Before Merge or Reset identifier, review dependent disks in the image and parent folders
and known local folders. Use **Include another folder…** for other locations. Scans cover
direct files only. Check for other children before proceeding, including on offline drives.

Full virtual disk backups and recovery copies require a folder without Windows Encrypting
File System (EFS) encryption. If the backup would inherit EFS encryption, the operation stops.
Choose a different physical drive. Manual backups, Maintenance backups and recovery
copies warn if the destination uses the same physical disk or the app cannot verify that
the disks are separate. **No** is the default. For copy recovery, Windows must also
confirm the destination is outside mounted virtual disks before copying begins.

If disk creation or conversion fails or you cancel, an incomplete file may remain.
Check the reported destination. Never mount an incomplete image. Use a new name to retry.

### Disk Manager (DiskPart GUI)

<img src="docs/images/disk-manager.png" alt="Disk Manager" width="720">

* Lists disks, partitions and volumes. Virtual disks are highlighted and shown with their backing file.
* Initialize (GPT/MBR) and convert partition style.
* Create, format (NTFS, ReFS, exFAT, FAT32), extend/shrink and delete partitions.
* Assign or remove drive letters, and mount volumes in folders.
* Online/offline, read-only, active flag, and clean.
* Retrim free space before compacting, and scan or spot-fix the file system.
  Check the repair result after the disk list refreshes.
* **Safety first:**
  * The system and boot disks can never be changed.
  * Physical disks are read-only until you explicitly unlock them.
  * Destructive actions require typed confirmation. Check the disk number, model, serial
    number when available, capacity and command before confirming.
  * Every change shows the **equivalent PowerShell command** before it runs.

Open Disk Manager from the Start menu or `VhdStudio.exe /DiskManager` to see all disks.
The toolbar shortcut (`Ctrl+D`) is available with no image selected or after VHD Studio
identifies an attached virtual hard disk. Image inspection runs in the background.


## Data safety

VHD Studio is built so that you don't lose data by accident. It never replaces existing files and
offers verified backups before in-place Maintenance changes. It protects system, boot, page-file
and image-hosting disks and rechecks disk identity before changes. The service records
operations in `%ProgramData%\xGND Software\VHD Studio\Logs`. Recovery Center can also show
backup receipts saved in your account. See [docs/SAFETY.md](docs/SAFETY.md).
An end-to-end test suite verifies the data on real virtual disks byte for byte after every operation.
VSUX uses an eight-byte signature lock and stores its password information in VHDX metadata.
Initial protection, legacy upgrades and conversion back update additional container metadata;
Windows also performs normal disk I/O while attached. Protection, legacy upgrades and conversion
back do not make a full backup. Keep one before changing an existing image. For a pending
VSUX log, recovering a full verified working copy preserves the source.


## Installation

Download one of the installers from [Releases](https://github.com/tgundhus/VHD-Studio/releases):

The application, service, VSUX library, recovery tool and both release installers are Authenticode-signed.

| Installer | Use it when |
|---|---|
| `vhdstudio-<version>-setup-standalone.exe` | You just want it to work. .NET is embedded, so there's nothing else to install. |
| `vhdstudio-<version>-setup.exe` | You manage machines centrally. The main app uses the shared [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0), which Windows Update, WSUS or Intune keep patched. Setup checks for it and links to the download if it's missing. Recovery always has its own embedded runtime. |

When upgrading from **VHD Attach 4.x**, setup removes the old version and its service and
keeps your auto-mount list. Review and confirm older local entries in **Options** before
relying on them at startup.

You can switch between the standalone and shared-runtime packages during an upgrade. Setup waits
for the service to become idle or asks you to retry. Finish all disk work before upgrading from
an older service, which cannot report startup activity. The shared-runtime package uses the globally installed
.NET 10 runtime even when a previous standalone installation left runtime files in the app folder.

Requires Windows 10 1809 or later, or Windows 11 (x64). Works on Home, Pro and Enterprise.


## Shortcut keys

| Key | Action |
|---|---|
| `F5` | Refresh |
| `F6` | Attach |
| `Ctrl+N` | New virtual disk |
| `Ctrl+O` | Open file |
| `Ctrl+D` | Disk Manager |
| `Alt+T` | Maintenance menu |
| `Alt+A` | Attach menu |
| `Alt+D` | Detach |
| `Alt+M` | Auto-mount menu |
| `Alt+O` | Recent files |
| `Ctrl+A` / `Ctrl+C` | Select all / copy details |


## Command line

`VhdStudio.Automation.exe` provides a headless JSON CLI and local stdio MCP server for agents and
scripts. It can list, inspect, create, attach and safely detach VHDX workspaces, with durable request
status. Configure an existing local directory with `--root`; `--allow-write` explicitly delegates
create, attach and detach, and `--max-size-bytes` bounds capacity. Creation can prepare GPT and one
NTFS partition on the new image. The Windows service performs privileged work using the caller's
file access. VSUX retains its interactive password flow.

Back up, compact, resize or convert detached standalone VHDX images. These operations
default to a dry run. Execution requires an elevated user, both `--allow-write` and
`--allow-maintenance`, the expected image ID and `dryRun: false`. Compact and Resize
require a verified backup. Use `--progress` for JSON progress on stderr. Use
`operation_pending` to find interrupted requests and review their status before recovery.
The default Program Files installation includes `Schedule-Maintenance.ps1` for optional
daily backups or compaction while the administrator who set up the task is signed in.
See the [automation guide](docs/product/automation.md) for examples and operator recovery.

The desktop supports the following shortcuts.

```text
VhdStudio.exe "disk.vhdx"                           Open a disk
VhdStudio.exe /attach [/readonly] "disk.vhdx"       Attach (read-only)
VhdStudio.exe /detach "disk.vhdx"                   Detach
VhdStudio.exe /detachdrive "X:"                     Detach the virtual disk behind a drive letter
VhdStudio.exe /changeletter "disk.vhdx" "Y:"        Set the drive letter of an attached disk
VhdStudio.exe /maintain "disk.vhdx" [/task=Compact] Open Maintenance (Details, Compact, Resize,
                                                    Convert, Differencing, Merge, Repair)
VhdStudio.exe /diskmanager [/disk=N]                Open Disk Manager
VhdStudio.exe /attach "disk.vsux"                   Password prompt, then attach
VhdStudio.exe /detach "disk.vsux"                   Password prompt, then safe detach and lock
Recovery\VsuRecover.exe --restore "disk.vsux"        Standalone eight-byte recovery
```

`/readonly` also works with VSUX. The mounted disk is read-only, but unlocking and relocking
still write the eight signature bytes. Passwords are entered interactively, never on the command line.

`VhdStudio.exe /detach` and `/detachdrive` return **0** on success, **2** on cancellation
and **1** on failure. In a batch, a failure takes precedence over cancellation. Cancelling
an ordinary disk's files-in-use prompt skips that disk and reports it as still attached.


## Reporting problems

When reporting an unexpected error, review the sanitized
preview locally before opening GitHub. Opening the issue form sends those details to GitHub.
The generated diagnostics omit exception messages, file paths and raw stack traces.

## Building

See [BUILD.md](BUILD.md). In short: `dotnet test Source\VhdStudio.sln`, then `Setup\Publish.ps1`.


## Roadmap

The market analysis and the prioritized feature proposal are in [docs/PROPOSAL.md](docs/PROPOSAL.md).
Bug reports and ideas are welcome in [Issues](https://github.com/tgundhus/VHD-Studio/issues).


## License

[MIT](LICENSE.md). VHD Studio © 2026 Tobias Gundhus, xGND Software. Based on VHD Attach © 2009-2020 Josip Medved.
