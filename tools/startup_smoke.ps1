param(
    [string]$ShellExe = (Join-Path $PSScriptRoot '..\Meridian.Shell\bin\Debug\net8.0-windows10.0.19041.0\Meridian.Shell.exe'),
    [string]$RealDataDir = (Join-Path $env:LOCALAPPDATA 'Meridian\Shell')
)

$ErrorActionPreference = 'Stop'
$ShellExe = (Resolve-Path $ShellExe).Path
if (-not (Test-Path -LiteralPath $RealDataDir -PathType Container)) {
    throw "Real data directory not found: $RealDataDir"
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("Meridian-StartupSmoke-" + [guid]::NewGuid().ToString('N'))
$freshData = Join-Path $tempRoot 'fresh'
$copiedData = Join-Path $tempRoot 'real-copy'

function Test-StartupWindow {
    param([string]$Label, [string]$DataDir)

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $ShellExe
    $startInfo.Arguments = '--startup-smoke --data-dir "' + $DataDir.Replace('"', '\"') + '"'
    $startInfo.WorkingDirectory = Split-Path $ShellExe
    $startInfo.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) {
        throw "${Label}: process failed to start."
    }

    try {
        $deadline = (Get-Date).AddSeconds(30)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            if ($process.HasExited) {
                throw "${Label}: process exited with code $($process.ExitCode) before the window appeared."
            }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -eq 'Meridian') {
                Write-Output ("PASS {0}: first window HWND {1}" -f $Label, $process.MainWindowHandle)
                return
            }
        } while ((Get-Date) -lt $deadline)
        throw "${Label}: no Meridian window appeared within 30 seconds."
    }
    finally {
        $process.Refresh()
        if (-not $process.HasExited) {
            if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(5000)) {
                Stop-Process -Id $process.Id -Force
                $process.WaitForExit(5000)
            }
        }
        $process.Dispose()
    }
}

try {
    New-Item -ItemType Directory -Force $freshData, $copiedData | Out-Null
    & robocopy.exe $RealDataDir $copiedData /E /COPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "Failed to copy real data for startup smoke test (robocopy exit $LASTEXITCODE)."
    }
    Test-StartupWindow 'fresh data' $freshData
    Test-StartupWindow 'copy of real data' $copiedData
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        for ($attempt = 0; $attempt -lt 20; $attempt++) {
            try {
                Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction Stop
                break
            }
            catch {
                if ($attempt -eq 19) {
                    throw
                }
                Start-Sleep -Milliseconds 500
            }
        }
    }
}
