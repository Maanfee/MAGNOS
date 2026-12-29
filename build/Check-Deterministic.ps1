# Reproducible-build check: clean -> build -> sha256, twice, and require the
# two manifests to be byte-for-byte identical.
#
# Covered: the IL the AOT compiler consumes (M12.Kernel.dll, M12.User.dll,
# M12.Boot.dll, M12AOT.dll), every generated .asm (kernel + user + the EFI
# loader + the generated GC runtime), every hand-written .asm as staged,
# every object (runtime.o, user_gc_runtime.o, gen_*.o, boot/*.o, ...),
# libuser_all.a, the kernel M12.bin, every user ELF and the EFI loader
# magnosx64.efi. Not covered: disk.img (timestamps by design).
#
# Each run starts from nothing: a fresh copy of the sources (no bin/, obj/,
# .vs/) in the SAME directory, a fresh WSL build directory, and the same
# steps the Bootstrapper does (M12AOT -> stage *.asm -> build.sh), with
# M12_SKIP_IMAGE=1 so build.sh stops after linking. Your own bin/, the
# launcher and the Bootstrapper's WSL folder are never touched.
#
# Usage (from anywhere):  powershell -ExecutionPolicy Bypass -File build\Check-Deterministic.ps1
# Exit code 0 = deterministic; 1 = differences (listed); 2 = a build failed.
#
# It is also the harness's build (build/vmtest.sh: -Runs 1): the same clean build
# once, nothing to compare with, so nothing is hashed. -Hash writes manifest-1.txt
# all the same. Run the check itself (no options) before a release and after a
# change to the compiler or to build/.
# -NoO0: without the -O0 copy of the user code (BIN/CTEST0.ELF); `test opt` is
# skipped on that image. For daily work only.

