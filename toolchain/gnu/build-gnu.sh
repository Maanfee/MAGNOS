#!/bin/bash
# Builds the x86_64-pc-linux-m12 toolchain (docs/EN/Toolchain.md, step 4):
#   binutils -> GCC stage 1 (C, no libc) -> glibc (with that GCC) -> full GCC
#   (C, C++, shared libgcc_s / libstdc++ against M12's glibc).
# Usage: build-gnu.sh <work>   - sources in <work>/src, patched by m12-patch.sh
# Result: <work>/tools/bin/x86_64-pc-linux-m12-*, sysroot <work>/sysroot.
# Each stage leaves <work>/build/<stage>.done; a rerun skips finished stages.
# Host needs: gcc g++ make bison flex gawk python3 libgmp-dev libmpfr-dev libmpc-dev.
set -e
W=$(cd "${1:?usage: build-gnu.sh <work dir>}" && pwd)
T=x86_64-pc-linux-m12
P=$W/tools
R=$W/sysroot
B=$W/build
J=${JOBS:-$(nproc)}
export PATH=$P/bin:$PATH
mkdir -p "$B" "$R"
done_() { touch "$B/$1.done"; echo "=== $1 done"; }
todo() { [ ! -f "$B/$1.done" ] && [ -z "$ONLY" -o "$ONLY" = "$1" ]; }
fresh() { rm -rf "$B/$1"; mkdir -p "$B/$1"; cd "$B/$1"; }

if todo binutils; then
    fresh binutils
    "$W/src/binutils-2.44/configure" --target=$T --prefix="$P" --with-sysroot="$R" \
        --disable-nls --disable-werror --disable-gdb --disable-gdbserver --disable-sim \
        --disable-gprofng --disable-multilib > configure.log
    make -j"$J" MAKEINFO=true > make.log 2>&1
    make install MAKEINFO=true > install.log 2>&1
    done_ binutils
fi

# Linux UAPI headers: the kernel ABI that M12's LAL implements.
if todo headers; then
    mkdir -p "$R/usr/include"
    cp -r /usr/include/linux /usr/include/asm-generic "$R/usr/include/"
    rm -rf "$R/usr/include/asm"
    cp -r /usr/include/x86_64-linux-gnu/asm "$R/usr/include/asm"
    done_ headers
fi

if todo gcc1; then
    fresh gcc1
    "$W/src/gcc-15.1.0/configure" --target=$T --prefix="$P" --with-sysroot="$R" \
        --with-glibc-version=2.43 --with-newlib --without-headers \
        --enable-languages=c --disable-shared --disable-threads --disable-multilib \
        --disable-nls --disable-libatomic --disable-libgomp --disable-libquadmath \
        --disable-libssp --disable-libvtv --disable-libstdcxx --disable-libsanitizer \
        --disable-decimal-float --enable-default-pie > configure.log
    make -j"$J" all-gcc all-target-libgcc MAKEINFO=true > make.log 2>&1
    make install-gcc install-target-libgcc MAKEINFO=true > install.log 2>&1
    done_ gcc1
fi

# glibc itself is C only; it uses a C++ compiler for its tests alone (CXX
# empty in config.make otherwise). There is none for M12 before gcc2, and
# the host g++ must not be picked (its links-dso-program fails), so C++ is
# off explicitly - the same configuration whether or not a $T-g++ from an
# earlier gcc2 is already installed.
if todo glibc; then
    fresh glibc
    echo "rootsbindir=/usr/sbin" > configparms
    "$W/src/glibc-2.43/configure" --prefix=/usr --host=$T \
        --build="$("$W/src/glibc-2.43/scripts/config.guess")" \
        --with-headers="$R/usr/include" --disable-werror --disable-nscd \
        CXX=false libc_cv_cxx_link_ok=no libc_cv_slibdir=/lib64 > configure.log
    make -j"$J" > make.log 2>&1
    make install DESTDIR="$R" > install.log 2>&1
    done_ glibc
fi

if todo gcc2; then
    fresh gcc2
    "$W/src/gcc-15.1.0/configure" --target=$T --prefix="$P" --with-sysroot="$R" \
        --with-glibc-version=2.43 --enable-languages=c,c++ --enable-shared \
        --enable-threads=posix --disable-multilib --disable-nls --disable-bootstrap \
        --disable-libsanitizer --disable-libgomp --enable-default-pie > configure.log   # libgomp 15.1: -Werror with glibc 2.43 const strchr
    make -j"$J" MAKEINFO=true > make.log 2>&1
    make install MAKEINFO=true > install.log 2>&1
    done_ gcc2
fi

