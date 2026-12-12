/* CDYN.ELF - a dynamically linked PIE program on M12: started through its
 * PT_INTERP, the real glibc dynamic linker (ld-linux-x86-64.so.2), which
 * maps libc.so.6, libm.so.6, libm12a.so and its dependency libm12b.so
 * (file mmap + MAP_FIXED), relocates them, sets up their TLS and runs their
 * constructors. Run by `test cdyn`. Exit 0 = every group ran and passed.
 *   1  the start: AT_BASE (the interpreter), AT_ENTRY, AT_PHDR; libc works
 *   2  shared libraries: calls, data, a DT_NEEDED dependency, constructor
 *      order (the dependency first), relocations across libraries
 *   3  TLS of a shared library: initial value, per thread
 *   4  dlopen / dlsym / dlclose, dynamic TLS (__tls_get_addr), a missing
 *      library (dlerror)
 *   5  libm.so.6
 *   6  process life: fork + execve of a dynamic program, and of a
 *      static-pie one (CSPIE.ELF: ET_DYN without interpreter) */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <errno.h>
#include <link.h>
#include <math.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/auxv.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <unistd.h>

extern int m12a_add(int a, int b);
extern int m12a_mul_add(int a, int b, int c);
extern int *m12a_tls_addr(void);
extern int m12a_b_order(void);
extern int m12a_counter;
extern int m12a_init_order;
extern __thread int m12a_tls;

#define CDYN_GROUPS 6
static unsigned long long groups_seen;
static int checks_run;
static int on_m12;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("cdyn: check %d failed (line %d): %s (errno %d)\n", (n), __LINE__, #cond, errno); return (n); } } while (0)

static const char *self = "/BIN/CDYN.ELF";
static const char *spie = "/BIN/CSPIE.ELF";

static int count_objects(struct dl_phdr_info *info, size_t size, void *data)
{
    (void)info;
    (void)size;
    (*(int *)data)++;
    return 0;
}

static void *tls_thread(void *arg)
{
    (void)arg;
    int first = m12a_tls;                     /* the initial image: 7 */
    m12a_tls = 1000;
    return (void *)(long)(first == 7 && *m12a_tls_addr() == 1000);
}

int main(int argc, char **argv)
{
    if (argc > 1 && strcmp(argv[1], "child") == 0)
        return m12a_add(20, 22) == 42 ? 42 : 1;
    setvbuf(stdout, NULL, _IOLBF, 0);
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    if (!on_m12) {                            /* the Linux oracle run: next to the build */
        self = "./cdyn.elf";
        spie = "./cspie.elf";
    }

    /* 1 */
    unsigned long base = getauxval(AT_BASE);
    CHECK(1, base != 0);                      /* an interpreter ran first */
    CHECK(1, getauxval(AT_ENTRY) != 0 && getauxval(AT_PHDR) != 0 && getauxval(AT_PHNUM) > 0);
    unsigned long me = (unsigned long)&main;
    if (on_m12)
        CHECK(1, me >= 0x20000000UL && me < base);   /* the PIE at the image window, ld.so after it */
    char *s = malloc(64);
    CHECK(1, s != NULL && snprintf(s, 64, "%d-%s", 12, "dyn") == 6 && strcmp(s, "12-dyn") == 0);
    free(s);
    int objs = 0;
    dl_iterate_phdr(count_objects, &objs);
    printf("cdyn: %d objects loaded (program, ld.so, libc, libm, libm12a, libm12b, ...)\n", objs);
    CHECK(1, objs >= 6);

    /* 2 */
    CHECK(2, m12a_add(2, 3) == 5);
    CHECK(2, m12a_mul_add(6, 7, 1) == 43);    /* through libm12b */
    CHECK(2, m12a_counter == 42);             /* its constructor ran before main */
    m12a_counter = 100;
    CHECK(2, m12a_counter == 100);
    CHECK(2, m12a_b_order() == 1 && m12a_init_order == 2);   /* the dependency first */
    int (*fp)(int, int) = m12a_add;           /* a function pointer across libraries */
    CHECK(2, fp(40, 2) == 42);

    /* 3 */
    CHECK(3, m12a_tls == 7 && *m12a_tls_addr() == 7);
    m12a_tls = 8;
    CHECK(3, *m12a_tls_addr() == 8);
    pthread_t t;
    void *ok;
    CHECK(3, pthread_create(&t, NULL, tls_thread, NULL) == 0 && pthread_join(t, &ok) == 0 && (long)ok == 1);
    CHECK(3, m12a_tls == 8);                  /* the main thread's copy */

    /* 4 */
    void *h = dlopen("libm12dl.so", RTLD_NOW);
    if (h == NULL)
        printf("cdyn: dlopen: %s\n", dlerror());
    CHECK(4, h != NULL);
    int (*sq)(int) = (int (*)(int))dlsym(h, "m12dl_square");
    int (*bump)(void) = (int (*)(void))dlsym(h, "m12dl_tls_bump");
    CHECK(4, sq != NULL && sq(9) == 81);
    CHECK(4, bump != NULL && bump() == 101 && bump() == 102);   /* dynamic TLS */
    CHECK(4, dlsym(h, "no_such_symbol") == NULL);
    CHECK(4, dlclose(h) == 0);
    CHECK(4, dlopen("libno_such.so", RTLD_NOW) == NULL && dlerror() != NULL);

    /* 5 */
    volatile double x = 2.0;
    CHECK(5, fabs(sqrt(x) - 1.41421356) < 1e-6);
    CHECK(5, fabs(sin(0.0)) < 1e-12 && fabs(cos(0.0) - 1.0) < 1e-12);

    /* 6 */
    pid_t c = fork();
    if (c == 0) {
        char *av[] = { (char *)self, "child", NULL };
        execv(self, av);
        _exit(100 + errno);
    }
    int st;
    CHECK(6, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 42);
    c = fork();
    if (c == 0) {
        char *av[] = { (char *)spie, NULL };
        execv(spie, av);
        _exit(100 + errno);
    }
    CHECK(6, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);

    unsigned long long want = ((1ULL << (CDYN_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("cdyn: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("cdyn: all %d groups passed - %d checks\n", CDYN_GROUPS, checks_run);
    return 0;
}
