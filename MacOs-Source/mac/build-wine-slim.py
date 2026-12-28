#!/usr/bin/env python3
"""Wine alleggerito per madVR e MPC Video Renderer: parte da MetalSharp Wine con le nostre patch (mac/wine-patches) e tiene
solo i file di mac/wine-slim.json con le loro dipendenze. Niente programmi a 32 bit, Mullion, DXVK, VKD3D, GStreamer, Mono.
La grafica Direct3D la fa CineMT, accanto a VideoHost.exe.

Uso: python3 mac/build-wine-slim.py <MetalSharp-Wine .app> <uscita .app>
"""
import importlib.util, json, os, re, shutil, struct, subprocess, sys
here = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("slim_engine", os.path.join(here, "slim-engine.py")); slim = importlib.util.module_from_spec(spec); spec.loader.exec_module(slim)
src, out = (os.path.join(os.path.abspath(p), "Contents") for p in sys.argv[1:3])
if os.path.exists(out): sys.exit("esiste gia': " + out)
names = json.load(open(os.path.join(here, "wine-slim.json")))
dll = os.path.join(src, "lib/wine/aarch64-windows"); have = {f.lower(): f for f in os.listdir(dll)}; barred = set(names["esclusi"])


def imports(path):
    """DLL importate (anche in ritardo) e quelle a cui inoltra le funzioni."""
    b = open(path, "rb").read(); found = set()
    if b[:2] != b"MZ": return found
    pe, = struct.unpack_from("<I", b, 0x3c); n, = struct.unpack_from("<H", b, pe + 6); size, = struct.unpack_from("<H", b, pe + 20); o = pe + 24
    dirs = o + (96 if struct.unpack_from("<H", b, o)[0] == 0x10b else 112)
    sections = [struct.unpack_from("<IIII", b, o + size + 40 * i + 8) for i in range(n)]

    def at(rva): return next((rva - va + raw for vs, va, rs, raw in sections if va <= rva < va + max(vs, rs)), None)
    def text(rva): q = at(rva); return b[q:b.index(b"\0", q)].decode("latin1").lower()
    for index, step, field in ((1, 20, 12), (13, 32, 4)):
        rva, = struct.unpack_from("<I", b, dirs + 8 * index)
        q = at(rva) if rva else None
        while q is not None:
            name, = struct.unpack_from("<I", b, q + field)
            if not name: break
            found.add(text(name)); q += step
    rva, length = struct.unpack_from("<II", b, dirs)
    if rva:
        q = at(rva); count, = struct.unpack_from("<I", b, q + 20); table = at(struct.unpack_from("<I", b, q + 28)[0])
        for i in range(count):
            f, = struct.unpack_from("<I", b, table + 4 * i)
            if rva <= f < rva + length: t = text(f).rsplit(".", 1)[0]; found.add(t if "." in t else t + ".dll")
    return found


keep, todo = set(), [x.lower() for x in names["necessari"] + names["margine"] if x.lower() in have]
missing = [x for x in names["necessari"] if x.lower() not in have]
if missing: sys.exit("mancano file necessari: " + ", ".join(missing))
while todo:
    x = todo.pop()
    if x in keep or x in barred: continue
    keep.add(x); todo += [i for i in imports(os.path.join(dll, have[x])) if i in have]

os.makedirs(os.path.join(out, "lib/wine/aarch64-windows")); os.makedirs(os.path.join(out, "lib/wine/aarch64-unix"))
for x in keep:
    data = open(os.path.join(dll, have[x]), "rb").read(); target = os.path.join(out, "lib/wine/aarch64-windows", have[x])
    open(target, "wb").write(slim.strip_debug(data) or data)
# Parte Mac di ogni DLL tenuta, e le librerie da cui dipende.
unix = os.path.join(src, "lib/wine/aarch64-unix"); libs, todo = set(), []
for f in os.listdir(unix):
    stem = f.rsplit(".", 1)[0]
    if f == "wine" or f.endswith(".so") and (stem == "ntdll" or any(stem + e in keep for e in (".dll", ".drv", ".sys", ".exe"))):
        shutil.copy2(os.path.join(unix, f), os.path.join(out, "lib/wine/aarch64-unix", f), follow_symlinks=False); todo.append(os.path.join(unix, f))
