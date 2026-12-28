<#
.SYNOPSIS
    Exercises real installers and upgrades only on disposable GitHub-hosted Windows runners.
.DESCRIPTION
    Installs the previous release, upgrades services that hang while stopping or remain alive
    after reporting stopped, switches between runtime modes and install directories, and checks
    file associations over upgrades, uninstall and a fresh install. Never run on
    a development PC: the script deliberately replaces its own temporary VhdStudio service.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PreviousInstaller,
    [Parameter(Mandatory)][string] $RegularInstaller,
    [Parameter(Mandatory)][string] $StandaloneInstaller,
    [string] $ResultsDirectory = (Join-Path $PSScriptRoot '..\TestResults\Installer')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or -not $IsWindows) {
    throw 'Installer smoke tests are restricted to disposable GitHub-hosted Windows runners.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'The disposable runner must be elevated.'
}
if (Get-Service VhdStudio, VhdAttach -ErrorAction SilentlyContinue) { throw 'A pre-existing product service is present; refusing to change it.' }
if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VhdStudio_is1') {
    throw 'A pre-existing VHD Studio installation is present; refusing to change it.'
}
$savedSettings = Get-ItemProperty 'HKLM:\SOFTWARE\xGND Software\VHD Studio' -ErrorAction SilentlyContinue
if ($savedSettings -and $savedSettings.PSObject.Properties['AutoAttachVhdList']) {
    throw 'A saved auto-mount list is present; refusing to start the product service.'
}
foreach ($installer in $PreviousInstaller, $RegularInstaller, $StandaloneInstaller) {
    if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Installer not found: $installer" }
}

$ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
$testRoot = Join-Path $env:RUNNER_TEMP ('VhdStudio-Installer-' + [guid]::NewGuid().ToString('N'))
$appDirectory = Join-Path $testRoot 'Installed App'
$movedAppDirectory = Join-Path $testRoot 'Moved App'
if ($appDirectory.Length -ge 128) { throw 'The previous release needs a fixture path shorter than 128 characters.' }
# Exercise the former startup failure for directory lengths 128–146 via the existing no-image /attach probe.
$freshAppDirectory = Join-Path $testRoot ('Fresh App'.PadRight(134 - $testRoot.Length, 'x'))
$servicePath = Join-Path $appDirectory 'VhdStudioService.exe'
$ownedAppDirectories = @($appDirectory, $freshAppDirectory, $movedAppDirectory)
New-Item -ItemType Directory -Path $testRoot, (Join-Path $testRoot 'Fixture'), (Join-Path $testRoot 'Unrelated') | Out-Null
$ownedProcesses = [Collections.Generic.List[Diagnostics.Process]]::new()

function Invoke-Bounded([string] $Executable, [string[]] $Arguments, [int] $ExpectedExit = 0, [int] $TimeoutSeconds = 120) {
    $startInfo = [Diagnostics.ProcessStartInfo]::new($Executable)
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($startInfo)
    $ownedProcesses.Add($process)
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        $process.Kill($true)
        throw "Timed out after ${TimeoutSeconds}s: $Executable $Arguments"
    }
    if ($process.ExitCode -ne $ExpectedExit) { throw "Unexpected exit $($process.ExitCode), expected ${ExpectedExit}: $Executable $Arguments" }
}

function Get-ServiceRecord {
    Get-CimInstance Win32_Service -Filter "Name='VhdStudio'"
}

function Wait-ServiceState([string] $State) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $record = Get-ServiceRecord
        if ($record -and $record.State -eq $State) { return $record }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "VhdStudio did not reach $State. Current state: $($record.State)"
}

function Get-DiskSnapshot {
    @(Get-CimInstance -Namespace root/Microsoft/Windows/Storage -ClassName MSFT_Disk | ForEach-Object {
        '{0}|{1}|{2}|{3}' -f $_.ObjectId, $_.Number, $_.Location, $_.Size
    } | Sort-Object) -join "`n"
}

