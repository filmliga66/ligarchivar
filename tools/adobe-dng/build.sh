#!/bin/sh
set -eu

cd "$(dirname "$0")"
archive=dng_sdk_1_7_1_2802_20261110.zip
sdk=dng_sdk_1_7_1
curl --fail --location --silent --show-error --retry 3 \
    "https://download.adobe.com/pub/adobe/dng/$archive" --output "$archive"
printf 'e9bb04e956da3605d8ef4f821bdb979a250c22546b0332b7f81a93b11da7cceb  %s\n' "$archive" | sha256sum --check
unzip -oq "$archive" "$sdk/dng_sdk/source/*" "$sdk/LICENSE.txt"
# JPEG XL's optional XMP handling also needs to respect the SDK's no-XMP build flag.
patch -d "$sdk" -p1 < without-xmp.patch
make -j4 ligarchivar-dng check
