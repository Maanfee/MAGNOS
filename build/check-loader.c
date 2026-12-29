/* The firmware of build/check-loader.sh: runs the EFI loader's own object code
 * as a Linux process, called and answered with gcc's Microsoft x64 convention
 * (ms_abi). It holds the loader to that convention in both directions:
 *   - at every firmware call: rsp 16-byte aligned, the direction flag clear, the
 *     arguments in place; the 32 bytes of shadow space and every register a
 *     callee may change are overwritten;
 *   - after efi_main: every register a callee must keep is as it was.
 * and to the kernel's entry contract: eax the Multiboot2 magic, rbx the boot
 * information, interrupts off. `cli` and `mov rax, cr4` fault in a process:
 * the signal handler does them. */
#define _GNU_SOURCE
#include <setjmp.h>
#include <signal.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <ucontext.h>
#include <unistd.h>

typedef unsigned long u64; typedef unsigned int u32; typedef unsigned short u16; typedef unsigned char u8;
#define USED __attribute__((used))
#define EFI USED __attribute__((ms_abi))
#define ERR(n) (0x8000000000000000UL | (n))

static const char *fail_at = "";          /* the firmware function that fails, or the file that is missing */
static int calls, bad, cli_done;
static char screen[8192];
static u64 next_page = 0x7FFFF000;
static jmp_buf back;

static void wrong(const char *f, ...) { va_list a; va_start(a, f); printf("  WRONG: "); vprintf(f, a); printf("\n"); va_end(a); bad = 1; }

static void *at(u64 a, u64 size) {
    void *p = mmap((void *)a, size, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0);
    if (p != (void *)a) { perror("mmap"); exit(2); }
    return p;
}

/* ---- the firmware's functions (the stubs below call them) */
static const char *config = "kernel /BOOT/K.BIN root=$bootvol x=1\nmodule /BOOT/A.ELF\nmodule /BOOT/B.ELF\n";
static u8 kernel[4096 + 64];
struct file { const char *name; const void *data; u64 size; u64 t[16]; };
static struct file files[4];
static u64 root[16], block_io[8], loaded[16], fs[2], con[2], bs[64];
static u32 media[8];

