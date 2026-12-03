#!/bin/sh
set -eu

version=0.8.0
architecture=$(dpkg --print-architecture)
case "$architecture" in
    amd64) sha256=8d21eebdf827a45e6ca10229c68f241830f37826cbbf9a1ee17cced27d60d1c1 ;;
    arm64) sha256=5cf649d521aadebf7922b503dce3f5ea77334bf89ed4cc53f1031f119cbc57f6 ;;
    *) printf 'dnglab %s: unsupported architecture %s\n' "$version" "$architecture" >&2; exit 1 ;;
esac

package="dnglab_${version}-1_${architecture}.deb"
temporary_directory=$(mktemp -d)
trap 'rm -f -- "$temporary_directory/$package"; rmdir -- "$temporary_directory"' EXIT
cd "$temporary_directory"

curl --fail --location --silent --show-error --retry 3 \
    "https://github.com/dnglab/dnglab/releases/download/v$version/$package" --output "$package"
printf '%s  %s\n' "$sha256" "$package" | sha256sum --check
dpkg --install "$package"
dnglab --version
