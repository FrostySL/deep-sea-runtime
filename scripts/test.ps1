<#
.SYNOPSIS
Build and run the Deep Sea test suite.
.PARAMETER Mode
UnitOnly (default) uses synthetic fixtures. WithGameData also reads a complete
Original installation from DEEPSEA_ORIGINAL_ROOT. Set DEEPSEA_REMASTERED_ROOT
to include the Remastered texture overlay.
.PARAMETER Configuration
Build configuration for both the runner and its AssetCooker dependency.
.PARAMETER SkipBuild
Run previously built binaries for the selected configuration.
#>
param(
    [ValidateSet('UnitOnly', 'WithGameData')][string]$Mode = 'UnitOnly',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$SkipBuild
)

. "$PSScriptRoot/common.ps1"
Push-Location $RepoRoot
try {
    Assert-DotnetSdk
    $project = 'tests/DeepSea.Tests/DeepSea.Tests.csproj'
    if (-not $SkipBuild) {
        # The test project builds the matching AssetCooker used by the CLI fixtures.
        Invoke-Checked dotnet @('build', $project, '--configuration', $Configuration)
    }
    $option = if ($Mode -eq 'WithGameData') { '--with-game-data' } else { '--unit-only' }
    & dotnet run --project $project --configuration $Configuration --no-build -- $option
    exit $LASTEXITCODE
} finally { Pop-Location }
