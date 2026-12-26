[CmdletBinding()]
param(
    [string]$LockFile = '',
    [string]$Destination = '',
    [string]$LocalDir = '',
    [switch]$Force,
    [switch]$SkipHashCheck
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

if ([string]::IsNullOrWhiteSpace($LockFile)) {
    $LockFile = Join-Path $PSScriptRoot '..\native\libvgmplay.lock.json'
}
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $PSScriptRoot '..\native\win-x64'
}

if (-not (Test-Path -LiteralPath $LockFile)) {
    throw "Lock file not found: $LockFile"
}

$lock = Get-Content -LiteralPath $LockFile -Raw | ConvertFrom-Json
$requiredFiles = @('vgmplay.dll', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'VERSION.txt')

function Get-LowerSha256 {
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}

function Resolve-PackageLayout {
    param([Parameter(Mandatory = $true)][string]$BaseDir)

    $directDll = Join-Path $BaseDir 'bin\vgmplay.dll'
    if (Test-Path -LiteralPath $directDll) {
        return @{
            DllPath = $directDll
            RootDir = $BaseDir
        }
    }

    $flatDll = Join-Path $BaseDir 'vgmplay.dll'
    if (Test-Path -LiteralPath $flatDll) {
        return @{
            DllPath = $flatDll
            RootDir = $BaseDir
        }
    }

    $found = Get-ChildItem -LiteralPath $BaseDir -Recurse -File -Filter 'vgmplay.dll' | Select-Object -First 1
    if ($null -eq $found) {
        throw "Could not find vgmplay.dll under: $BaseDir"
    }

    $dllDir = $found.Directory.FullName
    if ((Split-Path -Leaf $dllDir) -ieq 'bin') {
        $rootDir = Split-Path -Parent $dllDir
    }
    else {
        $rootDir = $dllDir
    }

    return @{
        DllPath = $found.FullName
        RootDir = $rootDir
    }
}

function Copy-LibVgmPlayFiles {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Layout,
        [Parameter(Mandatory = $true)][string]$TargetDir,
        [Parameter(Mandatory = $true)][string]$ExpectedDllHash,
        [switch]$NoHashCheck
    )

    $dllPath = $Layout.DllPath
    $rootDir = $Layout.RootDir

    if (-not $NoHashCheck) {
        $actualDllHash = Get-LowerSha256 -Path $dllPath
        if ($actualDllHash -ne $ExpectedDllHash.ToLowerInvariant()) {
            throw "vgmplay.dll SHA-256 mismatch! Expected: $ExpectedDllHash, Actual: $actualDllHash"
        }
    }

    foreach ($name in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'VERSION.txt')) {
        $src = Join-Path $rootDir $name
        if (-not (Test-Path -LiteralPath $src)) {
            throw "Required file missing from libvgmplay package: $src"
        }
    }

    if (-not (Test-Path -LiteralPath $TargetDir)) {
        New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
    }

    Copy-Item -LiteralPath $dllPath -Destination (Join-Path $TargetDir 'vgmplay.dll') -Force
    foreach ($name in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'VERSION.txt')) {
        Copy-Item -LiteralPath (Join-Path $rootDir $name) -Destination (Join-Path $TargetDir $name) -Force
    }
}

$destDll = Join-Path $Destination 'vgmplay.dll'
if (-not $Force) {
    $allPresent = $true
    foreach ($name in $requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $Destination $name))) {
            $allPresent = $false
            break
        }
    }

    if ($allPresent) {
        if ($SkipHashCheck) {
            Write-Host "libvgmplay files already present in $Destination (hash check skipped)."
            exit 0
        }
        $existingHash = Get-LowerSha256 -Path $destDll
        if ($existingHash -eq $lock.dllSha256.ToLowerInvariant()) {
            Write-Host "libvgmplay $($lock.version) is already up to date in $Destination."
            exit 0
        }
    }
}

if (-not [string]::IsNullOrWhiteSpace($LocalDir)) {
    $resolvedLocal = (Resolve-Path -LiteralPath $LocalDir).Path
    Write-Host "Installing libvgmplay $($lock.version) from local directory: $resolvedLocal"
    $layout = Resolve-PackageLayout -BaseDir $resolvedLocal
    Copy-LibVgmPlayFiles -Layout $layout -TargetDir $Destination -ExpectedDllHash $lock.dllSha256 -NoHashCheck:$SkipHashCheck
    Write-Host "Installed libvgmplay $($lock.version) into $Destination."
    exit 0
}

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("libvgmplay-" + [System.Guid]::NewGuid().ToString('N'))
$zipPath = Join-Path $tempDir $lock.archiveName
$extractDir = Join-Path $tempDir 'extracted'

New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
try {
    Write-Host "Downloading $($lock.url) ..."
    Invoke-WebRequest -Uri $lock.url -OutFile $zipPath -UseBasicParsing

    if (-not $SkipHashCheck) {
        $actualArchiveHash = Get-LowerSha256 -Path $zipPath
        if ($actualArchiveHash -ne $lock.archiveSha256.ToLowerInvariant()) {
            throw "Archive SHA-256 mismatch! Expected: $($lock.archiveSha256), Actual: $actualArchiveHash"
        }
    }

    Expand-Archive -Path $zipPath -DestinationPath $extractDir -Force
    $layout = Resolve-PackageLayout -BaseDir $extractDir
    Copy-LibVgmPlayFiles -Layout $layout -TargetDir $Destination -ExpectedDllHash $lock.dllSha256 -NoHashCheck:$SkipHashCheck
    Write-Host "Installed libvgmplay $($lock.version) into $Destination (SHA-256 verified)."
}
finally {
    if (Test-Path -LiteralPath $tempDir) {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
