# Reproducible-build check: clean -> build -> sha256, twice, and require the
# two manifests to be byte-for-byte identical.
#
# Covered: the IL the AOT compiler consumes (M12.Kernel.dll, M12.User.dll,
# M12AOT.dll), every generated .asm (kernel + user + the generated GC
# runtime), every hand-written .asm as staged, every object (runtime.o,
# user_gc_runtime.o, gen_*.o, ...), libuser_all.a, the kernel M12.bin and
# every user ELF. Not covered: disk.img (timestamps by design).
#
# Each run starts from nothing: a fresh copy of the sources (no bin/, obj/,
# .vs/) in the SAME directory, a fresh WSL build directory, and the same
# steps the Bootstrapper does (M12AOT -> stage *.asm -> build.sh), with
# M12_SKIP_IMAGE=1 so build.sh stops after linking. Your own bin/, the
# launcher and the Bootstrapper's WSL folder are never touched.
#
# Usage (from anywhere):  powershell -ExecutionPolicy Bypass -File build\Check-Deterministic.ps1
# Exit code 0 = deterministic; 1 = differences (listed); 2 = a build failed.

param(
    [string]$Repo = (Split-Path -Parent $PSScriptRoot),
    [string]$Work = (Join-Path $env:TEMP "m12-determinism"),
    [string]$Distro = "Ubuntu",
    [int]$Runs = 2
)

$ErrorActionPreference = "Stop"
$src = Join-Path $Work "src"
$wslDir = "/tmp/m12-determinism"

function Step([string]$msg) { Write-Host "  $msg" }

function Invoke-Checked([string]$exe, [string[]]$argv, [string]$log) {
    # PS 5.1: with Stop, any stderr line of a native tool becomes a
    # terminating error under 2>&1 - judge success by exit code only.
    $ErrorActionPreference = "Continue"
    $out = & $exe @argv 2>&1 | ForEach-Object { "$_" }
    $out | Out-File -FilePath $log -Encoding utf8
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FAILED: $exe $($argv -join ' ')  (see $log)" -ForegroundColor Red
        exit 2
    }
    return $out
}

function Copy-Sources {
    if (Test-Path $src) { Remove-Item -Recurse -Force $src }
    New-Item -ItemType Directory -Force $src | Out-Null
    # robocopy exit codes 0-7 are success variants
    & robocopy $Repo $src /E /NFL /NDL /NJH /NJS /NP /XD bin obj .vs .git launcher | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy failed ($LASTEXITCODE)" -ForegroundColor Red; exit 2 }
}

# Same staging rules as M12.Bootstrapper's "Copy to WSL": every hand-written
# .asm outside bin/obj/.vs goes to asm/ (or asm/user/ for the user project),
# never overwriting a file that is already there (generated output wins).
function Stage-HandAsm([string]$asmDir) {
    $userDir = Join-Path $asmDir "user"
    New-Item -ItemType Directory -Force $userDir | Out-Null
    $files = Get-ChildItem -Path $src -Recurse -Filter *.asm -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|\.vs)\\' } |
        Sort-Object FullName
    foreach ($f in $files) {
        $isUser = ($f.FullName -match 'M12\.User') -or ($f.FullName -match '\\user\\')
        $dst = Join-Path $asmDir $f.Name
        if ($isUser) { $dst = Join-Path $userDir $f.Name }
        if (-not (Test-Path $dst)) { Copy-Item $f.FullName $dst }
    }
    # The ABI contract (abi/*.inc): %include'd by the asm, read by build.sh.
    foreach ($inc in Get-ChildItem -Path (Join-Path $src "abi") -Filter *.inc -File) {
        Copy-Item $inc.FullName (Join-Path $asmDir $inc.Name) -Force
    }
    foreach ($n in @("linker.ld", "user.ld", "build.sh", "run.sh")) {
        $p = Join-Path (Join-Path $src "build") $n
        if (Test-Path $p) { Copy-Item $p (Join-Path $asmDir $n) -Force }
    }
    # C programs + the m12-cc wrapper (toolchain/): build.sh builds them
    # only when the host has gcc + static glibc (docs/EN/Toolchain.md)
    $tc = Join-Path $src "toolchain"
    if (Test-Path $tc) {
        $cDir = Join-Path $asmDir "toolchain"
        New-Item -ItemType Directory -Force $cDir | Out-Null
        foreach ($f in Get-ChildItem -Path $tc -File) { Copy-Item $f.FullName (Join-Path $cDir $f.Name) -Force }
        # the network service's sources (netd + its lwIP port), with their subfolders
        $net = Join-Path $tc "net"
        if (Test-Path $net) { Copy-Item $net (Join-Path $cDir "net") -Recurse -Force }
    }
    # the EFI loader's C source (os/M12.EfiLoader)
    $efi = Join-Path (Join-Path $src "os") "M12.EfiLoader"
    if (Test-Path $efi) {
        $eDir = Join-Path $asmDir "efiloader"
        New-Item -ItemType Directory -Force $eDir | Out-Null
        foreach ($f in Get-ChildItem -Path $efi -Filter *.c -File) { Copy-Item $f.FullName (Join-Path $eDir $f.Name) -Force }
    }
}

