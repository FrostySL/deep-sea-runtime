param([Parameter(ValueFromRemainingArguments = $true)][string[]]$InspectArgs)
. "$PSScriptRoot/common.ps1"
Push-Location $RepoRoot
try {
    Invoke-Checked dotnet (@('run', '--project', 'tools/DeepSea.Inspector/DeepSea.Inspector.csproj', '-c', 'Release', '--') + $InspectArgs)
} finally { Pop-Location }
