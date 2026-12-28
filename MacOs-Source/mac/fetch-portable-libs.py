#!/usr/bin/env python3
"""Librerie di Homebrew compilate per macOS 15, da mettere nel pacchetto al posto di quelle installate.

Homebrew installa le librerie compilate per il macOS di chi costruisce l'app: su un Mac con macOS 27 ffmpeg e altre
dichiarano 27.0 come minimo, e l'app non era garantita sui sistemi precedenti. Qui si scaricano le STESSE versioni
installate, nella variante arm64_sequoia, senza toccare l'installazione di Homebrew. Le usa bundle-native-libs.py.

Uso: python3 mac/fetch-portable-libs.py <cartella di uscita> <file di Homebrew>...
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
from concurrent.futures import ThreadPoolExecutor

BREW = os.environ.get("HOMEBREW_PREFIX", "/opt/homebrew")
CELLAR = os.path.join(BREW, "Cellar") + "/"
LIMIT = 15
TAG = "arm64_sequoia"


def run(*args):
    return subprocess.run(args, check=True, capture_output=True, text=True).stdout


def minos(path):
    values = [l.split()[1] for l in run("vtool", "-show-build", path).splitlines() if l.strip().startswith(("minos", "version "))]
    return float(".".join(values[0].split(".")[:2])) if values else 0.0


def curl(url, *extra):
    return subprocess.run(["curl", "-fsSL", "--retry", "3", "-H", "Authorization: Bearer QQ==", *extra, url],
                          check=True, capture_output=True).stdout


def fetch(out, keg):
    """keg = "nome/versione" come nella Cellar."""
    target = os.path.join(out, "Cellar", keg)
    if os.path.isdir(target):
        return f"{keg}: gia' pronta"
    name, version = keg.split("/")
    repo = "https://ghcr.io/v2/homebrew/core/" + name.replace("@", "/").replace("+", "x")
    receipt = json.load(open(os.path.join(CELLAR, keg, "INSTALL_RECEIPT.json")))
    rebuild = (receipt.get("source", {}).get("versions", {}) or {}).get("bottle_rebuild") or 0
    index = None
    for tag in ([f"{version}-{rebuild}"] if rebuild else []) + [version, f"{version}-1", f"{version}-2"]:
        try:
            index = json.loads(curl(f"{repo}/manifests/{tag}", "-H", "Accept: application/vnd.oci.image.index.v1+json"))
            break
        except subprocess.CalledProcessError:
            continue
    if index is None:
        raise SystemExit(f"{keg}: versione non trovata negli archivi di Homebrew (brew upgrade {name})")
    digest = next((m["annotations"]["sh.brew.bottle.digest"] for m in index["manifests"]
                   if m["annotations"].get("org.opencontainers.image.ref.name", "").split(".")[-1] == TAG
                   or f".{TAG}" in m["annotations"].get("org.opencontainers.image.ref.name", "")), None)
    if not digest:
        raise SystemExit(f"{keg}: nessuna variante {TAG}")
    data = curl(f"{repo}/blobs/sha256:{digest}")
    if hashlib.sha256(data).hexdigest() != digest:
        raise SystemExit(f"{keg}: impronta diversa da quella di Homebrew")
    with tempfile.TemporaryDirectory(dir=out) as work:
        archive = os.path.join(work, "bottle.tar.gz")
        open(archive, "wb").write(data)
        with tarfile.open(archive) as tar:
            tar.extractall(work, filter="tar")
        source = os.path.join(work, name, version)
        for folder in ("lib", "bin"):
            base = os.path.join(source, folder)
            for f in os.listdir(base) if os.path.isdir(base) else []:
                p = os.path.join(base, f)
                if os.path.islink(p) or not os.path.isfile(p) or open(p, "rb").read(4) != b"\xcf\xfa\xed\xfe":
                    continue
                os.chmod(p, 0o755)
                args = []
                real = lambda r: r.replace("@@HOMEBREW_PREFIX@@", BREW).replace("@@HOMEBREW_CELLAR@@", CELLAR[:-1])
                own = run("otool", "-D", p).splitlines()[1:]
                if own and "@@" in own[0]:
                    args += ["-id", real(own[0])]
                for l in run("otool", "-L", p).splitlines()[1:]:
                    ref = l.strip().split(" (")[0]
                    if "@@" in ref and ref not in own:
                        args += ["-change", ref, real(ref)]
                if args:
                    subprocess.run(["install_name_tool", *args, p], check=True, capture_output=True)
                subprocess.run(["codesign", "--force", "--sign", "-", p], check=True, capture_output=True)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        shutil.move(source, target)
    return f"{keg}: scaricata per macOS {LIMIT}"


def main():
    out, files = os.path.abspath(sys.argv[1]), [os.path.realpath(f) for f in sys.argv[2:]]
    os.makedirs(out, exist_ok=True)
    kegs = sorted({"/".join(f[len(CELLAR):].split("/")[:2]) for f in files if f.startswith(CELLAR) and minos(f) > LIMIT})
    with ThreadPoolExecutor(4) as pool:
        for line in pool.map(lambda k: fetch(out, k), kegs):
            print(line)


if __name__ == "__main__":
    main()
