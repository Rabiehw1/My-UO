#!/usr/bin/env bash
# Run from the protected release environment only. Never write the private PEM to disk.
set -euo pipefail
: "${UPDATE_SIGNING_PEM:?}" "${MYUO_UPDATE_PUBLIC_SPKI:?}" "${VERSION:?}" "${PACKAGE_NAME:?}" "${EXPECTED_SHA256:?}"
asset="$PACKAGE_NAME.zip"
[[ "$asset" == LordBritishKW-win-x64.zip && "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
[[ "$(unzip -p "$asset" v.txt)" == "$VERSION" ]]
size=$(stat -c '%s' "$asset")
(( size > 0 && size <= 1073741824 ))
digest=$(sha256sum "$asset" | cut -d' ' -f1)
[[ "$digest" == "$EXPECTED_SHA256" ]]
printf 'my-uo-v1\n%s\nwin-x64\n%s\n%s\n%s\n' "$VERSION" "$asset" "$size" "$digest" > manifest.txt
openssl dgst -sha256 -sign <(printf '%s\n' "$UPDATE_SIGNING_PEM") -out manifest.sig manifest.txt
printf '%s' "$MYUO_UPDATE_PUBLIC_SPKI" | base64 -d | openssl rsa -pubin -inform DER -out public.pem
bits=$(openssl rsa -pubin -in public.pem -text -noout | sed -n 's/^Public-Key: (\([0-9]*\) bit)$/\1/p')
(( bits >= 3072 ))
openssl dgst -sha256 -verify public.pem -signature manifest.sig manifest.txt
