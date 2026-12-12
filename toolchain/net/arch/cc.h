/* lwIP's compiler / platform port for netd: glibc (stdint, printf, abort)
 * on x86-64, little endian. */
#ifndef LWIP_ARCH_CC_H
#define LWIP_ARCH_CC_H

#include <stdio.h>
#include <stdlib.h>

#define LWIP_RAND() ((u32_t)random())
#define LWIP_PLATFORM_DIAG(x) do { printf x; } while (0)
#define LWIP_PLATFORM_ASSERT(x) do { printf("net: lwIP assertion \"%s\" at %s:%d\n", x, __FILE__, __LINE__); fflush(stdout); abort(); } while (0)

#endif
