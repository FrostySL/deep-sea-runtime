#requires -Version 7.2
param([string]$PythonExecutable)

. "$PSScriptRoot/common.ps1"
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Build the player on Windows x64.'
}
if (-not $PythonExecutable) {
    $PythonExecutable = (Get-Command python.exe -CommandType Application -All |
        Where-Object Source -NotLike '*\Microsoft\WindowsApps\*' | Select-Object -First 1).Source
}
if (-not $PythonExecutable -or -not [IO.Path]::IsPathFullyQualified($PythonExecutable) -or
    $PythonExecutable -like '*\Microsoft\WindowsApps\*' -or -not [IO.File]::Exists($PythonExecutable)) {
    throw 'Supply -PythonExecutable with the full path to an installed Python 3 interpreter.'
}

$scratchRoot = Join-Path $RepoRoot 'tmp'
$build = Join-Path $scratchRoot ('win-' + [IO.Path]::GetRandomFileName())
$source = Join-Path $build 'source'
$stage = Join-Path $build 'player'
$output = Join-Path $RepoRoot 'artifacts/preview'
$archiveName = 'DeepSeaRuntime-windows-x64.zip'
$profileBeforeBuild = $env:APPDATA
Push-Location $RepoRoot
try {
    $revision = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'A local Git commit is required to identify the build.' }
    $dirty = git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Commit the source changes before building the preview.' }
    $sourceReference = "Unpublished local candidate, Git commit $revision"
    if ($env:GITHUB_ACTIONS -ceq 'true') {
        if ($env:GITHUB_SHA -cne $revision -or -not $env:GITHUB_REPOSITORY) {
            throw 'The Actions checkout must match the workflow commit.'
        }
        $sourceReference = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/tree/$revision"
    }

    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    # Export an isolated checkout so ignored local assets and import caches cannot enter the PCK.
    $snapshot = Join-Path $build 'source.zip'
    Invoke-Checked git @('archive', '--format=zip', "--output=$snapshot", $revision)
    [IO.Compression.ZipFile]::ExtractToDirectory($snapshot, $source)
    $game = Join-Path $source 'game'
    $env:APPDATA = Join-Path $build 'profile'
    & "$PSScriptRoot/bootstrap.ps1" -ExportTemplates
    $templates = Join-Path $GodotDownloadDir 'templates'
    $version = (Get-Content -LiteralPath (Join-Path $templates 'version.txt') -Raw).Trim()
    $templateDir = Join-Path $env:APPDATA "Godot/export_templates/$version"
    New-Item -ItemType Directory -Path $templateDir -Force | Out-Null
    Copy-Item "$templates/*" -Destination $templateDir -Include '*.exe','*.dat','version.txt'

    $godotArgs = @('--headless', '--audio-driver', 'Dummy', '--path', $game)
    Invoke-Checked $GodotConsole ($godotArgs + @('--editor', '--import'))
    $exportLog = Join-Path $build 'export.log'
    Invoke-Checked $GodotConsole ($godotArgs + @('--log-file', $exportLog, '--export-release',
        'Windows x64', (Join-Path $stage 'DeepSeaRuntime.exe')))
    if (Select-String -LiteralPath $exportLog -Pattern '^(SCRIPT )?ERROR:' -Quiet) {
        throw 'Godot reported errors while exporting the player. See the preceding console output.'
    }

    $docs = Join-Path $source 'packaging/windows'
    Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination $stage
    $readme = [IO.File]::ReadAllText((Join-Path $docs 'README-RELEASE.txt'))
    [IO.File]::WriteAllText((Join-Path $stage 'README-RELEASE.txt'), $readme.Replace('@SOURCE@', $sourceReference))
    $notices = New-Item -Type Directory -Path (Join-Path $stage 'notices')
    Invoke-Checked $GodotConsole ($godotArgs + @('--script', (Join-Path $docs 'write-godot-notices.gd'),
        '--', (Join-Path $notices 'GODOT.txt')))
    $config = Get-Content -Raw (Join-Path $stage 'data_DeepSea.Game_windows_x86_64/DeepSea.Game.runtimeconfig.json') | ConvertFrom-Json
    $framework = $config.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App'
    if (-not $framework.version) { throw 'The exported player must include the .NET runtime.' }
    $runtimePack = Join-Path $env:NUGET_PACKAGES "microsoft.netcore.app.runtime.win-x64/$($framework.version)"
    foreach ($name in 'LICENSE','THIRD-PARTY-NOTICES') {
        Copy-Item -LiteralPath "$runtimePack/$name.TXT" -Destination "$notices/DOTNET-$name.txt"
    }

    $archive = Join-Path $build $archiveName
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive)
    Invoke-Checked $PythonExecutable @((Join-Path $PSScriptRoot 'verify-windows-package.py'), $archive,
        '--game', $game, '--source-reference', $sourceReference)
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$archive.sha256", "$hash  $archiveName`n")
    New-Item -Type Directory -Force -Path $output | Out-Null
    $lock = [IO.File]::Open((Join-Path $output '.build.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        [IO.File]::Move($archive, (Join-Path $output $archiveName), $true)
        [IO.File]::Move("$archive.sha256", (Join-Path $output "$archiveName.sha256"), $true)
    } finally { $lock.Dispose() }
    Write-Host "$hash  $output/$archiveName"
} finally {
    $env:APPDATA = $profileBeforeBuild
    Pop-Location
    if ([IO.Directory]::Exists($build) -and (Split-Path (Resolve-Path $build) -Parent) -eq (Resolve-Path $scratchRoot).Path) {
        Remove-Item -LiteralPath $build -Recurse -Force
    }
}
