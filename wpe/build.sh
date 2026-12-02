#!/bin/sh
# Builds the WPE WebKit runtime of Fuju.WebView.WPE for the architecture of the machine it runs on, into
# wpe/out/<rid>/ (see README.md). Run it with the packages README.md lists: the result needs the glibc of the build
# host or later.
#
#   sh wpe/build.sh              build, install into a staging directory, then package (wpe/package.sh)
#
# WPE_WORK (default ~/.cache/fuju-wpe) holds the download, the sources and the build tree; WPE_JOBS (default: the
# number of processors) limits parallel compilation, which needs about 2 GB of memory per job at its peak.
set -eu

here=$(cd "$(dirname "$0")" && pwd)
. "$here/versions.env"

case "$(uname -m)" in
    aarch64) rid=linux-arm64 ;;
    x86_64) rid=linux-x64 ;;
    *) echo "unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

work=${WPE_WORK:-$HOME/.cache/fuju-wpe}
jobs=${WPE_JOBS:-$(nproc)}
# The prefix the build is configured with. The runtime never uses it: the patch in patches/ makes it find its files
# relative to libWPEWebKit-2.0.so.1, wherever the directory is put.
prefix=/opt/fuju-wpe
tarball="$work/wpewebkit-$WPE_VERSION.tar.xz"
src="$work/src-$WPE_VERSION"
build="$work/build-$WPE_VERSION-$rid"
stage="$work/stage-$WPE_VERSION-$rid"
mkdir -p "$work"

if [ ! -f "$tarball" ]; then
    curl -sSLf -o "$tarball.part" "https://wpewebkit.org/releases/wpewebkit-$WPE_VERSION.tar.xz"
    mv "$tarball.part" "$tarball"
fi
echo "$WPE_SHA256  $tarball" | sha256sum -c --quiet -

# Fresh sources whenever the patches change, so that each build applies them to pristine files.
patches_id=$(cat "$here"/patches/*.patch | sha256sum | cut -c1-16)
if [ "$(cat "$src/.fuju-patches" 2>/dev/null)" != "$patches_id" ]; then
    rm -rf "$src"
    mkdir -p "$src"
    tar -xf "$tarball" -C "$src" --strip-components=1
    for patch in "$here"/patches/*.patch; do
        patch -d "$src" -p1 --quiet < "$patch"
    done
    echo "$patches_id" > "$src/.fuju-patches"
fi

# What Fuju does not use is left out: the libwpe API, the DRM and Wayland platforms (Fuju is the platform), the
# browser, tests and documentation, and features with dependencies a desktop may lack (JPEG XL, AVIF, spell checking,
# speech synthesis, gamepads, WebDriver).
cmake -S "$src" -B "$build" -G Ninja \
    -DPORT=WPE \
    -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_INSTALL_PREFIX="$prefix" \
    -DCMAKE_INSTALL_LIBDIR=lib \
    -DCMAKE_INSTALL_LIBEXECDIR=libexec \
    -DENABLE_WPE_PLATFORM=ON \
    -DENABLE_WPE_PLATFORM_HEADLESS=ON \
    -DENABLE_WPE_PLATFORM_DRM=OFF \
    -DENABLE_WPE_PLATFORM_WAYLAND=OFF \
    -DENABLE_WPE_LEGACY_API=OFF \
    -DENABLE_BUBBLEWRAP_SANDBOX=ON \
    -DBWRAP_EXECUTABLE=/usr/bin/bwrap \
    -DDBUS_PROXY_EXECUTABLE=/usr/bin/xdg-dbus-proxy \
    -DENABLE_MINIBROWSER=OFF \
    -DENABLE_API_TESTS=OFF \
    -DENABLE_LAYOUT_TESTS=OFF \
    -DENABLE_DOCUMENTATION=OFF \
    -DENABLE_INTROSPECTION=OFF \
    -DENABLE_WEBDRIVER=OFF \
    -DENABLE_GAMEPAD=OFF \
    -DENABLE_SPELLCHECK=OFF \
    -DENABLE_SPEECH_SYNTHESIS=OFF \
    -DENABLE_JOURNALD_LOG=OFF \
    -DUSE_FLITE=OFF \
    -DUSE_JPEGXL=OFF \
    -DUSE_AVIF=OFF \
    -DUSE_LIBBACKTRACE=OFF

ninja -C "$build" -j "$jobs"
rm -rf "$stage"
DESTDIR="$stage" ninja -C "$build" install >/dev/null
sh "$here/package.sh" "$stage$prefix" "$here/out/$rid"
