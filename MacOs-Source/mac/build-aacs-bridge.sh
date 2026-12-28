#!/usr/bin/env bash
# Ponte AACS / BD+ per madVR / MPC-VR: libaacs.dll e libbdplus.dll (Windows, accanto a VideoHost.exe) + cinecoreaacs.so (macOS, caricata nel
# processo di Wine). La decifratura dei Blu-ray protetti la fa il Mac con MakeMKV o libaacs, come per MPV.
# Uso: bash mac/build-aacs-bridge.sh [cartella di uscita]   (predefinita: dist/mac-native/aacs-bridge)
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
out="${1:-$root/dist/mac-native/aacs-bridge}"
src="$root/mac-native/AacsBridge"
mkdir -p "$out"
x86_64-w64-mingw32-gcc -std=c11 -O2 -Wall -Wextra -Werror -shared -I"$src" "$src/aacs_windows.c" \
    -o "$out/libaacs.dll"
x86_64-w64-mingw32-gcc -std=c11 -O2 -Wall -Wextra -Werror -shared -I"$src" "$src/bdplus_windows.c" \
    -o "$out/libbdplus.dll"
xcrun clang -arch arm64 -mmacosx-version-min=15.0 -std=c11 -O2 -Wall -Wextra -Werror -shared -fvisibility=hidden \
    -I"$src" "$src/aacs_unix.c" -o "$out/cinecoreaacs.so"
codesign --force --sign - "$out/cinecoreaacs.so" >/dev/null 2>&1 || true
echo "ponte AACS/BD+: $out/libaacs.dll, $out/libbdplus.dll, $out/cinecoreaacs.so"
