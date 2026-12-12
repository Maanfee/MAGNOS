/* hello.c - a first C program on Magnos, compiled by Magnos's own GCC.
 *
 * In the Magnos shell (it starts in /HOME):
 *     gcc hello.c -o hello
 *     ./hello one two
 */
#include <stdio.h>
#include <sys/utsname.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    struct utsname u;
    char cwd[256];

    printf("Hello from C on Magnos!\n");
    if (uname(&u) == 0)
        printf("system: %s %s (%s)\n", u.sysname, u.release, u.machine);
    if (getcwd(cwd, sizeof cwd) != NULL)
        printf("working directory: %s\n", cwd);
    printf("arguments: %d\n", argc);
    for (int i = 0; i < argc; i++)
        printf("  argv[%d] = %s\n", i, argv[i]);

    long sum = 0;
    for (int i = 1; i <= 100; i++)
        sum += i;
    printf("1 + 2 + ... + 100 = %ld\n", sum);
    return 0;
}