function Assert-Runtime([string] $CaseName, [bool] $Standalone, [bool] $RequireGlobalSearch) {
    $record = Wait-ServiceState 'Running'
    if ($record.PathName.Trim('"') -ne $servicePath) { throw "Service uses an unexpected executable: $($record.PathName)" }
    $process = Get-Process -Id $record.ProcessId
    $coreClr = @($process.Modules | Where-Object ModuleName -eq 'coreclr.dll')
    if ($coreClr.Count -ne 1) { throw 'The installed service did not load CoreCLR.' }
    $localRuntime = $coreClr[0].FileName.StartsWith($appDirectory + '\', [StringComparison]::OrdinalIgnoreCase)
    if ($localRuntime -ne $Standalone) { throw "Wrong service runtime for ${CaseName}: $($coreClr[0].FileName)" }

    # This existing command exits 1 from managed Main when no image is supplied. A hostfxr
    # bootstrap error has a different exit code, so this also catches the .NET download prompt.
    $trace = Join-Path $ResultsDirectory ($CaseName + '-host.txt')
    $startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $appDirectory 'VhdStudio.exe'))
    $startInfo.UseShellExecute = $false
    $startInfo.ArgumentList.Add('/attach')
    $startInfo.Environment['DOTNET_DISABLE_GUI_ERRORS'] = '1'
    $startInfo.Environment['DOTNET_HOST_TRACE'] = '1'
    $startInfo.Environment['DOTNET_HOST_TRACEFILE'] = $trace
    $startInfo.Environment['COREHOST_TRACE'] = '1'
    $startInfo.Environment['COREHOST_TRACEFILE'] = $trace
    $app = [Diagnostics.Process]::Start($startInfo)
    $ownedProcesses.Add($app)
    if (-not $app.WaitForExit(20000)) { $app.Kill($true); throw "Installed app startup timed out: $CaseName" }
    if ($app.ExitCode -ne 1) { throw "Installed app did not reach managed startup: $CaseName (exit $($app.ExitCode)); inspect $trace" }
    if (-not (Test-Path -LiteralPath $trace)) { throw "Host trace was not created: $CaseName" }
    $hostTrace = Get-Content -LiteralPath $trace -Raw
    if ($RequireGlobalSearch -and -not $Standalone -and $hostTrace -notmatch 'Using global install location') {
        throw "The framework-dependent app did not resolve the global runtime: $CaseName; inspect $trace"
    }
    Write-Host "PASS $CaseName (app bootstrap; service runtime $($coreClr[0].FileName))"
}

function Install-Product([string] $Installer, [string] $CaseName, [bool] $Standalone, [bool] $RequireGlobalSearch = $true) {
    Invoke-Bounded $Installer @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', ('/DIR=' + $appDirectory), ('/LOG=' + (Join-Path $ResultsDirectory ($CaseName + '-setup.log'))))
    Assert-Runtime $CaseName $Standalone $RequireGlobalSearch
    if ($Installer -ne $PreviousInstaller) { Assert-ExtensionDefaults }
}

function Uninstall-Product([string] $LogPath) {
    Invoke-Bounded (Join-Path $appDirectory 'unins000.exe') @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/LOG=' + $LogPath))
    # Inno's launcher exits before the second phase runs usPostUninstall and restores Explorer defaults.
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $log = Get-Content -LiteralPath $LogPath -Raw -ErrorAction SilentlyContinue
        if ($log -match 'Log closed\.\s*$') {
            if ($log -notmatch 'Uninstallation process succeeded\.') { throw "Uninstall failed. Inspect $LogPath" }
            return
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for the uninstaller to finish. Inspect $LogPath"
}

# Exercise each extension's default ProgID independently of the Windows.*File default verb.
$extensionDefaults = @{ '.vhd' = 'OtherApp.Vhd'; '.vhdx' = 'OtherApp.Vhdx'; '.iso' = 'OtherApp.Iso' }
function Set-AssociationFixture([string] $Subkey, [string] $Value) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey("Software\Classes\$Subkey")
    try { $key.SetValue('', $Value) } finally { $key.Dispose() }
}