function Invoke-Run([int]$r) {
    Write-Host "== run $r" -ForegroundColor Cyan
    Step "clean + fresh source copy -> $src"
    Copy-Sources
    $bin = Join-Path $src "bin"
    $log = Join-Path $Work "run$r"
    if (Test-Path $log) { Remove-Item -Recurse -Force $log }
    New-Item -ItemType Directory -Force $log | Out-Null

    Step "ABI contract guard (abi/Check-Abi.ps1)"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src "abi\Check-Abi.ps1") -Root $src | Out-File (Join-Path $log "abi.txt")
    if ($LASTEXITCODE -ne 0) { Get-Content (Join-Path $log "abi.txt"); Write-Host "FAILED: a value of abi/*.inc is duplicated outside it" -ForegroundColor Red; exit 2 }

    Step "dotnet build (compiler, kernel, user)"
    foreach ($proj in @("compiler\AOT\M12.AOT.csproj", "os\M12.Kernel\M12.Kernel.csproj", "os\M12.User\M12.User.csproj")) {
        $name = [IO.Path]::GetFileNameWithoutExtension($proj)
        Invoke-Checked "dotnet" @("build", (Join-Path $src $proj), "-nologo", "-v", "q") (Join-Path $log "build-$name.txt") | Out-Null
    }

    Step "M12AOT (kernel -> asm, user -> asm/user)"
    Push-Location $bin
    try {
        $aot = Invoke-Checked "dotnet" @("M12AOT.dll", "M12.Kernel.dll", "-o", "asm", "M12.User.dll", "-o", "asm/user") (Join-Path $log "aot.txt")
    } finally { Pop-Location }
    $bad = $aot | Select-String -Pattern "hard failures: [1-9]"
    if ($bad) { Write-Host "FAILED: M12AOT reported hard failures" -ForegroundColor Red; exit 2 }

    # The same user DLL again with the optimizer OFF -> asm/user_o0; build.sh
    # links CTEST0.ELF from it, and `test opt` in M12 compares its output
    # with CTEST.ELF (-O1) byte for byte.
    Step "M12AOT -O0 (user -> asm/user_o0)"
    Push-Location $bin
    try {
        $aot0 = Invoke-Checked "dotnet" @("M12AOT.dll", "-O0", "M12.User.dll", "-o", "asm/user_o0") (Join-Path $log "aot-o0.txt")
    } finally { Pop-Location }
    $bad0 = $aot0 | Select-String -Pattern "hard failures: [1-9]"
    if ($bad0) { Write-Host "FAILED: M12AOT -O0 reported hard failures" -ForegroundColor Red; exit 2 }

    $asmDir = Join-Path $bin "asm"
    Step "stage hand-written asm + build scripts"
    Stage-HandAsm $asmDir
    $il = Join-Path $asmDir "_il"
    New-Item -ItemType Directory -Force $il | Out-Null
    foreach ($d in @("M12.Kernel.dll", "M12.User.dll", "M12AOT.dll")) { Copy-Item (Join-Path $bin $d) (Join-Path $il $d) }

    Step "WSL: nasm + ld (build.sh, M12_SKIP_IMAGE=1) in $wslDir"
    $winAsm = (& wsl -d $Distro -e wslpath -a ($asmDir -replace '\\', '/')).Trim()
    $sh = "set -e; rm -rf '$wslDir'; mkdir -p '$wslDir'; cp -r '$winAsm'/. '$wslDir'/; cd '$wslDir'; " +
          "sed -i 's/\r$//' build.sh; M12_SKIP_IMAGE=1 bash build.sh > build.log 2>&1 || { tail -30 build.log; exit 1; }; " +
          "find . -type f ! -name build.log ! -name '*.ld' ! -name run.sh ! -name build.sh | LC_ALL=C sort | xargs sha256sum"
    $manifest = Invoke-Checked "wsl" @("-d", $Distro, "-e", "bash", "-c", $sh) (Join-Path $log "wsl.txt")
    $mf = Join-Path $Work "manifest-$r.txt"
    $manifest | Out-File -FilePath $mf -Encoding ascii
    Step ("{0} files hashed -> {1}" -f @($manifest).Count, $mf)
    return $mf
}

New-Item -ItemType Directory -Force $Work | Out-Null
$manifests = @()
for ($r = 1; $r -le $Runs; $r++) { $manifests += (Invoke-Run $r) }

$base = Get-Content $manifests[0]
$failed = 0
for ($r = 1; $r -lt $manifests.Count; $r++) {
    $other = Get-Content $manifests[$r]
    $diff = Compare-Object $base $other
    if ($diff) {
        $failed = 1
        Write-Host ("NOT deterministic: run 1 vs run {0}, {1} differing line(s):" -f ($r + 1), @($diff).Count) -ForegroundColor Red
        $diff | Select-Object -First 40 | ForEach-Object { Write-Host ("  {0} {1}" -f $_.SideIndicator, $_.InputObject) }
    }
}
if ($failed -eq 0) {
    $sum = (Get-FileHash -Algorithm SHA256 $manifests[0]).Hash
    Write-Host ("DETERMINISTIC: {0} runs, {1} files identical (manifest sha256 {2})" -f $Runs, $base.Count, $sum) -ForegroundColor Green
    exit 0
}
exit 1
