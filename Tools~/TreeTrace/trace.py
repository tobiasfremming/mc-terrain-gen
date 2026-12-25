#!/usr/bin/env python3
"""Tree trace (GPU trees Task 7m): measure the CHARACTER of a tree photographed (or rendered) against a plain light
background, so a procedural tree can be scored against it.

  python trace.py <image> [-o target.json] [--overlay overlay.png] [--border 6] [--label name]

Pipeline (every size is a fraction of the tree's own pixel height H, so a photo and a render compare at any scale):
  foreground   background colour = the median of the top / right / bottom border pixels; a pixel is tree when its
               colour is farther than BG_DIST (RGB, 0..255) from it; an opening + closing of 0.006 H, then the largest
               connected component (+ any piece within 0.03 H of it: needle tufts cut off by the threshold). A strip of
               --border px is ignored on every side (the reference has a dashed ruler at its left edge).
  foliage      tree pixels that are green: G - (R + B) / 2 > GREEN (the bark is grey or brown); the rest is wood.
  crown low    the row below which 1 % of the foliage lies (the lowest foliage; it bounds the bole fit and the hull).
  trunk line   the centroid of the tree pixels in each bare-bole row, a least-squares line x(y). lean = its angle off
               vertical, degrees (+ = leaning to image right). In the crown, left / right are taken about the vertical
               through the bole's top.
  masses       markers = the foliage after an opening of MASS_OPEN x H (only the cores of the separate masses survive),
               components smaller than 0.6 % of the foliage dropped; every foliage pixel then goes to its marker by a
               watershed on the foliage's distance transform. Masses that touch are split where they narrow (the
               horizontal-band + gap analysis was not needed: the watershed handles touching masses).
  main crown   the biggest masses until they hold MAIN_SHARE (80 %) of the mass area; crown_start = the 2nd percentile
               of their pixel heights / H, so a small low spray on one side does not set it (crown_low and low_spray =
               the foliage share below crown_start report the spray).
  per tree     height_px, crown_start (main crown bottom / H), crown_low, crown_w_over_h (foliage bbox width / crown height),
               lean_deg, asym (|foliage right - left of the vertical through the trunk BASE| / all foliage, signed in
               asym_signed: a crown hung out to one side of where the tree stands),
               sky_share (pixels inside the crown's convex hull that are not tree), mass_count, mass_offset (area-weighted
               mean |cx| of the masses: masses hung out to the sides at different heights), outline (the tree's
               closed + hole-filled silhouette on a 64 x 64 grid, x -0.5..0.5 H about the trunk base, y 0..H).
  per mass     cx (offset from the trunk line / H), cy (height of the centre / H), w and h (/ H), w_over_h,
               flatness (the underside = each column's lowest pixel, median-filtered over 0.03 H, central 60 %;
               1 - its median absolute residual about the best line / the same for a half-ellipse of that w, h:
               1 = straight, 0 = as round as an ellipse, < 0 = more broken; mass_flatness = over the main masses.
               At ~240 px it is noise per mass - score.py does not score it),
               ragged (outer perimeter, holes filled / convex hull perimeter, >= 1), dark_top / dark_bottom (mean luminance 0..1 of the
               upper / lower half of the mass) and under_dark = 1 - dark_bottom / dark_top (+ = darker underside).
"""
import argparse, json, os, sys
import numpy as np
from PIL import Image
from scipy import ndimage as ndi
from skimage import measure, morphology, segmentation

BG_DIST = 42.0
GREEN = 5.0
DENSE = 0.52      # foliage = green AND darker than DENSE x the background luminance (the light, see-through grey between
                  # the masses of a small photo is sky mixed with a few needles, not a mass)
MASS_OPEN = 0.022
MAIN_SHARE = 0.8   # the main crown: the biggest masses holding this share of the mass area
OUT_N = 64


def disk(r):
    r = max(1, int(round(r)))
    return morphology.disk(r)


def load(path):
    im = np.asarray(Image.open(path).convert('RGB')).astype(np.float64)
    return im


def foreground(im, border):
    H, W, _ = im.shape
    edge = np.concatenate([im[0, :], im[-1, :], im[:, -1]], 0)
    bg = np.median(edge, 0)
    d = np.sqrt(((im - bg) ** 2).sum(-1))
    fg = d > BG_DIST
    if border > 0:
        fg[:, :border] = False; fg[:, -border:] = False; fg[:border, :] = False; fg[-border:, :] = False
    rows = np.where(fg.any(1))[0]
    h0 = (rows.max() - rows.min() + 1) if len(rows) else H
    k = disk(0.006 * h0)
    fg2 = ndi.binary_closing(ndi.binary_opening(fg, k), k)
    lab, n = ndi.label(fg2)
    if n == 0:
        raise SystemExit('no foreground')
    sizes = ndi.sum(fg2, lab, range(1, n + 1))
    main = lab == (1 + int(np.argmax(sizes)))
    near = ndi.binary_dilation(main, disk(0.03 * h0))
    keep = main.copy()
    for i in range(1, n + 1):
        comp = lab == i
        if (comp & near).any():
            keep |= comp
    return keep & fg | main, bg


