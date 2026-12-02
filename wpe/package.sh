#!/bin/sh
# Turns a WPE WebKit installation (build.sh's staging prefix) into the relocatable runtime that Fuju.WebView.WPE ships:
#
#   <out>/lib/libWPEWebKit-2.0.so.1            the engine, and the libraries bundled with it
#   <out>/lib/wpe-webkit-2.0/injected-bundle/  loaded into each web process
#   <out>/libexec/wpe-webkit-2.0/              WPEWebProcess, WPENetworkProcess, WPEGPUProcess
#   <out>/share/wpe-webkit-2.0/                inspector resources
#   <out>/manifest.txt                         version, bundled libraries, and the system libraries it expects
#
#   sh wpe/package.sh <installed-prefix> <out>
#
# A library is bundled unless it is one every desktop has with the same soname (the list below): ICU, libxml2 and
# libjpeg, for example, change their sonames between distributions. Everything finds what it loads through RPATHs
# relative to its own location, and the engine finds its helper processes the same way (patches/).
set -eu

installed=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
. "$here/versions.env"

# Sonames left to the system: the C and C++ runtimes, GLib and GStreamer, graphics and fonts, and the stable
# libraries every GNOME or KDE desktop installs. A pattern matches the start of a soname.
system_libraries='
ld-linux libc.so libm.so libdl.so libpthread.so librt.so libresolv.so libstdc++.so libgcc_s.so libz.so libatomic.so
libglib-2.0 libgobject-2.0 libgio-2.0 libgmodule-2.0 libffi.so libpcre2 libmount libblkid libselinux
libgst liborc
libEGL libGL libGLX libGLdispatch libgbm libdrm libepoxy libwayland libxkbcommon libX libxcb
libfontconfig libfreetype libharfbuzz.so libexpat libpng16 libbrotli libbz2 liblzma libzstd
libsoup-3.0 libpsl libnghttp2 libsqlite3 libgcrypt libgpg-error libtasn1 libseccomp libsystemd libcap.so liblcms2
libwebp libsharpyuv libatk-1.0 libatk-bridge-2.0 libatspi libdbus-1 libgnutls libnettle libhogweed libgmp libidn2
libunistring libp11-kit
'

is_system() {
    for pattern in $system_libraries; do
        case "$1" in "$pattern"*) return 0 ;; esac
    done
    return 1
}

rm -rf "$out"
mkdir -p "$out/lib" "$out/libexec" "$out/share"
# Only the soname, as a file: packages cannot hold symbolic links, and both dlopen and the helpers ask for it.
cp -L "$installed/lib/libWPEWebKit-2.0.so.1" "$out/lib/"
mkdir -p "$out/lib/wpe-webkit-2.0"
cp -a "$installed/lib/wpe-webkit-2.0/injected-bundle" "$out/lib/wpe-webkit-2.0/"
cp -a "$installed/libexec/wpe-webkit-2.0" "$out/libexec/"
[ -d "$installed/share/wpe-webkit-2.0" ] && cp -a "$installed/share/wpe-webkit-2.0" "$out/share/"

engine="$out/lib/libWPEWebKit-2.0.so.1"
objects="$engine $(find "$out/lib/wpe-webkit-2.0" "$out/libexec" -type f)"

# The libraries to bundle: starting from the engine, the injected bundle and the helpers, each object's direct
# dependencies (DT_NEEDED), followed into the libraries that are bundled but not into system ones. A system library's
# own dependencies stay the system's: an RPATH (written as DT_RUNPATH) applies to the object that has it only.
# ldd, run once over everything, gives where the build host has each soname.
paths=$(for object in $objects; do LD_LIBRARY_PATH="$out/lib" ldd "$object"; done | awk '/=> \// {print $1, $3}' | sort -u)
needed() { readelf -d "$1" | sed -n 's/.*(NEEDED).*\[\(.*\)\]/\1/p'; }
: > "$out/libraries.txt"
queue=$objects
while [ -n "$queue" ]; do
    next=''
    for object in $queue; do
        for soname in $(needed "$object"); do
            case "$soname" in libWPEWebKit-2.0.so*) continue ;; esac
            grep -q " $soname\$" "$out/libraries.txt" && continue
            if is_system "$soname"; then
                echo "system $soname" >> "$out/libraries.txt"
            else
                path=$(echo "$paths" | awk -v s="$soname" '$1 == s {print $2; exit}')
                [ -n "$path" ] || { echo "no $soname on the build host" >&2; exit 1; }
                cp -L "$path" "$out/lib/$soname"
                echo "bundled $soname" >> "$out/libraries.txt"
                next="$next $out/lib/$soname"
            fi
        done
    done
    queue=$next
done

# Each object finds the bundled libraries beside the engine.
for library in "$out"/lib/*.so*; do
    patchelf --set-rpath '$ORIGIN' "$library"
done
for library in "$out"/lib/wpe-webkit-2.0/injected-bundle/*.so; do
    patchelf --set-rpath '$ORIGIN/../..' "$library"
done
for program in "$out"/libexec/wpe-webkit-2.0/*; do
    patchelf --set-rpath '$ORIGIN/../../lib' "$program"
done
find "$out" -type f \( -name '*.so*' -o -path '*/libexec/*' \) -exec strip --strip-unneeded {} +

glibc=$(find "$out" -type f \( -name '*.so*' -o -path '*/libexec/*' \) -exec objdump -T {} + 2>/dev/null |
    grep -o 'GLIBC_[0-9.]*' | sort -uV | tail -1)
{
    echo "WPE WebKit $WPE_VERSION for Fuju.WebView.WPE ($(basename "$out"))"
    echo "source     wpewebkit-$WPE_VERSION.tar.xz, sha256 $WPE_SHA256"
    echo "patches    $(cd "$here/patches" && ls | tr '\n' ' ')"
    echo "built      $(date -u +%Y-%m-%dT%H:%M:%SZ) on $(. /etc/os-release && echo "$PRETTY_NAME") $(uname -m)"
    echo "glibc      $glibc or later"
    echo "size       $(du -sh "$out" | cut -f1)"
    echo
    grep '^bundled' "$out/libraries.txt" | sort
    echo
    grep '^system' "$out/libraries.txt" | sort
} > "$out/manifest.txt"
rm "$out/libraries.txt"
cat "$out/manifest.txt" | head -8
