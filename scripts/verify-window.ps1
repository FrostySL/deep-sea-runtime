param(
    [string]$Map = '1-Welcome.bsm',
    [ValidateSet('d3d12', 'vulkan')][string]$Driver = 'd3d12',
    [string]$OutPath = 'artifacts/smoke/desktop-window.png',
    [int]$WaitSeconds = 8,
    [switch]$SkipBuild
)
. "$PSScriptRoot/common.ps1"
$env:DEEPSEA_SILENT_AUDIO = '1'

Push-Location $RepoRoot
try {
    Assert-Toolchain
    if (-not $SkipBuild) {
        Invoke-Checked dotnet @('build', 'game/DeepSea.Game.csproj', '-c', 'Debug')
    }

    $absOut = if ([IO.Path]::IsPathRooted($OutPath)) { $OutPath } else { [IO.Path]::GetFullPath((Join-Path $RepoRoot $OutPath)) }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $absOut) | Out-Null

    $playerArgs = @(Get-GodotPlayerArgs $Driver) + @('--map', $Map)
    $quotedArgs = $playerArgs | ForEach-Object { '"{0}"' -f $_ }
    $proc = Start-Process -FilePath $GodotGui -ArgumentList $quotedArgs -PassThru
    try {
        Start-Sleep -Seconds $WaitSeconds

        Add-Type -AssemblyName System.Drawing
        Add-Type -AssemblyName System.Windows.Forms
        if (-not ('DesktopCaptureHelper' -as [type])) {
            Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class DesktopCaptureHelper {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

    public static RECT FoundRect;
    public static IntPtr FoundHwnd = IntPtr.Zero;
    public static string FoundInfo = "";

    public static bool FindDeepSeaWindow(uint playerPid) {
        SetProcessDPIAware();
        FoundHwnd = IntPtr.Zero;
        FoundInfo = "";
        IntPtr fg = GetForegroundWindow();
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, 256);
            string title = sb.ToString();
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == playerPid && title.Contains("Deep Sea Runtime")) {
                RECT r; GetWindowRect(h, out r);
                int cloaked = 0; DwmGetWindowAttribute(h, 14, out cloaked, 4);
                FoundHwnd = h;
                FoundRect = r;
                FoundInfo = string.Format("PID={0} HWND={1} Foreground={2} Iconic={3} Cloaked={4} Rect=({5},{6})-({7},{8}) [{9}x{10}] Title='{11}'",
                    pid, h, h == fg, IsIconic(h), cloaked, r.L, r.T, r.R, r.B, r.R - r.L, r.B - r.T, title);
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return FoundHwnd != IntPtr.Zero;
    }

    public static bool CaptureWindowDwm(IntPtr hwnd, IntPtr hdc) {
        // PW_RENDERFULLCONTENT (2) asks Windows DWM to capture the live composited DXGI/D3D12/Vulkan surface!
        return PrintWindow(hwnd, hdc, 2);
    }
}
"@
        }

        if (-not [DesktopCaptureHelper]::FindDeepSeaWindow($proc.Id)) {
            throw "No visible Deep Sea Runtime window found after ${WaitSeconds}s (driver=$Driver)."
        }
        Write-Host "[verify-window] $([DesktopCaptureHelper]::FoundInfo)"

        $r = [DesktopCaptureHelper]::FoundRect
        $w = [Math]::Max(1, $r.R - $r.L)
        $h = [Math]::Max(1, $r.B - $r.T)
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $ok = $false
            try {
                $hdc = $g.GetHdc()
                try {
                    $ok = [DesktopCaptureHelper]::CaptureWindowDwm([DesktopCaptureHelper]::FoundHwnd, $hdc)
                } finally { $g.ReleaseHdc($hdc) }
            } finally { $g.Dispose() }

            # Sample client area (skip titlebar) and check variance so we never mistake the grey boot splash for rendered 3D!
            $nonDark = 0; $samples = 0; $sumLuma = 0.0; $sumSq = 0.0
            for ($y = 60; $y -lt ($h - 20); $y += 24) {
                for ($x = 20; $x -lt ($w - 20); $x += 24) {
                    $c = $bmp.GetPixel($x, $y)
                    $luma = 0.2126 * $c.R + 0.7152 * $c.G + 0.0722 * $c.B
                    $sumLuma += $luma
                    $sumSq += $luma * $luma
                    if ($luma -gt 8) { $nonDark++ }
                    $samples++
                }
            }
            $meanLuma = if ($samples -gt 0) { $sumLuma / $samples } else { 0 }
            $stdDev = if ($samples -gt 0) { [Math]::Sqrt([Math]::Max(0.0, ($sumSq / $samples) - ($meanLuma * $meanLuma))) } else { 0 }
            $pctLit = if ($samples -gt 0) { 100.0 * $nonDark / $samples } else { 0 }

            $bmp.Save($absOut, [System.Drawing.Imaging.ImageFormat]::Png)
            Write-Host ("[verify-window] Saved DWM window capture (PrintWindow={0}): {1} ({2}x{3}) | MeanLuma={4:F1} StdDev={5:F1} LitPixels={6:F1}%" -f $ok, $absOut, $w, $h, $meanLuma, $stdDev, $pctLit)
            if (-not $ok -or $meanLuma -lt 3.0 -or $pctLit -lt 5.0 -or $stdDev -lt 12.0) {
                throw ("Window capture appears blank or stuck on splash (PrintWindow={0}, MeanLuma={1:F1}, StdDev={2:F1}, LitPixels={3:F1}%)" -f $ok, $meanLuma, $stdDev, $pctLit)
            }
        } finally { $bmp.Dispose() }
    } finally {
        if (-not $proc.HasExited) { $proc.Kill() }
        $proc.Dispose()
    }
} finally { Pop-Location }