def trace(path, border=6, label=None):
    im = load(path)
    fg, bg = foreground(im, border)
    lum = (0.299 * im[..., 0] + 0.587 * im[..., 1] + 0.114 * im[..., 2]) / 255.0
    green = im[..., 1] - 0.5 * (im[..., 0] + im[..., 2])
    bg_lum = (0.299 * bg[0] + 0.587 * bg[1] + 0.114 * bg[2]) / 255.0
    fol = fg & (green > GREEN) & (lum < DENSE * bg_lum)
    fol = ndi.binary_opening(fol, np.ones((2, 2))) if fol.sum() > 400 else fol
    rows = np.where(fg.any(1))[0]
    top, bot = int(rows.min()), int(rows.max())
    Hpx = bot - top + 1
    yfrac = lambda y: (bot - y) / Hpx          # height above the ground / H

    # crown start: cumulative foliage from the ground
    frow = fol.sum(1).astype(float)
    tot = frow.sum()
    cum_from_ground = np.cumsum(frow[::-1])     # index 0 = bottom row of the image
    idx = np.searchsorted(cum_from_ground, 0.01 * tot)
    crown_bottom = im.shape[0] - 1 - idx        # image row
    crown_top = int(np.where(fol.any(1))[0].min())

    # trunk line from the bare bole (rows between crown_bottom + 2 % H and the ground)
    ys, xs = [], []
    for y in range(min(bot, crown_bottom + int(0.02 * Hpx)), bot + 1):
        c = np.where(fg[y])[0]
        if len(c):
            ys.append(y); xs.append(np.median(c))
    if len(ys) >= 3:
        A = np.stack([np.array(ys, float), np.ones(len(ys))], 1)
        (kx, bx), *_ = np.linalg.lstsq(A, np.array(xs, float), rcond=None)
    else:
        kx, bx = 0.0, float(np.median(np.where(fg[bot])[0]))
    lean = float(np.degrees(np.arctan(-kx)))   # x grows with image row (downward): -kx = rightward per unit of height
    # left / right are measured from the vertical through the bole's top (where the trunk enters the crown): the bole
    # line extrapolated up through the crown would wander off with any curve of the trunk
    x_bole_top = kx * crown_bottom + bx
    trunk_x = lambda y: np.where(np.asarray(y) >= crown_bottom, kx * np.asarray(y) + bx, x_bole_top)
    bole_w = float(np.median([np.sum(fg[y]) for y in ys])) if ys else 1.0

    # asymmetry: foliage right vs left of the vertical through the trunk BASE (where the tree stands): a crown hung out to
    # one side - the bole's lean plus a one-sided spread - counts, a balanced crown does not (fix round 1: the bole-top
    # vertical read the photo's lean-then-curve-back crown as balanced, 0.016)
    Y, X = np.nonzero(fol)
    side = X - (kx * bot + bx)
    right, left = float((side > 0).sum()), float((side < 0).sum())
    asym_signed = (right - left) / max(1.0, right + left)

    # crown hull sky share (the crown = tree pixels at or above the crown bottom)
    crown = fg.copy(); crown[crown_bottom + 1:, :] = False
    hull = morphology.convex_hull_image(crown) if crown.any() else crown
    sky_share = float(1.0 - (crown & hull).sum() / max(1, hull.sum()))
    fol_bbox_w = float(X.max() - X.min() + 1) if len(X) else 0.0
    crown_h = float(crown_bottom - crown_top + 1)

    # masses: markers from an opening, watershed on the distance transform
    mk = ndi.binary_opening(fol, disk(MASS_OPEN * Hpx))
    lab, n = ndi.label(mk)
    if n:
        sizes = ndi.sum(mk, lab, range(1, n + 1))
        for i, s in enumerate(sizes, 1):
            if s < 0.006 * fol.sum():
                lab[lab == i] = 0
    lab, _, _ = segmentation.relabel_sequential(lab)
    dist = ndi.distance_transform_edt(fol)
    masses_lab = segmentation.watershed(-dist, lab, mask=fol) if lab.max() > 0 else fol.astype(int)
    masses = []
    for i in range(1, int(masses_lab.max()) + 1):
        m = masses_lab == i
        if m.sum() < 0.004 * max(1, fol.sum()):
            continue
        yy, xx = np.nonzero(m)
        y0, y1, x0, x1 = yy.min(), yy.max(), xx.min(), xx.max()
        w, h = float(x1 - x0 + 1), float(y1 - y0 + 1)
        cy, cx = yy.mean(), xx.mean()
        # underside: the lowest pixel of each column, the central 80 % of the columns
        cols = np.arange(x0, x1 + 1)
        lo = np.array([yy[xx == c].max() if (xx == c).any() else np.nan for c in cols])
        # fix round 1: robust - the profile median-filtered over 0.03 H, the central 60 % of the columns, the median
        # absolute residual about the best line (single ragged tufts no longer dominate), against the same for a half-ellipse
        if (~np.isnan(lo)).sum() >= 3:
            lo = np.interp(cols, cols[~np.isnan(lo)], lo[~np.isnan(lo)])
            lo = ndi.median_filter(lo, size=max(3, int(round(0.03 * Hpx))), mode='nearest')
        k0, k1 = int(0.2 * len(cols)), max(int(0.2 * len(cols)) + 3, int(np.ceil(0.8 * len(cols))))
        cc, ll = cols[k0:k1].astype(float), lo[k0:k1]
        ok = ~np.isnan(ll)
        if ok.sum() >= 3:
            p = np.polyfit(cc[ok], ll[ok], 1)
            dev = float(np.median(np.abs(ll[ok] - np.polyval(p, cc[ok]))))
        else:
            dev = 0.0
        u = np.linspace(-0.6, 0.6, 64)
        e = 0.5 * h * np.sqrt(np.clip(1 - u * u, 0, 1))
        pe = np.polyfit(u, e, 1)
        dev_e = float(np.median(np.abs(e - np.polyval(pe, u))))
        flat = 1.0 - dev / max(dev_e, 1e-6)
        props = measure.regionprops(m.astype(np.uint8))[0]
        per = float(measure.perimeter(ndi.binary_fill_holes(m)))   # the outer outline only (holes are sky_share's)
        hper = float(measure.perimeter(props.image_convex))
        ragged = per / max(hper, 1e-6)
        mid = 0.5 * (y0 + y1)
        lt = float(lum[m & (np.arange(im.shape[0])[:, None] <= mid)].mean())
        lb = float(lum[m & (np.arange(im.shape[0])[:, None] > mid)].mean()) if (m & (np.arange(im.shape[0])[:, None] > mid)).any() else lt
        masses.append(dict(id=i, cx=float((cx - trunk_x(cy)) / Hpx), cy=float(yfrac(cy)), w=w / Hpx, h=h / Hpx, w_over_h=w / max(h, 1.0),
                           area=float(m.sum()) / Hpx ** 2, flatness=float(flat), ragged=float(ragged), dark_top=lt, dark_bottom=lb,
                           under_dark=float(1.0 - lb / max(lt, 1e-6))))
    masses.sort(key=lambda d: -d['cy'])

    # fix round 1: the MAIN crown = the biggest masses until they hold MAIN_SHARE of the mass area; its start = the 2nd
    # percentile of their pixel heights. A small low spray (the photo's drooping tufts on one side) no longer sets the
    # crown start; it is reported as crown_low (the 1 % foliage row) and low_spray (foliage share below the main start).
    order = sorted(range(len(masses)), key=lambda i: -masses[i]['area'])
    atot = sum(m['area'] for m in masses); acc = 0.0; main = []
    for i in order:
        main.append(i); acc += masses[i]['area']
        if acc >= MAIN_SHARE * atot: break
    for i, m in enumerate(masses): m['main'] = i in main
    main_ids = [masses[i]['id'] for i in main]
    if main_ids:
        mm = np.isin(masses_lab, main_ids)
        my = np.nonzero(mm)[0]
        main_bottom = int(np.percentile(my, 98))
    else:
        main_bottom = crown_bottom
    low_spray = float((fol[main_bottom + 1:, :]).sum()) / max(1.0, float(fol.sum()))

    # the normalised outline (closed + hole filled), trunk base centred
    out_mask = ndi.binary_fill_holes(ndi.binary_closing(fg, disk(0.04 * Hpx)))
    base_x = trunk_x(bot)
    grid = np.zeros((OUT_N, OUT_N), np.uint8)
    yy, xx = np.nonzero(out_mask)
    gx = np.floor(((xx - base_x) / Hpx + 0.5) * OUT_N).astype(int)
    gy = np.floor((bot - yy) / Hpx * OUT_N).astype(int)
    ok = (gx >= 0) & (gx < OUT_N) & (gy >= 0) & (gy < OUT_N)
    np.add.at(grid, (gy[ok], gx[ok]), 1)
    cell = (Hpx / OUT_N) ** 2
    grid = (grid >= 0.5 * cell).astype(np.uint8)

    def wavg(key, main_only=False):
        ms = [m for m in masses if m['main'] or not main_only]
        a = np.array([m['area'] for m in ms]); v = np.array([m[key] for m in ms])
        return float((a * v).sum() / max(a.sum(), 1e-9)) if len(ms) else 0.0

    res = dict(source=os.path.abspath(path), label=label or os.path.splitext(os.path.basename(path))[0],
               height_px=int(Hpx), crown_start=float(yfrac(main_bottom)), crown_low=float(yfrac(crown_bottom)), low_spray=low_spray, crown_top=float(yfrac(crown_top)),
               crown_w_over_h=fol_bbox_w / max(crown_h, 1.0), lean_deg=lean, asym=abs(asym_signed), asym_signed=asym_signed,
               bole_w=bole_w / Hpx, sky_share=sky_share, mass_count=len(masses),
               mass_flatness=wavg('flatness', main_only=True), mass_ragged=wavg('ragged'), mass_under_dark=wavg('under_dark'),
               mass_w_over_h=wavg('w_over_h'), mass_offset=float(np.sum([m['area'] * abs(m['cx']) for m in masses]) / max(1e-9, np.sum([m['area'] for m in masses]))), foliage_share=float(fol.sum()) / max(1, fg.sum()),
               masses=masses, outline=[''.join(str(v) for v in r) for r in grid[::-1]])
    vis = dict(im=im, fg=fg, fol=fol, masses=masses_lab, hull=hull, trunk=(kx, bx), top=top, bot=bot,
               crown_bottom=crown_bottom, main_bottom=main_bottom, crown_top=crown_top)
    return res, vis


