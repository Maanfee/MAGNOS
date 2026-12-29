; ============================================================
; LALT.ELF - the kernel's LAL end to end, with no C runtime
; (docs/EN/AbiTarget.md): a static ELF64 linked by GNU ld exactly as a C
; program would be (the headers inside the first PT_LOAD, AT_PHDR points
; at them), entered with the SysV initial stack, talking to the kernel only
; through the `syscall` instruction with Linux x86-64 numbers.
;
;   LALT.ELF lal x    the checks below; exit status = the first failed
;                       check's number, 0 = all passed
;   LALT.ELF child     exit(42) at once (the fork + execve check)
;   LALT.ELF winrows / wincols   exit(TIOCGWINSZ ws_row / ws_col of fd 0,
;                       low 8 bits; 0 = failed) - the console grid
;   LALT.ELF high      the LAL's pointers above 128 GB (64-bit plan step
;                       4.8, 4.9): every buffer, path, struct and stack of
;                       checks 40-75 in a MAP_FIXED page at HI; checks 76-88
;                       (step 4.10) mmap without an address; exit status =
;                       the first failed check, 0 = all passed
;
; Run by `test lal` (os/M12.User/Tests/LalTest.cs).
; ============================================================
bits 64
default rel

%define LNX_read 0
%define LNX_write 1
%define LNX_open 2
%define LNX_close 3
%define LNX_fstat 5
%define LNX_poll 7
%define LNX_mmap 9
%define LNX_mprotect 10
%define LNX_munmap 11
%define LNX_rt_sigaction 13
%define LNX_rt_sigprocmask 14
%define LNX_rt_sigreturn 15
%define LNX_pread64 17
%define LNX_writev 20
%define LNX_select 23
%define LNX_msync 26
%define LNX_madvise 28
%define LNX_kill 62
%define LNX_getcwd 79
%define LNX_sigaltstack 131
%define LNX_futex 202
%define LNX_pipe2 293
%define LNX_brk 12
%define LNX_ioctl 16
%define LNX_sched_yield 24
%define LNX_nanosleep 35
%define LNX_getpid 39
%define LNX_statfs 137
%define LNX_fstatfs 138
%define LNX_newfstatat 262
%define LNX_socket 41
%define LNX_sendto 44
%define LNX_recvfrom 45
%define LNX_sendmsg 46
%define LNX_recvmsg 47
%define LNX_bind 49
%define LNX_getsockname 51
%define LNX_fork 57
%define LNX_execve 59
%define LNX_exit 60
%define LNX_wait4 61
%define LNX_uname 63
%define LNX_getuid 102
%define LNX_arch_prctl 158
%define LNX_gettid 186
%define LNX_clock_gettime 228
%define LNX_exit_group 231
%define LNX_getrandom 318
%define HI 0x2000400000                ; the high window (USER_HIGH_BASE) + 4 MB
%define HI_LEN 0x10000
%define ARCH_SET_FS 0x1002
%define ARCH_GET_FS 0x1003

%define AT_NULL 0
%define AT_PHDR 3
%define AT_PAGESZ 6
%define AT_ENTRY 9
%define AT_RANDOM 25

; CHECK n: if the condition (flags) says "bad", record check n (first only)
%macro FAIL_IF 2                      ; %1 = jcc that means failure, %2 = check number
    j%-1 %%ok
    test r13d, r13d
    jnz %%ok
    mov r13d, %2
%%ok:
%endmacro

; FAIL_IF, and check %2's letter in hipmsg: F instead of P
%macro FAIL_P 2
    j%-1 %%pok
    mov byte [hipmsg.r + %2 - 85], 'F'
    test r13d, r13d
    jnz %%pok
    mov r13d, %2
%%pok:
%endmacro

section .text
global _start
_start:
    mov r15, rsp                      ; the initial stack: argc
    xor r13d, r13d                    ; the first failed check (0 = none)

    ; ---- "child": the fork + execve check's other half (any argc: the
    ; argv-limit check of `test lal` runs it with 32 arguments) ----
    mov rax, [r15]
    cmp rax, 2
    jb .main
    mov rsi, [r15 + 16]               ; argv[1]
    cmp dword [rsi], 'chil'
    jne .notchild
    mov edi, 42
    mov eax, LNX_exit_group
    syscall
.notchild:
    ; ---- "winrows" / "wincols": ioctl(0, TIOCGWINSZ) - the
    ; exit status is ws_row / ws_col (low 8 bits), 0 if it failed; `test lal`
    ; compares it with the console's grid ----
    mov ebx, [rsi]
    cmp ebx, 'high'
    jne .nothigh
    cmp byte [rsi + 4], 0
    je .high
.nothigh:
    cmp ebx, 'winr'
    je .winsz
    cmp ebx, 'winc'
    jne .main
.winsz:
    xor edi, edi
    mov esi, 0x5413
    lea rdx, [scratch]
    mov eax, LNX_ioctl
    syscall
    xor edi, edi
    test rax, rax
    jnz .winexit
    movzx edi, word [scratch]         ; ws_row
    cmp ebx, 'winr'
    je .winexit
    movzx edi, word [scratch + 2]     ; ws_col
.winexit:
    and edi, 255
    mov eax, LNX_exit_group
    syscall

