"""Fetch the CC0 terrain layer sources named in a manifest (terrain material stack plan, Task 3).

usage: python -I fetch_cc0.py <manifest.json> <out_dir>

For every entry of manifest["layers"] writes <out_dir>/<layer>/{albedo,normal,height}.png and prints the
sha256 of each file. An entry is either
  - a zip ("download": URL of a 1K-PNG zip, as ambientCG ships them): "files" name the members to take,
    by exact name or by SUFFIX (e.g. "_Color.png", "_NormalGL.png", "_Displacement.png"); or
  - direct files ("download": ""): "files" values are https URLs (Poly Haven's per-map PNGs).
"normalConvention" is recorded for the builder (it flips G for "DirectX"); nothing is converted here.
Each download goes to a fresh temp dir; only the named files are extracted, under OUR names, so nothing
in an archive can choose a path. A failed entry prints a warning and the batch goes on (exit 0).
Standard library only, so it runs under `python -I`. If Pillow is importable, each map is also COMPACTED
for the repo: a 16-bit height becomes 8-bit (the terrain builder keeps 8 bits of height anyway) and every PNG
is re-encoded losslessly at maximum compression (about halves a 1K set). The printed sha256 is of the
written file.
"""
import hashlib
import json
import os
import shutil
import sys
import tempfile
import urllib.request
import zipfile

USER_AGENT = "terrain-layer-fetch/1.0"
MAPS = ("albedo", "normal", "height")


def _download(url, dest):
    if not url.startswith("https://"):
        raise ValueError("refusing a non-https URL: " + url)
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=120) as r, open(dest, "wb") as f:
        shutil.copyfileobj(r, f)


def _member(names, wanted):
    if wanted in names:
        return wanted
    hits = [n for n in names if n.endswith(wanted) and not n.endswith("/")]
    if len(hits) == 1:
        return hits[0]
    raise KeyError(f"{wanted!r}: {len(hits)} matches in the archive")


def _sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _compact(path):
    try:
        from PIL import Image
    except ImportError:
        return False
    im = Image.open(path)
    im.load()
    if im.mode in ("I;16", "I;16B", "I"):
        # 16-bit -> 8-bit with rounding; stdlib-only math so numpy is not needed
        im = im.point(lambda v: v / 257.0, "F").point(lambda v: v + 0.5).convert("L") if im.mode == "I" else \
             im.convert("I").point(lambda v: v / 257.0, "F").point(lambda v: v + 0.5).convert("L")
    im.save(path, "PNG", optimize=True, compress_level=9)
    return True


def fetch_entry(e, out_dir):
    layer = e["layer"]
    files = e.get("files") or {}
    dest_dir = os.path.join(out_dir, layer)
    tmp = tempfile.mkdtemp(prefix="cc0_")
    try:
        staged = {}
        if e.get("download"):
            zpath = os.path.join(tmp, "set.zip")
            _download(e["download"], zpath)
            with zipfile.ZipFile(zpath) as z:
                names = z.namelist()
                for m in MAPS:
                    if not files.get(m):
                        continue
                    target = os.path.join(tmp, m + ".png")
                    with z.open(_member(names, files[m])) as src, open(target, "wb") as dst:
                        shutil.copyfileobj(src, dst)
                    staged[m] = target
        else:
            for m in MAPS:
                if files.get(m):
                    target = os.path.join(tmp, m + ".png")
                    _download(files[m], target)
                    staged[m] = target
        if "albedo" not in staged or "normal" not in staged:
            raise KeyError("albedo and normal are required")
        os.makedirs(dest_dir, exist_ok=True)
        for m, p in staged.items():
            final = os.path.join(dest_dir, m + ".png")
            shutil.copyfile(p, final)
            compacted = _compact(final)
            print(f"  {layer}/{m}.png  sha256 {_sha(final)}{'  (compacted)' if compacted else ''}")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def main(argv):
    if len(argv) != 3:
        print(__doc__)
        return 2
    with open(argv[1], encoding="utf-8") as f:
        manifest = json.load(f)
    entries = manifest.get("layers", [])
    if not entries:
        print("manifest has no layers: nothing to fetch")
    for e in entries:
        try:
            print(f"{e.get('layer')}: {e.get('provider')} {e.get('assetId')} ({e.get('license')})")
            fetch_entry(e, argv[2])
        except Exception as ex:  # one bad entry never aborts the batch
            print(f"WARNING {e.get('layer')}: {ex}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
