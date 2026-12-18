"""Bakes the waterfall texture atlas (water: fall bodies as strands, 2026-12-18).

Output: Resources/Water/WaterFallAtlas.bytes (a PNG, loaded at runtime as a LINEAR texture by WaterRivers) and a
preview next to this script. 256 x 512 RGBA8, tileable in both directions:
  R  strand streak: the alpha of one falling strand - u across the strand (a frayed, noise-widened core), v along
     it: long streaks (anisotropic filtered noise, ~1/16 across, ~1 along) breaking into packets.
  G  clumps / foam: billowy blobs (inverted cellular + filtered noise), for whitewater clumps and the breakup.
  B  fine crests: high-frequency streaks along v (bright crests, darker gaps between them).
  A  1.
Periodic by construction (noise filtered in the frequency domain; cellular on a torus). One seed.
"""
import numpy as np, sys, os
from PIL import Image

W, H = 256, 512
rng = np.random.default_rng(1218)

def filtered(sx, sy, power=1.0):
    """Periodic noise: white noise low-passed with an anisotropic gaussian (sx, sy: feature size in texels)."""
    n = rng.standard_normal((H, W))
    fy = np.fft.fftfreq(H)[:, None]; fx = np.fft.fftfreq(W)[None, :]
    g = np.exp(-((fx * sx) ** 2 + (fy * sy) ** 2) * 2 * np.pi ** 2)
    r = np.real(np.fft.ifft2(np.fft.fft2(n) * g))
    r = (r - r.mean()) / (r.std() + 1e-9)
    return r

def norm01(a):
    return np.clip((a - a.min()) / (a.max() - a.min() + 1e-9), 0, 1)

ys, xs = np.mgrid[0:H, 0:W]
u = (xs + 0.5) / W
# R: a strand: core across u (width wobbling along v), long streaks inside, frayed edges, packets along v
wob = 0.16 + 0.07 * filtered(30, 90)                 # half-width wobble
edge = filtered(6, 40) * 0.06                          # fraying
d = np.abs(u - 0.5) + edge
core = np.clip(1 - (d / np.clip(wob + 0.12, 0.08, 0.45)) ** 2, 0, 1)
streak = norm01(0.7 * filtered(5, 120) + 0.5 * filtered(2.5, 60))
packets = norm01(filtered(40, 70))
r = core * (0.35 + 0.65 * streak) * np.clip(0.45 + 0.9 * packets, 0, 1)
r = np.clip((r - 0.08) / 0.75, 0, 1)

# G: clumps: inverted cellular (on a torus) mixed with billowy noise
pts = rng.random((48, 2)) * [W, H]
best = np.full((H, W), 1e9)
for px, py in pts:
    dx = np.abs(xs - px); dx = np.minimum(dx, W - dx)
    dy = np.abs(ys - py); dy = np.minimum(dy, H - dy)
    best = np.minimum(best, np.sqrt(dx * dx + (dy * 0.6) ** 2))
cell = 1 - norm01(best)
bill = norm01(np.abs(filtered(10, 14)))
g = norm01(0.6 * cell ** 1.5 + 0.4 * (1 - bill))

# B: fine crests along v
b = norm01(np.maximum(filtered(1.6, 25), 0) ** 0.8 + 0.3 * filtered(1.2, 6))

img = np.stack([r, g, b, np.ones_like(r)], -1)
img8 = (np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8)
here = os.path.dirname(os.path.abspath(__file__))
out = os.path.join(here, "..", "..", "Resources", "Water")
os.makedirs(out, exist_ok=True)
Image.fromarray(img8, "RGBA").save(os.path.join(out, "WaterFallAtlas.png"))
os.replace(os.path.join(out, "WaterFallAtlas.png"), os.path.join(out, "WaterFallAtlas.bytes"))
prev = np.concatenate([img8[..., 0], img8[..., 1], img8[..., 2]], 1)
Image.fromarray(prev).save(os.path.join(here, "fall_atlas_preview.png"))
print("baked", out)
