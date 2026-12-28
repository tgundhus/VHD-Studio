# Create an opt-in daily task, or preview a single run without registering anything.
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Backup','Compact')][string] $Operation,
    [Parameter(Mandatory)][string] $Root,
    [Parameter(Mandatory)][string] $Image,
    [Parameter(Mandatory)][guid] $ExpectedImageId,
    [Parameter(Mandatory)][string] $BackupRoot,
    [ValidateRange(67108864, [long]::MaxValue)][long] $MaxSizeBytes = 100GB,
    [switch] $ZeroOnly,
    [switch] $AllowSameDiskBackup,
    [Parameter(Mandatory, ParameterSetName='Register')]
    [ValidatePattern('^(?:[01][0-9]|2[0-3]):[0-5][0-9]$')][string] $DailyAt,
    [Parameter(Mandatory, ParameterSetName='Execute')][switch] $Run,
    [Parameter(ParameterSetName='Execute')][ValidatePattern('^[0-9a-fA-F]{64}$')][string] $ExpectedSelection,
    [Parameter(Mandatory, ParameterSetName='Preview')][switch] $Preview
)

$ErrorActionPreference = 'Stop'
if (($PSCmdlet.ParameterSetName -eq 'Preview' -and !$Preview) -or
    ($PSCmdlet.ParameterSetName -eq 'Execute' -and !$Run)) { throw 'Specify -Preview, -DailyAt HH:mm or -Run.' }
if ($ExpectedImageId -eq [guid]::Empty) { throw 'Supply the persistent ID from image_inspect.' }
if ($ZeroOnly -and $Operation -ne 'Compact') { throw 'ZeroOnly applies to Compact only.' }
if ($MaxSizeBytes % 4096) { throw 'MaxSizeBytes must be aligned to 4096 bytes.' }
foreach ($directory in $Root, $BackupRoot) {
    if ($directory -notmatch '^[A-Za-z]:[\\/]') { throw 'Use full local directories for Root and BackupRoot.' }
}
foreach ($path in $PSCommandPath, $Root, $BackupRoot, $Image) {
    # Task Scheduler expands environment variables. Do not allow this to change a selection.
    if ($path -match '["%\x00-\x1f]' -or $path.StartsWith('-')) { throw 'Unsupported character in scheduled path.' }
}
if ($Image -notmatch '\.vhdx$') { throw 'Select a VHDX file.' }
$Root = [IO.Path]::GetFullPath($Root)
$BackupRoot = [IO.Path]::GetFullPath($BackupRoot)
$exe = Join-Path $PSScriptRoot 'VhdStudio.Automation.exe'
$operationName = 'image_' + $Operation.ToLowerInvariant()
$request = [guid]::NewGuid().ToString()
$outputName = '{0}-{1:yyyyMMdd-HHmmss}-{2}.vhdx' -f $ExpectedImageId, [datetime]::UtcNow, $request
$payload = @{ path=$Image; expectedImageId=$ExpectedImageId.ToString(); requestId=$request; dryRun=$true }
if ($ExpectedSelection) { $payload.expectedSelection = $ExpectedSelection }
if ($Operation -eq 'Backup') { $payload.destination = $outputName }
else { $payload.backupPath = $outputName; $payload.zeroOnly = $ZeroOnly.IsPresent }
$options = @('--root', $Root, '--backup-root', $BackupRoot, '--max-size-bytes', $MaxSizeBytes)
if ($AllowSameDiskBackup) { $options += '--allow-same-disk-backup' }
$taskName = "VHD Studio $Operation $ExpectedImageId"
if ($WhatIfPreference) {
    return [pscustomobject]@{ TaskName=$taskName; DailyAt=$DailyAt; Operation=$operationName; Preview=$payload; Options=$options }
}

if ($DailyAt) {
    # A highest-privilege task must not launch code from a checkout or user profile.
    $installation = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'VHD Studio'
    if (![Environment]::Is64BitProcess -or $PSScriptRoot -ne $installation) {
        throw 'Register tasks from the default Program Files installation using 64-bit PowerShell.'
    }
    foreach ($item in $installation, $PSCommandPath, $exe) {
        if ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) { throw 'Cannot register a task from a linked installation.' }
    }
}