# ---- the native toolchain: binutils and GCC that run ON M12 ----
# Built with the cross toolchain above as a "crossed native" (build = this
# machine, host = target = x86_64-pc-linux-m12), linked static, installed
# under <work>/native with prefix /usr (build.sh copies it onto the disk).
#
# GCC needs GMP, MPFR and MPC built for the host it runs on. M12's LAL
# personality is binary-compatible with x86-64 Linux user space, so the
# build machine's static libraries (libgmp-dev, libmpfr-dev, libmpc-dev:
# plain x86-64 objects that call glibc) link into a static M12 program as
# they are; <work>/hostlibs collects them with their headers.
N=$W/native
if todo hostlibs; then
    rm -rf "$W/hostlibs"; mkdir -p "$W/hostlibs/include" "$W/hostlibs/lib"
    for h in gmp.h mpfr.h mpf2mpfr.h mpc.h; do
        f=/usr/include/$h; [ -f "$f" ] || f=/usr/include/x86_64-linux-gnu/$h
        cp "$f" "$W/hostlibs/include/"
    done
    for l in gmp mpfr mpc; do cp /usr/lib/x86_64-linux-gnu/lib$l.a "$W/hostlibs/lib/"; done
    done_ hostlibs
fi

BUILD_TRIPLE=$("$W/src/gcc-15.1.0/config.guess")
# -static in CC/CXX makes every plain link static (GCC's own programs); a
# libtool link drops it, so binutils' make adds libtool's -all-static
native_env=(CC="$T-gcc -static" CXX="$T-g++ -static" AR=$T-ar RANLIB=$T-ranlib)

if todo binutils-native; then
    fresh binutils-native
    env "${native_env[@]}" "$W/src/binutils-2.44/configure" --build="$BUILD_TRIPLE" --host=$T --target=$T \
        --prefix=/usr --disable-nls --disable-werror --disable-gdb --disable-gdbserver \
        --disable-sim --disable-gprofng --disable-multilib --disable-plugins \
        --without-zstd > configure.log
    # libtool links: -all-static is its spelling of a fully static program;
    # the subdirectories are configured first, without it (their link tests
    # would fail with a flag only libtool knows)
    make -j"$J" configure-host MAKEINFO=true > make.log 2>&1
    make -j"$J" MAKEINFO=true LDFLAGS=-all-static >> make.log 2>&1
    rm -rf "$N.binutils"
    make install DESTDIR="$N.binutils" MAKEINFO=true > install.log 2>&1
    done_ binutils-native
fi

if todo gcc-native; then
    fresh gcc-native
    env "${native_env[@]}" "$W/src/gcc-15.1.0/configure" --build="$BUILD_TRIPLE" --host=$T --target=$T \
        --prefix=/usr --with-gmp="$W/hostlibs" --with-mpfr="$W/hostlibs" --with-mpc="$W/hostlibs" \
        --with-native-system-header-dir=/usr/include --with-glibc-version=2.43 \
        --enable-languages=c --disable-multilib --disable-nls --disable-bootstrap \
        --disable-plugin --disable-lto --without-isl --without-zstd --disable-libsanitizer \
        --disable-libgomp --enable-default-pie > configure.log
    # the compiler proper only: the target libraries (libgcc, crt*.o) are the
    # ones the cross build already made for this exact configuration
    make -j"$J" all-gcc MAKEINFO=true > make.log 2>&1
    rm -rf "$N.gcc"
    make install-gcc DESTDIR="$N.gcc" MAKEINFO=true > install.log 2>&1
    done_ gcc-native
fi

# GNU coreutils 9.7 for M12, built with the M12 toolchain twice: dynamic
# (PIE, PT_INTERP = M12's ld.so) into <work>/coreutils/dyn and static into
# <work>/coreutils/static (bin/ under each).
cu_flags="--host=$T --prefix=/usr --disable-nls --without-selinux --disable-acl \
    --disable-xattr --disable-libcap --without-openssl --without-libgmp \
    --disable-year2038"
# Every program configure chose (bin_PROGRAMS) is required, except the
# optional ones below; the stage is done only when each required one is
# installed. Optional: stdbuf needs its LD_PRELOAD library (libstdbuf.so),
# which a -static build cannot make.
cu_optional_static="stdbuf"
for kind in dyn static; do
    if todo coreutils-$kind; then
        fresh coreutils-$kind
        ldf=""
        [ $kind = static ] && ldf="-static"
        "$W/src/coreutils-9.7/configure" $cu_flags LDFLAGS="$ldf" > configure.log
        # -k: one program that fails does not stop the others; whether the
        # result is complete is decided by the check below, not by make
        make -k -j"$J" MAKEINFO=true > make.log 2>&1 || true
        rm -rf "$W/coreutils/$kind"
        make -k install DESTDIR="$W/coreutils/$kind" MAKEINFO=true > install.log 2>&1 || true
        optional=""
        [ $kind = static ] && optional=$cu_optional_static
        progs=$(printf 'print-progs:\n\t@echo $(bin_PROGRAMS)\n' | make -s -f Makefile -f - print-progs)
        [ -n "$progs" ] || { echo "coreutils-$kind: no bin_PROGRAMS in the Makefile"; exit 1; }
        missing="" skipped=""
        for p in $progs; do
            p=${p#src/}
            [ "$p" = ginstall ] && p=install     # built as ginstall, installed as install
            [ -x "$W/coreutils/$kind/usr/bin/$p" ] && continue
            case " $optional " in
                *" $p "*) skipped="$skipped $p" ;;
                *) missing="$missing $p" ;;
            esac
        done
        [ -z "$skipped" ] || echo "    coreutils-$kind: optional, not built:$skipped"
        if [ -n "$missing" ]; then
            echo "coreutils-$kind: required programs missing:$missing (see $B/coreutils-$kind/make.log, install.log)"
            exit 1
        fi
        done_ coreutils-$kind
    fi
