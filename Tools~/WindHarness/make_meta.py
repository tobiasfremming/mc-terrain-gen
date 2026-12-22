"""Writes a .meta (fresh guid, final newline) for every given asset path that has none. python make_meta.py <path> ..."""
import os, sys, uuid
for p in sys.argv[1:]:
    m = p + ".meta"
    if os.path.exists(m): continue
    g = uuid.uuid4().hex
    tail = "" if p.endswith(".cs") else ("folderAsset: yes\n" if os.path.isdir(p) else "") + \
        ("TextScriptImporter" if p.endswith(".md") else "NativeFormatImporter" if p.endswith(".asset") else "DefaultImporter") + \
        ":\n  externalObjects: {}\n" + ("  mainObjectFileID: 11400000\n" if p.endswith(".asset") else "") + "  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
    open(m, "w", newline="\n").write(f"fileFormatVersion: 2\nguid: {g}\n{tail}"); print(m, g)