def overlay(res, vis, path, scale=3):
    import matplotlib
    matplotlib.use('Agg')
    import matplotlib.pyplot as plt
    im = vis['im'] / 255.0
    H, W, _ = im.shape
    fig, axs = plt.subplots(1, 2, figsize=(2 * W * scale / 100, H * scale / 100 + 0.6), dpi=100)
    axs[0].imshow(im); axs[0].set_title('source', fontsize=8)
    ml = vis['masses']
    rng = np.random.default_rng(3)
    cols = rng.uniform(0.2, 1, (int(ml.max()) + 1, 3))
    shown = im * 0.45 + 0.55
    for i in range(1, int(ml.max()) + 1):
        shown[ml == i] = 0.35 * im[ml == i] + 0.65 * cols[i]
    wood = vis['fg'] & ~vis['fol']
    shown[wood] = [0.45, 0.3, 0.2]
    axs[1].imshow(shown)
    for i in range(1, int(ml.max()) + 1):
        for c in measure.find_contours((ml == i).astype(float), 0.5):
            axs[1].plot(c[:, 1], c[:, 0], lw=0.6, color='k')
    for c in measure.find_contours(vis['hull'].astype(float), 0.5):
        axs[1].plot(c[:, 1], c[:, 0], lw=0.6, ls='--', color='b')
    kx, bx = vis['trunk']
    yb = float(vis['crown_bottom']); xt = kx * yb + bx
    axs[1].plot([kx * vis['bot'] + bx, xt, xt], [vis['bot'], yb, vis['top']], color='r', lw=1)
    axs[1].axhline(vis['crown_bottom'], color='m', lw=0.6, ls=':')
    axs[1].axhline(vis['main_bottom'], color='m', lw=1.0, ls='-')
    for k, m in enumerate(res['masses']):
        cy = vis['bot'] - m['cy'] * res['height_px']
        cx = (kx * cy + bx if cy >= vis['crown_bottom'] else kx * vis['crown_bottom'] + bx) + m['cx'] * res['height_px']
        axs[1].text(cx, cy, str(k), fontsize=7, ha='center', va='center', color='w', weight='bold')
    axs[1].set_title('trace: %d masses, crown from %.2f H, sky %.2f, asym %.2f, lean %.1f' % (
        res['mass_count'], res['crown_start'], res['sky_share'], res['asym'], res['lean_deg']), fontsize=7)
    for a in axs:
        a.set_axis_off()
    plt.tight_layout()
    plt.savefig(path)
    plt.close(fig)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('image')
    ap.add_argument('-o', '--out')
    ap.add_argument('--overlay')
    ap.add_argument('--border', type=int, default=6)
    ap.add_argument('--label')
    a = ap.parse_args()
    res, vis = trace(a.image, a.border, a.label)
    txt = json.dumps(res, indent=1)
    if a.out:
        os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
        open(a.out, 'w', encoding='utf-8', newline='\n').write(txt + '\n')
    if a.overlay:
        overlay(res, vis, a.overlay)
    summary = {k: (round(v, 3) if isinstance(v, float) else v) for k, v in res.items() if k not in ('masses', 'outline', 'source')}
    print(json.dumps(summary))
    for k, m in enumerate(res['masses']):
        print(' mass %d: ' % k + ' '.join('%s %.3f' % (kk, vv) for kk, vv in m.items()))


if __name__ == '__main__':
    main()
