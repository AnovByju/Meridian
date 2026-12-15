function Read-Varint($b, [ref]$p) {
    $v = 0; $s = 0
    while ($p.Value -lt $b.Length) {
        $x = $b[$p.Value]; $p.Value++
        $v = $v -bor (($x -band 0x7F) -shl $s)
        if (($x -band 0x80) -eq 0) { break }
        $s += 7
    }
    return $v
}
$root = "c:\379\theSafariProject\realPkg"
$nibs = Get-ChildItem -Path $root -Recurse -Filter "*.nib" | Select-Object -First 30
$out = [System.Collections.Generic.List[string]]::new()
$out.Add("# Design Tokens (from realPkg NIBArchive)")
$out.Add("")
foreach ($nib in $nibs) {
    $d = [System.IO.File]::ReadAllBytes($nib.FullName)
    if ($d.Length -lt 50 -or [System.Text.Encoding]::ASCII.GetString($d, 0, 10) -ne "NIBArchive") { continue }
    $keyCount = [BitConverter]::ToUInt32($d, 26); $keyOff = [BitConverter]::ToUInt32($d, 30)
    $valCount = [BitConverter]::ToUInt32($d, 34); $valOff = [BitConverter]::ToUInt32($d, 38)
    $keys = [System.Collections.Generic.List[string]]::new()
    $p = [int]$keyOff
    for ($i = 0; $i -lt $keyCount; $i++) {
        $kl = Read-Varint $d ([ref]$p)
        $keys.Add([System.Text.Encoding]::UTF8.GetString($d, $p, $kl))
        $p += $kl
    }
    $toks = @{}
    $p = [int]$valOff
    for ($i = 0; $i -lt $valCount; $i++) {
        $ki = Read-Varint $d ([ref]$p)
        $vt = $d[$p]; $p++
        $k = if ($ki -lt $keys.Count) { $keys[$ki] } else { "k$ki" }
        $v = $null
        switch ($vt) {
            0 { $v = $d[$p]; $p += 1 }
            1 { $v = [BitConverter]::ToUInt16($d, $p); $p += 2 }
            2 { $v = [BitConverter]::ToUInt32($d, $p); $p += 4 }
            3 { $v = [BitConverter]::ToUInt64($d, $p); $p += 8 }
            4 { $v = $false }
            5 { $v = $true }
            6 { $v = [Math]::Round([BitConverter]::ToSingle($d, $p), 3); $p += 4 }
            7 { $v = [Math]::Round([BitConverter]::ToDouble($d, $p), 3); $p += 8 }
            8 { $sl = Read-Varint $d ([ref]$p); $p += $sl }
            9 { }
            10 { $p += 4 }
            default { break }
        }
        if ($null -ne $v -and $v -isnot [bool] -and $k -match "radius|margin|spacing|padding|height|width|material|alpha|size|constant") {
            if (-not $toks.ContainsKey($k)) { $toks[$k] = [System.Collections.Generic.HashSet[string]]::new() }
            [void]$toks[$k].Add("$v")
        }
    }
    if ($toks.Count -gt 0) {
        $rel = $nib.FullName.Substring($root.Length + 1)
        $out.Add("## ``$rel``")
        foreach ($k in ($toks.Keys | Sort-Object)) {
            $vals = ($toks[$k] | Select-Object -First 6) -join ", "
            $out.Add("- ``$k``: $vals")
        }
        $out.Add("")
    }
}
[System.IO.File]::WriteAllLines("c:\379\theSafariProject\Meridian\spec\design-tokens.md", $out)
Write-Output "Wrote $($out.Count) lines to spec/design-tokens.md"