function Save-ScheduledResult([string] $State, [string] $Message, $Data) {
    if (!$ExpectedSelection) { return }
    # Retain one result per registered job, including failures before journal creation.
    $entry = @{
        state=$State; timeUtc=[datetime]::UtcNow.ToString('o'); requestId=$request; image=$Image
        destination=[IO.Path]::Combine($BackupRoot, $outputName)
        message=$Message.Substring(0, [Math]::Min(2048, $Message.Length))
        sha256=$Data.sha256; receiptSaved=$Data.receiptSaved
    }
    [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\Software\xGND Software\VHD Studio\ScheduledMaintenance',
        $taskName, ($entry | ConvertTo-Json -Compress))
}

$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$executionData = $null
try {
    Save-ScheduledResult 'preflight' '' $null
    $plan = $payload | ConvertTo-Json -Compress | & $exe @options $operationName | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $plan.success -ne $true -or $plan.data.dryRun -ne $true -or
        $plan.requestId -ne $request -or $plan.data.selection -notmatch '^[0-9a-fA-F]{64}$') {
        throw "Maintenance preflight failed. $($plan.error.message)"
    }
    if ($Preview) { return $plan }
    if ($plan.data.requiresSameDiskApproval) { throw $plan.data.warning }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if ($identity.IsSystem -or !([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this as the Windows administrator who will own the task.'
    }
    if ($Run) {
        if (!$PSCmdlet.ShouldProcess($plan.data.path, "$Operation with verified backup $outputName")) { return }
        Save-ScheduledResult 'running' '' $null
        $payload.dryRun = $false
        $payload.expectedSelection = $plan.data.selection
        if (!$ExpectedSelection) { $options += '--progress' }
        $result = $payload | ConvertTo-Json -Compress | & $exe @options --allow-write --allow-maintenance $operationName | ConvertFrom-Json
        # Compact can fail after a verified backup. Keep only this request's receipt.
        $sameRequest = $request -eq $result.requestId
        if ($sameRequest) { $executionData = $result.data }
        if ($LASTEXITCODE -ne 0 -or $result.success -ne $true -or !$sameRequest) {
            throw "Maintenance request $request failed. Check operation_status before retrying. $($result.error.message)"
        }
        Save-ScheduledResult 'completed' '' $executionData
        return $result
    }
} catch {
    Save-ScheduledResult 'failed' $_.Exception.Message $executionData
    throw
}
if (!$DailyAt) { throw 'Specify -Preview, -DailyAt HH:mm or -Run.' }
if (!$PSCmdlet.ShouldProcess($plan.data.path, "Register $taskName daily at $DailyAt using $BackupRoot")) { return }

# Use -File with positional values quoted as data, and never register a password or a SYSTEM job.
$engine = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$arguments = '-NoProfile -NonInteractive -File "{0}" -Run -Operation {1} -Root "{2}" -Image "{3}" -ExpectedImageId {4} -BackupRoot "{5}" -MaxSizeBytes {6}' -f
    $PSCommandPath, $Operation, $Root.Replace('\','/'), $Image, $ExpectedImageId, $BackupRoot.Replace('\','/'), $MaxSizeBytes
$arguments += ' -ExpectedSelection ' + $plan.data.selection
if ($ZeroOnly) { $arguments += ' -ZeroOnly' }
if ($AllowSameDiskBackup) { $arguments += ' -AllowSameDiskBackup' }
$action = New-ScheduledTaskAction -Execute $engine -Argument $arguments
$trigger = New-ScheduledTaskTrigger -Daily -At ([datetime]::ParseExact($DailyAt, 'HH:mm', [cultureinfo]::InvariantCulture))
$principal = New-ScheduledTaskPrincipal -UserId $identity.User.Value -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([timespan]::Zero) -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings
