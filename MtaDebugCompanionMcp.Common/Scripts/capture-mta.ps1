param(
    [string]$Out = (Join-Path $env:TEMP "opencode\mta-mcp-shot.png")
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;

public class MtaShot {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

# Locate the MTA (gta_sa) window. Fall back to the window title if the
# process has no registered main window handle.
$hwnd = [IntPtr]::Zero

$proc = Get-Process -Name gta_sa -ErrorAction SilentlyContinue |
    Where-Object { $_.MainWindowHandle -ne 0 } |
    Select-Object -First 1

if ($proc) {
    $hwnd = $proc.MainWindowHandle
}

if ($hwnd -eq [IntPtr]::Zero) {
    $hwnd = [MtaShot]::FindWindow($null, "MTA: San Andreas")
}

if ($hwnd -eq [IntPtr]::Zero) {
    throw "MTA window not found (process gta_sa / title 'MTA: San Andreas')."
}

# Restore and foreground the window so the game renders into the capture.
[MtaShot]::ShowWindow($hwnd, 9) | Out-Null   # SW_RESTORE
[MtaShot]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 400

$rect = New-Object MtaShot+RECT
if (-not [MtaShot]::GetWindowRect($hwnd, [ref]$rect)) {
    throw "GetWindowRect failed."
}

$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
if ($width -le 0 -or $height -le 0) {
    throw "Invalid window size ${width}x${height}."
}

$bmp = New-Object System.Drawing.Bitmap($width, $height)

# Primary path: PrintWindow with PW_RENDERFULLCONTENT (2), works for D3D windows.
$gfx = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $gfx.GetHdc()
$printed = [MtaShot]::PrintWindow($hwnd, $hdc, 2)
$gfx.ReleaseHdc($hdc)
$gfx.Dispose()

# Detect an all-black capture (PrintWindow can fail on GPU-composited windows)
# and fall back to a screen copy of the foregrounded window.
function Test-Blank([System.Drawing.Bitmap]$img) {
    $max = 0
    for ($x = 0; $x -lt $img.Width; $x += [Math]::Max(1, [int]($img.Width / 8))) {
        for ($y = 0; $y -lt $img.Height; $y += [Math]::Max(1, [int]($img.Height / 8))) {
            $c = $img.GetPixel($x, $y)
            $lum = [int]$c.R + [int]$c.G + [int]$c.B
            if ($lum -gt $max) { $max = $lum }
        }
    }
    return ($max -lt 24)
}

if ((-not $printed) -or (Test-Blank $bmp)) {
    $gfx = [System.Drawing.Graphics]::FromImage($bmp)
    $gfx.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($width, $height)))
    $gfx.Dispose()
}

$dir = Split-Path -Parent $Out
if ($dir -and -not (Test-Path $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

if (-not (Test-Path $Out)) {
    throw "Capture failed: output file was not created."
}

Write-Output $Out
