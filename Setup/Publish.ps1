<#
.SYNOPSIS
    Builds VHD Studio, optionally signs it, and creates the Inno Setup 7.1+ installer.

.DESCRIPTION
    1. dotnet test (unless -SkipTests)
    2. dotnet publish into ..\Publish\VhdStudio (win-x64), including standalone VSUX recovery
    3. optional Authenticode signing (-SignFile or -CertificateThumbprint)
    4. ISCC.exe Setup\VhdStudio.iss -> ..\Releases\vhdstudio-<version>-setup.exe

.EXAMPLE
    .\Publish.ps1
.EXAMPLE
    .\Publish.ps1 -CertificateThumbprint 0123abcd... -TimestampUrl http://timestamp.digicert.com
.EXAMPLE
    .\Publish.ps1 -SignFile -SelfContained
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [string] $CertificateThumbprint,
    [switch] $SignFile,        #use the configured sign-file command (signs and verifies with a timestamp)
    [string] $TimestampUrl = 'http://timestamp.digicert.com',
    [switch] $SkipTests,
    [switch] $SkipInstaller,
    [string] $InnoCompiler,
    [switch] $SelfContained     #embed the .NET runtime (standalone installer, no prerequisite)
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'Source\VhdStudio.sln'
$publishDir = [IO.Path]::GetFullPath((Join-Path $root 'Publish\VhdStudio'))
$releaseDir = Join-Path $root 'Releases'

if ($SignFile -and $CertificateThumbprint) { throw 'Choose -SignFile or -CertificateThumbprint, not both.' }
if ($SignFile) { $signFileCommand = (Get-Command sign-file -ErrorAction Stop).Source }

function Invoke-SignFile([string] $FilePath) {
    & $signFileCommand $FilePath
    if ($LASTEXITCODE -ne 0) { throw "sign-file failed for $FilePath (exit code $LASTEXITCODE)." }
    Assert-Signature $FilePath
}

function Assert-Signature([string] $FilePath) {
    $signature = Get-AuthenticodeSignature -LiteralPath $FilePath
    if ($signature.Status -ne 'Valid' -or -not $signature.TimeStamperCertificate) {
        throw "A valid timestamped signature is required: $FilePath ($($signature.Status))"
    }
}

function Invoke-Step([string] $Title, [scriptblock] $Action) {
    Write-Host "--- $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$Title failed (exit code $LASTEXITCODE)." }
    Write-Host ''
}

$hash = (git -C $root log -n 1 --format=%h 2>$null)
if ($hash -and (git -C $root status --porcelain)) { $hash += '+' }

if (-not $SkipTests) {
    Invoke-Step 'Test' {
        dotnet test $solution -c $Configuration --nologo -- --output Detailed
        if ($LASTEXITCODE -ne 0) { #show why, not just that it failed
            Get-ChildItem (Join-Path $root 'Source') -Recurse -Filter '*.log' | Where-Object { $_.DirectoryName -like '*TestResults*' } |
                ForEach-Object { Select-String -Path $_.FullName -Pattern '^\s*> failed ' -Context 0, 8 } | Select-Object -First 30 | ForEach-Object { Write-Host $_.ToString() }
        }
    }
}

Invoke-Step 'Publish' {
    # Clean only this production staging directory; keep separately published prototypes.
    if (Test-Path -LiteralPath $publishDir) {
        $resolved = (Resolve-Path -LiteralPath $publishDir).Path
        if ($resolved -ne (Join-Path $root 'Publish\VhdStudio')) { throw "Unexpected publish directory: $resolved" }
        foreach ($directory in $publishDir, (Split-Path -Parent $publishDir)) {
            if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to clean a linked publish directory: $directory" }
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    foreach ($project in 'VhdAttach\VhdAttach.csproj', 'VhdAttach-Service\VhdAttach-Service.csproj', 'VhdStudio.Automation\VhdStudio.Automation.csproj') {
        dotnet publish (Join-Path $root "Source\$project") -c $Configuration -r win-x64 --self-contained $(if ($SelfContained) { 'true' } else { 'false' }) -o $publishDir --nologo
        if ($LASTEXITCODE -ne 0) { return }
    }
    # Recovery must also run on a PC without VHD Studio or a shared .NET runtime.
    dotnet publish (Join-Path $root 'Research\VsuPrototype\Recovery\VsuRecover.csproj') -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -o (Join-Path $publishDir 'Recovery') --nologo
}

Invoke-Step 'Check published automation runtime' {
    foreach ($name in 'VhdStudio.Automation.exe', 'VhdStudio.Automation.dll', 'VhdStudio.Automation.deps.json', 'VhdStudio.Automation.runtimeconfig.json', 'Schedule-Maintenance.ps1') {
        if (-not (Test-Path -LiteralPath (Join-Path $publishDir $name) -PathType Leaf)) { throw "Missing automation runtime file: $name" }
    }
    & (Join-Path $publishDir 'VhdStudio.Automation.exe') --help | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The published automation executable could not start.' }
}

if ($SignFile) {
    Invoke-Step 'Sign executables and product libraries with sign-file' {
        Get-ChildItem $publishDir -Include 'VhdStudio*.exe', 'VhdStudio*.dll', 'VsuRecover.exe' -Recurse |
            ForEach-Object { Invoke-SignFile $_.FullName }
    }
} elseif ($CertificateThumbprint) {
    Invoke-Step 'Sign executables' {
        $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        if (-not $signtool) { throw 'signtool.exe not found (install the Windows SDK).' }
        $files = Get-ChildItem $publishDir -Include 'VhdStudio*.exe', 'VhdStudio*.dll', 'VsuRecover.exe' -Recurse
        & $signtool.FullName sign /fd SHA256 /sha1 $CertificateThumbprint /tr $TimestampUrl /td SHA256 $files.FullName
    }
}

if (-not $SkipInstaller) {
    $iscc = $InnoCompiler
    if (-not $iscc) {
        $iscc = @("$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $iscc) { $iscc = (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source }
    if (-not $iscc) { throw 'Inno Setup 7.1 or newer (ISCC.exe) not found. Supply -InnoCompiler, install it from https://jrsoftware.org/isinfo.php or run with -SkipInstaller.' }

    Invoke-Step 'Build installer' {
        New-Item -ItemType Directory -Force $releaseDir | Out-Null
        $defines = @("/DVersionHash=$hash")
        if ($SelfContained) { $defines += '/DSelfContained' }
        if ($SignFile) {
            $defines += '/DSignFile'
            # Inno expands $q to a quote and $f to the quoted file path.
            $defines += '/SVhdStudioSignFile=$q' + $env:ComSpec + '$q /d /c $q$q' + $signFileCommand + '$q $f$q'
        }
        & $iscc @defines (Join-Path $PSScriptRoot 'VhdStudio.iss')
    }

    if ($SignFile) {
        Invoke-Step 'Verify signed installer' {
            $setup = Get-ChildItem $releaseDir -Filter 'vhdstudio-*-setup*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            Assert-Signature $setup.FullName
        }
    } elseif ($CertificateThumbprint) {
        Invoke-Step 'Sign installer' {
            $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1
            $setup = Get-ChildItem $releaseDir -Filter 'vhdstudio-*-setup*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            & $signtool.FullName sign /fd SHA256 /sha1 $CertificateThumbprint /tr $TimestampUrl /td SHA256 $setup.FullName
        }
    }
    Get-ChildItem $releaseDir -Filter 'vhdstudio-*-setup*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | ForEach-Object { Write-Host "Created $($_.FullName)" -ForegroundColor Green }
} else {
    Write-Host "Binaries are in $publishDir" -ForegroundColor Green
}
