/* libm12b.so - the dependency of libm12a.so (`test cdyn`): loaded by ld.so
 * because libm12a.so lists it in DT_NEEDED, initialized before it. */
int m12b_init_order;
static int order_counter;

__attribute__((constructor)) static void m12b_ctor(void)
{
    m12b_init_order = ++order_counter;      /* 1: before libm12a's constructor */
}

int m12b_mul(int a, int b)
{
    return a * b;
}

int m12b_next_order(void)
{
    return ++order_counter;
}
