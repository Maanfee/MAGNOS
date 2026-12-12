Compiling C on Magnos
=====================

Magnos has its own GCC 15.1 and binutils 2.44 (they run inside Magnos, in /usr/bin).
The shell starts in this directory, /HOME.

Compile and run hello.c:

    gcc hello.c -o hello
    ./hello one two

A compile takes about a minute under QEMU (most of it is loading cc1).

More:

    gcc -static hello.c -o hello-static     a static program (no ld.so)
    gcc -O2 hello.c -o hello                optimize
    gcc -c hello.c                          compile only: hello.o
    gcc main.o util.o -lm -o prog           link objects, with the math library
    gcc -E hello.c                          preprocess only
    gcc -S hello.c                          assembly: hello.s

A program by name is looked up in /usr/bin, then /bin; any other program is
run by its path (./hello, /HOME/hello). pwd shows the current directory and
cd changes it. A command line is at most 64 characters.

Headers are in /usr/include, the C library (glibc 2.43) in /usr/lib and
/lib64. Temporary files go to /VAR/TMP.
