"""Pack ambientCG sets into the repo's Ground texture files.

Re-run:  python -I Tools~/GroundTextures/pack_masks.py <extracted_set_dir> <AssetId> <Layer> [out_dir]
  e.g.   python -I Tools~/GroundTextures/pack_masks.py scratch/Ground048 Ground048 Soil Textures/Ground
Input dir must hold <AssetId>_2K-JPG_Color/NormalGL/Roughness/AmbientOcclusion/Displacement.jpg.
Output (out_dir, default Textures/Ground):
  Ground_<Layer>_Albedo.jpg  2K, sRGB, re-encoded q86 to fit the size budget
  Ground_<Layer>_Normal.jpg  2K, OpenGL (+Y), q92, 4:4:4
  Ground_<Layer>_Mask.png    1K linear: R=roughness G=AO B=height A=255
Missing roughness -> 0.85; missing AO -> 1; missing height -> blurred albedo luminance (synthesized).
"""
import os, sys
from PIL import Image, ImageFilter, ImageFile
ImageFile.MAXBLOCK = 1 << 27  # optimize=True needs a big encoder buffer for 2K JPGs

def load(d, a, kind):
    p = os.path.join(d, f"{a}_2K-JPG_{kind}.jpg")
    return Image.open(p) if os.path.exists(p) else None

def main():
    d, a, layer = sys.argv[1:4]
    out = sys.argv[4] if len(sys.argv) > 4 else "Textures/Ground"
    os.makedirs(out, exist_ok=True)
    col = load(d, a, "Color").convert("RGB")
    nrm = load(d, a, "NormalGL").convert("RGB")
    col.save(os.path.join(out, f"Ground_{layer}_Albedo.jpg"), quality=86, optimize=True, subsampling=2)
    nrm.save(os.path.join(out, f"Ground_{layer}_Normal.jpg"), quality=92, optimize=True, subsampling=0)
    S = (1024, 1024)
    rough = load(d, a, "Roughness"); ao = load(d, a, "AmbientOcclusion"); h = load(d, a, "Displacement")
    r = rough.convert("L").resize(S, Image.LANCZOS) if rough else Image.new("L", S, int(0.85 * 255))
    g = ao.convert("L").resize(S, Image.LANCZOS) if ao else Image.new("L", S, 255)
    if h: b = h.convert("L").resize(S, Image.LANCZOS)
    else: b = col.convert("L").resize(S, Image.LANCZOS).filter(ImageFilter.GaussianBlur(3))
    Image.merge("RGBA", (r, g, b, Image.new("L", S, 255))).save(os.path.join(out, f"Ground_{layer}_Mask.png"), optimize=True)

main()