EFI static u64 f_watchdog(void) { return 0; }
EFI static u64 f_stall(u64 us) { if (us != 10000000) wrong("Stall(%lu)", us); return 0; }
EFI static u64 f_print(u64 *self, u16 *s) {
    if (self != con) wrong("OutputString: this");
    size_t n = strlen(screen);
    for (; *s && n < sizeof screen - 1; s++) if (*s != '\r') screen[n++] = (char)*s;
    screen[n] = 0; return 0;
}
EFI static u64 f_handle(u64 h, u8 *guid, void **out) {
    *out = guid[0] == 0xA1 ? (void *)loaded : guid[0] == 0x22 ? (void *)fs : (void *)block_io;
    if (h != (guid[0] == 0xA1 ? 0x1111UL : 0x2222UL)) wrong("HandleProtocol: handle %lx", h);
    return 0;
}
EFI static u64 f_volume(u64 *self, u64 **out) {
    if (self != fs) wrong("OpenVolume: this");
    if (!strcmp(fail_at, "OpenVolume")) return ERR(7);
    *out = root; return 0;
}
EFI static u64 f_open(u64 *self, u64 **out, u16 *name, u64 mode, u64 attributes) {
    char n[64]; int i = 0;
    for (; name[i] && i < 63; i++) n[i] = name[i] == '\\' ? '/' : (char)name[i];
    n[i] = 0;
    if (self != root || mode != 1 || attributes != 0) wrong("Open(%s): mode %lx, attributes %lx", n, mode, attributes);
    for (i = 0; i < 4; i++) if (!strcmp(files[i].name, n) && strcmp(fail_at, n)) { *out = files[i].t; return 0; }
    return ERR(14);
}
static struct file *of(u64 *self) { for (int i = 0; i < 4; i++) if (files[i].t == self) return &files[i]; wrong("a file: this"); return files; }
EFI static u64 f_close(u64 *self) { of(self); return 0; }
EFI static u64 f_info(u64 *self, u8 *guid, u64 *size, u8 *buf) {
    if (*size != 512 || guid[0] != 0x92) wrong("GetInfo: size %lu", *size);
    memset(buf, 0, 80); *(u64 *)(buf + 8) = of(self)->size; return 0;
}
EFI static u64 f_read(u64 *self, u64 *size, u8 *buf) {
    struct file *f = of(self);
    if (*size != f->size) wrong("Read: size %lu", *size);
    memcpy(buf, f->data, f->size); return 0;
}
EFI static u64 f_block(u64 *self, u32 id, u64 lba, u64 size, u8 *buf) {      /* five arguments that are not 0 */
    if (self != block_io || id != 7 || lba != 0 || size != 512 || (u64)buf != next_page) { wrong("ReadBlocks(%u, %lu, %lu, %p)", id, lba, size, buf); return ERR(2); }
    memset(buf, 0, 512); memcpy(buf + 82, "FAT32   ", 8); *(u32 *)(buf + 67) = 0xA5C31234; buf[510] = 0x55; buf[511] = 0xAA; return 0;
}
EFI static u64 f_alloc(u32 type, u32 memory, u64 pages, u64 *where) {
    if (type == 2) { if (memory != 1) wrong("the kernel's memory type %u", memory); at(*where, pages * 4096); return 0; }
    if (type != 1 || memory != 2 || pages == 0 || pages > 1024) wrong("AllocatePages(%u, %u, %lu)", type, memory, pages);
    next_page -= pages * 4096;
    if (next_page > *where) wrong("AllocatePages: limit %lx", *where);
    *where = next_page; at(next_page, pages * 4096); return 0;
}
EFI static u64 f_free(u64 a, u64 pages) { if (munmap((void *)a, pages * 4096)) wrong("FreePages(%lx, %lu)", a, pages); return 0; }
EFI static u64 f_none(void) { return ERR(14); }
EFI static u64 f_map(u64 *size, u64 *map, u64 *key, u64 *each, u32 *version) {
    *each = 48; *version = 1; *key = 0x5150;
    if (*size < 96) { *size = 96; return ERR(5); }
    memset(map, 0, 96); *size = 96;
    ((u32 *)map)[0] = 7; map[3] = 0x100; map[6 + 1] = 0x100000; map[6 + 3] = 0x8000; ((u32 *)map)[12] = 7;
    return 0;
}
EFI static u64 f_exit(u64 image, u64 key) {
    static int n;
    if (image != 0x1111 || key != 0x5150) wrong("ExitBootServices(%lx, %lx)", image, key);
    return n++ == 0 ? ERR(2) : 0;                                             /* a stale key first */
}

/* ---- the border: a stub per function; r11 its C function */
USED static void unaligned(void) { wrong("firmware call %d: rsp is not 16-byte aligned", calls); }
USED static void direction(void) { wrong("firmware call %d: the direction flag is set", calls); }
#define STUB(f) __attribute__((ms_abi)) u64 s_##f(void); asm(".text\ns_" #f ":\n lea " #f "(%rip), %r11\n jmp border\n");
asm(".text\nborder:\n"
    " push %rbp\n mov %rsp, %rbp\n and $-16, %rsp\n sub $80, %rsp\n"
    " mov %rcx, 48(%rsp)\n mov %rdx, 56(%rsp)\n mov %r8, 64(%rsp)\n mov %r9, 72(%rsp)\n mov %r11, 40(%rsp)\n"
    " incl calls(%rip)\n"
    " push %rsi\n push %rdi\n pushfq\n pop %rax\n cld\n test $0x400, %eax\n jz 1f\n call direction\n1:\n"
    " test $15, %bpl\n jz 2f\n call unaligned\n2:\n pop %rdi\n pop %rsi\n"
    " mov 48(%rsp), %rcx\n mov 56(%rsp), %rdx\n mov 64(%rsp), %r8\n mov 72(%rsp), %r9\n mov 40(%rsp), %r11\n"
    " mov $0x5AD0E5AD0E5AD0E5, %rax\n mov %rax, 16(%rbp)\n mov %rax, 24(%rbp)\n mov %rax, 32(%rbp)\n mov %rax, 40(%rbp)\n"
    " mov 48(%rbp), %rax\n mov %rax, 32(%rsp)\n call *%r11\n"
    " mov $0xC10BBE8EDC10BBE8, %rcx\n mov %rcx, %rdx\n mov %rcx, %r8\n mov %rcx, %r9\n mov %rcx, %r10\n mov %rcx, %r11\n"
    " movq %rcx, %xmm0\n movq %rcx, %xmm1\n movq %rcx, %xmm2\n movq %rcx, %xmm3\n movq %rcx, %xmm4\n movq %rcx, %xmm5\n"
    " mov %rbp, %rsp\n pop %rbp\n ret\n");