.main:
    ; 1 rsp 16-byte aligned at argc (the ABI's process entry)
    test r15, 15
    FAIL_IF nz, 1
    ; 2 argc = 3, argv[1] = "lal", argv[2] = "x", argv[3] = NULL
    cmp qword [r15], 3
    FAIL_IF ne, 2
    mov rsi, [r15 + 16]
    cmp dword [rsi], 'lal'              ; "lal" and its NUL
    FAIL_IF ne, 3
    cmp byte [rsi + 3], 0
    FAIL_IF ne, 3
    mov rsi, [r15 + 24]
    cmp word [rsi], 'x'
    FAIL_IF ne, 4
    cmp qword [r15 + 32], 0
    FAIL_IF ne, 5
    ; 6 envp: the system's default for a program started without an
    ; environment (spawned by M12's shell - Process.StageDefaultEnv):
    ; exactly "PATH=...", "HOME=...", "TMPDIR=...", then NULL
    mov rsi, [r15 + 40]
    test rsi, rsi
    FAIL_IF z, 6
    cmp dword [rsi], 'PATH'
    FAIL_IF ne, 6
    mov rsi, [r15 + 48]
    test rsi, rsi
    FAIL_IF z, 6
    cmp dword [rsi], 'HOME'
    FAIL_IF ne, 6
    mov rsi, [r15 + 56]
    test rsi, rsi
    FAIL_IF z, 6
    cmp dword [rsi], 'TMPD'
    FAIL_IF ne, 6
    cmp qword [r15 + 64], 0
    FAIL_IF ne, 6
    ; auxv: AT_PAGESZ = 4096, AT_ENTRY = _start, AT_PHDR -> our own
    ; program headers (its first entry's type is PT_PHDR or PT_LOAD), AT_RANDOM
    lea rbx, [r15 + 72]
    xor r12d, r12d                    ; bit 0 pagesz, 1 entry, 2 phdr, 3 random
.aux:
    mov rax, [rbx]
    cmp rax, AT_NULL
    je .auxdone
    mov rdx, [rbx + 8]
    cmp rax, AT_PAGESZ
    jne .a1
    cmp rdx, 4096
    jne .a1
    or r12d, 1
.a1:
    cmp rax, AT_ENTRY
    jne .a2
    lea rcx, [_start]
    cmp rdx, rcx
    jne .a2
    or r12d, 2
.a2:
    cmp rax, AT_PHDR
    jne .a3
    test rdx, rdx
    jz .a3
    mov ecx, [rdx]
    cmp ecx, 6                        ; PT_PHDR
    je .phok
    cmp ecx, 1                        ; PT_LOAD
    jne .a3
.phok:
    or r12d, 4
.a3:
    cmp rax, AT_RANDOM
    jne .a4
    mov rcx, [rdx]                    ; readable
    or rcx, [rdx + 8]
    jz .a4                            ; 16 zero bytes: not random
    or r12d, 8
.a4:
    add rbx, 16
    jmp .aux
.auxdone:
    cmp r12d, 15
    FAIL_IF ne, 7

    ; 8 TLS: arch_prctl(SET_FS), fs:[0] reads it, it survives switches
    mov edi, ARCH_SET_FS
    lea rsi, [tls]
    mov eax, LNX_arch_prctl
    syscall
    test rax, rax
    FAIL_IF nz, 8
    mov rax, [fs:0]
    mov rcx, 0x4C503634544C5321       ; "!SLT46PL"
    cmp rax, rcx
    FAIL_IF ne, 9
    mov ebx, 50
.yield:
    mov eax, LNX_sched_yield
    syscall
    dec ebx
    jnz .yield
    mov rax, [fs:0]
    mov rcx, 0x4C503634544C5321
    cmp rax, rcx
    FAIL_IF ne, 10
    mov edi, ARCH_GET_FS
    lea rsi, [scratch]
    mov eax, LNX_arch_prctl
    syscall
    lea rcx, [tls]
    cmp [scratch], rcx
    FAIL_IF ne, 11

    ; 12 brk: query, grow by 8 KB, use it
    xor edi, edi
    mov eax, LNX_brk
    syscall
    mov rbx, rax
    lea rdi, [rax + 8192]
    mov eax, LNX_brk
    syscall
    lea rcx, [rbx + 8192]
    cmp rax, rcx
    FAIL_IF ne, 12
    mov qword [rbx], 0x1234
    mov byte [rbx + 8191], 0x56
    cmp qword [rbx], 0x1234
    FAIL_IF ne, 13

    ; 14 mmap anonymous 64 KB, write the last byte, munmap
    xor edi, edi
    mov esi, 65536
    mov edx, 3                        ; PROT_READ | PROT_WRITE
    mov r10d, 0x22                    ; MAP_PRIVATE | MAP_ANONYMOUS
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    cmp rax, -4096
    FAIL_IF ae, 14
    cmp rax, -4096                    ; (the macro changed the flags)
    jae .nomap
    mov rbx, rax
    mov byte [rbx + 65535], 7
    cmp byte [rbx + 65535], 7
    FAIL_IF ne, 15
    mov rdi, rbx
    mov esi, 65536
    mov eax, LNX_munmap
    syscall
    test rax, rax
    FAIL_IF nz, 16
.nomap:

    ; 17 write(1, ...) = its length
    mov edi, 1
    lea rsi, [msg]
    mov edx, msg_len
    mov eax, LNX_write
    syscall
    cmp rax, msg_len
    FAIL_IF ne, 17

    ; 18 getpid = gettid > 0
    mov eax, LNX_getpid
    syscall
    mov rbx, rax
    mov eax, LNX_gettid
    syscall
    cmp rax, rbx
    FAIL_IF ne, 18
    test rbx, rbx
    FAIL_IF le, 18

    ; 19 clock_gettime, nanosleep 30 ms, clock_gettime: >= 25 ms passed
    mov edi, 1                        ; CLOCK_MONOTONIC
    lea rsi, [ts0]
    mov eax, LNX_clock_gettime
    syscall
    test rax, rax
    FAIL_IF nz, 19
    lea rdi, [sleep30]
    xor esi, esi
    mov eax, LNX_nanosleep
    syscall
    test rax, rax
    FAIL_IF nz, 20
    mov edi, 1
    lea rsi, [ts1]
    mov eax, LNX_clock_gettime
    syscall
    mov rax, [ts1]
    sub rax, [ts0]
    imul rax, rax, 1000000000
    add rax, [ts1 + 8]
    sub rax, [ts0 + 8]
    cmp rax, 25000000
    FAIL_IF l, 21

    ; 22 uname: sysname "M12", machine "x86_64"
    lea rdi, [uts]
    mov eax, LNX_uname
    syscall
    test rax, rax
    FAIL_IF nz, 22
    cmp dword [uts], 0x0032314D       ; "M12\0"
    FAIL_IF ne, 22
    mov eax, [uts + 260]
    cmp eax, 'x86_'
    FAIL_IF ne, 23

    ; 24 a pointer above 4 GB is EFAULT - never truncated
    mov edi, 1
    mov rsi, 0x100000000
    mov edx, 1
    mov eax, LNX_write
    syscall
    cmp rax, -14
    FAIL_IF ne, 24

    ; 25 an unknown number is ENOSYS
    mov eax, 999
    syscall
    cmp rax, -38
    FAIL_IF ne, 25

    ; 26 fstat(1): 0 and a file type in st_mode
    mov edi, 1
    lea rsi, [statbuf]
    mov eax, LNX_fstat
    syscall
    test rax, rax
    FAIL_IF nz, 26
    mov eax, [statbuf + 24]
    and eax, 0xF000
    FAIL_IF z, 27

    ; 28 ioctl(TCGETS) on a bad fd: an error, never 0
    mov edi, 77
    mov esi, 0x5401
    lea rdx, [scratch]
    mov eax, LNX_ioctl
    syscall
    test rax, rax
    FAIL_IF ns, 28

    ; 29 getrandom: 16 bytes
    lea rdi, [scratch]
    mov esi, 16
    xor edx, edx
    mov eax, LNX_getrandom
    syscall
    cmp rax, 16
    FAIL_IF ne, 29

    ; 30 fork; the child execve's this program with argv "child" (8-byte
    ; pointers) and exits 42; wait4 gives the parent that status
    mov eax, LNX_fork
    syscall
    test rax, rax
    FAIL_IF s, 30
    test rax, rax
    js .nofork
    jnz .parent
    lea rdi, [path]
    lea rsi, [childargv]
    xor edx, edx
    mov eax, LNX_execve
    syscall
    mov edi, 99                       ; execve failed
    mov eax, LNX_exit_group
    syscall
.parent:
    mov rbx, rax
    mov rdi, rax
    lea rsi, [wstatus]
    xor edx, edx
    xor r10d, r10d
    mov eax, LNX_wait4
    syscall
    cmp rax, rbx
    FAIL_IF ne, 31
    cmp dword [wstatus], 42 << 8      ; WIFEXITED, WEXITSTATUS = 42
    FAIL_IF ne, 32
    cmp dword [wstatus], 42 << 8
    je .statusok
    ; diagnostic: "lal: wait4 status=XXXXXXXX" (hex)
    mov eax, [wstatus]
    lea rdi, [hexout + 8]
    mov ecx, 8
.hex:
    dec rdi
    mov edx, eax
    and edx, 15
    movzx edx, byte [hexdig + rdx]
    mov [rdi], dl
    shr eax, 4
    dec ecx
    jnz .hex
    mov edi, 1
    lea rsi, [statmsg]
    mov edx, statmsg_len
    mov eax, LNX_write
    syscall
.statusok:
.nofork:

    ; r12-r15 kept across all of it (r15 still the initial stack)
    cmp qword [r15], 3
    FAIL_IF ne, 33

    mov edi, r13d
    mov eax, LNX_exit_group
    syscall
    hlt

; ============================================================
; "high" (steps 4.8-4.10): checks 40-88, everything the calls read or write in a
; page above 128 GB - r12 = HI throughout, r13d = the first failed check
; ============================================================
.high:
    mov r12, HI
    ; 40 mmap(HI, HI_LEN, RW, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED) = HI
    ; (nothing else can run without it: exit 40 at once)
    mov rdi, r12
    mov esi, HI_LEN
    mov edx, 3
    mov r10d, 0x32
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    cmp rax, r12
    je .h40
    mov edi, 40
    jmp .hexit
.h40:
    ; 41 write(1, HI, n): the message copied up there
    lea rsi, [himsg]
    mov rdi, r12
    mov ecx, himsg_len
    rep movsb
    mov edi, 1
    mov rsi, r12
    mov edx, himsg_len
    mov eax, LNX_write
    syscall
    cmp rax, himsg_len
    FAIL_IF ne, 41
    ; 42 open(HI + 0x100 = "BIN/LALT.ELF", O_RDONLY)
    lea rsi, [path]
    lea rdi, [r12 + 0x100]
    mov ecx, 13
    rep movsb
    lea rdi, [r12 + 0x100]
    xor esi, esi
    xor edx, edx
    mov eax, LNX_open
    syscall
    mov rbx, rax
    test rax, rax
    FAIL_IF s, 42
    js .hnofile
    ; 43 read(fd, HI + 0x1000, 64) = 64, the ELF magic
    mov rdi, rbx
    lea rsi, [r12 + 0x1000]
    mov edx, 64
    mov eax, LNX_read
    syscall
    cmp rax, 64
    FAIL_IF ne, 43
    cmp dword [r12 + 0x1000], 0x464C457F
    FAIL_IF ne, 43
    ; 44 fstat(fd, HI + 0x2000) = 0, st_size > 0
    mov rdi, rbx
    lea rsi, [r12 + 0x2000]
    mov eax, LNX_fstat
    syscall
    test rax, rax
    FAIL_IF nz, 44
    cmp qword [r12 + 0x2000 + 48], 0
    FAIL_IF le, 44
    ; 45 pread64(fd, HI + 0x3000, 4, 0) = 4, the ELF magic
    mov rdi, rbx
    lea rsi, [r12 + 0x3000]
    mov edx, 4
    xor r10d, r10d
    mov eax, LNX_pread64
    syscall
    cmp rax, 4
    FAIL_IF ne, 45
    cmp dword [r12 + 0x3000], 0x464C457F
    FAIL_IF ne, 45
    ; 46 close
    mov rdi, rbx
    mov eax, LNX_close
    syscall
    test rax, rax
    FAIL_IF nz, 46
.hnofile:
    ; 47 clock_gettime(CLOCK_MONOTONIC, HI + 0x4000) = 0, not all zero
    mov edi, 1
    lea rsi, [r12 + 0x4000]
    mov eax, LNX_clock_gettime
    syscall
    test rax, rax
    FAIL_IF nz, 47
    mov rax, [r12 + 0x4000]
    or rax, [r12 + 0x4008]
    FAIL_IF z, 47
    ; 48 uname(HI + 0x5000) = 0, sysname "M12"
    lea rdi, [r12 + 0x5000]
    mov eax, LNX_uname
    syscall
    test rax, rax
    FAIL_IF nz, 48
    cmp dword [r12 + 0x5000], 0x0032314D
    FAIL_IF ne, 48
    ; 49 nanosleep(HI + 0x4800 = { 0, 1 ms }, NULL) = 0
    mov qword [r12 + 0x4800], 0
    mov qword [r12 + 0x4808], 1000000
    lea rdi, [r12 + 0x4800]
    xor esi, esi
    mov eax, LNX_nanosleep
    syscall
    test rax, rax
    FAIL_IF nz, 49
    ; 50 pipe2(HI + 0x6000): 4 bytes from HI through it into HI + 0x6100
    lea rdi, [r12 + 0x6000]
    xor esi, esi
    mov eax, LNX_pipe2
    syscall
    test rax, rax
    FAIL_IF nz, 50
    jnz .hnopipe
    mov edi, [r12 + 0x6004]
    mov rsi, r12
    mov edx, 4
    mov eax, LNX_write
    syscall
    cmp rax, 4
    FAIL_IF ne, 50
    mov edi, [r12 + 0x6000]
    lea rsi, [r12 + 0x6100]
    mov edx, 4
    mov eax, LNX_read
    syscall
    cmp rax, 4
    FAIL_IF ne, 50
    mov eax, [r12]
    cmp eax, [r12 + 0x6100]
    FAIL_IF ne, 50
    mov edi, [r12 + 0x6000]
    mov eax, LNX_close
    syscall
    mov edi, [r12 + 0x6004]
    mov eax, LNX_close
    syscall
.hnopipe:
    ; 51 writev(1, HI + 0x6200 = { HI, n }, 1) = n
    mov [r12 + 0x6200], r12
    mov qword [r12 + 0x6208], himsg_len
    mov edi, 1
    lea rsi, [r12 + 0x6200]
    mov edx, 1
    mov eax, LNX_writev
    syscall
    cmp rax, himsg_len
    FAIL_IF ne, 51
    ; 52 getcwd(HI + 0x7000, 256) > 0, an absolute path
    lea rdi, [r12 + 0x7000]
    mov esi, 256
    mov eax, LNX_getcwd
    syscall
    test rax, rax
    FAIL_IF le, 52
    cmp byte [r12 + 0x7000], '/'
    FAIL_IF ne, 52
    ; 53 getrandom(HI + 0x7800, 16, 0) = 16
    lea rdi, [r12 + 0x7800]
    mov esi, 16
    xor edx, edx
    mov eax, LNX_getrandom
    syscall
    cmp rax, 16
    FAIL_IF ne, 53
    ; 54 futex on HI + 0x7900 (0): FUTEX_WAKE = 0 woken, FUTEX_WAIT for 5 = EAGAIN
    lea rdi, [r12 + 0x7900]
    mov esi, 1
    mov edx, 1
    xor r10d, r10d
    mov eax, LNX_futex
    syscall
    test rax, rax
    FAIL_IF nz, 54
    lea rdi, [r12 + 0x7900]
    xor esi, esi
    mov edx, 5
    xor r10d, r10d
    mov eax, LNX_futex
    syscall
    cmp rax, -11
    FAIL_IF ne, 54
    ; 55 rt_sigprocmask(SIG_BLOCK, HI + 0x8000 = {}, HI + 0x8008, 8) = 0
    mov qword [r12 + 0x8000], 0
    xor edi, edi
    lea rsi, [r12 + 0x8000]
    lea rdx, [r12 + 0x8008]
    mov r10d, 8
    mov eax, LNX_rt_sigprocmask
    syscall
    test rax, rax
    FAIL_IF nz, 55
    ; 56-57 SIGUSR1 while rsp is in the high page: the handler's frame is
    ; built there (rt_sigaction's act and oldact up there too) and
    ; rt_sigreturn comes back to it
    lea rax, [hhandler]
    mov [r12 + 0x8100], rax
    mov qword [r12 + 0x8108], 0x04000004        ; SA_RESTORER | SA_SIGINFO
    lea rax, [hrestorer]
    mov [r12 + 0x8110], rax
    mov qword [r12 + 0x8118], 0
    mov edi, 10
    lea rsi, [r12 + 0x8100]
    lea rdx, [r12 + 0x8200]
    mov r10d, 8
    mov eax, LNX_rt_sigaction
    syscall
    test rax, rax
    FAIL_IF nz, 56
    mov dword [sigflag], 0
    mov r14, rsp
    lea rsp, [r12 + 0xF000]
    mov eax, LNX_getpid
    syscall
    mov rdi, rax
    mov esi, 10
    mov eax, LNX_kill
    syscall
    mov rbx, rsp                                  ; rsp back as it was (sigreturn)
    mov rsp, r14
    cmp dword [sigflag], 1
    FAIL_IF ne, 56
    lea rax, [r12 + 0xF000]
    cmp rbx, rax
    FAIL_IF ne, 57
    mov rax, [sigrsp]
    cmp rax, r12
    FAIL_IF b, 57
    lea rcx, [r12 + 0xF000]
    cmp rax, rcx
    FAIL_IF ae, 57
    ; 58-59 SIGUSR2 on an alternate stack in the high page (sigaltstack's ss
    ; and old_ss up there too), SA_ONSTACK
    lea rax, [r12 + 0xA000]
    mov [r12 + 0x8300], rax
    mov qword [r12 + 0x8308], 0
    mov qword [r12 + 0x8310], 0x4000
    lea rdi, [r12 + 0x8300]
    lea rsi, [r12 + 0x8400]
    mov eax, LNX_sigaltstack
    syscall
    test rax, rax
    FAIL_IF nz, 58
    mov qword [r12 + 0x8108], 0x0C000004        ; SA_ONSTACK | SA_RESTORER | SA_SIGINFO
    mov edi, 12
    lea rsi, [r12 + 0x8100]
    xor edx, edx
    mov r10d, 8
    mov eax, LNX_rt_sigaction
    syscall
    test rax, rax
    FAIL_IF nz, 58
    mov dword [sigflag], 0
    mov eax, LNX_getpid
    syscall
    mov rdi, rax
    mov esi, 12
    mov eax, LNX_kill
    syscall
    cmp dword [sigflag], 1
    FAIL_IF ne, 59
    mov rax, [sigrsp]
    lea rcx, [r12 + 0xA000]
    cmp rax, rcx
    FAIL_IF b, 59
    lea rcx, [r12 + 0xE000]
    cmp rax, rcx
    FAIL_IF ae, 59
    ; 60 fork + wait4(child, HI + 0x9000, 0, HI + 0x9100): status 42 << 8
    mov eax, LNX_fork
    syscall
    test rax, rax
    jnz .hparent
    mov edi, 42
    mov eax, LNX_exit_group
    syscall
.hparent:
    mov rbx, rax
    test rax, rax
    FAIL_IF s, 60
    js .hnofork
    mov rdi, rbx
    lea rsi, [r12 + 0x9000]
    xor edx, edx
    lea r10, [r12 + 0x9100]
    mov eax, LNX_wait4
    syscall
    cmp rax, rbx
    FAIL_IF ne, 60
    cmp dword [r12 + 0x9000], 42 << 8
    FAIL_IF ne, 60
.hnofork:
    ; ---- step 4.9: what the VFS server gets in its record's 8-byte fields ----
    ; 67 poll(HI + 0x6300 = { fd 1, POLLOUT }, 1, 0) = 1, revents POLLOUT
    mov dword [r12 + 0x6300], 1
    mov dword [r12 + 0x6304], 4
    lea rdi, [r12 + 0x6300]
    mov esi, 1
    xor edx, edx
    mov eax, LNX_poll
    syscall
    cmp rax, 1
    FAIL_IF ne, 67
    test word [r12 + 0x6306], 4
    FAIL_IF z, 67
    ; 68 select(2, NULL, HI + 0x6400 = { fd 1 }, NULL, HI + 0x6410 = { 0, 0 })
    ; = 1, the write set keeps fd 1 (the write set travels in VR_OTHER)
    mov qword [r12 + 0x6400], 2
    mov qword [r12 + 0x6410], 0
    mov qword [r12 + 0x6418], 0
    mov edi, 2
    xor esi, esi
    lea rdx, [r12 + 0x6400]
    xor r10d, r10d
    lea r8, [r12 + 0x6410]
    mov eax, LNX_select
    syscall
    cmp rax, 1
    FAIL_IF ne, 68
    cmp qword [r12 + 0x6400], 2
    FAIL_IF ne, 68
    ; 69 socket(AF_INET, SOCK_DGRAM, 0)
    mov edi, 2
    mov esi, 2
    xor edx, edx
    mov eax, LNX_socket
    syscall
    mov rbx, rax
    test rax, rax
    FAIL_IF s, 69
    js .hnosock
    ; 70 bind(fd, HI + 0x6500 = 127.0.0.1 port 0, 16) = 0
    mov dword [r12 + 0x6500], 2                   ; AF_INET, port 0
    mov dword [r12 + 0x6504], 0x0100007F          ; 127.0.0.1
    mov qword [r12 + 0x6508], 0
    mov rdi, rbx
    lea rsi, [r12 + 0x6500]
    mov edx, 16
    mov eax, LNX_bind
    syscall
    test rax, rax
    FAIL_IF nz, 70
    ; 71 getsockname(fd, HI + 0x6520, HI + 0x6540 = 16) = 0: a port, len 16
    mov dword [r12 + 0x6540], 16
    mov rdi, rbx
    lea rsi, [r12 + 0x6520]
    lea rdx, [r12 + 0x6540]
    mov eax, LNX_getsockname
    syscall
    test rax, rax
    FAIL_IF nz, 71
    cmp word [r12 + 0x6522], 0
    FAIL_IF e, 71
    cmp dword [r12 + 0x6540], 16
    FAIL_IF ne, 71
    mov dword [r12 + 0x6524], 0x0100007F          ; to itself on 127.0.0.1
    ; 72 sendto(fd, HI, 8, 0, HI + 0x6520, 16) = 8
    mov rdi, rbx
    mov rsi, r12
    mov edx, 8
    xor r10d, r10d
    lea r8, [r12 + 0x6520]
    mov r9d, 16
    mov eax, LNX_sendto
    syscall
    cmp rax, 8
    FAIL_IF ne, 72
    ; 73 poll(HI + 0x6310 = { fd, POLLIN }, 1, 5 s) = 1 (a lost datagram
    ; fails, never hangs), then recvfrom(fd, HI + 0x6600, 64, 0, HI + 0x6580,
    ; HI + 0x65A0 = 16) = 8, the bytes and the sender (its own port)
    mov [r12 + 0x6310], ebx
    mov dword [r12 + 0x6314], 1
    lea rdi, [r12 + 0x6310]
    mov esi, 1
    mov edx, 5000
    mov eax, LNX_poll
    syscall
    cmp rax, 1
    FAIL_IF ne, 73
    cmp rax, 1
    jne .hsockclose                               ; nothing came: never block in recvfrom
    mov dword [r12 + 0x65A0], 16
    mov rdi, rbx
    lea rsi, [r12 + 0x6600]
    mov edx, 64
    xor r10d, r10d
    lea r8, [r12 + 0x6580]
    lea r9, [r12 + 0x65A0]
    mov eax, LNX_recvfrom
    syscall
    cmp rax, 8
    FAIL_IF ne, 73
    mov rax, [r12]
    cmp rax, [r12 + 0x6600]
    FAIL_IF ne, 73
    mov ax, [r12 + 0x6582]
    cmp ax, [r12 + 0x6522]
    FAIL_IF ne, 73
    ; 74 sendmsg(fd, HI + 0x6700, 0) / recvmsg(fd, HI + 0x6800, 0): the msghdrs,
    ; their names and iovecs, the bytes - all up there
    lea rax, [r12 + 0x6520]
    mov [r12 + 0x6700], rax                       ; msg_name
    mov qword [r12 + 0x6708], 16                  ; msg_namelen
    lea rax, [r12 + 0x6740]
    mov [r12 + 0x6710], rax                       ; msg_iov
    mov qword [r12 + 0x6718], 1                   ; msg_iovlen
    mov qword [r12 + 0x6720], 0                   ; msg_control
    mov qword [r12 + 0x6728], 0                   ; msg_controllen
    mov qword [r12 + 0x6730], 0                   ; msg_flags
    mov [r12 + 0x6740], r12                       ; iov_base = HI
    mov qword [r12 + 0x6748], 8
    mov rdi, rbx
    lea rsi, [r12 + 0x6700]
    xor edx, edx
    mov eax, LNX_sendmsg
    syscall
    cmp rax, 8
    FAIL_IF ne, 74
    mov [r12 + 0x6310], ebx
    mov dword [r12 + 0x6314], 1
    lea rdi, [r12 + 0x6310]
    mov esi, 1
    mov edx, 5000
    mov eax, LNX_poll
    syscall
    cmp rax, 1
    FAIL_IF ne, 74
    cmp rax, 1
    jne .hsockclose
    lea rax, [r12 + 0x6880]
    mov [r12 + 0x6800], rax
    mov qword [r12 + 0x6808], 16
    lea rax, [r12 + 0x68C0]
    mov [r12 + 0x6810], rax
    mov qword [r12 + 0x6818], 1
    mov qword [r12 + 0x6820], 0
    mov qword [r12 + 0x6828], 0
    mov qword [r12 + 0x6830], 0
    lea rax, [r12 + 0x6900]
    mov [r12 + 0x68C0], rax
    mov qword [r12 + 0x68C8], 64
    mov rdi, rbx
    lea rsi, [r12 + 0x6800]
    xor edx, edx
    mov eax, LNX_recvmsg
    syscall
    cmp rax, 8
    FAIL_IF ne, 74
    mov rax, [r12]
    cmp rax, [r12 + 0x6900]
    FAIL_IF ne, 74
    mov ax, [r12 + 0x6882]
    cmp ax, [r12 + 0x6522]
    FAIL_IF ne, 74
    ; 75 close
.hsockclose:
    mov rdi, rbx
    mov eax, LNX_close
    syscall
    test rax, rax
    FAIL_IF nz, 75
.hnosock:
    ; 61 madvise(HI + 0x7000, 4096, MADV_DONTNEED) = 0, the page reads zero
    lea rdi, [r12 + 0x7000]
    mov esi, 4096
    mov edx, 4
    mov eax, LNX_madvise
    syscall
    test rax, rax
    FAIL_IF nz, 61
    cmp byte [r12 + 0x7000], 0
    FAIL_IF ne, 61
    ; 62 msync(HI, 4096, MS_ASYNC) = 0
    mov rdi, r12
    mov esi, 4096
    mov edx, 1
    mov eax, LNX_msync
    syscall
    test rax, rax
    FAIL_IF nz, 62
    ; 63 mprotect(HI + 0xF000, 4096, PROT_READ) = 0
    lea rdi, [r12 + 0xF000]
    mov esi, 4096
    mov edx, 1
    mov eax, LNX_mprotect
    syscall
    test rax, rax
    FAIL_IF nz, 63
    ; 64 an unmapped address inside the window: EFAULT
    mov edi, 1
    mov rsi, 0x2F00000000
    mov edx, 1
    mov eax, LNX_write
    syscall
    cmp rax, -14
    FAIL_IF ne, 64
    ; 65 past the window's end (HI's window + 64 GB): EFAULT
    mov edi, 1
    mov rsi, 0x3000000000
    mov edx, 1
    mov eax, LNX_write
    syscall
    cmp rax, -14
    FAIL_IF ne, 65
    ; 66 munmap(HI, HI_LEN) = 0, then write from it: EFAULT
    mov rdi, r12
    mov esi, HI_LEN
    mov eax, LNX_munmap
    syscall
    test rax, rax
    FAIL_IF nz, 66
    mov edi, 1
    mov rsi, r12
    mov edx, 1
    mov eax, LNX_write
    syscall
    cmp rax, -14
    FAIL_IF ne, 66
    ; ---- step 4.10: mmap without an address is above 128 GB ----
    ; 76 mmap(NULL, 4096, RW, MAP_PRIVATE | MAP_ANONYMOUS) in the high window
    xor edi, edi
    mov esi, 4096
    mov edx, 3
    mov r10d, 0x22
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    mov r14, rax
    mov rcx, 0x2000000000
    cmp rax, rcx
    jb .hmap76
    mov rcx, 0x3000000000
    cmp rax, rcx
    jb .hmap76ok
.hmap76:
    test r13d, r13d
    jnz .hmapdone
    mov r13d, 76
    jmp .hmapdone
.hmap76ok:
    ; 77 a handler's code up there: mov rax, sigflag / mov dword [rax], 7 /
    ; ret, written, then mprotect(PROT_READ | PROT_EXEC) = 0
    mov word [r14], 0xB848
    lea rax, [sigflag]
    mov [r14 + 2], rax
    mov dword [r14 + 10], 0x000700C7
    mov word [r14 + 14], 0
    mov byte [r14 + 16], 0xC3
    mov rdi, r14
    mov esi, 4096
    mov edx, 5
    mov eax, LNX_mprotect
    syscall
    test rax, rax
    FAIL_IF nz, 77
    ; 78 rt_sigaction(SIGUSR2, { that handler, SA_RESTORER, hrestorer }) = 0
    sub rsp, 32
    mov [rsp], r14
    mov qword [rsp + 8], 0x04000000
    lea rax, [hrestorer]
    mov [rsp + 16], rax
    mov qword [rsp + 24], 0
    mov edi, 12
    mov rsi, rsp
    xor edx, edx
    mov r10d, 8
    mov eax, LNX_rt_sigaction
    syscall
    add rsp, 32
    test rax, rax
    FAIL_IF nz, 78
    ; 79 kill(self, SIGUSR2): the handler above 128 GB ran (sigflag 7)
    mov dword [sigflag], 0
    mov eax, LNX_getpid
    syscall
    mov rdi, rax
    mov esi, 12
    mov eax, LNX_kill
    syscall
    cmp dword [sigflag], 7
    FAIL_IF ne, 79
    ; 80 MAP_32BIT (0x40): the low window, below 2 GB
    xor edi, edi
    mov esi, 4096
    mov edx, 3
    mov r10d, 0x62
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    test rax, rax
    FAIL_IF le, 80
    mov rcx, 0x80000000
    cmp rax, rcx
    FAIL_IF ae, 80
    ; 81 a private file mapping without an address: above 128 GB, the
    ; file's bytes (ELF magic) - filled by the VFS server's read there
    lea rdi, [path]
    xor esi, esi
    mov eax, LNX_open
    syscall
    mov rbx, rax
    test rax, rax
    FAIL_IF s, 81
    js .hmapdone
    xor edi, edi
    mov esi, 4096
    mov edx, 1
    mov r10d, 2
    mov r8, rbx
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    mov r14, rax
    mov rdi, rbx
    mov eax, LNX_close
    syscall
    mov rcx, 0x2000000000
    cmp r14, rcx
    FAIL_IF b, 81
    mov rcx, 0x3000000000
    cmp r14, rcx
    FAIL_IF ae, 81
    jae .hmapdone
    cmp dword [r14], 0x464C457F
    FAIL_IF ne, 81
    ; 82-84 the stat buffers in a page mmapped above 128 GB
    xor edi, edi
    mov esi, 4096
    mov edx, 3
    mov r10d, 0x22
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    mov r14, rax
    mov rcx, 0x2000000000
    cmp rax, rcx
    FAIL_IF b, 82
    jb .hmapdone
    ; 82 newfstatat(open("BIN", O_DIRECTORY), "LALT.ELF", buf, 0) = 0, st_size > 0
    lea rdi, [bindir]
    mov esi, 0x10000
    mov eax, LNX_open
    syscall
    mov rbx, rax
    test rax, rax
    FAIL_IF s, 82
    js .hmapdone
    mov rdi, rbx
    lea rsi, [binname]
    mov rdx, r14
    xor r10d, r10d
    mov eax, LNX_newfstatat
    syscall
    test rax, rax
    FAIL_IF nz, 82
    cmp qword [r14 + 48], 0
    FAIL_IF le, 82
    ; 83 newfstatat(AT_FDCWD, "", buf + 0x100, AT_EMPTY_PATH) = 0: a directory
    mov rdi, -100
    lea rsi, [emptystr]
    lea rdx, [r14 + 0x100]
    mov r10d, 0x1000
    mov eax, LNX_newfstatat
    syscall
    test rax, rax
    FAIL_IF nz, 83
    test dword [r14 + 0x100 + 24], 0x4000
    FAIL_IF z, 83
    ; 84 fstatfs(dirfd, buf + 0x200) and statfs("BIN", buf + 0x300) = 0, f_bsize > 0
    mov rdi, rbx
    lea rsi, [r14 + 0x200]
    mov eax, LNX_fstatfs
    syscall
    test rax, rax
    FAIL_IF nz, 84
    cmp qword [r14 + 0x208], 0
    FAIL_IF le, 84
    lea rdi, [bindir]
    lea rsi, [r14 + 0x300]
    mov eax, LNX_statfs
    syscall
    test rax, rax
    FAIL_IF nz, 84
    cmp qword [r14 + 0x308], 0
    FAIL_IF le, 84
    ; 85-88 the path in that page too, beside its buffer: the calls that take
    ; both (82-84's paths are the image's, low - they passed while the kernel
    ; refused a path up there with EFAULT). Each one's result is printed
    ; too: the exit status is the first failure only
    mov dword [r14 + 0x800], 'BIN'                    ; + NUL
    mov rax, 'LALT.ELF'
    mov [r14 + 0x810], rax                            ; the page is zero: NUL
    mov rax, 'BIN/LALT'
    mov [r14 + 0x820], rax
    mov dword [r14 + 0x828], '.ELF'
    ; 85 statfs("BIN", buf + 0x400) = 0, f_bsize > 0
    lea rdi, [r14 + 0x800]
    lea rsi, [r14 + 0x400]
    mov eax, LNX_statfs
    syscall
    test rax, rax
    FAIL_P nz, 85
    cmp qword [r14 + 0x408], 0
    FAIL_P le, 85
    ; 86 newfstatat(dirfd, "LALT.ELF", buf + 0x500, 0) = 0, st_size > 0
    mov rdi, rbx
    lea rsi, [r14 + 0x810]
    lea rdx, [r14 + 0x500]
    xor r10d, r10d
    mov eax, LNX_newfstatat
    syscall
    test rax, rax
    FAIL_P nz, 86
    cmp qword [r14 + 0x500 + 48], 0
    FAIL_P le, 86
    ; 87 newfstatat(AT_FDCWD, "", buf + 0x600, AT_EMPTY_PATH) = 0: a directory
    mov rdi, -100
    lea rsi, [r14 + 0x840]
    lea rdx, [r14 + 0x600]
    mov r10d, 0x1000
    mov eax, LNX_newfstatat
    syscall
    test rax, rax
    FAIL_P nz, 87
    test dword [r14 + 0x600 + 24], 0x4000
    FAIL_P z, 87
    ; 88 newfstatat(AT_FDCWD, "BIN/LALT.ELF", buf + 0x700, 0) = 0, st_size > 0
    mov rdi, -100
    lea rsi, [r14 + 0x820]
    lea rdx, [r14 + 0x700]
    xor r10d, r10d
    mov eax, LNX_newfstatat
    syscall
    test rax, rax
    FAIL_P nz, 88
    cmp qword [r14 + 0x700 + 48], 0
    FAIL_P le, 88
    ; 89 mmap(the GC range's top page, RW, PRIVATE | ANON | MAP_FIXED) =
    ; -ENOMEM: the C# runtime's heap range is no Linux program's (VMA
    ; GcReserveStart)
    mov rdi, 0x2800000000 + 0x7000000 - 4096          ; USER_GC_HEAP_BASE + USER_GC_HEAP_MAX - 4096
    mov esi, 4096
    mov edx, 3
    mov r10d, 0x32
    mov r8, -1
    xor r9d, r9d
    mov eax, LNX_mmap
    syscall
    cmp rax, -12
    FAIL_P ne, 89
    ; 90 munmap of the GC range's first heap page = -EPERM: the range's pages
    ; are no program's to unmap, through this door either (VMA.Munmap;
    ; Linux would say 0 for an unmapped range)
    mov rdi, 0x2800000000                               ; USER_GC_HEAP_BASE
    mov esi, 4096
    mov eax, LNX_munmap
    syscall
    cmp rax, -1
    FAIL_P ne, 90
    mov edi, 1
    lea rsi, [hipmsg]
    mov edx, hipmsg_len
    mov eax, LNX_write
    syscall
    mov rdi, rbx
    mov eax, LNX_close
    syscall
.hmapdone:
    mov edi, r13d
.hexit:
    mov eax, LNX_exit_group
    syscall
    hlt

; SIGUSR1 / SIGUSR2 (SA_SIGINFO): note the frame's rsp, back through the restorer
hhandler:
    mov [sigrsp], rsp
    mov dword [sigflag], 1
    ret
hrestorer:
    mov eax, LNX_rt_sigreturn
    syscall
    hlt

section .rodata
himsg: db "lal: a buffer above 128 GB", 10
himsg_len equ $ - himsg
msg: db "lal: syscall instruction, Linux numbers, SysV stack", 10
msg_len equ $ - msg
path: db "BIN/LALT.ELF", 0
bindir: db "BIN", 0
binname: db "LALT.ELF", 0
emptystr: db 0
arg0: db "BIN/LALT.ELF", 0
argchild: db "child", 0
align 8
sleep30: dq 0, 30000000

hexdig: db "0123456789abcdef"

section .data
statmsg: db "lal: wait4 status="
hexout: db "00000000", 10
statmsg_len equ $ - statmsg
hipmsg: db "lal: paths above 128 GB, checks 85-88, the GC range 89-90: "
.r: db "PPPPPP", 10
hipmsg_len equ $ - hipmsg
align 8
childargv: dq arg0, argchild, 0
tls: dq 0x4C503634544C5321

section .bss
alignb 16
scratch: resq 4
ts0: resq 2
ts1: resq 2
wstatus: resd 2
uts: resb 390
alignb 8
statbuf: resb 144
sigrsp: resq 1                        ; "high": the handler's rsp
sigflag: resd 1                       ; "high": the handler ran