done

# GNU bash 5.2 and make 4.4 for M12 (sources in <work>/src next to the
# others, config.sub patched by m12-patch.sh), static: /bin/sh must not
# depend on ld.so. Installed into <work>/bash and <work>/make (DESTDIR).
# Cross-compiling, bash cannot run its own feature probes: the answers are
# M12's (docs/EN/Toolchain.md - the LAL's features).
# GCC 15 defaults to C23 and makes implicit declarations errors; bash 5.2 (K&R
# declarations, its own termcap) needs gnu17 + -fpermissive.
if todo bash; then
    fresh bash
    "$W/src/bash-5.2.37/configure" --host=$T --prefix=/usr --disable-nls \
        --without-bash-malloc --enable-static-link --enable-job-control \
        bash_cv_job_control_missing=present bash_cv_sys_named_pipes=missing \
        bash_cv_func_sigsetjmp=present bash_cv_printf_a_format=yes \
        bash_cv_unusable_rtsigs=no bash_cv_getcwd_malloc=yes \
        bash_cv_dev_fd=absent bash_cv_dev_stdin=absent \
        bash_cv_wcwidth_broken=no bash_cv_func_strchrnul_works=yes \
        bash_cv_must_reinstall_sighandlers=no bash_cv_func_ctype_nonascii=no \
        CFLAGS="-O2 -std=gnu17 -fpermissive" CFLAGS_FOR_BUILD="-O2 -std=gnu17 -fpermissive" \
        > configure.log
    make -j"$J" MAKEINFO=true > make.log 2>&1
    rm -rf "$W/bash"
    make install DESTDIR="$W/bash" MAKEINFO=true > install.log 2>&1
    done_ bash
fi
if todo make; then
    fresh make
    "$W/src/make-4.4.1/configure" --host=$T --prefix=/usr --disable-nls \
        --without-guile --disable-load LDFLAGS=-static > configure.log
    make -j"$J" MAKEINFO=true > make.log 2>&1
    rm -rf "$W/make"
    make install DESTDIR="$W/make" MAKEINFO=true > install.log 2>&1
    done_ make
fi

# lwIP 2.2.0 for netd (toolchain/net; build.sh compiles it with netd): only
# unpacked into <work>/src from ${GNU_TARBALLS:-~/gnu}/lwip-2.2.0.zip
if todo lwip; then
    if [ ! -d "$W/src/lwip-2.2.0" ]; then
        python3 -c "import sys, zipfile; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])" \
            "${GNU_TARBALLS:-$HOME/gnu}/lwip-2.2.0.zip" "$W/src"
    fi
    [ -f "$W/src/lwip-2.2.0/src/core/tcp.c" ] || { echo "lwip: src/core/tcp.c missing"; exit 1; }
    done_ lwip
fi

# More GNU tools for M12, static (no ld.so dependency, like /bin/sh): the
# tarballs come from ${GNU_TARBALLS:-~/gnu} (unpacked into <work>/src and
# config.sub patched by m12-patch.sh the first time), installed into
# <work>/tools-gnu (DESTDIR) - build.sh copies them to /usr/bin.
GNU_TOOLS="grep-3.11 sed-4.9 gawk-5.3.1 findutils-4.10.0 diffutils-3.10 tar-1.35 gzip-1.13"
for pv in $GNU_TOOLS; do
    p=${pv%%-*}
    if todo $p; then
        if [ ! -d "$W/src/$pv" ]; then
            tar -C "$W/src" -xf "${GNU_TARBALLS:-$HOME/gnu}/$pv.tar.xz"
            bash "$(dirname "$0")/m12-patch.sh" "$W/src" > /dev/null
        fi
        fresh $p
        # tar: its configure refuses to run as root without this
        FORCE_UNSAFE_CONFIGURE=1 "$W/src/$pv/configure" --host=$T --prefix=/usr --disable-nls \
            LDFLAGS=-static CFLAGS="-O2" > configure.log
        make -j"$J" MAKEINFO=true > make.log 2>&1
        make install DESTDIR="$W/tools-gnu" MAKEINFO=true > install.log 2>&1
        done_ $p
    fi
done