for f in ("MacOS", "Resources", "Info.plist"):
    p = os.path.join(src, f)
    shutil.copytree(p, os.path.join(out, f), symlinks=True) if os.path.isdir(p) else shutil.copy2(p, os.path.join(out, f))
for f in os.listdir(os.path.join(out, "MacOS")):   # gli altri servono a compilare Wine o a scompattare giochi
    if f not in ("wine", "wineserver"): os.remove(os.path.join(out, "MacOS", f))
todo += [os.path.join(src, "MacOS", f) for f in ("wine", "wineserver")]
lib = os.path.join(src, "lib")
# Aperte per nome (dlopen): i caratteri, i certificati, il convertitore di shader di Apple che serve a CineMT.
todo += [os.path.join(lib, f) for f in os.listdir(lib) if re.match(r"lib(freetype|gnutls|metalirconverter|dxbcconverter)[.\d]*\.dylib$", f)]
while todo:
    p = todo.pop(); real = os.path.realpath(p)
    if os.path.dirname(p) == lib:
        if os.path.basename(p) in libs: continue
        libs.add(os.path.basename(p))
        if real != p and os.path.dirname(real) == os.path.realpath(lib): todo.append(os.path.join(lib, os.path.basename(real)))
    for line in subprocess.run(["otool", "-L", p], capture_output=True, text=True).stdout.splitlines()[1:]:
        q = os.path.join(lib, os.path.basename(line.split()[0]))
        if not line.split()[0].startswith(("/usr/lib", "/System")) and os.path.exists(q): todo.append(q)
for f in libs: shutil.copy2(os.path.join(lib, f), os.path.join(out, "lib", f), follow_symlinks=False)
for d in ("share/wine/nls", "share/wine/fonts", "share/licenses"):
    if os.path.isdir(os.path.join(src, d)): shutil.copytree(os.path.join(src, d), os.path.join(out, d), symlinks=True)
# MPC-VR compila gli shader col d3dcompiler_47 di Microsoft. DXC (Direct3D 12) e i metadati WinRT non servono: via anche da
# wine.inf, altrimenti la creazione del prefisso riprova all'infinito a copiarli.
os.makedirs(os.path.join(out, "share/wine/shadercompilers/arm64"))
shutil.copy2(os.path.join(src, "share/wine/shadercompilers/arm64/d3dcompiler_47.dll"), os.path.join(out, "share/wine/shadercompilers/arm64"))
inf = open(os.path.join(src, "share/wine/wine.inf"), encoding="latin1", newline="").read()
inf = inf.replace(",WinmdFiles", ""); section, lines = "", []
for line in inf.splitlines(keepends=True):
    t = line.strip().lower(); section = t if t.startswith("[") else section
    if t in ("dxcompiler.dll", "dxil.dll") or t == "copyfiles=shadercompilers.ntx86" or (section == "[winmdfiles]" and t.endswith(".winmd")): continue
    lines.append(line)
open(os.path.join(out, "share/wine/wine.inf"), "w", encoding="latin1", newline="").write("".join(lines))
# Il caricatore e' un collegamento verso una piccola app annidata, con la sua firma: si copia intera.
shutil.copytree(os.path.join(unix, "wine.app"), os.path.join(out, "lib/wine/aarch64-unix/wine.app"), symlinks=True)
if os.path.islink(os.path.join(src, "bin")): os.symlink(os.readlink(os.path.join(src, "bin")), os.path.join(out, "bin"))
subprocess.run(["/usr/bin/codesign", "--force", "--deep", "--sign", "-", os.path.dirname(out)], check=True, capture_output=True)
total = sum(os.lstat(os.path.join(r, f)).st_size for r, _, fs in os.walk(out) for f in fs)
print(f"{len(keep)} DLL, {len(libs)} librerie, {total / 1e6:.0f} MB")