STUB(f_watchdog) STUB(f_stall) STUB(f_print) STUB(f_handle) STUB(f_volume) STUB(f_open) STUB(f_close) STUB(f_info)
STUB(f_read) STUB(f_block) STUB(f_alloc) STUB(f_free) STUB(f_none) STUB(f_map) STUB(f_exit)

/* ---- calls efi_main with a known value in every register it must keep */
u64 kept_in[8 + 20], kept_out[8 + 20], result;
void enter(u64 image, u64 table);
asm(".text\n.globl enter\nenter:\n"
    " push %rbx\n push %rbp\n push %r12\n push %r13\n push %r14\n push %r15\n sub $40, %rsp\n"
    " mov %rdi, %rcx\n mov %rsi, %rdx\n lea kept_in(%rip), %rax\n"
    " mov (%rax), %rbx\n mov 8(%rax), %rbp\n mov 16(%rax), %rsi\n mov 24(%rax), %rdi\n mov 32(%rax), %r12\n mov 40(%rax), %r13\n mov 48(%rax), %r14\n mov 56(%rax), %r15\n"
    " .irp n,6,7,8,9,10,11,12,13,14,15\n movdqu 64+16*(\\n-6)(%rax), %xmm\\n\n .endr\n"
    " call efi_main\n mov %rax, result(%rip)\n lea kept_out(%rip), %rax\n"
    " mov %rbx, (%rax)\n mov %rbp, 8(%rax)\n mov %rsi, 16(%rax)\n mov %rdi, 24(%rax)\n mov %r12, 32(%rax)\n mov %r13, 40(%rax)\n mov %r14, 48(%rax)\n mov %r15, 56(%rax)\n"
    " .irp n,6,7,8,9,10,11,12,13,14,15\n movdqu %xmm\\n, 64+16*(\\n-6)(%rax)\n .endr\n"
    " add $40, %rsp\n pop %r15\n pop %r14\n pop %r13\n pop %r12\n pop %rbp\n pop %rbx\n ret\n");

/* ---- the kernel's entry */
USED static u64 k_rax, k_rbx, k_flags;
USED static void kernel_c(void) { longjmp(back, 1); }
asm(".text\nkernel_entry:\n pushfq\n pop k_flags(%rip)\n cld\n mov %rax, k_rax(%rip)\n mov %rbx, k_rbx(%rip)\n and $-16, %rsp\n call kernel_c\n");
extern char kernel_entry[];

static void fault(int sig, siginfo_t *i, void *c) {
    greg_t *r = ((ucontext_t *)c)->uc_mcontext.gregs; u8 *ip = (u8 *)r[REG_RIP];
    if (ip[0] == 0xFA) { cli_done = 1; r[REG_RIP]++; return; }
    if (ip[0] == 0x0F && ip[1] == 0x20 && ip[2] == 0xE0) { r[REG_RAX] = !strcmp(fail_at, "LA57") ? 0x1020 : 0x20; r[REG_RIP] += 3; return; }
    printf("  WRONG: signal %d at %p, address %p, after %d firmware calls\n", sig, ip, i->si_addr, calls); exit(1);
}

