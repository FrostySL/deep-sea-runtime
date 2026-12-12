# Exercise bootstrap up to extraction with synthetic files and no network or Godot.
$ErrorActionPreference = 'Stop'
$scratch = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../tmp'))
$RepoRoot = Join-Path $scratch ('bootstrap test ' + [IO.Path]::GetRandomFileName())
$SharedGodotDir = Join-Path $RepoRoot 'local/tools/godot'
$GodotDownloadDir = Join-Path $RepoRoot 'artifacts/tools/godot'
$GodotConsole = Join-Path $RepoRoot 'unused'
$IsLinuxHost = $IsLinux
$UnsupportedHost = $null
$cached = Join-Path $GodotDownloadDir 'engine.zip'
$shared = Join-Path $SharedGodotDir 'engine.zip'

function Assert-DotnetSdk {}

function Invoke-Checked([string]$Exe, [string[]]$Arguments) {
    $index = [Array]::IndexOf($Arguments, '-o')
    if ($Exe -notin 'curl', 'curl.exe' -or $index -lt 0 -or !$Download) {
        throw "Unexpected command: $Exe $Arguments"
    }
    [IO.File]::WriteAllText($Arguments[$index + 1], $Download)
    if ($Download -eq 'partial') { throw 'Interrupted' }
}

function Expand-Archive($LiteralPath, $DestinationPath, [switch]$Force) {
    if ($LiteralPath -ne $ExpectedArchive -or [IO.File]::ReadAllText($LiteralPath) -ne 'complete') {
        throw "Unexpected archive selected for extraction: $LiteralPath"
    }
    throw 'Ready for extraction'
}

function Test-Bootstrap($Download, $ExpectedArchive = $cached, $ExpectedResult = 'Ready for extraction') {
    try {
        & (Join-Path $RepoRoot 'bootstrap.ps1')
        throw 'Bootstrap did not reach extraction'
    } catch {
        if ($_.Exception.Message -ne $ExpectedResult) { throw }
    }
}

try {
    New-Item -ItemType Directory -Path $SharedGodotDir -Force | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/../../scripts/bootstrap.ps1" -Destination $RepoRoot
    # Leave common.ps1 empty so bootstrap inherits the isolated paths and stubs above.
    New-Item -ItemType File -Path (Join-Path $RepoRoot 'common.ps1') | Out-Null
    [IO.File]::WriteAllText($shared, 'complete')
    $pin = @{ file = 'engine.zip'; sha256 = (Get-FileHash -LiteralPath $shared).Hash; url = 'https://example.invalid/engine' }
    @{ engine = $pin; engineLinux = $pin } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $RepoRoot 'toolchain.json')
    Remove-Item -LiteralPath $shared

    Test-Bootstrap -Download partial -ExpectedResult 'Interrupted'
    Test-Bootstrap -Download complete
    Test-Bootstrap

    # Recover a partial file left by older versions and reject an incorrect fresh download.
    [IO.File]::WriteAllText($cached, 'old')
    Test-Bootstrap -Download complete
    Remove-Item -LiteralPath $cached
    Test-Bootstrap -Download wrong -ExpectedResult "Archive hash mismatch: $cached"
    if (Get-ChildItem -LiteralPath $GodotDownloadDir -Force) { throw 'Failed downloads left files behind' }

    Test-Bootstrap -Download complete
    [IO.File]::WriteAllText($shared, 'bad')
    Test-Bootstrap -ExpectedResult "Archive hash mismatch: $shared"
    if ([IO.File]::ReadAllText($shared) -ne 'bad') { throw 'Shared archive was modified' }
    [IO.File]::WriteAllText($shared, 'complete')
    Test-Bootstrap -ExpectedArchive $shared
    Write-Host 'Bootstrap download recovery, checksum and shared archive checks passed.'
} finally {
    if ([IO.Directory]::Exists($RepoRoot) -and (Split-Path (Resolve-Path $RepoRoot) -Parent) -eq (Resolve-Path $scratch).Path) {
        Remove-Item -LiteralPath $RepoRoot -Recurse -Force
    }
}
