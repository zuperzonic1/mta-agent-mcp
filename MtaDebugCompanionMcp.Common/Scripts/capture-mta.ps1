param(
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$ProcessName = 'gta_sa',
    [string]$WindowTitle = 'MTA: San Andreas',
    [string]$Focus = 'true',
    [int]$DelayMs = 150
)

$focusEnabled = -not ($Focus -match '^(false|0|no)$')
$DelayMs = [Math]::Max(0, [Math]::Min(2000, $DelayMs))

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;

public class MtaShot {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }

    public static string GetTitle(IntPtr hWnd) {
        int len = GetWindowTextLength(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static IntPtr FindWindowByTitle(string title, bool contains, string processName) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;

            string text = GetTitle(h);
            if (text.Length == 0) return true;

            if (!string.IsNullOrEmpty(processName)) {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                try {
                    using (var p = Process.GetProcessById((int)pid)) {
                        if (!string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                } catch {
                    return true;
                }
            }

            if (string.Equals(text, title, StringComparison.OrdinalIgnoreCase)) {
                found = h;
                return false;
            }
            if (contains && text.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0) {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
"@

function Test-Blank([System.Drawing.Bitmap]$img) {
    $max = 0
    $stepX = [Math]::Max(1, [int]($img.Width / 8))
    $stepY = [Math]::Max(1, [int]($img.Height / 8))
    for ($x = 0; $x -lt $img.Width; $x += $stepX) {
        for ($y = 0; $y -lt $img.Height; $y += $stepY) {
            $c = $img.GetPixel($x, $y)
            $lum = [int]$c.R + [int]$c.G + [int]$c.B
            if ($lum -gt $max) { $max = $lum }
        }
    }
    return ($max -lt 24)
}

try {
    [MtaShot]::SetProcessDPIAware() | Out-Null

    $hwnd = [IntPtr]::Zero
    $processMissing = $false

    if ($ProcessName) {
        $processes = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq $ProcessName })
        if ($processes.Count -eq 0) {
            $processMissing = $true
        }
        else {
            $withWindow = $processes | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
            if ($withWindow) {
                $hwnd = $withWindow.MainWindowHandle
            }
        }
    }

    # Fall back to a visible top-level window with the configured title. The
    # owning process must match ProcessName (when provided) so a browser tab
    # with the same title is never captured.
    if ($hwnd -eq [IntPtr]::Zero -and $WindowTitle) {
        $hwnd = [MtaShot]::FindWindowByTitle($WindowTitle, $false, $ProcessName)
        if ($hwnd -eq [IntPtr]::Zero) {
            $hwnd = [MtaShot]::FindWindowByTitle($WindowTitle, $true, $ProcessName)
        }
    }

    if ($hwnd -eq [IntPtr]::Zero) {
        if ($processMissing) {
            throw "MTA:SA is not running (no process named '$ProcessName') and no visible window titled '$WindowTitle' was found. Start MTA:SA, or pass processName/windowTitle for your build."
        }
        throw "MTA:SA is running but no visible window titled '$WindowTitle' was found. It may still be loading; wait for the main menu and retry, or pass the correct windowTitle."
    }

    $windowTitleActual = [MtaShot]::GetTitle($hwnd)
    if ($windowTitleActual) { $WindowTitle = $windowTitleActual }

    $minimized = [MtaShot]::IsIconic($hwnd)
    if ($minimized) {
        if (-not $focusEnabled) {
            throw "MTA window is minimized. Retry with focus=true (the default) so it can be restored before capture."
        }
        [MtaShot]::ShowWindow($hwnd, 9) | Out-Null   # SW_RESTORE
        Start-Sleep -Milliseconds 200
    }

    if ($focusEnabled) {
        $foregrounded = [MtaShot]::SetForegroundWindow($hwnd)
        if (-not $foregrounded) {
            [MtaShot]::ShowWindow($hwnd, 5) | Out-Null   # SW_SHOW
            Start-Sleep -Milliseconds 100
            [MtaShot]::SetForegroundWindow($hwnd) | Out-Null
        }
    }

    if ($DelayMs -gt 0) {
        Start-Sleep -Milliseconds $DelayMs
    }

    $client = New-Object MtaShot+RECT
    if (-not [MtaShot]::GetClientRect($hwnd, [ref]$client)) {
        throw "GetClientRect failed for the MTA window. The window may have closed; retry."
    }

    $width = $client.Right - $client.Left
    $height = $client.Bottom - $client.Top
    if ($width -le 0 -or $height -le 0) {
        throw "MTA window has an invalid client size ${width}x${height}. Restore the game window (or use focus=true) and retry."
    }

    $foreground = ([MtaShot]::GetForegroundWindow() -eq $hwnd)
    $mode = 'printwindow'
    $warning = $null

    $bmp = New-Object System.Drawing.Bitmap($width, $height)

    # PW_CLIENTONLY (1) | PW_RENDERFULLCONTENT (2): capture the game client
    # area only, not the title bar/borders or the rest of the desktop.
    $gfx = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $gfx.GetHdc()
    try {
        $printed = [MtaShot]::PrintWindow($hwnd, $hdc, 3)
    }
    finally {
        $gfx.ReleaseHdc($hdc)
        $gfx.Dispose()
    }

    if ((-not $printed) -or (Test-Blank $bmp)) {
        if (-not ($focusEnabled -or $foreground)) {
            $bmp.Dispose()
            throw "PrintWindow returned a blank image and the MTA window is not in the foreground, so a screen copy would capture other windows. Retry with focus=true (the default)."
        }

        $origin = New-Object MtaShot+POINT
        $origin.X = 0
        $origin.Y = 0
        if (-not [MtaShot]::ClientToScreen($hwnd, [ref]$origin)) {
            $bmp.Dispose()
            throw "ClientToScreen failed for the MTA window; cannot fall back to a screen copy. Retry with focus=true."
        }

        $gfx = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $gfx.CopyFromScreen($origin.X, $origin.Y, 0, 0, (New-Object System.Drawing.Size($width, $height)))
        }
        finally {
            $gfx.Dispose()
        }

        $mode = 'screen'
        if (Test-Blank $bmp) {
            $warning = "The captured image is uniformly dark. MTA may be minimized, still loading, or showing a fade; focus the window and retry."
        }
    }

    $dir = Split-Path -Parent $Out
    if ($dir -and -not (Test-Path $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }

    $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()

    if (-not (Test-Path $Out)) {
        throw "Capture failed: output file was not created at '$Out'."
    }

    [pscustomobject]@{
        path        = (Resolve-Path -LiteralPath $Out).Path
        windowTitle = $WindowTitle
        mode        = $mode
        width       = $width
        height      = $height
        warning     = $warning
    } | ConvertTo-Json -Compress
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
