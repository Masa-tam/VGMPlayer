[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$ChangelogPath = '',
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$ZipName = '',
    [string]$ZipSha256 = '',
    [switch]$Strict
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ChangelogPath)) {
    $ChangelogPath = Join-Path $PSScriptRoot '..\CHANGELOG.md'
}

if (-not (Test-Path -LiteralPath $ChangelogPath)) {
    throw "Changelog file not found: $ChangelogPath"
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$rawText = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $ChangelogPath).Path, $utf8NoBom)
$lines = $rawText -split "`r?`n"

$version = $Tag -replace '^v', ''
$jaHeading = [System.Text.RegularExpressions.Regex]::Unescape('\u65e5\u672c\u8a9e')

function Get-TopSectionLines {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][AllowEmptyCollection()][string[]]$AllLines,
        [Parameter(Mandatory = $true)][string]$SectionTitle
    )

    $pattern = '^##\s+' + [regex]::Escape($SectionTitle) + '\s*$'
    $inSection = $false
    $result = New-Object System.Collections.Generic.List[string]

    foreach ($line in $AllLines) {
        if (-not $inSection) {
            if ($line -match $pattern) {
                $inSection = $true
            }
            continue
        }

        if ($line -match '^##\s+') {
            break
        }

        $result.Add($line)
    }

    return ,$result.ToArray()
}

function Get-VersionBody {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][AllowEmptyCollection()][string[]]$SectionLines,
        [Parameter(Mandatory = $true)][string]$TargetVersion
    )

    $escaped = [regex]::Escape($TargetVersion)
    $bracketPattern = '^###\s+\[' + $escaped + '\](?:\s|$)'
    $plainPattern = '^###\s+v?' + $escaped + '(?:\s|$)'

    $inVersion = $false
    $result = New-Object System.Collections.Generic.List[string]

    foreach ($line in $SectionLines) {
        if (-not $inVersion) {
            if ($line -match $bracketPattern -or $line -match $plainPattern) {
                $inVersion = $true
            }
            continue
        }

        if ($line -match '^###\s+' -or $line -match '^##\s+' -or $line -match '^---\s*$') {
            break
        }

        $result.Add($line)
    }

    if (-not $inVersion) {
        return $null
    }

    $start = 0
    while ($start -lt $result.Count -and [string]::IsNullOrWhiteSpace($result[$start])) {
        $start++
    }
    $end = $result.Count - 1
    while ($end -ge $start -and [string]::IsNullOrWhiteSpace($result[$end])) {
        $end--
    }

    if ($start -gt $end) {
        return ''
    }

    return ($result[$start..$end] -join "`n")
}

$jaSection = Get-TopSectionLines -AllLines $lines -SectionTitle $jaHeading
$enSection = Get-TopSectionLines -AllLines $lines -SectionTitle 'English'

$jaBody = if ($jaSection.Count -gt 0) { Get-VersionBody -SectionLines $jaSection -TargetVersion $version } else { $null }
$enBody = if ($enSection.Count -gt 0) { Get-VersionBody -SectionLines $enSection -TargetVersion $version } else { $null }

$hasJa = $null -ne $jaBody -and $jaBody.Trim().Length -gt 0
$hasEn = $null -ne $enBody -and $enBody.Trim().Length -gt 0

if (-not $hasJa -and -not $hasEn) {
    if ($Strict) {
        throw "Version '$version' (from tag '$Tag') was not found in $ChangelogPath"
    }
    Write-Warning "Version '$version' (from tag '$Tag') not found in $ChangelogPath; skipping release notes file."
    if (Test-Path -LiteralPath $OutputPath) {
        Remove-Item -LiteralPath $OutputPath -Force
    }
    exit 0
}

$outParts = New-Object System.Collections.Generic.List[string]

if ($hasJa -and $hasEn) {
    $outParts.Add('[English](#english)')
    $outParts.Add('')
}

if ($hasJa) {
    $outParts.Add("## $jaHeading")
    $outParts.Add('')
    $outParts.Add($jaBody)

    if (-not [string]::IsNullOrWhiteSpace($ZipName)) {
        $jaAssetsHeading = [System.Text.RegularExpressions.Regex]::Unescape('### \u914d\u5e03\u30d5\u30a1\u30a4\u30eb / SHA-256')
        $jaReqHeading = [System.Text.RegularExpressions.Regex]::Unescape('### \u52d5\u4f5c\u8981\u4ef6')
        $jaDesktopNote = [System.Text.RegularExpressions.Regex]::Unescape('\uff08Desktop Runtime \u304c\u5fc5\u8981\u3067\u3059\uff09')
        $jaVcNote = [System.Text.RegularExpressions.Regex]::Unescape('\u518d\u9812\u5e03\u53ef\u80fd\u30d1\u30c3\u30b1\u30fc\u30b8 (x64)')
        $jaSmartScreen = [System.Text.RegularExpressions.Regex]::Unescape('\u30b3\u30fc\u30c9\u7f72\u540d\u306a\u3057\u306e\u305f\u3081\u3001\u521d\u56de\u8d77\u52d5\u6642\u306b Windows Defender SmartScreen \u306e\u8b66\u544a\u304c\u8868\u793a\u3055\u308c\u308b\u5834\u5408\u304c\u3042\u308a\u307e\u3059\u3002')

        $outParts.Add('')
        $outParts.Add($jaAssetsHeading)
        $outParts.Add('')
        if (-not [string]::IsNullOrWhiteSpace($ZipSha256)) {
            $outParts.Add("- ``$ZipName`` (SHA-256: ``$ZipSha256``)")
        }
        else {
            $outParts.Add("- ``$ZipName``")
        }
        $outParts.Add("- $jaSmartScreen")
        $outParts.Add('')
        $outParts.Add($jaReqHeading)
        $outParts.Add('')
        $outParts.Add('- Windows 10 22H2+ / 11 (x64)')
        $outParts.Add("- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)$jaDesktopNote")
        $outParts.Add("- Microsoft Visual C++ 2015-2022 $jaVcNote")
    }
}

if ($hasJa -and $hasEn) {
    $outParts.Add('')
    $outParts.Add('---')
    $outParts.Add('')
}

if ($hasEn) {
    $outParts.Add('## English')
    $outParts.Add('')
    $outParts.Add($enBody)

    if (-not [string]::IsNullOrWhiteSpace($ZipName)) {
        $outParts.Add('')
        $outParts.Add('### Assets / SHA-256')
        $outParts.Add('')
        if (-not [string]::IsNullOrWhiteSpace($ZipSha256)) {
            $outParts.Add("- ``$ZipName`` (SHA-256: ``$ZipSha256``)")
        }
        else {
            $outParts.Add("- ``$ZipName``")
        }
        $outParts.Add('- Release binaries are currently unsigned, so Windows Defender SmartScreen may display a warning on first launch.')
        $outParts.Add('')
        $outParts.Add('### Requirements')
        $outParts.Add('')
        $outParts.Add('- Windows 10 22H2+ / 11 (x64)')
        $outParts.Add('- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) (Desktop Runtime is required)')
        $outParts.Add('- Microsoft Visual C++ 2015-2022 Redistributable (x64)')
    }
}

$outputDir = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDir) -and -not (Test-Path -LiteralPath $outputDir)) {
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
}

$finalText = ($outParts -join "`n") + "`n"
[System.IO.File]::WriteAllText($OutputPath, $finalText, $utf8NoBom)
Write-Host "Extracted release notes for '$Tag' (JA=$hasJa, EN=$hasEn) -> $OutputPath"
