#Requires -Version 7.2
<#
.SYNOPSIS
Capture matched before-and-after views for a pull request.
.DESCRIPTION
Builds the merge base and committed head in private external snapshots. Both revisions must
support the primary-start-v1 capture preset. Run only with revisions you have reviewed.
Omit RemasteredRoot for original textures. Each run writes six PNGs and comparison.json to
a fresh directory under OutDir. The work subdirectory contains private build files and logs.
.EXAMPLE
./scripts/capture-pr.ps1 -BaseRef main -HeadRef HEAD -OriginalRoot $env:DEEPSEA_ORIGINAL_ROOT -GodotPath $env:DEEPSEA_GODOT -OutDir $env:DEEPSEA_CAPTURE_DIR
#>
[CmdletBinding()]
param(
    [string]$BaseRef = 'main',
    [string]$HeadRef = 'HEAD',
    [string]$OriginalRoot = $env:DEEPSEA_ORIGINAL_ROOT,
    [string]$GodotPath = $env:DEEPSEA_GODOT,
    [string]$OutDir = $env:DEEPSEA_CAPTURE_DIR,
    [string]$RemasteredRoot,
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$protocol = 'primary-start-v1'
$maps = [ordered]@{
    'lighthouse-start' = '0-Lighthouse.bsm'
    'welcome-start' = '1-Welcome.bsm'
    'medical-start' = '1-Medical.bsm'
}

function Invoke-Git([string[]]$Arguments) {
    $value = & git -C $repo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git command failed: $($Arguments[0])" }
    return $value
}

# Resolve each component. GetFullPath alone leaves a junction in an existing parent intact.
function Get-PhysicalPath([string]$Path) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $root = [IO.Path]::GetPathRoot($path)
    $result = $root
    foreach ($part in $path.Substring($root.Length).Split([IO.Path]::DirectorySeparatorChar,
            [StringSplitOptions]::RemoveEmptyEntries)) {
        $result = Join-Path $result $part
        $item = Get-Item -Force -LiteralPath $result -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            $result = Get-PhysicalPath $item.ResolveLinkTarget($true).FullName
        }
    }
    return $result
}

function Assert-ExternalOutput([string]$Path, [string[]]$ProtectedPaths) {
    for ($dir = [IO.DirectoryInfo]::new($Path); $dir; $dir = $dir.Parent) {
        if (Test-Path -LiteralPath (Join-Path $dir.FullName '.git')) {
            throw 'Choose an output directory outside Git working trees.'
        }
        if ($dir.FullName -in $ProtectedPaths) {
            throw 'Choose an output directory outside game and tool installations.'
        }
    }
}