function Assert-AssociationDefault([string] $Subkey, [string] $Expected) {
    $value = [Microsoft.Win32.Registry]::GetValue("HKEY_LOCAL_MACHINE\Software\Classes\$Subkey", '', $null)
    if ($value -cne $Expected) { throw "Expected '$Expected' for $Subkey but found '$value'." }
}

function Assert-ExtensionDefaults {
    foreach ($extension in $extensionDefaults.Keys) {
        Assert-AssociationDefault $extension $extensionDefaults[$extension]
    }
}

function Set-ExplorerDefaultFixture([string] $ClassName, [string] $Verb) {
    $shell = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey("Software\Classes\$ClassName\shell")
    try {
        $shell.SetValue('', $Verb)
        if ($Verb -ne 'mount') {
            $command = $shell.CreateSubKey("$Verb\command")
            try { $command.SetValue('', 'stale fixture command') } finally { $command.Dispose() }
        }
    } finally { $shell.Dispose() }
}

function Assert-ExplorerDefault([string] $ClassName, [string] $Verb, [string] $Parameters) {
    $handler = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('Software\Classes\Applications\VhdStudio.exe\shell\open\command')
    try {
        if (-not $handler -or $handler.GetValue('') -ne ('"' + (Join-Path $appDirectory 'VhdStudio.exe') + '" /explorer "%1"')) {
            throw 'Open with VHD Studio must route Explorer launches through the current install.'
        }
    } finally { if ($handler) { $handler.Dispose() } }
    $shell = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("Software\Classes\$ClassName\shell")
    try {
        if (-not $shell -or $shell.GetValue('') -ne $Verb) { throw "Upgrade changed the default for $ClassName ($Verb)." }
        if ($Verb -ne 'mount') {
            $command = $shell.OpenSubKey("$Verb\command")
            $expected = '"' + (Join-Path $appDirectory 'VhdStudio.exe') + '" ' + $Parameters + ' "%1"'
            try {
                if (-not $command -or $command.GetValue('') -ne $expected) { throw "Upgrade failed to refresh the selected $ClassName command ($Verb)." }
            } finally { if ($command) { $command.Dispose() } }
        }
        $open = $shell.OpenSubKey('VhdAttach-Open\command')
        try {
            if (-not $open -or $open.GetValue('') -ne ('"' + (Join-Path $appDirectory 'VhdStudio.exe') + '" "%1"')) {
                throw "Explicit Open in VHD Studio was changed or removed for $ClassName."
            }
        } finally { if ($open) { $open.Dispose() } }
    } finally { if ($shell) { $shell.Dispose() } }
}

function Start-HungFixture([string] $Mode) {
    Invoke-Bounded "$env:SystemRoot\System32\sc.exe" @('stop', 'VhdStudio')
    $null = Wait-ServiceState 'Stopped'
    foreach ($process in @(Get-Process VhdStudioService -ErrorAction SilentlyContinue)) {
        if ($process.Path -eq $servicePath -and -not $process.WaitForExit(10000)) { throw 'The real service failed to stop before fixture replacement.' }
    }
    Copy-Item -LiteralPath $fixtureExe -Destination $servicePath -Force
    Set-Content -LiteralPath ($servicePath + '.mode') -Value $Mode -Encoding ascii
    Invoke-Bounded "$env:SystemRoot\System32\sc.exe" @('config', 'VhdStudio', 'binPath=', ('"' + $servicePath + '"'))
    Invoke-Bounded "$env:SystemRoot\System32\sc.exe" @('start', 'VhdStudio')
    $record = Wait-ServiceState 'Running'
    $process = Get-Process -Id $record.ProcessId
    $null = $process.Handle # Keep the original process identity even if its PID is reused later.
    $ownedProcesses.Add($process)
    return $process
}

