param([switch]$ExportTemplates)
. "$PSScriptRoot/common.ps1"
Push-Location $RepoRoot
try {
    $pins = Get-Content (Join-Path $RepoRoot 'toolchain.json') -Raw | ConvertFrom-Json
    Assert-DotnetSdk
    if ($UnsupportedHost) { throw $UnsupportedHost }

    function Get-PinnedArchive($Package) {
        $sharedPath = Join-Path $SharedGodotDir $Package.file
        if (Test-Path -LiteralPath $sharedPath) {
            if ((Get-FileHash -LiteralPath $sharedPath -Algorithm SHA256).Hash -ne $Package.sha256) {
                throw "Archive hash mismatch: $sharedPath"
            }
            return $sharedPath
        }
        $archivePath = Join-Path $GodotDownloadDir $Package.file
        if ((Test-Path -LiteralPath $archivePath) -and
            (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -eq $Package.sha256) {
            return $archivePath
        }

        # Older bootstraps could leave partial downloads under the final name.
        New-Item -ItemType Directory -Force -Path $GodotDownloadDir | Out-Null
        $partial = "$archivePath.$([IO.Path]::GetRandomFileName()).part"
        try {
            Invoke-Checked $(if ($IsLinuxHost) { 'curl' } else { 'curl.exe' }) @('-fL', '--retry', '2', '-o', $partial, $Package.url)
            if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Package.sha256) {
                throw "Archive hash mismatch: $archivePath"
            }
            [IO.File]::Move($partial, $archivePath, $true)
        } finally {
            if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        }
        return $archivePath
    }

    if (-not (Test-Path -LiteralPath $GodotConsole)) {
        $engineArchive = Get-PinnedArchive $(if ($IsLinuxHost) { $pins.engineLinux } else { $pins.engine })
        Expand-Archive -LiteralPath $engineArchive -DestinationPath (Join-Path $GodotDownloadDir '4.7.2') -Force
    }
    # Expand-Archive does not keep Unix permissions, so restore the executable bit (also after an interrupted run).
    # Skip editors that are already executable, such as a shared copy owned by another user.
    if ($IsLinuxHost -and (Test-Path -LiteralPath $GodotConsole) -and
        -not ((Get-Item -LiteralPath $GodotConsole).UnixFileMode -band [IO.UnixFileMode]::UserExecute)) {
        Invoke-Checked chmod @('+x', $GodotConsole)
    }
    if ($ExportTemplates) {
        $templateArchive = Get-PinnedArchive $pins.templates
        $templateDir = Join-Path $GodotDownloadDir 'templates'
        New-Item -ItemType Directory -Force -Path $templateDir | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead($templateArchive)
        try {
            foreach ($name in @('version.txt', 'icudt_godot.dat',
                'windows_debug_x86_64.exe', 'windows_debug_x86_64_console.exe',
                'windows_release_x86_64.exe', 'windows_release_x86_64_console.exe')) {
                $entry = $archive.GetEntry("templates/$name")
                if ($null -eq $entry) { throw "Export template missing: $name" }
                [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $templateDir $name), $true)
            }
        } finally { $archive.Dispose() }
    }
    Assert-Toolchain
    $engineVersion = & $GodotConsole --version
    if ($LASTEXITCODE -ne 0 -or $engineVersion -cne $pins.godotVersion) {
        throw "Expected Godot $($pins.godotVersion), found $engineVersion."
    }
    Write-Host 'Portable Godot 4.7.2 .NET is ready.'
} finally { Pop-Location }
