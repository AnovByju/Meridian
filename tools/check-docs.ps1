$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$files = @("$root\README.md") + (Get-ChildItem "$root\docs\*.md" | Select-Object -ExpandProperty FullName)
$missing = @()

foreach ($f in $files) {
    $text = Get-Content $f -Raw
    $matches = [regex]::Matches($text, '`([A-Za-z0-9_.\-/\\]+(?:\.[A-Za-z0-9]+|/))`')
    foreach ($m in $matches) {
        $p = $m.Groups[1].Value -replace '/', '\'
        if ($p -match '^(http|ms-settings|\*|bin\\|\.\.)') { continue }
        if ($p -notmatch '\\') { continue }
        $candidate = Join-Path $root $p
        if (-not (Test-Path $candidate)) {
            $missing += "${f}: $p"
        }
    }
}

if ($missing.Count -gt 0) {
    Write-Host "MISSING PATHS:"
    $missing | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "check-docs.ps1: ALL PATHS VERIFIED ($($files.Count) files checked)"
