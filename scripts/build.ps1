param([switch]$SkipImport)
. "$PSScriptRoot/common.ps1"
Push-Location $RepoRoot
try {
    Assert-Toolchain
    Invoke-Checked dotnet @('build', 'DeepSea.sln', '-c', 'Debug')
    if (-not $SkipImport) {
        $audio = @(Get-GodotAudioArgs)
        Invoke-Checked $GodotConsole ($audio + @('--headless', '--path', (Join-Path $RepoRoot 'game'), '--editor', '--import'))
    }
    Write-Host 'Build succeeded.'
} finally { Pop-Location }
