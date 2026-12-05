$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ToolchainScratch = Join-Path $RepoRoot 'tmp/toolchain'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = '0'
$env:DOTNET_CLI_HOME = Join-Path $ToolchainScratch 'dotnet'
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = Join-Path $ToolchainScratch 'packages' }

$GodotDownloadDir = Join-Path $RepoRoot 'artifacts/tools/godot'
$SharedGodotDir = Join-Path $RepoRoot 'local/tools/godot'
# Windows and Linux x64 use different pinned Godot .NET archives (toolchain.json: engine, engineLinux).
# $IsLinux and $IsMacOS exist only in PowerShell 6+. Windows PowerShell 5.1 (the play.cmd fallback) lacks
# them, so read them without tripping Set-StrictMode.
$IsLinuxHost = [bool](Get-Variable IsLinux -ValueOnly -ErrorAction Ignore)
# Other hosts can still run the .NET-only commands; Assert-Toolchain and bootstrap reject them.
$UnsupportedHost = if (Get-Variable IsMacOS -ValueOnly -ErrorAction Ignore) {
    'The Godot scripts support Windows x64 and Linux x64.'
} elseif ($IsLinuxHost -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64) {
    'Linux support covers x64 only.'
}
if ($IsLinuxHost) {
    $enginePath = '4.7.2/Godot_v4.7.2-stable_mono_linux_x86_64/Godot_v4.7.2-stable_mono_linux.x86_64'
} else {
    $enginePath = '4.7.2/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe'
}
$GodotConsole = Join-Path $GodotDownloadDir $enginePath
if (-not (Test-Path -LiteralPath $GodotConsole) -and (Test-Path -LiteralPath (Join-Path $SharedGodotDir $enginePath))) {
    $GodotConsole = Join-Path $SharedGodotDir $enginePath
}
# The Linux editor writes to the terminal itself, so one binary serves as console and GUI.
$GodotGui = $GodotConsole -replace '_console\.exe$', '.exe'
$DefaultRenderingDriver = if ($IsLinuxHost) { 'vulkan' } else { 'd3d12' }

function Assert-DotnetSdk {
    # global.json selects a stable .NET 10 feature band from the repository root.
    $version = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^10\.0\.\d+$') {
        throw 'Install the .NET 10 SDK (10.0.100 or a later 10.0 feature band).'
    }
}

function Assert-Toolchain {
    Assert-DotnetSdk
    if ($UnsupportedHost) { throw $UnsupportedHost }
    if (-not (Test-Path -LiteralPath $GodotConsole)) {
        throw 'Godot 4.7.2 .NET was not found. Run ./scripts/bootstrap.ps1 first.'
    }
}

function Get-GodotAudioArgs {
    if ($env:DEEPSEA_SILENT_AUDIO -ceq '1') {
        return @('--audio-driver', 'Dummy')
    }
    return @()
}

function Get-GodotPlayerArgs([string]$Driver) {
    if ($Driver -eq 'd3d12' -and $IsLinuxHost) {
        throw 'D3D12 is only available on Windows. Use -Driver vulkan.'
    }
    if ($Driver -eq 'vulkan' -and -not $IsLinuxHost) {
        # The OBS and Steam implicit layers can interfere with the Windows swapchain.
        $env:DISABLE_VULKAN_OBS_CAPTURE = '1'
        $env:VK_LOADER_LAYERS_DISABLE = '*OBS*,*steam*'
    }
    return @(Get-GodotAudioArgs) + @('--rendering-driver', $Driver, '--path', (Join-Path $RepoRoot 'game'), '--')
}

function Invoke-Checked {
    param([string]$Exe, [string[]]$Arguments)
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Exe failed with exit code $LASTEXITCODE"
    }
}
