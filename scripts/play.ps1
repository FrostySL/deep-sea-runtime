param(
    [string]$Map = '1-Welcome.bsm',
    [string]$OriginalRoot = '',
    [string]$RemasteredRoot = '',
    [switch]$NoRemasteredTextures,
    [switch]$SkipBuild,
    [string]$Screenshot = '',
    [int]$SmokeFrames = 0,
    [int]$Landmark = -1,
    [ValidateSet('d3d12', 'vulkan')][string]$Driver = '',
    [switch]$RemasteredScenery
)
. "$PSScriptRoot/common.ps1"
if (-not $Driver) { $Driver = $DefaultRenderingDriver }
Push-Location $RepoRoot
try {
    Assert-Toolchain
    if (-not $SkipBuild) {
        Invoke-Checked dotnet @('build', 'game/DeepSea.Game.csproj', '-c', 'Debug')
    }
    $userArgs = @('--map', $Map)
    if ($OriginalRoot) { $userArgs += @('--original-root', $OriginalRoot) }
    if ($NoRemasteredTextures) {
        $userArgs += @('--texture-mode', 'original')
    } elseif ($RemasteredRoot) {
        $userArgs += @('--remastered-root', $RemasteredRoot)
    }
    if ($RemasteredScenery) { $userArgs += '--remastered-scenery' }
    if ($Screenshot) {
        $absShot = if ([IO.Path]::IsPathRooted($Screenshot)) { $Screenshot } else { [IO.Path]::GetFullPath((Join-Path $RepoRoot $Screenshot)) }
        $userArgs += @('--screenshot', $absShot)
    }
    if ($SmokeFrames -gt 0) { $userArgs += @('--smoke-frames', "$SmokeFrames") }
    if ($Landmark -ge 0) { $userArgs += @('--landmark', "$Landmark") }

    $godotArgs = @(Get-GodotPlayerArgs $Driver) + $userArgs
    & $GodotConsole @godotArgs
    if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Godot exited with code $LASTEXITCODE" }
} finally { Pop-Location }
