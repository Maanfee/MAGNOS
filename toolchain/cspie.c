/* CSPIE.ELF - a static-pie program (`test cdyn`): an ET_DYN image with no
 * interpreter, loaded at the image window's base; glibc relocates itself
 * (_dl_relocate_static_pie) from AT_PHDR. Exit 0 = its checks passed. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/auxv.h>
#include <sys/utsname.h>

static int table[4] = { 1, 2, 3, 4 };
static int *ptr_to_table = &table[2];       /* needs an R_X86_64_RELATIVE */
static __thread int tls_val = 9;

int main(int argc, char **argv)
{
    (void)argc;
    (void)argv;
    if (*ptr_to_table != 3)
        return 1;
    if (tls_val != 9)
        return 2;
    if (getauxval(AT_BASE) != 0)             /* no interpreter */
        return 3;
    unsigned long me = (unsigned long)&main;
    struct utsname u;
    int on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    if (on_m12 && (me < 0x20000000UL || me >= 0x28000000UL))   /* relocated to where it was loaded */
        return 4;
    char *p = malloc(100);
    strcpy(p, "static-pie");
    printf("cspie: %s at %p\n", p, (void *)me);
    free(p);
    return 0;
}
