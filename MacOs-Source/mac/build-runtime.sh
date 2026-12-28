#!/usr/bin/env bash
# Motore di sviluppo del player in dist/mac/runtime: Wine alleggerito (mac/build-wine-slim.py) e il suo prefisso, creati
# come fa l'app (MacEngine). Da qui build-engine-overlay.sh prende Wine; l'app nella cartella del progetto lo usa cosi' com'e'.
# Uso: bash mac/build-runtime.sh WINE_COMPLETO.app CARTELLA_FILTRI   (LAV, madVR, MPCVR, XySubFilter)
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"; FULL="$1"; FILTERS="$2"; R="$ROOT/dist/mac/runtime"; S="$ROOT/mac/engine-settings"
[[ ! -e "$R" ]] || { echo "Esiste gia': $R" >&2; exit 1; }
mkdir -p "$R"; python3 -I -B "$ROOT/mac/build-wine-slim.py" "$FULL" "$R/Cinecore-Wine.app"
B="$R/Cinecore-Wine.app/Contents/MacOS"; X="$R/prefix"
w() { env WINEPREFIX="$X" WINEDEBUG=-all WINEDLLOVERRIDES="mscoree,mshtml=" perl -e 'alarm 60; exec @ARGV' "$B/wine" "$@" >/dev/null 2>&1 || { echo "non riuscito: $*" >&2; exit 1; }; }
w wineboot -i; env WINEPREFIX="$X" perl -e 'alarm 60; exec @ARGV' "$B/wineserver" -w
for u in "$X"/drive_c/users/*/*; do if [[ -L "$u" ]]; then rm "$u"; mkdir "$u"; fi; done
cp -cR "$FILTERS" "$X/drive_c/Cinecore"; cp "$S"/settings.b* "$X/drive_c/Cinecore/madVR/"; cp "$S/quartz.dll" "$X/drive_c/windows/system32/"
for f in LAV/LAVSplitter.ax LAV/LAVVideo.ax LAV/LAVAudio.ax madVR/madVR64.ax MPCVR/MpcVideoRenderer64.ax XySubFilter/XySubFilter.dll; do w regsvr32 /s "C:\\Cinecore\\${f//\//\\}"; done
w regedit /S "Z:${S//\//\\}\\cinecore-settings.reg"; env WINEPREFIX="$X" perl -e 'alarm 60; exec @ARGV' "$B/wineserver" -w
echo "Creato: $R ($(du -sh "$R" | cut -f1))"
