# Checking the build

A deterministic full build (compiler, kernel, userland; NASM + ld in WSL) can be checked from PowerShell:

```bash
powershell -ExecutionPolicy Bypass -File build\Check-Deterministic.ps1
```

It builds everything twice from clean sources and compares the hashes of every output file (about 3 minutes). `-Runs 1` builds once without hashing (about 80 seconds; what `build/vmtest.sh` uses), `-Hash` writes the manifest of that one build too, and `-NoO0` leaves out the `-O0` copy of the user code (`test opt` is then skipped).

The solution builds without compiler warnings. `M12.Kernel`, `M12.User`, `CompilerTests.Host` and `TableGen` use `<Nullable>annotations</Nullable>`: the `?` annotations stay, but the compiler reports no nullable warnings. Their code fills static tables and fields in `Init()` methods, not in constructors (CS8618 alone was 488 warnings), and `= null!` on every such field would add initialisation code to the kernel and change the generated assembly. The other projects keep `<Nullable>enable</Nullable>`. The few deliberate `x != x` NaN tests (CS1718) and never-assigned test fields (CS0649) carry a `#pragma warning disable` with the reason, at the line.

# Installing and Setting Up Magnos on Windows

Step-by-step setup: Windows + WSL + QEMU with KVM.

1. First, open **Run** and type `appwiz.cpl`, then go to **Programs and Features**. From the left side, click **Turn Windows features on or off**, and in the list that appears, check the boxes for:
   - Virtual Machine Platform
   - Windows Subsystem for Linux

2. Next, go to the **Microsoft Store**, search for **Ubuntu**, and install it (if there are multiple versions available, install the latest one).

3. After installation, open **PowerShell** and type the following commands:

   ```
   wsl --update
   wsl --shutdown
   ```

   After that, open **Run** and type `\\wsl.localhost` to view the WSL path. It should look something like this:

   `\\wsl.localhost\Ubuntu`

4. Then, in the **Start** menu, search for **Ubuntu** and click on it to open the shell. It asks for a username and a password. Use the user name `osuser` (the Bootstrapper copies the build to `/home/osuser/`) and a password of your own choosing.

   Keep the home path, `\\wsl.localhost\Ubuntu\home\osuser`, since it is used later.

5. In **bash**, type the following commands to install the required software:

   ```
   sudo apt update

   sudo apt update && sudo apt install -y \
     nasm \
     mtools \
     fdisk \
     xorriso \
     mtools \
     qemu-system-x86 \
     qemu-system-gui \
     qemu-utils \
     ovmf \
     gcc libc6-dev \
   ```

   **UEFI only (since 2026-12-10, 1.2.0):** Magnos boots on UEFI firmware only - no BIOS boot, no GRUB. The disk is GPT with one EFI System Partition (FAT32); its boot loader `EFI/BOOT/BOOTX64.EFI` is Magnos's own, written in C# (`os/M12.Boot`, since 2026-12-14; it was C, `os/M12.EfiLoader/loader.c`), which reads `BOOT/MAGNOS.CFG` (the kernel and the boot modules) and enters the kernel in 64-bit mode. M12AOT compiles `M12.Boot.dll` with `--target magnos-efi` into `bin/asm/boot` (the Bootstrapper's **Compile to ASM** does it after the kernel and the user programs), and `build.sh` assembles it with NASM and links it to a PE32+ EFI application with GNU `ld` (its `i386pep` emulation - part of binutils on Ubuntu x86-64, nothing more to install); without it the build stops with an error. `build/run.sh` and the test harness (`build/vmtest.sh`) boot QEMU with OVMF (package `ovmf`, `/usr/share/OVMF/OVMF_CODE_4M.fd`). On a real computer: write the image to a USB disk with the Bootstrapper's **Image to USB** button (`bin\magnos-usb.img`, the `disk.img` that **Build and Run** copies there after each build; everything on the USB disk is erased), then boot it in UEFI mode with Secure Boot off (the loader is not signed). The GRUB packages (`grub-pc-bin`, `grub-common`, `grub-efi-amd64-bin`) are no longer needed.

   **KVM is required.** Magnos's only timer is the local APIC's TSC-deadline timer, and QEMU offers it only with KVM (its software emulator, TCG, refuses `tsc-deadline`). `build/run.sh` starts QEMU with:

   ```bash
   qemu-system-x86_64 -accel kvm -cpu qemu64,+x2apic,+tsc-deadline,+invtsc,-svm ...
   ```

   Give the WSL user access to `/dev/kvm` once (in WSL):

   ```bash
   sudo usermod -aG kvm osuser
   ```

   Then restart WSL (in PowerShell) so the new group takes effect:

   ```bash
   wsl --shutdown
   ```

   Without KVM the kernel stops at boot with: `Timer: this CPU has no TSC-deadline timer ... QEMU needs -accel kvm -cpu ...,+tsc-deadline`.

