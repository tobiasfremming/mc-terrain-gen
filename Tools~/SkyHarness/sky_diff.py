# sky_diff.py a.npy b.npy --out <prefix> [--exposure e] [--flip-a] [--max-mean 0.02]
# Compares two linear pictures or tables. The error is symmetric, |a-b| / max(|a|, |b|, floor), so the order only matters for the panels
# (a left, b middle, difference right). floor = 2 % of the mean of b: without it the black parts would decide everything.
import argparse, json, os, sys
import numpy as np
from sky_ref import display, save_png

def blur(x, sigma=1.5, r=5):
    k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * sigma * sigma)); k /= k.sum()
    for ax in (0, 1):
        n = min(r, x.shape[ax] - 1)
        p = [(0, 0)] * x.ndim; p[ax] = (r, r)
        y = np.pad(x, p, mode='reflect' if n == r else 'edge')
        x = sum(k[i] * np.take(y, np.arange(i, i + x.shape[ax]), axis=ax) for i in range(2 * r + 1))
    return x

def ssim(a, b):
    """Mean SSIM of two 0..1 pictures (Gaussian window, sigma 1.5), averaged over the channels."""
    a, b = a.astype(np.float64), b.astype(np.float64)
    ma, mb = blur(a), blur(b)
    va, vb, cv = blur(a * a) - ma * ma, blur(b * b) - mb * mb, blur(a * b) - ma * mb
    return float((((2 * ma * mb + 1e-4) * (2 * cv + 9e-4)) / ((ma * ma + mb * mb + 1e-4) * (va + vb + 9e-4))).mean())

def errors(a, b):
    bad = ~(np.isfinite(a) & np.isfinite(b))
    a, b = np.where(bad, 0, a).astype(np.float64), np.where(bad, 0, b).astype(np.float64)
    floor = max(0.02 * np.abs(b).mean(), 1e-12)
    d = np.abs(a - b); e = d / np.maximum(np.maximum(np.abs(a), np.abs(b)), floor)
    return dict(mean=float(e.mean()), p95=float(np.percentile(e, 95)), max=float(e.max()), mean_absolute=float(d.mean()), max_absolute=float(d.max()),
                bias=float((a.mean() - b.mean()) / max(abs(b.mean()), 1e-12)))

def compare(a, b, exposure=1.0):
    """Returns (report dict, side-by-side picture 0..1). Arrays are H x W [x C]; a 4th channel (cloud transmittance) is reported apart."""
    a, b = (np.asarray(x, np.float32) for x in (a, b))
    a, b = (x[..., None] if x.ndim == 2 else x for x in (a, b))
    if a.shape[:2] != b.shape[:2]: raise ValueError('sizes differ: %s and %s' % (a.shape, b.shape))
    n = min(a.shape[2], b.shape[2]); a, b = a[..., :n], b[..., :n]
    r = dict(size=[a.shape[1], a.shape[0]], nonfinite_a=int((~np.isfinite(a)).sum()), nonfinite_b=int((~np.isfinite(b)).sum()), exposure=exposure)
    c = min(n, 3); r['relative_error'] = errors(a[..., :c], b[..., :c])
    if n == 4: r['alpha_error'] = errors(a[..., 3], b[..., 3])
    rgb = lambda x: x[..., :3] if c == 3 else np.repeat(x[..., :1], 3, -1)
    da, db = display(rgb(a), exposure), display(rgb(b), exposure)
    r['ssim'] = ssim(da, db)
    diff = np.abs(da - db); r['display_difference_of_255'] = dict(mean=float(diff.mean() * 255), p95=float(np.percentile(diff, 95) * 255), max=float(diff.max() * 255))
    gap = np.ones((a.shape[0], 4, 3), np.float32)
    return r, np.concatenate([da, gap, db, gap, np.clip(diff * 8, 0, 1)], 1)

def main():
    p = argparse.ArgumentParser(); p.add_argument('a'); p.add_argument('b'); p.add_argument('--out', required=True)
    p.add_argument('--exposure', type=float, help='default: from the json beside b or a, else 1')
    p.add_argument('--flip-a', action='store_true', help='turn a upside down first (our kernels write row 0 at the bottom, sky_ref pictures at the top)')
    p.add_argument('--max-mean', type=float, help='exit 1 when the mean relative error is larger, or anything is NaN')
    o = p.parse_args(); e = o.exposure
    for f in (o.b, o.a):
        j = os.path.splitext(f)[0] + '.json'
        if e is None and os.path.exists(j): e = json.load(open(j)).get('exposure')
    a, b = np.load(o.a), np.load(o.b)
    r, pic = compare(a[::-1] if o.flip_a else a, b, 1.0 if e is None else e)
    os.makedirs(os.path.dirname(os.path.abspath(o.out)), exist_ok=True)
    save_png(o.out + '.png', pic); json.dump(r, open(o.out + '.json', 'w'), indent=1)
    q = r['relative_error']
    print('relative error mean %.4f  p95 %.4f  max %.4f  bias %+.4f' % (q['mean'], q['p95'], q['max'], q['bias']))
    if 'alpha_error' in r: print('alpha: mean absolute %.5f  max absolute %.4f' % (r['alpha_error']['mean_absolute'], r['alpha_error']['max_absolute']))
    print('SSIM %.4f   NaN/inf: a %d, b %d   exposure %.4f   %s.png (a | b | difference x 8)' % (r['ssim'], r['nonfinite_a'], r['nonfinite_b'], r['exposure'], o.out))
    if o.max_mean is not None and (q['mean'] > o.max_mean or r['nonfinite_a']): sys.exit(1)

if __name__ == '__main__': main()
