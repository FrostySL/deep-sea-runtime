param(
    [string]$Out,
    [ValidateSet('cook-animations', 'list-packages')][string]$Command = 'cook-animations'
)
. "$PSScriptRoot/common.ps1"
if ($Out) { $Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out) }
Push-Location $RepoRoot
try {
    $arguments = @('run', '--project', 'tools/DeepSea.AssetCooker', '--', $Command)
    if ($Out) { $arguments += @('--out', $Out) }
    Invoke-Checked dotnet $arguments
} finally { Pop-Location }
