# Agent automation: VHDX workspaces

`VhdStudio.Automation.exe` provides a headless JSON CLI and local stdio MCP server. Both use the
same operations and policy checks. Privileged creation, attach and safe detach go through the
local Windows service; the automation process runs as the intended Windows user. Install the
application and service from the same build before using mutation tools.
Automation checks the service protocol before submitting service requests. An older installed service
returns `service_upgrade_required` without receiving a disk operation.

Maintenance runs in the automation process and requires elevation for execution.
This interface supports standalone VHDX workspaces. VSUX retains its interactive
password flow. Remote image transfer, arbitrary partition editing, forced detach and program
execution are outside this interface.

## Authorize a directory

`--root` must be an existing full local directory. Without `--allow-write`, only inspection,
planning and status are available. That flag explicitly delegates create, attach (including read-only attach)
and safe detach within the root; tool arguments cannot enable it. `--max-size-bytes` limits
creation and attachment capacity, defaulting to 100 GiB. The limit must be at least 64 MiB and
aligned to 4096 bytes. New images have the same minimum/alignment, including blank images.

Paths can be relative to the root or full paths inside it. Junctions, symbolic links, mounted
folders, hard-linked images, network/device paths and alternate data streams are refused.
`image_list` inspects at most 100 images directly in the root and reports truncation. Nested
images can be addressed explicitly. Scope and capacity settings are API guardrails for a trusted
local agent, not an OS sandbox. Windows permissions and the service's caller checks still apply.
The service opens existing images and creates new files under the caller's own Windows token.

## JSON CLI

Use `--help` for syntax or `capabilities` for machine-readable discovery. Each call reads one
JSON object from redirected stdin or `--input FILE`, limited to 64 KiB of UTF-8 JSON. With no
redirected input it uses `{}`. Standard output contains one JSON result. The exit code
is 0 for success, 1 for an operation failure and 2 for invalid startup options or input.

PowerShell example, after creating and explicitly authorizing `D:\AgentDisks`:

```powershell
$automation = 'C:\Program Files\VHD Studio\VhdStudio.Automation.exe'
$imageRoot = 'D:\AgentDisks'
$ErrorActionPreference = 'Stop'
function Invoke-WorkspaceRequest([string] $Operation, [hashtable] $Body) {
    $Body.requestId = [guid]::NewGuid().ToString()
    Write-Host "Submitting $Operation $($Body.requestId)"
    $reply = $Body | ConvertTo-Json -Compress |
        & $automation --root $imageRoot --allow-write $Operation | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $reply.success -ne $true -or $reply.requestId -ne $Body.requestId) {
        throw "Stopped on $Operation $($Body.requestId). $($reply.error.message)"
    }
    return $reply.data
}
$created = Invoke-WorkspaceRequest image_create @{ path = 'project.vhdx'; sizeBytes = 1073741824 }
if (!$created.imageId) { throw 'No verified image ID. Inspect the request before continuing.' }
$mounted = Invoke-WorkspaceRequest image_attach @{
    path = 'project.vhdx'; expectedImageId = $created.imageId; readOnly = $false
}

# Work with returned data.volumes paths, then close all file handles.
Invoke-WorkspaceRequest image_detach @{ path = 'project.vhdx'; expectedImageId = $created.imageId }
```

| Operation | Arguments | Behavior |
|---|---|---|
| `image_list` | `{}` | Lists top-level VHDX images and per-image errors. |
| `image_inspect` | `path` | Returns identity, type, capacity, attachment and volumes. |
| `image_create` | `path`, integer `sizeBytes`; optional `prepare` (true), `fixedSize` (false), `requestId` | Creates a new image. Preparation initializes GPT and one NTFS partition on that exact new disk, then safely detaches it. Clearing `prepare` leaves a blank image. |
| `image_attach` | `path`; optional `readOnly` (true), `expectedImageId`, `requestId` | Attaches without initializing or formatting. Returns actual volume paths. |
| `image_detach` | `path`; optional `expectedImageId`, `requestId` | Flushes, locks and dismounts volumes first. Open files cause `volume_busy`; no force option exists. |
| `operation_status` | `requestId` | Returns the stored outcome and fresh inspection separately. |
| `operation_pending` | `path` | Lists unresolved requests for the source or output, including their IDs. |
| `operation_reconcile` | `path`, `requestId`, observed identities or absence | CLI only. Records operator-verified recovery without repeating the request. |
| `image_backup` | `path`, `destination` | Creates and verifies a new full VHDX backup. |
| `image_compact` | `path`, `backupPath`, optional `zeroOnly` | Backs up a dynamic disk, then compacts it. The default is full compaction. |
| `image_resize` | `path`, `backupPath`, `sizeBytes` | Backs up and changes disk capacity. Partitions stay the same size. |
| `image_convert` | `path`, `destination`, optional `fixedSize` | Creates a new dynamic or fixed VHDX or VHD under the image root, retaining the logical sector size. |

