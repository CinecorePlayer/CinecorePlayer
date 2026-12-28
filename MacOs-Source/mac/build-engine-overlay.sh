#!/usr/bin/env bash
# Motore madVR / MPC Video Renderer per Mac: i pezzi che entrano nell'app (Contents/Resources/Engine), compreso Wine
# alleggerito (wine.tar.xz). I filtri l'app li scarica dai siti ufficiali al primo avvio (MacEngine):
# madVR (madshi.net), MPC Video Renderer, LAV Filters, XySubFilter (GitHub degli autori)
# e il prefisso di Windows lo crea Wine stesso (wineboot) sul Mac dell'utente.
#
# Presi dal motore di sviluppo dist/mac/runtime (mac/build-runtime.sh), quello provato:
#   - Cinecore-Wine.app: MetalSharp Wine 6.0 ARM64 con le patch di mac/wine-patches, solo i file che servono
#   - quartz.dll di DirectShow ricompilata (system32 del prefisso)
#   - impostazioni di madVR (settings.bin/.bak e il blocco "Settings" del registro), di LAV, MPC-VR e XySubFilter,
#     modalita' Retina del driver Mac di Wine: in cinecore-settings.reg
#   - CinecoreVideoToolbox.dll (decodifica HEVC con VideoToolbox)
# Il manifesto (mac/engine-manifest.json) fissa le impronte SHA-256 di tutto: archivi ufficiali, file presi da ognuno
# e pezzi nostri. Uso: bash mac/build-engine-overlay.sh [versione]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${1:-$(date +%Y.%m.%d)}"
SRC="$ROOT/dist/mac/runtime"
APPNAME="Cinecore-Wine.app"
P="$SRC/prefix"
OUT="$ROOT/dist/engine-pack/overlay"
CACHE="$ROOT/dist/engine-pack/components-cache"
[[ -x "$SRC/$APPNAME/Contents/MacOS/wine" && -d "$P/drive_c" ]] || { echo "Manca il motore di sviluppo in $SRC" >&2; exit 1; }
rm -rf "$OUT"; mkdir -p "$OUT" "$CACHE"
# xz e' veloce da aprire (2 s) e lo legge il tar di macOS.
tar -C "$SRC/$APPNAME" -cf - Contents | xz -9e -T0 > "$OUT/wine.tar.xz"

python3 - "$ROOT" "$SRC" "$APPNAME" "$P" "$OUT" "$CACHE" "$VERSION" <<'PY'
import sys, os, json, hashlib, shutil, urllib.request, zipfile, re, pathlib
root, src, appname, prefix, out, cache, version = sys.argv[1:8]
def sha(data): return hashlib.sha256(data).hexdigest()
def sha_file(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""): h.update(c)
    return h.hexdigest()

overlay = []
def add(src_path, rel):
    dst = os.path.join(out, rel)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    shutil.copy2(src_path, dst)
    overlay.append({"path": rel, "sha256": sha_file(dst), "size": os.path.getsize(dst)})

# Impostazioni di serie: quelle di mac/engine-settings, non quelle del prefisso di chi prepara (sono sue).
settings = os.path.join(root, "mac", "engine-settings")
add(os.path.join(settings, "quartz.dll"), "prefix/drive_c/windows/system32/quartz.dll")
for n in ["settings.bin", "settings.bak"]: add(os.path.join(settings, n), f"prefix/drive_c/Cinecore/madVR/{n}")
add(os.path.join(src, "CinecoreVideoToolbox.dll"), "CinecoreVideoToolbox.dll")
add(os.path.join(settings, "cinecore-settings.reg"), "cinecore-settings.reg")

# Componenti ufficiali: archivio (impronta fissata) e, per ognuno, i file che il motore usa (identici al prefisso).
components = []
for c in json.load(open(os.path.join(root, "mac", "engine-components.json")))["components"]:
    archive = pathlib.Path(cache, c["sha256"] + ".zip")
    if not archive.exists():
        data = urllib.request.urlopen(urllib.request.Request(c["url"], headers={"User-Agent": "CinecorePlayer-Build"}), timeout=120).read()
        if sha(data) != c["sha256"]: sys.exit(c["name"] + ": archivio ufficiale cambiato, aggiorna mac/engine-components.json")
        archive.write_bytes(data)
    files = []
    with zipfile.ZipFile(archive) as z:
        for info in z.infolist():
            if info.is_dir() or not info.filename.startswith(c["zipRoot"]): continue
            rel = info.filename[len(c["zipRoot"]):]
            target = os.path.join(prefix, c["dest"], rel)
            if not os.path.isfile(target): continue
            data = z.read(info)
            if sha(data) != sha_file(target): sys.exit(f"{c['name']}: {rel} diverso dal prefisso di sviluppo")
            files.append({"zip": info.filename, "path": c["dest"] + "/" + rel, "sha256": sha(data), "size": len(data)})
    components.append({"name": c["name"], "version": c["version"], "url": c["url"], "sha256": c["sha256"],
                       "size": archive.stat().st_size, "files": files})
    print(f"  {c['name']} {c['version']}: {len(files)} file")

# Ogni file della cartella C:\Cinecore del prefisso di sviluppo deve arrivare: da un archivio ufficiale o dai pezzi nostri.
have = {f["path"] for c in components for f in c["files"]} | {o["path"][len("prefix/"):] for o in overlay if o["path"].startswith("prefix/")}
for dp, dn, fn in os.walk(os.path.join(prefix, "drive_c", "Cinecore")):
    for n in fn:
        rel = os.path.relpath(os.path.join(dp, n), prefix)
        if rel not in have and not rel.endswith(".off"):
            print("  (non arriva, non serve al motore):", rel)

wine = os.path.join(out, "wine.tar.xz")
runtime = {"name": "MetalSharp Wine", "version": "6.0", "archive": "wine.tar.xz", "sha256": sha_file(wine), "size": os.path.getsize(wine)}
register = ["drive_c/Cinecore/LAV/LAVSplitter.ax", "drive_c/Cinecore/LAV/LAVVideo.ax", "drive_c/Cinecore/LAV/LAVAudio.ax",
            "drive_c/Cinecore/madVR/madVR64.ax", "drive_c/Cinecore/MPCVR/MpcVideoRenderer64.ax", "drive_c/Cinecore/XySubFilter/XySubFilter.dll"]
installed = 600_000_000  # Wine 0,38 GB, prefisso con le DLL in collegamenti, filtri, cache
manifest = {"version": version, "runtime": runtime, "components": components, "overlay": overlay,
            "register": register, "installedSize": installed}
pathlib.Path(root, "mac", "engine-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
print(f"Pezzi nostri: {len(overlay)} file, {sum(o['size'] for o in overlay) / 1e6:.1f} MB in {out}")
PY
echo "Manifesto: $ROOT/mac/engine-manifest.json (lo copia build-native-app.sh insieme ai pezzi nostri)"