param(
    [string]$Repo = (Split-Path -Parent $PSScriptRoot),
    [string]$Work = (Join-Path $env:TEMP "m12-determinism"),
    [string]$Distro = "Ubuntu",
    [int]$Runs = 2,
    [switch]$Hash,
    [switch]$NoO0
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

# M12AOT, one process a unit, all at the same time (they share nothing but the
# input). @{ name = arguments }; the log of each: aot-<name>.txt.
function Invoke-Aot([string]$bin, [string]$log, $units) {
    $jobs = foreach ($n in $units.Keys) {
        Start-Process -FilePath "dotnet" -NoNewWindow -PassThru -WorkingDirectory $bin -ArgumentList (@("M12AOT.dll") + $units[$n]) `
            -RedirectStandardOutput (Join-Path $log "aot-$n.txt") -RedirectStandardError (Join-Path $log "aot-$n.err.txt")
    }
    foreach ($j in $jobs) { $null = $j.Handle }     # else ExitCode is not kept
    $jobs | Wait-Process
    $i = 0
    foreach ($n in $units.Keys) {
        $out = Join-Path $log "aot-$n.txt"
        # a skipped method of the EFI loader is a failure too
        $pattern = if ($n -eq "boot") { "hard failures: [1-9]|Skipped [1-9]" } else { "hard failures: [1-9]" }
        if (@($jobs)[$i].ExitCode -ne 0 -or (Select-String -Path $out -Pattern $pattern)) {
            Write-Host "FAILED: M12AOT ($n)  (see $out, aot-$n.err.txt)" -ForegroundColor Red
            exit 2
        }
        $i++
    }
}

function Copy-Sources {
    if (Test-Path $src) { Remove-Item -Recurse -Force $src }
    New-Item -ItemType Directory -Force $src | Out-Null
    # robocopy exit codes 0-7 are success variants
    # .claude: Claude Code worktrees (.claude/worktrees/<name>) are whole
    # copies of the repo - their old hand-written .asm sorted before os\ and
    # were staged instead of the real ones
    & robocopy $Repo $src /E /NFL /NDL /NJH /NJS /NP /XD bin obj .vs .git launcher .claude | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy failed ($LASTEXITCODE)" -ForegroundColor Red; exit 2 }
}

# Same staging rules as M12.Bootstrapper's "Copy to WSL": every hand-written
# .asm outside bin/obj/.vs goes to asm/ (or asm/user/ for the user project,
# asm/gc/ for the garbage collector library lib/M12.GC/X64), never overwriting a file that is already there
# (generated output wins).
function Stage-HandAsm([string]$asmDir) {
    $userDir = Join-Path $asmDir "user"
    New-Item -ItemType Directory -Force $userDir | Out-Null
    $files = Get-ChildItem -Path $src -Recurse -Filter *.asm -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|\.vs)\\' } |
        Sort-Object FullName
    foreach ($f in $files) {
        # the garbage collector library (lib/M12.GC/X64): one object for the
        # kernel and the programs - asm/gc/ (ARM64 would be another folder)
        if ($f.FullName -match '\\M12\.Gc\\') {
            if ($f.FullName -match '\\M12\.Gc\\X64\\') {
                New-Item -ItemType Directory -Force (Join-Path $asmDir "gc") | Out-Null
                Copy-Item $f.FullName (Join-Path (Join-Path $asmDir "gc") $f.Name) -Force
            }
            continue
        }
        $isUser = ($f.FullName -match 'M12\.User') -or ($f.FullName -match '\\user\\')
        $dst = Join-Path $asmDir $f.Name
        if ($isUser) { $dst = Join-Path $userDir $f.Name }
        if (-not (Test-Path $dst)) { Copy-Item $f.FullName $dst }
    }
    # The ABI contract (abi/*.inc): %include'd by the asm, read by build.sh.
    foreach ($inc in Get-ChildItem -Path (Join-Path $src "abi") -Filter *.inc -File) {
        Copy-Item $inc.FullName (Join-Path $asmDir $inc.Name) -Force
    }
    foreach ($n in @("linker.ld", "build.sh", "run.sh")) {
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

    Step "dotnet build (compiler, kernel, user, EFI loader)"
    foreach ($proj in @("compiler\M12.AOT\M12.AOT.csproj", "os\M12.Kernel\M12.Kernel.csproj", "os\M12.User\M12.User.csproj", "os\M12.Boot\M12.Boot.csproj")) {
        $name = [IO.Path]::GetFileNameWithoutExtension($proj)
        Invoke-Checked "dotnet" @("build", (Join-Path $src $proj), "-nologo", "-v", "q") (Join-Path $log "build-$name.txt") | Out-Null
    }

    # Each unit's .asm files in one archive, unpacked on the Linux side: ~60000
    # small files made, copied and deleted on this side took a minute and a half
    # (compiler/M12.AOT/Common/Output/NasmOutput.cs; docs/MasterRoadmap.md 0.1.6, 0.1.8).
    #   kernel -> asm/, user -> asm/user/
    #   o0     -> asm/user_o0/: the same user DLL with the optimizer off; build.sh
    #             links CTEST0.ELF from it, and `test opt` compares its output with
    #             CTEST.ELF (-O1) byte for byte
    #   boot   -> asm/boot/: the EFI loader (os/M12.Boot -> \EFI\BOOT\BOOTX64.EFI),
    #             its own target (firmware calls, no system calls), linked to PE32+
    $units = [ordered]@{
        user   = @("M12.User.dll", "-o", "aot/user.tar")
        kernel = @("M12.Kernel.dll", "-o", "aot/kernel.tar")
        boot   = @("--target", "magnos-efi", "M12.Boot.dll", "-o", "aot/boot.tar")
    }
    if (-not $NoO0) { $units["o0"] = @("-O0", "M12.User.dll", "-o", "aot/o0.tar") }
    Step "M12AOT ($($units.Keys -join ', '))"
    Invoke-Aot $bin $log $units

    $asmDir = Join-Path $bin "asm"
    Step "stage hand-written asm + build scripts"
    Stage-HandAsm $asmDir
    $il = Join-Path $asmDir "_il"
    New-Item -ItemType Directory -Force $il | Out-Null
    foreach ($d in @("M12.Kernel.dll", "M12.User.dll", "M12.Boot.dll", "M12AOT.dll")) { Copy-Item (Join-Path $bin $d) (Join-Path $il $d) }

    Step "WSL: nasm + ld (build.sh, M12_SKIP_IMAGE=1) in $wslDir"
    # one archive over the Windows/WSL border (file by file took minutes)
    $rest = Join-Path $bin "aot\rest.tar"
    & (Join-Path $env:SystemRoot "System32\tar.exe") -cf $rest -C $asmDir .
    if ($LASTEXITCODE -ne 0) { Write-Host "FAILED: tar of $asmDir" -ForegroundColor Red; exit 2 }
    $winAot = (& wsl -d $Distro -e wslpath -a ((Join-Path $bin "aot") -replace '\\', '/')).Trim()
    # the hand-written files first: generated output wins, as in Stage-HandAsm
    $sh = "set -e; rm -rf '$wslDir'; mkdir -p '$wslDir'; cd '$winAot'; tar -C '$wslDir' -xf rest.tar; P=; " +
          "for u in kernel:. user:user o0:user_o0 boot:boot; do [ -f `${u%%:*}.tar ] || continue; mkdir -p '$wslDir'/`${u#*:}; tar -C '$wslDir'/`${u#*:} -xf `${u%%:*}.tar & P=`$P:`$!; done; " +
          "for p in `${P//:/ }; do wait `$p; done; cd '$wslDir'; " +
          "sed -i 's/\r$//' build.sh; M12_SKIP_IMAGE=1 bash build.sh > build.log 2>&1 || { tail -30 build.log; exit 1; }"
    if ($Hash) { $sh += "; find . -type f ! -name build.log ! -name .linked ! -name '*.ld' ! -name run.sh ! -name build.sh | LC_ALL=C sort | xargs sha256sum" }
    $manifest = Invoke-Checked "wsl" @("-d", $Distro, "-e", "bash", "-c", $sh) (Join-Path $log "wsl.txt")
    if (-not $Hash) { return }
    $manifest = @($manifest | Where-Object { $_ -match '^[0-9a-f]{64} ' })     # not wsl.exe's own messages
    $mf = Join-Path $Work "manifest-$r.txt"
    $manifest | Out-File -FilePath $mf -Encoding ascii
    Step ("{0} files hashed -> {1}" -f @($manifest).Count, $mf)
    return $mf
}

New-Item -ItemType Directory -Force $Work | Out-Null
if ($Runs -gt 1) { $Hash = $true }
if (-not $Hash) {
    Invoke-Run 1
    Write-Host "BUILT: one clean build, not hashed (the reproducibility check: no options)" -ForegroundColor Green
    exit 0
}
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