Existing destinations, including directories, are refused. Failed creation can retain a partial
image or attached disk; keep it for inspection. Attachment defaults to read-only. Pending VHDX
logs require interactive repair before automation attachment. Differencing images can be
inspected but are excluded from attachment.

Results contain `success`, `operation`, `requestId`, `data`, and `error` (`code`, `message`). An
image result includes `path`, `imageId`, `format`, `kind`, `virtualSizeBytes`, `physicalSizeBytes`,
`attached`, `physicalDrive`, `needsLogReplay`, and `volumes` (`volumePath`, `driveLetter`). Paths
and letters are host-specific. Windows can publish volumes shortly after an attach reply;
inspect again if paths are unavailable. For a detached image with a pending log, inspection
reports that condition without opening the provider; identity/capacity may be unavailable.

## Plan and run offline maintenance

The four maintenance operations default to `dryRun: true`. They check the selection, destination,
capacity and available space without creating an image or operation record. Keep the source
detached, clean and standalone. Compact and Resize refuse known dependent images and incomplete
dependency checks. The scan covers the source folder, workspace root and known image folders
inside the workspace, including the current and recorded backup folders. It skips external
backup folders and completed operations' old locations outside a relocated workspace.
Check other locations and subfolders for children before authorizing a change.

The plan returns a `selection` token for the Windows identities of the workspace,
source folder, source file and destination folder. Include it as `expectedSelection`
to detect replacements, even if a copied VHDX has the same virtual disk ID. The token
does not check file contents. Review the image and destination name separately.

Use an existing local `--backup-root` to place backups on another drive. Otherwise backups
stay under `--root`. Use a new name on every run. Preflight rejects a backup larger than
4 GiB minus one byte on FAT32, even if enough free space is available. When separate physical storage cannot be
confirmed, execution requires explicit `--allow-same-disk-backup`. Retain the SHA-256 digest
if the receipt could not be saved. Compact and Resize require a verified backup even with
strict mode off. Conversion preserves the original and refuses an existing output.

For example, plan compaction using PowerShell.

```powershell
$automation = 'C:\Program Files\VHD Studio\VhdStudio.Automation.exe'
$scope = @('--root', 'D:\AgentDisks', '--backup-root', 'E:\Backups')
$job = @{ path = 'project.vhdx'; backupPath = 'project-before-compact.vhdx'; zeroOnly = $true }
$plan = $job | ConvertTo-Json -Compress | & $automation @scope image_compact | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$plan.success -or !$plan.data.imageId) { throw 'Preflight failed.' }
$plan.data
```

Review the selection and any warnings. To proceed under an elevated Windows account,
use the returned image ID, a fresh request ID, `dryRun: false` and both grants.

```powershell
$job.expectedImageId = $plan.data.imageId
$job.expectedSelection = $plan.data.selection
$job.requestId = [guid]::NewGuid().ToString()
$job.dryRun = $false
Write-Host "Submitting $($job.requestId)"
$job | ConvertTo-Json -Compress |
    & $automation @scope --allow-write --allow-maintenance --progress image_compact
if ($LASTEXITCODE -ne 0) { throw "Inspect request $($job.requestId) before continuing." }
```

`--progress` streams JSON lines to stderr with the request ID, operation, phase and percent.
Stdout still contains one result. In MCP, supply a progress token instead. Keep the process
running until the result arrives. A resize cannot be interrupted safely once started.

### Daily backups and compaction

Use the installed `Schedule-Maintenance.ps1` under the account that will own the task.
Obtain the persistent ID from `image_inspect` and review it before scheduling.

```powershell
$schedule = 'C:\Program Files\VHD Studio\Schedule-Maintenance.ps1'
$automation = Join-Path (Split-Path $schedule) 'VhdStudio.Automation.exe'
$inspection = @{ path = 'project.vhdx' } | ConvertTo-Json -Compress |
    & $automation --root 'D:\AgentDisks' image_inspect | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$inspection.success -or !$inspection.data.imageId) { throw 'Inspection failed.' }
$inspection.data
$settings = @{
    Operation = 'Backup'
    Root = 'D:\AgentDisks'
    Image = 'project.vhdx'
    ExpectedImageId = $inspection.data.imageId
    BackupRoot = 'E:\Backups'
}
& $schedule @settings -Preview
```

Use `-DailyAt '02:30'` in place of `-Preview` to register a daily task at local time from
an elevated PowerShell window. Use `-Run` for one immediate execution. For compaction,
choose `-Operation Compact` and optionally `-ZeroOnly`. Configure `-MaxSizeBytes` if needed.
Registration requires 64-bit PowerShell and the default Program Files installation.
The task uses Windows PowerShell and runs only while its administrator is signed in.
It skips overlapping starts and checks the saved disk ID and selection token.
Use `-AllowSameDiskBackup` only after reviewing a warning about shared or unknown
physical storage. Every run uses a new backup name. Monitor free space.