function Invoke-CaptureStep([string]$Name, [string]$Exe, [string[]]$Arguments,
                            [string]$Directory, [hashtable]$Variables) {
    $info = [Diagnostics.ProcessStartInfo]::new($Exe)
    $info.WorkingDirectory = $Directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    foreach ($key in $Variables.Keys) { $info.Environment[$key] = $Variables[$key] }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    $started = $false
    try {
        $started = $process.Start()
        if (!$started) { throw "Could not start $Name." }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(1000 * $TimeoutSeconds)) { throw "$Name timed out after $TimeoutSeconds seconds." }
        $output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $work "$Name.log"), $output)
        if ($process.ExitCode -ne 0) { throw "$Name exited with code $($process.ExitCode). See work/$Name.log." }
        return $output
    } finally {
        if ($started -and !$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

$exitCode = 2
$manifest = $null
$clock = [Diagnostics.Stopwatch]::StartNew()
try {
    if (!$OriginalRoot -or !$GodotPath -or !$OutDir) {
        throw 'Set OriginalRoot, GodotPath and OutDir, or DEEPSEA_ORIGINAL_ROOT, DEEPSEA_GODOT and DEEPSEA_CAPTURE_DIR.'
    }
    $OriginalRoot = Get-PhysicalPath $OriginalRoot
    foreach ($map in $maps.Values) {
        if (![IO.File]::Exists((Join-Path $OriginalRoot "Content/Maps/$map"))) {
            throw "Missing original map $map. Check DEEPSEA_ORIGINAL_ROOT."
        }
    }
    if (![IO.File]::Exists((Join-Path $OriginalRoot 'Content/BulkContent/Catalog.bdc'))) {
        throw 'The original texture catalog is missing. Check DEEPSEA_ORIGINAL_ROOT.'
    }
    $GodotPath = Get-PhysicalPath $GodotPath
    if (![IO.File]::Exists($GodotPath)) { throw 'GodotPath must point to the Godot 4.7.2 .NET executable.' }
    $toolDir = Split-Path -Parent $GodotPath
    if ((Test-Path -LiteralPath (Join-Path $toolDir '_sc_')) -or (Test-Path -LiteralPath (Join-Path $toolDir '._sc_'))) {
        throw 'Choose a Godot installation without self-contained editor mode so tool files stay read-only.'
    }
    $protected = @($OriginalRoot, $toolDir)
    $mode = 'original'
    if ($RemasteredRoot) {
        $RemasteredRoot = Get-PhysicalPath $RemasteredRoot
        if (![IO.File]::Exists((Join-Path $RemasteredRoot 'ContentBaked/pc/BulkContent/Catalog.bdc'))) {
            throw 'Missing remastered texture catalog. Check RemasteredRoot.'
        }
        $protected += $RemasteredRoot
        $mode = 'remastered-overlay'
    } elseif ($env:DEEPSEA_REMASTERED_ROOT) {
        $protected += Get-PhysicalPath $env:DEEPSEA_REMASTERED_ROOT
    }
    $OutDir = Get-PhysicalPath $OutDir
    Assert-ExternalOutput $OutDir $protected
    $tip = Invoke-Git @('rev-parse','--verify','--end-of-options',($BaseRef + '^{commit}'))
    $head = Invoke-Git @('rev-parse','--verify','--end-of-options',($HeadRef + '^{commit}'))
    $base = Invoke-Git @('merge-base',$tip,$head)
    if ($HeadRef -ceq 'HEAD' -and (Invoke-Git @('status','--porcelain','--untracked-files=normal'))) {
        throw 'HEAD has local changes. Commit them before capturing HEAD, or specify a reviewed commit explicitly.'
    }
    foreach ($sha in @($base,$head) | Select-Object -Unique) {
        & git -C $repo grep -q -F $protocol $sha -- 'game/*.cs'
        if ($LASTEXITCODE -ne 0) { throw "Commit $sha lacks the $protocol adapter. Compare this transition manually." }
    }
    Write-Host "Requested base $tip; rendering merge base $base and head $head ($mode)."
    $run = Join-Path $OutDir ('capture-' + [guid]::NewGuid().ToString('N'))
    $work = Join-Path $run 'work'
    [void][IO.Directory]::CreateDirectory($work)
    $exitCode = 1
    $manifest = [ordered]@{ protocol=$protocol; baseTip=$tip; before=$base; after=$head; textureMode=$mode
        status='incomplete'; buildSeconds=@{}; shots=@(); elapsedSeconds=0 }
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    foreach ($side in 'before','after') {
        $sha = if ($side -eq 'before') { $base } else { $head }
        $snapshot = Join-Path $work "$side-source"
        $archive = Join-Path $work "$side.zip"
        $null = Invoke-Git @('archive','--format=zip',"--output=$archive",$sha)
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $snapshot)
        [IO.File]::Delete($archive)
        $private = Join-Path $work "$side-state"
        $vars = @{
            DOTNET_CLI_TELEMETRY_OPTOUT='1'; DOTNET_NOLOGO='1'; DOTNET_CLI_UI_LANGUAGE='en-US'
            DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='0'; DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
            DOTNET_GENERATE_ASPNET_CERTIFICATE='0'; DEEPSEA_SILENT_AUDIO='1'
            DISABLE_VULKAN_OBS_CAPTURE='1'; VK_LOADER_LAYERS_DISABLE='*OBS*,*steam*'
        }
        foreach ($key in 'APPDATA','LOCALAPPDATA','XDG_DATA_HOME','XDG_CONFIG_HOME','XDG_CACHE_HOME',
                'DOTNET_CLI_HOME','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','MSBuildUserExtensionsPath',
                'DEEPSEA_CACHE_ROOT','TEMP') {
            $vars[$key] = [IO.Directory]::CreateDirectory((Join-Path $private $key)).FullName
        }
        $vars.TMP = $vars.TMPDIR = $vars.TEMP
        $game = Join-Path $snapshot 'game'
        $sideDir = [IO.Directory]::CreateDirectory((Join-Path $run $side)).FullName
        $version = (Invoke-CaptureStep "$side-version" $GodotPath @('--version') $snapshot $vars).Trim()
        if ($version -notmatch '^4\.7\.2\.stable\.mono\.') { throw "Expected Godot 4.7.2 .NET, found $version." }
        $feed = Join-Path $toolDir 'GodotSharp/Tools/nupkgs'
        if ([IO.Directory]::Exists($feed)) {
            # The portable editor ships the matching SDK and its dependencies.
            $configPath = Join-Path $snapshot 'NuGet.Config'
            $config = [xml](Get-Content -LiteralPath $configPath -Raw)
            $source = $config.CreateElement('add')
            $source.SetAttribute('key','capture-editor')
            $source.SetAttribute('value',$feed)
            [void]$config.configuration.packageSources.PrependChild($source)
            $config.Save($configPath)
        }
        $start = $clock.Elapsed.TotalSeconds
        $null = Invoke-CaptureStep "$side-build" $dotnet @('build','game/DeepSea.Game.csproj','-c','Debug',
            '--disable-build-servers','-p:NuGetAudit=false') $snapshot $vars
        $null = Invoke-CaptureStep "$side-import" $GodotPath @('--headless','--audio-driver','Dummy',
            '--path',$game,'--editor','--import','--log-file',(Join-Path $work "$side-import-engine.log")) $snapshot $vars
        $manifest.buildSeconds[$side] = [math]::Round($clock.Elapsed.TotalSeconds - $start, 2)

        foreach ($shot in $maps.Keys) {
            $map = $maps[$shot]
            $file = Join-Path $sideDir "$shot.png"
            $pose = Join-Path $work "$shot-pose.json"
            $poseArg = if ($side -eq 'before') { '--write-camera' } else { '--read-camera' }
            $arguments = @('--path',$game,'--audio-driver','Dummy','--rendering-method','forward_plus',
                '--rendering-driver','vulkan','--resolution','1440x900','--fixed-fps','60','--time-scale','0',
                '--log-file',(Join-Path $work "$side-$shot-engine.log"),'--','--map',$map,'--original-root',
                $OriginalRoot,'--texture-mode',$mode,'--capture-preset',$protocol,$poseArg,$pose,'--screenshot',$file)
            if ($RemasteredRoot) { $arguments += @('--remastered-root',$RemasteredRoot) }
            $start = $clock.Elapsed.TotalSeconds
            $null = Invoke-CaptureStep "$side-$shot" $GodotPath $arguments $snapshot $vars
            $receipt = Get-Content -LiteralPath "$file.json" -Raw | ConvertFrom-Json -AsHashtable
            if ($receipt.protocol -cne $protocol -or $receipt.map -cne $map -or $receipt.textureMode -cne $mode -or
                $receipt.renderer -cne 'forward_plus' -or $receipt.driver -cne 'vulkan' -or
                $receipt.width -ne 1440 -or $receipt.height -ne 900 -or $receipt.fov -ne 62 -or
                $receipt.transform.Count -ne 12 -or $receipt.warmupFrames -ne 25 -or $receipt.seed -ne 1 -or
                $receipt.simulationSeconds -ne 0) { throw "Inconsistent capture receipt for $side/$shot." }
            if ($side -eq 'after') {
                $before = $manifest.shots | Where-Object shot -eq $shot | Select-Object -First 1
                if ($before.editorVersion -cne $version) { throw "Godot versions differ for $shot." }
                foreach ($key in 'transform','fov','gpu','renderer','driver','api','projection','near','far',
                        'msaa','postAA','physicsHz','lightingPreset','hud','input') {
                    if ((ConvertTo-Json -Compress $before[$key]) -cne (ConvertTo-Json -Compress $receipt[$key])) {
                        throw "Capture mismatch in $key for $shot."
                    }
                }
            }
            $receipt.editorVersion = $version
            $receipt.shot = $shot
            $receipt.side = $side
            $receipt.file = "$side/$shot.png"
            $receipt.bytes = (Get-Item -LiteralPath $file).Length
            $receipt.sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
            $receipt.seconds = [math]::Round($clock.Elapsed.TotalSeconds - $start, 2)
            $manifest.shots += $receipt
            [IO.File]::Move("$file.json", (Join-Path $work "$side-$shot.json"))
            Write-Host "$side/$shot $map ($($receipt.width)x$($receipt.height), $($receipt.seconds)s)"
        }
    }
    $manifest.status = 'passed'
    $exitCode = 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
} finally {
    if ($manifest) {
        $manifest.elapsedSeconds = [math]::Round($clock.Elapsed.TotalSeconds, 2)
        $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $run 'comparison.json') -Encoding utf8NoBOM
        Write-Host "Capture $($manifest.status); $($manifest.shots.Count)/6 images in $($manifest.elapsedSeconds)s. Results: $run"
    }
}
exit $exitCode