int main(int argc, char **argv) {
    if (argc > 1) fail_at = argv[1];
    static u8 sigstack[65536]; stack_t ss = { .ss_sp = sigstack, .ss_size = sizeof sigstack }; sigaltstack(&ss, 0);
    struct sigaction sa = { .sa_sigaction = fault, .sa_flags = SA_SIGINFO | SA_ONSTACK };
    sigaction(SIGSEGV, &sa, 0); sigaction(SIGILL, &sa, 0); sigaction(SIGBUS, &sa, 0);
    /* a kernel: one segment at 512 MB, its code a jump to kernel_entry */
    memcpy(kernel, "\177ELF\2\1\1", 7); *(u16 *)(kernel + 16) = 2; *(u16 *)(kernel + 18) = 62; *(u32 *)(kernel + 20) = 1;
    *(u64 *)(kernel + 24) = 0x20000000; *(u64 *)(kernel + 32) = 64; *(u16 *)(kernel + 52) = 64; *(u16 *)(kernel + 54) = 56; *(u16 *)(kernel + 56) = 1;
    u64 *ph = (u64 *)(kernel + 64); ph[0] = 1 | 5UL << 32; ph[1] = 4096; ph[2] = ph[3] = 0x20000000; ph[4] = 64; ph[5] = 8192; ph[6] = 4096;
    memcpy(kernel + 4096, "\x49\xBA", 2); *(u64 *)(kernel + 4098) = (u64)kernel_entry; memcpy(kernel + 4106, "\x41\xFF\xE2", 3);
    if (!strcmp(fail_at, "config")) config = "kernel /BOOT/K.BIN\nmodul /BOOT/A.ELF\n";
    files[0] = (struct file){ "/BOOT/MAGNOS.CFG", config, strlen(config) }; files[1] = (struct file){ "/BOOT/K.BIN", kernel, sizeof kernel };
    files[2] = (struct file){ "/BOOT/A.ELF", "module A", 8 }; files[3] = (struct file){ "/BOOT/B.ELF", kernel, 4100 };
    for (int i = 0; i < 4; i++) { files[i].t[2] = (u64)s_f_close; files[i].t[4] = (u64)s_f_read; files[i].t[8] = (u64)s_f_info; }
    root[1] = (u64)s_f_open; fs[1] = (u64)s_f_volume; con[1] = (u64)s_f_print; loaded[3] = 0x2222;
    media[0] = 7; media[3] = 512; block_io[1] = (u64)media; block_io[3] = (u64)s_f_block;
    int o[] = { 5, 6, 7, 19, 29, 31, 32, 40 };                      /* EFI_BOOT_SERVICES, by its 8-byte slots */
    void *f[] = { s_f_alloc, s_f_free, s_f_map, s_f_handle, s_f_exit, s_f_stall, s_f_watchdog, s_f_none };
    for (int i = 0; i < 64; i++) bs[i] = 0xBAD0000000000000UL + i;
    for (int i = 0; i < 8; i++) bs[o[i]] = (u64)f[i];
    u64 *st = at(0x30000000, 4096);                                 /* its address is in the boot information */
    st[8] = (u64)con; st[12] = (u64)bs;
    for (int i = 0; i < 28; i++) kept_in[i] = 0x1234567890ABCDEFUL * (i + 3);
    int kernel_entered = setjmp(back);
    if (!kernel_entered) enter(0x1111, (u64)st);
    if (kernel_entered) {
        u32 *volatile at_mb = (u32 *)k_rbx, *mb = at_mb;
        if (k_rax != 0x36D76289) wrong("the kernel got rax %lx", k_rax);
        if (!cli_done) wrong("interrupts were left on");
        if (k_flags & 0x400) wrong("the kernel got the direction flag set");
        if (k_rbx >> 31 || mb[0] < 100 || mb[0] > 65536 || mb[2] != 1 || strcmp((char *)(mb + 4), "root=A5C3-1234 x=1"))
            wrong("the boot information: %lx, %u bytes, \"%s\"", k_rbx, mb[0], (char *)(mb + 4));
        u64 h = 14695981039346656037UL;
        for (u32 i = 0; i < mb[0]; i++) h = (h ^ ((u8 *)mb)[i]) * 1099511628211UL;
        printf("  kernel entered after %d firmware calls; boot information %u bytes", calls, mb[0]);
        if (getenv("HASH")) printf(", hash %lx", h);
        printf("\n");
    } else {
        static const char *n[] = { "rbx", "rbp", "rsi", "rdi", "r12", "r13", "r14", "r15" };
        for (int i = 0; i < 28; i++) if (kept_in[i] != kept_out[i]) i < 8 ? wrong("efi_main did not keep %s", n[i]) : wrong("efi_main did not keep xmm%d", 6 + (i - 8) / 2);
        printf("  returned %lx after %d firmware calls\n", result, calls);
    }
    fputs(screen, stdout);
    return bad;
}