The latest scheduled result for each task, including preflight failures and available
SHA-256 receipts, is stored in the task owner's registry. Read it with
`Get-ItemProperty 'HKCU:\Software\xGND Software\VHD Studio\ScheduledMaintenance'`.
Discover interrupted runs with `operation_pending`. Disable or remove the task in
Windows Task Scheduler before relocating or uninstalling the application.

## MCP configuration

For a client using an `mcpServers` configuration object:

```json
{
  "mcpServers": {
    "vhdstudio": {
      "command": "C:\\Program Files\\VHD Studio\\VhdStudio.Automation.exe",
      "args": [
        "--mcp", "--root", "D:\\AgentDisks",
        "--allow-write", "--max-size-bytes", "21474836480"
      ]
    }
  }
}
```

Omit `--allow-write` for inspection and planning only. The eleven tools match the CLI operations
except operator reconciliation. Add `--allow-maintenance` only when explicitly delegating
offline maintenance to an elevated process. The tools return
structured content plus text, with MCP's error flag on failure. Protocol data uses stdout and
diagnostics use stderr. Client configuration syntax varies. There is no HTTP listener. A remote
agent needs a local worker or separately scoped file access to use Windows volume paths.

## Request tracking and recovery

Supply a new GUID in `requestId` for each intended mutation and store it before submission. If
omitted, the server generates and returns one, but an interrupted client might never receive it.
`expectedImageId` accepts the GUID returned by inspection to reject a changed image identifier.
It is the persistent VHDX metadata disk ID and stays valid across normal writable sessions.
The separate content-change identifier used by maintenance and differencing chains is preserved.

The root's `.vhdstudio-operations` directory stores intent before sending the service request and
the final result afterward. Repeating the same ID and arguments returns the recorded result
without rerunning it. Changed arguments return `request_conflict`. Inspect the image for
its present state. Only one mutation, maintenance plan or reconciliation can run at a time
per Windows user or per workspace, even across accounts. A conflicting call returns
`operation_busy`. Status and pending lookups remain available.
Journal readers allow atomic replacement, so polling status cannot block the final result save.
Saved paths are normalized like incoming paths before checking for unresolved requests, including
8.3 aliases in parent directories and custom short names without a tilde. Record paths must be
fully qualified.

A timeout or interruption can have an unknown outcome. Status shows the recorded state and fresh
inspection separately; an existing image is not proof that all preparation completed. Unknown
requests are never automatically repeated and block new mutations for that image. Inspect and
recover through the desktop UI. Use `operation_pending` with the source or output path if the ID
was lost. A relative VHDX name searches both `--root` and `--backup-root` when configured.
The response lists `searchedPaths` and returns each matching request once. Use a full path
to distinguish files with the same name.
Inspect `current` and, for operations that created a file, `currentDestination` in
`operation_status`. Supply the original backup root when checking a backup on another drive.
Once the request has certainly ended and the files have been checked, a human operator can
invoke `operation_reconcile` with `--allow-write --confirm-recovery <requestId>`. The JSON
must contain the same `requestId`, the source `path` and its `expectedImageId`. For a recorded
output include `expectedDestinationImageId` too. Only for a confirmed absent source or output,
substitute `confirmMissing: true` or `confirmDestinationMissing: true` for the relevant ID.
Present images must be clean and detached. Reconciliation preserves history and allows
new requests. It never reruns an operation. Keep these local records at the source
when carrying a detached image to another machine.

Disconnecting a client does not force detach or cancel noninterruptible work. Service audit logs
attribute mutations to the caller. `service_unavailable` means the request was not submitted to a
trusted service; `outcome_unknown` requires inspection before further action.

## Portable handoff and verification

Close programs and handles, confirm safe detach, then copy the standalone VHDX. It carries files,
including any project instructions or manifest inside it. The receiving Windows host needs its
own compatible installation, permissions and agent runtime. Conversations, host tools, process
state and credentials do not travel automatically. A VHDX does not isolate code from its host.
VSUX has its own single-file portability and experimental unencrypted mount lock; see
[VSUX usage](../VSUX.md).

`AutomationTest` covers scope, delegation, links, capacity, overwrite refusal, malformed input and
interrupted requests. `CreationBrokerTest` covers caller-bound creation and native preparation.
`AutomationJournalTest` verifies replacement while a status reader remains open, complete old/new
snapshots, equivalent-path replay and unresolved-request blocking for ordinary and custom short
directory names. Custom-name fixtures require elevation and change only their own temporary directory.
The opt-in `AutomationNative` test covers request replay/status, writable attach, busy-detach
refusal, safe detach and read-only reattach with SHA-256 payload verification. It needs elevation,
the matching running service and `VHDSTUDIO_AUTOMATION_NATIVE_TEST=1`. Tests touch only their own
unique temporary images and retain an image if safe cleanup cannot be confirmed.

After building, run `pwsh -File Source\VhdStudio.Automation\Smoke-Test.ps1` for CLI and legacy/current
MCP checks without touching disks. See [BUILD.md](../../BUILD.md).
