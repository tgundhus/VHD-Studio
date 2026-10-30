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

### Attach & auto-mount
* Attach / detach from Explorer's context menu (VHD, VHDX, ISO, VSUX), read-only if you like.
* Choose Explorer's **default double-click action** in **Options**: open VHD/VHDX in VHD Studio,
  attach, attach read-only, or open Maintenance. ISO has its own open/read-only attach setting.
  **Open in VHD Studio** remains a separate menu command. On Windows 11, these commands are
  under **Show more options**. Installer upgrades retain these choices when changing the install
  directory; uninstall removes VHD Studio-owned defaults. See [Explorer settings](docs/product/explorer.md).
* **Auto-mount at startup** through a small Windows service: read-only, no drive letter, or
  **mounted into an empty folder** instead of a drive letter (folder mounts require an administrator).
* Users without admin rights can attach ordinary disks, because the service does the privileged work.
  The service checks the user's own permissions first, so nobody can attach a file they couldn't open themselves.
* **VHDX log replay.** A VHDX that wasn't closed cleanly (crash, power loss) normally fails with a
  confusing *"Access denied"*. VHD Studio detects the pending log and replays it for a normal attach.
  A read-only attach never writes to the file; it explains the problem and points you to
  Repair → Replay log, which takes a backup first.
* **Safe detach.** Volumes are flushed and locked before a disk is detached. If files are still open,
  you get the choice to retry instead of losing unsaved data.
* Mapped network drives are translated to UNC paths so the service can reach them.
* Each ordinary disk remembers its last drive letter. Attach restores it when available and avoids
  letters used by network and `subst` drives, including remembered network connections.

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
These actions request administrator approval and run outside the auto-mount service.

For an existing VSUX, open **Soft protection** from the toolbar to convert a legacy image to the
single-file format, **Export recovery file…**, or **Convert back to VHDX…**. Conversion needs a
detached disk: enter the password and click **OK**. It removes the VSUX password metadata and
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

Recovery needs no password or recovery file. It restores only the eight signature bytes after
validation and an exclusive-access check; rename the detached file to `.vhdx` to use it normally.
Use **Convert back to VHDX…** when the password is available to remove the embedded VSUX
metadata too. An exported recovery file is optional and is not a full backup.

### Maintenance (no Hyper-V required)

<img src="docs/images/maintenance.png" alt="Maintenance window" width="640">

| Task | What it does |
|---|---|
| **Soft protection** | Protect a detached standalone VHDX as a single-file VSUX. Stores password information in VHDX metadata and masks eight signature bytes; the data stays unencrypted. Keep a full backup separately. |
| **Compact** | Returns free space to the host. Full (NTFS/ReFS-aware) or zeroed-blocks-only mode for WSL / Docker `ext4.vhdx`, with optional `wsl --shutdown`. Shows the before/after size. |
| **Resize** | Grow VHD/VHDX, or shrink VHDX down to the smallest safe size. |
| **Convert** | VHD ↔ VHDX, dynamic ↔ fixed, 512 / 4K logical sectors. The source file is never modified. |
| **Differencing disk** | Create a child disk to experiment safely. Merge it back later, or delete it to discard the changes. |
| **Merge** | Merge a differencing (child) disk into its parent. |
| **Repair** | Replay the VHDX log, fix a broken parent path (`Set-VHD -ParentPath` equivalent), or reset a duplicate disk identifier. |
| **Details** | Type, virtual / on-disk size, fragmentation, sector sizes, smallest safe size, parent chain. |

Maintenance operations that change disk contents or metadata first show exactly what will change and make a
**verified backup** (checksum re-read from disk) (enabled by default when there is room). They refuse disks that are attached
or in use, and check the result afterwards. Long operations show progress, and those that are
safe to interrupt can be cancelled. VSUX soft protection and conversion back do not make a full
backup; make one before changing an existing image. Optional recovery diagnostics are not a backup.

### Disk Manager (DiskPart GUI)

<img src="docs/images/disk-manager.png" alt="Disk Manager" width="720">

* Lists disks, partitions and volumes. Virtual disks are highlighted and shown with their backing file.
* Initialize (GPT/MBR) and convert partition style.
* Create, format (NTFS, ReFS, exFAT, FAT32), extend/shrink and delete partitions.
* Assign or remove drive letters, and mount volumes in folders.
* Online/offline, read-only, active flag, and clean.
* Retrim free space before compacting, and scan or spot-fix the file system.
* **Safety first:**
  * The system and boot disks can never be changed.
  * Physical disks are read-only until you explicitly unlock them.
  * Destructive actions require typed confirmation.
  * Every change shows the **equivalent PowerShell command** before it runs.

Disk Manager is available from the toolbar (`Ctrl+D`), the Start menu, or `VhdStudio.exe /DiskManager`.


## Data safety

VHD Studio is built so that you don't lose data by accident. It never replaces existing files, makes
verified backups before in-place Maintenance changes, protects system, boot, page-file and image-hosting disks,
re-checks every disk before changing it, refuses to touch volumes with open files, and logs every
change to `%ProgramData%\xGND Software\VHD Studio\Logs`. The full model is in [docs/SAFETY.md](docs/SAFETY.md).
An end-to-end test suite verifies the data on real virtual disks byte for byte after every operation.
VSUX uses an eight-byte signature lock and stores its password information in VHDX metadata.
Initial protection, legacy upgrades and conversion back update additional container metadata;
Windows also performs normal disk I/O while attached. No VSUX action makes a full backup. Keep
one before adopting this experimental format or changing an existing image.


## Installation

Download one of the installers from [Releases](https://github.com/tgundhus/VHD-Studio/releases):

The application, service, VSUX library, recovery tool and both release installers are Authenticode-signed.

| Installer | Use it when |
|---|---|
| `vhdstudio-<version>-setup-standalone.exe` | You just want it to work. .NET is embedded, so there's nothing else to install. |
| `vhdstudio-<version>-setup.exe` | You manage machines centrally. The main app uses the shared [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0), which Windows Update, WSUS or Intune keep patched. Setup checks for it and links to the download if it's missing. Recovery always has its own embedded runtime. |

Upgrading from **VHD Attach 4.x**: setup removes the old version and its service automatically and
keeps your auto-mount list.

You can switch between the standalone and shared-runtime packages during an upgrade. Setup stops
the previous service before replacing files; the shared-runtime package uses the globally installed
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
file access. VSUX retains its interactive password flow. See the [automation guide](docs/product/automation.md)
for CLI examples, MCP configuration and timeout recovery. Desktop shortcuts remain available:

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


## Building

See [BUILD.md](BUILD.md). In short: `dotnet test Source\VhdStudio.sln`, then `Setup\Publish.ps1`.


## Roadmap

The market analysis and the prioritized feature proposal are in [docs/PROPOSAL.md](docs/PROPOSAL.md).
Bug reports and ideas are welcome in [Issues](https://github.com/tgundhus/VHD-Studio/issues).


## License

[MIT](LICENSE.md). VHD Studio © 2026 Tobias Gundhus, xGND Software. Based on VHD Attach © 2009-2020 Josip Medved.
