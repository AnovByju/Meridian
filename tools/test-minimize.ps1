param(
    [switch]$StartMaximized,
    [int]$Cycles = 5,
    [string]$ExePath = "c:\379\theSafariProject\Meridian\Meridian.Shell\bin\Debug\net8.0-windows10.0.19041.0\Meridian.Shell.exe"
)

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win32Window {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    public const int SW_MINIMIZE = 6;
    public const int SW_RESTORE = 9;
    public const int SW_MAXIMIZE = 3;
}
"@

if (-not (Test-Path $ExePath)) {
    Write-Error "Exe not found: $ExePath"
    exit 1
}

$proc = Start-Process -FilePath $ExePath -PassThru
$deadline = (Get-Date).AddSeconds(15)
while ((Get-Date) -lt $deadline -and -not $proc.HasExited -and $proc.MainWindowHandle -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 250
    $proc.Refresh()
}

if ($proc.HasExited -or $proc.MainWindowHandle -eq [IntPtr]::Zero) {
    Write-Output "STARTUP_FAILED HasExited=$($proc.HasExited) ExitCode=$(if ($proc.HasExited) { '0x{0:X}' -f $proc.ExitCode } else { 'N/A' })"
    if (-not $proc.HasExited) { $proc.Kill() }
    exit 1
}

if ($StartMaximized) {
    [Win32Window]::ShowWindow($proc.MainWindowHandle, [Win32Window]::SW_MAXIMIZE) | Out-Null
    Start-Sleep -Milliseconds 500
}

$allPassed = $true
for ($i = 1; $i -le $Cycles; $i++) {
    [Win32Window]::ShowWindow($proc.MainWindowHandle, [Win32Window]::SW_MINIMIZE) | Out-Null
    Start-Sleep -Milliseconds 500
    [Win32Window]::ShowWindow($proc.MainWindowHandle, [Win32Window]::SW_RESTORE) | Out-Null
    Start-Sleep -Milliseconds 500
    $proc.Refresh()
    $alive = -not $proc.HasExited
    $resp = if ($alive) { $proc.Responding } else { $false }
    Write-Output "Cycle $i (StartMaximized=$StartMaximized): Alive=$alive Responding=$resp"
    if (-not $alive -or -not $resp) {
        $allPassed = $false
        break
    }
}

if (-not $proc.HasExited) {
    $proc.Kill()
}
exit $(if ($allPassed) { 0 } else { 1 })
