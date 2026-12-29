# بررسی فرایند ساخت (Build)

می‌توان ساخت کامل و قطعی پروژه (کامپایلر، کرنل و فضای کاربر؛ با استفاده از NASM و ld در WSL) را از طریق PowerShell بررسی کرد:

```powershell
powershell -ExecutionPolicy Bypass -File build\Check-Deterministic.ps1
```

این اسکریپت همه‌چیز را دو بار از سورس تمیز می‌سازد و هش همهٔ فایل‌های خروجی را مقایسه می‌کند (حدود 3 دقیقه). با `-Runs 1` فقط یک بار و بدون هش می‌سازد (حدود 80 ثانیه؛ همان که `build/vmtest.sh` به کار می‌برد)، `-Hash` فهرست هش همان یک ساخت را هم می‌نویسد، و `-NoO0` نسخهٔ `-O0` کد کاربر را نمی‌سازد (آن وقت `test opt` اجرا نمی‌شود).

# نصب و راه‌اندازی Magnos در ویندوز

راهنمای گام‌به‌گام راه‌اندازی محیط Windows + WSL + QEMU با KVM.

1. ابتدا پنجره **Run** را باز کنید و عبارت `appwiz.cpl` را وارد کنید. سپس به بخش **Programs and Features** بروید. از سمت چپ، روی **Turn Windows features on or off** کلیک کنید و در فهرست بازشده، گزینه‌های زیر را علامت بزنید:
   - Virtual Machine Platform
   - Windows Subsystem for Linux

2. سپس وارد **Microsoft Store** شوید، عبارت **Ubuntu** را جست‌وجو و آن را نصب کنید. (اگر چند نسخه در دسترس بود، جدیدترین نسخه را نصب کنید.)

3. پس از نصب، **PowerShell** را باز کرده و فرمان‌های زیر را اجرا کنید:

   ```powershell
   wsl --update
   wsl --shutdown
   ```

   پس از آن، پنجره **Run** را باز کنید و عبارت `\\wsl.localhost` را وارد کنید تا مسیر WSL را ببینید. این مسیر باید چیزی شبیه نمونه زیر باشد:

   `\\wsl.localhost\Ubuntu`

4. سپس از منوی **Start**، عبارت **Ubuntu** را جست‌وجو کرده و برای باز کردن محیط خط فرمان روی آن کلیک کنید. در این مرحله از شما نام کاربری و گذرواژه خواسته می‌شود. نام کاربری `osuser` را انتخاب کنید (زیرا Bootstrapper خروجی ساخت را در مسیر `/home/osuser/` کپی می‌کند) و یک گذرواژه دلخواه تعیین کنید.

   مسیر پوشه خانگی را به خاطر بسپارید؛ در مراحل بعد از این مسیر استفاده می‌شود:

   `\\wsl.localhost\Ubuntu\home\osuser`

5. در محیط **bash**، فرمان‌های زیر را برای نصب نرم‌افزارهای موردنیاز اجرا کنید:

   ```bash
   sudo apt update

   sudo apt update && sudo apt install -y \
     nasm \
     mtools \
     grub-pc-bin \
     grub-common \
     xorriso \
     mtools \
     qemu-system-x86 \
     qemu-system-gui \
     qemu-utils \
     ovmf \
     gcc libc6-dev \
   ```

   **استفاده از KVM الزامی است.** تنها تایمر Magnos، تایمر TSC-deadline در Local APIC است و QEMU این قابلیت را فقط با KVM ارائه می‌دهد؛ شبیه‌ساز نرم‌افزاری آن، یعنی TCG، از `tsc-deadline` پشتیبانی نمی‌کند. اسکریپت `build/run.sh`، QEMU را با فرمان زیر اجرا می‌کند:

   ```bash
   qemu-system-x86_64 -accel kvm -cpu qemu64,+x2apic,+tsc-deadline,+invtsc,-svm ...
   ```

   یک بار دسترسی کاربر WSL به `/dev/kvm` را برقرار کنید (در محیط WSL):

   ```bash
   sudo usermod -aG kvm osuser
   ```

   سپس برای اعمال عضویت جدید در گروه، WSL را از طریق PowerShell مجدداً راه‌اندازی کنید:

   ```powershell
   wsl --shutdown
   ```

   در صورت استفاده نکردن از KVM، کرنل هنگام بوت با پیام زیر متوقف می‌شود:

   `Timer: this CPU has no TSC-deadline timer ... QEMU needs -accel kvm -cpu ...,+tsc-deadline`

6. فایل‌های منبع GNU (و lwIP، پشته شبکه) را در مسیر `~/gnu` در WSL دانلود کنید. این فایل‌ها برای ساخت ایمیج کامل دیسک لازم هستند: اسکریپت `toolchain/gnu/build-gnu.sh` با استفاده از آن‌ها bash، coreutils، GCC و سایر برنامه‌های GNU را برای قرار گرفتن روی دیسک می‌سازد. (۱۴ فایل با حجم تقریبی ۱۷۶ مگابایت)

   در **PowerShell** فرمان‌های زیر را اجرا کنید. اگر دانلود متوقف شد، اجرای دوباره این فرمان‌ها دانلود را از ادامه محل قبلی پی می‌گیرد:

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

7. در ویندوز، یک محیط توسعه (IDE) برای C# نصب کنید. **Visual Studio** پیشنهاد می‌شود.

8. پس از نصب، کد منبع را باز کنید و ابتدا کل راهکار (`M12.slnx`) را **Rebuild** کنید. پوشه‌ای با نام `bin` در پوشه اصلی ایجاد می‌شود که خروجی فایل‌های C# در آن کپی خواهد شد. سپس پروژه **M12.Bootstrapper** را به‌عنوان پروژه شروع (Startup Project) انتخاب کرده و راهکار را **Run** کنید.

9. در Magnos، ابتدا فایل‌های C# توسط Visual Studio کامپایل می‌شوند و سپس **M12.AOT** آن‌ها را به اسمبلی تبدیل می‌کند. این فایل‌ها به لینوکس منتقل شده و با ابزارهای مختلفی مانند `nasm` ساخته می‌شوند و در نهایت روی **QEMU** اجرا خواهند شد.

   حالا **M12.Bootstrapper** را اجرا کنید. پس از باز شدن برنامه، ابتدا روی **Delete Bin** کلیک کنید. این گزینه پوشه `asm` ایجادشده درون پوشه `Bin` (محلی که کد C# توسط M12.AOT به اسمبلی تبدیل می‌شود) و همچنین پوشه `Bin` موجود در WSL را حذف می‌کند.

10. سپس روی **Compile to ASM** کلیک کنید. با این کار، پوشه `asm` درون پوشه `bin` ایجاد می‌شود و کل پروژه به‌صورت فایل‌های اسمبلی در آن قرار می‌گیرد. فقط مطمئن شوید که مقدار **"Skipped 0"** نمایش داده شود؛ در غیر این صورت، هنگام کامپایل مشکلی رخ داده است.

11. سپس روی **Copy to WSL** کلیک کنید. تمام فایل‌های موردنیاز، از جمله فایل‌های ساخت و فایل‌های اسمبلی، به مسیر زیر در WSL منتقل می‌شوند:

    `\\wsl.localhost\Ubuntu\home\osuser`

12. اکنون روی **Build and Run** کلیک کنید. اگر همه‌چیز به‌درستی پیکربندی شده باشد، QEMU باز می‌شود و Magnos اجرا خواهد شد.
