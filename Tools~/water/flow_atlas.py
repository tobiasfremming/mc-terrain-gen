"""Bakes the stream texture atlas (water: streams as flowing water, not rectangles; 2026-12-18).

Output: Resources/Water/WaterFlowAtlas.bytes (a PNG, loaded at runtime as a LINEAR repeating texture by WaterRivers)
and a preview next to this script. 256 x 512 RGBA8, tileable both ways, v = along the flow (1 tile = 8 m), u across
(1 tile = 4 m):
  R  flow streaks: long, thin, slightly wavy streaks along the flow (the sheen of moving water).
  G  foam lines: thin lines of foam stretched along the flow, merging and splitting (cellular edges, stretched).
  B  riffles: short bands across the flow, broken, for the surface over shallow beds and rapids.
  A  edge noise: a slow, blobby field for an irregular bank line.
One seed; periodic by construction.
"""
import numpy as np, os
from PIL import Image

W, H = 256, 512
rng = np.random.default_rng(2612)

def filtered(sx, sy):
    n = rng.standard_normal((H, W))
    fy = np.fft.fftfreq(H)[:, None]; fx = np.fft.fftfreq(W)[None, :]
    g = np.exp(-((fx * sx) ** 2 + (fy * sy) ** 2) * 2 * np.pi ** 2)
    r = np.real(np.fft.ifft2(np.fft.fft2(n) * g))
    return (r - r.mean()) / (r.std() + 1e-9)

def norm01(a):
    return np.clip((a - a.min()) / (a.max() - a.min() + 1e-9), 0, 1)

ys, xs = np.mgrid[0:H, 0:W]
# R: streaks: anisotropic noise warped sideways by a slow field (wavy)
warp = filtered(40, 120) * 6.0
xw = (xs + warp) % W
base = filtered(2.2, 70)
r = norm01(base[ys, xw.astype(int)])
r = r ** 1.4

# G: foam lines: cellular distance on a torus, stretched along v, edges = lines
pts = rng.random((70, 2)) * [W, H]
d1 = np.full((H, W), 1e9); d2 = np.full((H, W), 1e9)
wx = xs + filtered(14, 30) * 9.0; wy = ys + filtered(20, 20) * 14.0   # organic, not polygonal
for px, py in pts:
    dx = np.abs(wx - px) % W; dx = np.minimum(dx, W - dx)
    dy = np.abs(wy - py) % H; dy = np.minimum(dy, H - dy)
    d = np.sqrt((dx * 1.0) ** 2 + (dy * 0.18) ** 2)
    d2 = np.where(d < d1, d1, np.minimum(d2, d))
    d1 = np.minimum(d1, d)
edge = d2 - d1
g = np.clip(1 - edge / 5.0, 0, 1) ** 2
g *= norm01(filtered(12, 40)) * 0.6 + 0.4           # lines come and go
g = norm01(g)

# B: riffles: bands across the flow, broken
band = np.sin((ys / H) * 2 * np.pi * 24 + filtered(30, 20) * 1.2)
b = norm01(np.maximum(band, 0) ** 2 * np.clip(norm01(filtered(10, 5)) * 2.2 - 1.0, 0, 1))

# A: edge noise
a = norm01(filtered(18, 30))

img = np.stack([r, g, b, a], -1)
img8 = (np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8)
here = os.path.dirname(os.path.abspath(__file__))
out = os.path.join(here, "..", "..", "Resources", "Water")
os.makedirs(out, exist_ok=True)
png = os.path.join(out, "WaterFlowAtlas.png")
Image.fromarray(img8, "RGBA").save(png)
os.replace(png, os.path.join(out, "WaterFlowAtlas.bytes"))
Image.fromarray(np.concatenate([img8[..., k] for k in range(4)], 1)).save(os.path.join(here, "flow_atlas_preview.png"))
print("baked", out)