6. Download the GNU sources (and lwIP, the network stack) to `~/gnu` in WSL. They are needed for the full disk image: `toolchain/gnu/build-gnu.sh` builds bash, coreutils, GCC and the other GNU programs on the disk from them (14 files, about 176 MB). In **PowerShell** (run it again to continue an interrupted download):

   ```powershell
   $gnu = "\\wsl.localhost\Ubuntu\home\osuser\gnu"
   New-Item -ItemType Directory -Force $gnu | Out-Null
   $urls = @(
     "https://ftp.gnu.org/gnu/binutils/binutils-2.44.tar.xz",
     "https://ftp.gnu.org/gnu/gcc/gcc-15.1.0/gcc-15.1.0.tar.xz",
     "https://ftp.gnu.org/gnu/glibc/glibc-2.43.tar.xz",
     "https://ftp.gnu.org/gnu/coreutils/coreutils-9.7.tar.xz",
     "https://ftp.gnu.org/gnu/bash/bash-5.2.37.tar.gz",
     "https://ftp.gnu.org/gnu/make/make-4.4.1.tar.gz",
     "https://ftp.gnu.org/gnu/grep/grep-3.11.tar.xz",
     "https://ftp.gnu.org/gnu/sed/sed-4.9.tar.xz",
     "https://ftp.gnu.org/gnu/gawk/gawk-5.3.1.tar.xz",
     "https://ftp.gnu.org/gnu/findutils/findutils-4.10.0.tar.xz",
     "https://ftp.gnu.org/gnu/diffutils/diffutils-3.10.tar.xz",
     "https://ftp.gnu.org/gnu/tar/tar-1.35.tar.xz",
     "https://ftp.gnu.org/gnu/gzip/gzip-1.13.tar.xz",
     "https://download.savannah.nongnu.org/releases/lwip/lwip-2.2.0.zip"
   )
   foreach ($u in $urls) { curl.exe -fL -C - --output-dir $gnu -O $u }
   ```

7. On Windows, install a C# IDE (Visual Studio is recommended).

8. After installation, open the source code and first **rebuild** the solution (`M12.slnx`). A folder named `bin` is created in the main folder, where the output of the C# files is copied. Set **M12.Bootstrapper** as the startup project and **run** the solution.

9. In Magnos, the C# files are first compiled by Visual Studio, and then **M12.AOT** compiles them into assembly. These files are transferred to Linux and built using various tools such as `nasm`, etc., and then run on **QEMU**.

   Now let's run **M12.Bootstrapper**. After it starts, first click **Delete Bin** — this deletes the `asm` folder created inside the `Bin` folder (where the C# code is compiled to assembly by M12.AOT), and also deletes the `Bin` folder inside WSL.

10. Then click **Compile to ASM** — this creates an `asm` folder inside the `bin` folder, and the entire project is transferred there as assembly files. Just make sure it shows **"Skipped 0"** — otherwise, the compilation ran into a problem.

11. Then click **Copy to WSL** — all the necessary files, including build files and assembly files, are transferred to WSL, in this location:

    `\\wsl.localhost\Ubuntu\home\osuser`

12. Now click **Build and Run**. If everything is set up correctly, QEMU will open and Magnos will run.

