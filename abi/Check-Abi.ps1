# ============================================================
# M12 ABI contract guard
# ============================================================
# The values in abi/*.inc must exist ONLY there. This scan fails (exit 1)
# when a copy creeps back in:
#   - an asm file defining a contract name itself (%define / equ)
#   - a literal syscall number in user_sys.asm (mov eax, <digit>)
#   - a literal syscall number in C# (RawSyscall3(<digit>, PtCall(<digit>,
#     PtSweep(id, <digit>,)
#   - a C# const of a contract name holding a literal number instead of
#     M12.Abi.<File>.<NAME>
# Usage: powershell -File abi/Check-Abi.ps1 [-Root <repo root>]
param([string]$Root = (Split-Path -Parent $PSScriptRoot))

$abiDir = Join-Path $Root "abi"
$names = @{}
foreach ($inc in Get-ChildItem $abiDir -Filter *.inc -File) {
    foreach ($line in Get-Content $inc.FullName) {
        if ($line -match '^\s*%define\s+([A-Za-z_]\w*)\s') {
            if (-not $Matches[1].StartsWith("ABI_")) { $names[$Matches[1]] = $inc.Name }
        }
    }
}

$problems = New-Object System.Collections.Generic.List[string]
$skip = '\\(bin|obj|\.vs)\\'

$asmFiles = Get-ChildItem (Join-Path $Root "os") -Recurse -Filter *.asm -File | Where-Object { $_.FullName -notmatch $skip }
foreach ($f in $asmFiles) {
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        if ($line -match '^\s*%define\s+([A-Za-z_]\w*)\s' -and $names.ContainsKey($Matches[1])) {
            $problems.Add("$($f.Name):$n defines contract name $($Matches[1]) - %include `"$($names[$Matches[1]])`" instead")
        }
        if ($line -match '^\s*([A-Za-z_]\w*)\s+equ\s' -and $names.ContainsKey($Matches[1])) {
            $problems.Add("$($f.Name):$n defines contract name $($Matches[1]) - %include `"$($names[$Matches[1]])`" instead")
        }
        if ($f.Name -eq "user_sys.asm" -and $line -match '^\s*mov\s+eax,\s*\d') {
            $problems.Add("$($f.Name):$n literal syscall number: $($line.Trim()) - use SYS_* from SyscallABI.inc")
        }
    }
}

$csFiles = Get-ChildItem (Join-Path $Root "os") -Recurse -Filter *.cs -File | Where-Object { $_.FullName -notmatch $skip }
foreach ($f in $csFiles) {
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        if ($line -match '\b(RawSyscall3|PtCall)\(\s*\d' -or $line -match '\bPtSweep\(\s*\d+\s*,\s*\d') {
            $problems.Add("$($f.Name):$n literal syscall number - use M12.Abi.SyscallABI.SYS_*")
        }
        if ($line -match '\bconst\s+(int|long|uint)\s+([A-Za-z_]\w*)\s*=\s*(0[xX][0-9A-Fa-f]+|\d+)\s*;' -and $names.ContainsKey($Matches[2])) {
            $problems.Add("$($f.Name):$n const $($Matches[2]) holds a literal - use M12.Abi.$([IO.Path]::GetFileNameWithoutExtension($names[$Matches[2]])).$($Matches[2])")
        }
    }
}

if ($problems.Count -gt 0) {
    Write-Host "ABI contract violations ($($problems.Count)):" -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "ABI contract: $($names.Count) names, no copies outside abi/*.inc" -ForegroundColor Green
exit 0
