/* libm12dl.so - opened at run time by `test cdyn` (dlopen / dlsym /
 * dlclose), with its own TLS (dynamic TLS: __tls_get_addr). */
static __thread int dl_tls = 100;

int m12dl_square(int x)
{
    return x * x;
}

int m12dl_tls_bump(void)
{
    return ++dl_tls;
}
