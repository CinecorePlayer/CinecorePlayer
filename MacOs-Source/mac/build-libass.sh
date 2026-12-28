#!/usr/bin/env bash
# Compila libass (sottotitoli) con mac/libass-patches: gli ideogrammi cinesi e giapponesi uscivano come quadratini
# perche' il carattere di riserva proposto da macOS (PingFang) non e' leggibile da FreeType.
# Stessa versione e dipendenze di Homebrew: nel pacchetto prende il posto della sua (bundle-native-libs.py).
# Uso: bash mac/build-libass.sh [uscita]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT="${1:-$ROOT/dist/mac-native/libass/libass.9.dylib}"
VERSION=0.17.5
SHA=2dca25c0e0c837ddf00b52011b3f82cac1e4ddd3ad018227806b0c2288864acc
export PATH="/opt/homebrew/bin:$PATH" MACOSX_DEPLOYMENT_TARGET=13.0
[[ "$(brew list --versions libass)" == "libass $VERSION"* ]] || echo "Attenzione: Homebrew ha un'altra versione di libass, aggiorna VERSION" >&2
WORK="$(mktemp -d "${TMPDIR:-/tmp}/cinecore-libass.XXXXXX")"
trap 'rm -rf -- "$WORK"' EXIT
curl -fsSL -o "$WORK/libass.tar.xz" "https://github.com/libass/libass/releases/download/$VERSION/libass-$VERSION.tar.xz"
echo "$SHA  $WORK/libass.tar.xz" | shasum -a 256 -c - >/dev/null
tar -xf "$WORK/libass.tar.xz" -C "$WORK"
cd "$WORK/libass-$VERSION"
patch -p1 < "$ROOT/mac/libass-patches/coretext-ideogrammi-v$VERSION.patch"
./configure --disable-static --disable-fontconfig --disable-dependency-tracking --prefix="$WORK/out" > configure.log 2>&1 || { tail -20 configure.log; exit 1; }
make -j"$(sysctl -n hw.ncpu)" > make.log 2>&1 || { tail -20 make.log; exit 1; }
make install > /dev/null 2>&1
mkdir -p "$(dirname "$OUT")"
cp "$WORK/out/lib/libass.9.dylib" "$OUT"
echo "libass $VERSION corretta: $OUT"
