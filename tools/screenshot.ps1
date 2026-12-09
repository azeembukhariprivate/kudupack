# Takes a picture of the app's window for the README and the KUDU home page (the build keeps it as a download).
#   tools/screenshot.ps1 -Exe out/KUDUPACK/KUDUPACK.exe -Arguments '"a.zip"' -Title '^KUDUPACK' -Out screenshots/main.png
# Starts the app, waits for its window, puts it in front (and at -Width x -Height, when given), waits for it to settle,
# copies it from the screen, and closes the app again.
param(
  [Parameter(Mandatory)] [string] $Exe,
  [string] $Arguments = '',
  [Parameter(Mandatory)] [string] $Title,
  [Parameter(Mandatory)] [string] $Out,
  [int] $Width = 0,
  [int] $Height = 0,
  [int] $Settle = 4
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class Win {
  public delegate bool EnumProc(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr p);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool paint);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  public static List<KeyValuePair<IntPtr, string>> Windows(uint pid) {
    var found = new List<KeyValuePair<IntPtr, string>>();
    EnumWindows((h, p) => {
      uint owner; GetWindowThreadProcessId(h, out owner);
      if (owner == pid && IsWindowVisible(h)) { var s = new StringBuilder(512); GetWindowText(h, s, 512); found.Add(new KeyValuePair<IntPtr, string>(h, s.ToString())); }
      return true;
    }, IntPtr.Zero);
    return found;
  }
}
"@
[Win]::SetProcessDPIAware() | Out-Null

$process = if ($Arguments) { Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru } else { Start-Process -FilePath $Exe -PassThru }
try {
  $window = $null
  for ($i = 0; $i -lt 120 -and -not $window; $i++) {
    Start-Sleep -Milliseconds 500
    if ($process.HasExited) { throw "The app closed before showing its window (exit code $($process.ExitCode))." }
    $window = [Win]::Windows([uint32]$process.Id) | Where-Object { $_.Value -match $Title } | Select-Object -First 1
  }
  if (-not $window) {
    $seen = ([Win]::Windows([uint32]$process.Id) | ForEach-Object { "'$($_.Value)'" }) -join ', '
    throw "No window called '$Title' appeared within a minute (its windows: $seen)."
  }
  $h = $window.Key
  if ($Width -gt 0 -and $Height -gt 0) { [Win]::MoveWindow($h, 8, 8, $Width, $Height, $true) | Out-Null }
  [Win]::SetForegroundWindow($h) | Out-Null
  Start-Sleep -Seconds $Settle
  [Win]::SetForegroundWindow($h) | Out-Null
  Start-Sleep -Milliseconds 500
  # The window's own edges, without the invisible border Windows adds around it for resizing.
  $r = New-Object Win+RECT
  [Win]::DwmGetWindowAttribute($h, 9, [ref]$r, [System.Runtime.InteropServices.Marshal]::SizeOf($r)) | Out-Null
  $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
  if ($w -le 0 -or $ht -le 0) { throw "The window has no size ($w x $ht)." }
  $bmp = New-Object System.Drawing.Bitmap $w, $ht
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
  $g.Dispose()
  New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
  $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  Write-Host "Saved $Out ($w x $ht) of the window '$($window.Value)'."
} finally {
  if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
}
