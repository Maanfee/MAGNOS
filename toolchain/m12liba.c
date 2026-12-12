/* libm12a.so - a shared library of `test cdyn`: functions, data, a
 * constructor, thread-local storage, and a dependency (libm12b.so). */
extern int m12b_mul(int a, int b);
extern int m12b_next_order(void);
extern int m12b_init_order;

int m12a_counter = 40;                      /* data the program reads and writes */
int m12a_init_order;
__thread int m12a_tls = 7;                  /* static TLS of an initially loaded DSO */

__attribute__((constructor)) static void m12a_ctor(void)
{
    m12a_init_order = m12b_next_order();    /* 2: after libm12b's */
    m12a_counter += 2;
}

int m12a_add(int a, int b)
{
    return a + b;
}

int m12a_mul_add(int a, int b, int c)
{
    return m12b_mul(a, b) + c;              /* a call into the dependency */
}

int *m12a_tls_addr(void)
{
    return &m12a_tls;
}

int m12a_b_order(void)
{
    return m12b_init_order;
}