$fixtureSource = @'
using System;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
sealed class HungService : ServiceBase {
    static bool lingering;
    HungService() { ServiceName = "VhdStudio"; CanStop = true; AutoLog = false; }
    static void Main(string[] args) {
        if (args.Length > 0 && (args[0] == "/Sleep" || args[0] == "/Uninstall")) {
            Thread.Sleep(Timeout.Infinite); return;
        }
        lingering = File.ReadAllText(Assembly.GetExecutingAssembly().Location + ".mode").Trim() == "Lingering";
        ServiceBase.Run(new HungService());
        if (lingering) Thread.Sleep(Timeout.Infinite);
    }
    protected override void OnStart(string[] args) { }
    protected override void OnStop() {
        if (!lingering) { RequestAdditionalTime(120000); Thread.Sleep(Timeout.Infinite); }
    }
}
'@
$fixtureFile = Join-Path $testRoot 'Fixture\HungService.cs'
$fixtureExe = Join-Path $testRoot 'Fixture\VhdStudioService.exe'
Set-Content -LiteralPath $fixtureFile -Value $fixtureSource
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
& (Join-Path $framework 'csc.exe') /nologo /target:winexe ('/reference:' + (Join-Path $framework 'System.ServiceProcess.dll')) ('/out:' + $fixtureExe) $fixtureFile
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile the dependency-free service fixture.' }
$disksBefore = Get-DiskSnapshot
$unrelated = $null
Start-Transcript -Path (Join-Path $ResultsDirectory 'smoke.log') -Force | Out-Null
try {
    Install-Product $PreviousInstaller 'baseline-previous-release' $false $false
    # The previous release cleared extension defaults. Simulate another app being selected since then.
    foreach ($extension in $extensionDefaults.Keys) {
        Set-AssociationFixture $extension $extensionDefaults[$extension]
    }
    # The VHD read-only menu task is unchecked in the previous install. Its selected default must survive anyway.
    Set-ExplorerDefaultFixture 'Windows.VhdFile' 'VhdAttach-AttachReadOnly'
    Set-ExplorerDefaultFixture 'Windows.IsoFile' 'VhdAttach-AttachReadOnly'
    $unrelatedPath = Join-Path $testRoot 'Unrelated\VhdStudioService.exe'
    Copy-Item -LiteralPath $fixtureExe -Destination $unrelatedPath
    $unrelated = Start-Process -FilePath $unrelatedPath -ArgumentList '/Sleep' -PassThru -WindowStyle Hidden
    $ownedProcesses.Add($unrelated)

    $hung = Start-HungFixture 'Pending'
    Install-Product $RegularInstaller 'upgrade-hung-stop' $false
    Assert-ExplorerDefault 'Windows.VhdFile' 'VhdAttach-AttachReadOnly' '/readonly /attach'
    Assert-ExplorerDefault 'Windows.IsoFile' 'VhdAttach-AttachReadOnly' '/readonly /attach'
    if (-not $hung.HasExited) { throw 'The hung service process survived the upgrade.' }
    if ($unrelated.HasExited) { throw 'The installer killed an unrelated process with the same filename.' }

    # A live operation must defer setup before even requesting service stop.
    # Exercise the real installer with the startup slot occupied, without touching a disk.
    $before = Wait-ServiceState 'Running'
    $startup = [Threading.Mutex]::new($false, 'Global\VhdStudio.StartupMount')
    try {
        if (-not $startup.WaitOne(0)) { throw 'Unexpected concurrent startup mount in the installer fixture.' }
        try {
            Invoke-Bounded $RegularInstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', ('/DIR=' + $appDirectory), ('/LOG=' + (Join-Path $ResultsDirectory 'upgrade-busy.log'))) -ExpectedExit 7
            $after = Get-ServiceRecord
            if ($after.State -ne 'Running' -or $after.ProcessId -ne $before.ProcessId) { throw 'Upgrade stopped a busy service.' }
        } finally { $startup.ReleaseMutex() }
    } finally { $startup.Dispose() }

    Set-ExplorerDefaultFixture 'Windows.VhdFile' 'VhdStudio-Maintain'
    Set-ExplorerDefaultFixture 'Windows.IsoFile' 'mount'
    Set-AssociationFixture '.vhd' 'VhdAttachFile'
    $extensionDefaults['.vhd'] = 'Windows.VhdFile'
    Install-Product $StandaloneInstaller 'regular-to-standalone' $true
    $extensionDefaults['.vhd'] = 'OtherApp.Vhd'
    Set-AssociationFixture '.vhd' $extensionDefaults['.vhd']
    Assert-ExplorerDefault 'Windows.VhdFile' 'VhdStudio-Maintain' '/maintain'
    Assert-ExplorerDefault 'Windows.IsoFile' 'mount'
    if (-not (Test-Path -LiteralPath (Join-Path $appDirectory 'hostfxr.dll'))) { throw 'Standalone runtime fixture is missing hostfxr.dll.' }
    Install-Product $RegularInstaller 'standalone-to-regular' $false
    Assert-ExplorerDefault 'Windows.VhdFile' 'VhdStudio-Maintain' '/maintain'
    Assert-ExplorerDefault 'Windows.IsoFile' 'mount'

    $lingering = Start-HungFixture 'Lingering'
    Install-Product $StandaloneInstaller 'upgrade-stopped-process-alive' $true
    if (-not $lingering.HasExited) { throw 'The stopped service process survived the upgrade.' }
    if ($unrelated.HasExited) { throw 'An unrelated same-name process was killed during upgrade.' }

    $orphan = Start-HungFixture 'Lingering'
    Invoke-Bounded "$env:SystemRoot\System32\sc.exe" @('stop', 'VhdStudio')
    $null = Wait-ServiceState 'Stopped'
    if ($orphan.HasExited) { throw 'The initial-stopped fixture did not remain alive.' }
    Install-Product $RegularInstaller 'upgrade-already-stopped-process-alive' $false
    if (-not $orphan.HasExited) { throw 'The already-stopped service process survived the upgrade.' }
    if ($unrelated.HasExited) { throw 'An unrelated same-name process was killed during orphan cleanup.' }

    # Old logs in the original directory include unconditional uninsdeletevalue records for both verbs.
    foreach ($className in 'Windows.VhdFile', 'Windows.IsoFile') {
        Set-AssociationFixture "$className\shell" 'OtherApp-Open'
    }
    Uninstall-Product (Join-Path $ResultsDirectory 'uninstall-upgraded.log')
    if (Get-Service VhdStudio -ErrorAction SilentlyContinue) { throw 'Same-directory uninstall left its service registered.' }
    Assert-ExtensionDefaults
    foreach ($className in 'Windows.VhdFile', 'Windows.IsoFile') {
        Assert-AssociationDefault "$className\shell" 'OtherApp-Open'
    }
    $appDirectory = $freshAppDirectory
    $servicePath = Join-Path $appDirectory 'VhdStudioService.exe'
    Install-Product $RegularInstaller 'fresh-with-other-associations' $false
    foreach ($className in 'Windows.VhdFile', 'Windows.IsoFile') {
        Assert-AssociationDefault "$className\shell" 'OtherApp-Open'
    }

    # A different directory creates a new uninstall log; cleanup cannot rely on the old log's default records.
    Set-ExplorerDefaultFixture 'Windows.VhdFile' 'VhdStudio-Maintain'
    Set-ExplorerDefaultFixture 'Windows.IsoFile' 'VhdAttach-AttachReadOnly'
    $previousAppDirectory = $appDirectory
    $previousService = Get-Process -Id (Get-ServiceRecord).ProcessId
    $null = $previousService.Handle
    $ownedProcesses.Add($previousService)
    $appDirectory = $movedAppDirectory
    $servicePath = Join-Path $appDirectory 'VhdStudioService.exe'
    Install-Product $RegularInstaller 'upgrade-different-directory' $false
    if (-not $previousService.HasExited) { throw 'The previous directory service process survived relocation.' }
    if (-not (Test-Path -LiteralPath (Join-Path $previousAppDirectory 'unins000.dat'))) { throw 'The old uninstall log fixture is missing.' }
    if (-not (Test-Path -LiteralPath (Join-Path $appDirectory 'unins000.dat'))) { throw 'Relocation did not create a separate uninstall log.' }
    Assert-ExplorerDefault 'Windows.VhdFile' 'VhdStudio-Maintain' '/maintain'
    Assert-ExplorerDefault 'Windows.IsoFile' 'VhdAttach-AttachReadOnly' '/readonly /attach'
    if ($unrelated.HasExited) { throw 'Relocation killed an unrelated same-name process.' }

    $installedService = Get-Process -Id (Get-ServiceRecord).ProcessId
    $null = $installedService.Handle
    $ownedProcesses.Add($installedService)
    $uninstallLog = Join-Path $ResultsDirectory 'uninstall.log'
    Uninstall-Product $uninstallLog
    if (-not $installedService.HasExited) { throw 'Uninstall left its service process running.' }
    if (Test-Path -LiteralPath $servicePath) { throw 'Uninstall left the installed service executable on disk.' }
    if ((Get-Content -LiteralPath $uninstallLog -Raw) -match 'Failed to delete the file') { throw 'Uninstall failed to delete installed files; inspect its log.' }
    if (Get-Service VhdStudio -ErrorAction SilentlyContinue) { throw 'Uninstall left its service registered.' }
    Assert-ExtensionDefaults
    if (Test-Path -LiteralPath 'HKLM:\Software\Classes\Applications\VhdStudio.exe\shell\open\command') {
        throw 'Uninstall left the Explorer application handler registered.'
    }
    foreach ($className in @('Windows.VhdFile', 'Windows.IsoFile')) {
        $shell = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("Software\Classes\$className\shell")
        try {
            if ($shell) {
                if ($null -ne $shell.GetValue('')) { throw "Relocated uninstall left a default verb for $className." }
                if (@($shell.GetSubKeyNames() | Where-Object { $_ -like 'VhdAttach-*' -or $_ -eq 'VhdStudio-Maintain' }).Count) {
                    throw "Relocated uninstall left VHD Studio commands for $className."
                }
                if ($shell.GetSubKeyNames() -notcontains 'mount') { throw "Uninstall removed Windows' Mount action for $className." }
            } else { throw "Uninstall removed Windows' shell registration for $className." }
        } finally { if ($shell) { $shell.Dispose() } }
    }
    if ($unrelated.HasExited) { throw 'Uninstall killed an unrelated same-name process.' }
    if ((Get-DiskSnapshot) -ne $disksBefore) { throw 'Disk inventory changed while exercising installers.' }
    Write-Host 'PASS installer upgrades, runtime modes, relocation, service shutdown, third-party associations and uninstall cleanup'
} finally {
    # Cleanup is restricted to the test-owned path and recorded child process handles.
    $record = Get-ServiceRecord
    $registeredPath = if ($record) { $record.PathName.Trim('"') } else { '' }
    $ownsService = $ownedAppDirectories | Where-Object {
        [string]::Equals($registeredPath, (Join-Path $_ 'VhdStudioService.exe'), [StringComparison]::OrdinalIgnoreCase)
    }
    if ($record -and $ownsService) {
        if ($record.ProcessId) {
            $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
            if ($process -and [string]::Equals($process.Path, $registeredPath, [StringComparison]::OrdinalIgnoreCase)) { $process.Kill($true); $null = $process.WaitForExit(5000) }
        }
        & "$env:SystemRoot\System32\sc.exe" delete VhdStudio | Out-Null
    }
    foreach ($process in $ownedProcesses) {
        if (-not $process.HasExited) { $process.Kill($true); $null = $process.WaitForExit(5000) }
        $process.Dispose()
    }
    Stop-Transcript | Out-Null
}
