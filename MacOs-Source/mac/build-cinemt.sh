#!/usr/bin/env bash
# CineMT per il player, dalla release pubblica (https://github.com/CinecorePlayer/CineMT, sorgenti compresi): solo i moduli
# Direct3D 9 e 11 e la parte Mac, in dist/mac-native/cinemt (li prende build-native-app.sh).
# Le DLL pubblicate portano il segno "Wine builtin": accanto a un programma, con WINEDLLOVERRIDES=n, Wine le scarterebbe.
# Qui si rimette al suo posto la normale intestazione DOS.
# Uso: bash mac/build-cinemt.sh [versione]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"; V="${1:-0.1}"; OUT="$ROOT/dist/mac-native/cinemt"
URL="https://github.com/CinecorePlayer/CineMT/releases"
W="$(mktemp -d "${TMPDIR:-/tmp}/cinecore-cinemt.XXXXXX")"; trap 'rm -rf -- "$W"' EXIT
for f in "CineMT-$V.zip" SHA256.txt; do curl -fsSL -o "$W/$f" "$URL/download/v$V/$f"; done
(cd "$W" && grep " \*\{0,1\}CineMT-$V.zip\$" SHA256.txt | shasum -a 256 -c - >/dev/null)
unzip -q "$W/CineMT-$V.zip" -d "$W"; B="$W/CineMT-$V"
rm -rf "$OUT"; mkdir -p "$OUT/licenze"
python3 -I - "$B/x86_64-windows" "$OUT" <<'PY'
import sys
stub = bytes.fromhex("0e1fba0e00b409cd21b8014ccd21") + b"This program cannot be run in DOS mode.\r\r\n$"
for n in ("d3d9", "d3d11", "dxgi", "d3d10core"):
    data = bytearray(open(f"{sys.argv[1]}/{n}.dll", "rb").read())
    data[0x40:0x60] = stub[:32]  # il segno occupa 32 byte
    open(f"{sys.argv[2]}/{n}.dll", "wb").write(data)
PY
cp "$B/aarch64-unix/cinemt-native.so" "$OUT/"
cp -R "$B"/{COPYING,LICENSE,NOTICE.md,licenses} "$OUT/licenze/"
echo "CineMT $V - $URL/tag/v$V" > "$OUT/licenze/SOURCE.txt"
echo "CineMT $V: $OUT"
