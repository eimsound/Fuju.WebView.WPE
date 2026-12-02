#!/bin/sh
# Follows wpewebkit.org's releases (https://wpewebkit.org/releases/) within the stable series versions.env names.
#
#   sh wpe/upstream.sh check               prints, as name=value lines: latest, the newest release of WPE_SERIES;
#                                          sha256, its tarball's SHA-256 from its .sums file; newer_series, the
#                                          newest release of a later stable series, or nothing
#   sh wpe/upstream.sh pin VERSION SHA256  pins that release of WPE_SERIES: versions.env and THIRD-PARTY-NOTICES
#
# A stable series has an even minor version (2.54); an odd one (2.55) is a development series. A later stable series
# may change the WPEPlatform API Fuju.WebView uses, so it is reported and never followed: a person moves WPE_SERIES.
set -eu

here=$(cd "$(dirname "$0")" && pwd)
. "$here/versions.env"
releases=https://wpewebkit.org/releases

fail() { echo "upstream.sh: $*" >&2; exit 1; }

case "${1:-}" in
check)
    # Every stable release the index links to, oldest first.
    stable=$(curl -sSLf "$releases/" \
        | grep -oE 'href="wpewebkit-[0-9]+\.[0-9]+\.[0-9]+\.tar\.xz"' \
        | sed 's/^href="wpewebkit-//; s/\.tar\.xz"$//' \
        | awk -F. '$2 % 2 == 0' | sort -uV)
    echo "$stable" | grep -qx "$WPE_VERSION" || fail "$releases/ does not list the pinned $WPE_VERSION"
    latest=$(echo "$stable" | grep "^$WPE_SERIES\." | tail -n 1)
    [ -n "$latest" ] || fail "$releases/ lists no release of $WPE_SERIES"
    series_major=${WPE_SERIES%%.*}
    series_minor=${WPE_SERIES#*.}
    newer_series=$(echo "$stable" \
        | awk -F. -v major="$series_major" -v minor="$series_minor" '$1 > major || ($1 == major && $2 > minor)' \
        | tail -n 1)
    sha256=$(curl -sSLf "$releases/wpewebkit-$latest.tar.xz.sums" | awk '$1 == "sha256sum:" {print $2}')
    echo "$sha256" | grep -qxE '[0-9a-f]{64}' || fail "no SHA-256 in wpewebkit-$latest.tar.xz.sums"
    echo "latest=$latest"
    echo "sha256=$sha256"
    echo "newer_series=$newer_series"
    ;;
pin)
    version=${2:-}
    sha256=${3:-}
    case "$version" in "$WPE_SERIES".*) ;; *) fail "$version is not a release of $WPE_SERIES" ;; esac
    echo "$sha256" | grep -qxE '[0-9a-f]{64}' || fail "$sha256 is not a SHA-256"
    notices="$here/../THIRD-PARTY-NOTICES"
    sed -i.bak "s/^WPE_VERSION=.*/WPE_VERSION=$version/; s/^WPE_SHA256=.*/WPE_SHA256=$sha256/" "$here/versions.env"
    sed -i.bak "s/^WPE WebKit $WPE_VERSION\$/WPE WebKit $version/; s/wpewebkit-$WPE_VERSION\.tar\.xz\$/wpewebkit-$version.tar.xz/; s/SHA-256 $WPE_SHA256\$/SHA-256 $sha256/" "$notices"
    rm "$here/versions.env.bak" "$notices.bak"
    # The notices name the release in three places; each must have changed.
    for line in "WPE WebKit $version" "wpewebkit-$version.tar.xz" "SHA-256 $sha256"; do
        grep -q "$line\$" "$notices" || fail "THIRD-PARTY-NOTICES does not name $line"
    done
    ;;
*)
    sed -n '3,6p' "$0" >&2
    exit 2
    ;;
esac
