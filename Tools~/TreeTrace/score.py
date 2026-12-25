#!/usr/bin/env python3
"""Score harness dumps against a traced target (GPU trees Task 7m).

  python score.py <target.json> <dump dir> <out dir> [--seeds 1,2,3,4] [--views 0,90] [--atlas ...] [--keep]

For each seed x view: render_side.py (white background, level orthographic camera, the tree --px tall like the photo)
-> trace.py -> the metrics -> a weighted distance to the target. Every term is |ours - target| / its scale (so 1 = one
"typical miss"), the score is the weighted mean of the terms (0 = the target's numbers; lower is better):

  term          measure                                                  scale   weight
  outline       1 - IoU of the normalised silhouettes (the better of      0.25    1.5
                as-is / mirrored: every seed leans its own way)
  masses        |ln((n + 1) / (n_t + 1))|                                 0.5     1.0
  flatness      main-mass underside flatness (REPORT ONLY: noise at       0.5     0
                240 px - fix round 1)
  ragged        area-weighted outline / hull perimeter                   0.4     1.0
  sky           sky share inside the crown hull                          0.1     1.0
  crown_start   MAIN crown bottom / H (fix round 1)                      0.1     1.0
  asym          |foliage right - left of the trunk base| / all           0.1     0.5
  offset        area-weighted |mass centre - trunk| / H                  0.05    0.5
  wide          area-weighted mass width / height                        0.5     0.5

Writes <out>/score.json (per seed / view metrics and terms, the mean) and prints a table.
"""
import argparse, json, math, os, subprocess, sys
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import trace as tt  # noqa: E402

TERMS = [  # name, scale, weight
    ('outline', 0.25, 1.5), ('masses', 0.5, 1.0), ('flatness', 0.5, 0.0), ('ragged', 0.4, 1.0), ('sky', 0.1, 1.0),
    ('crown_start', 0.1, 1.0), ('asym', 0.1, 0.5), ('offset', 0.05, 0.5), ('wide', 0.5, 0.5)]


def grid(res):
    return np.array([[int(c) for c in r] for r in res['outline']], np.uint8)


def iou(a, b):
    u = (a | b).sum()
    return float((a & b).sum() / u) if u else 0.0


def terms(m, t):
    gm, gt = grid(m), grid(t)
    out = dict(
        outline=1.0 - max(iou(gm, gt), iou(gm[:, ::-1], gt)),
        masses=abs(math.log((m['mass_count'] + 1) / (t['mass_count'] + 1))),
        flatness=abs(m['mass_flatness'] - t['mass_flatness']),
        ragged=abs(m['mass_ragged'] - t['mass_ragged']),
        sky=abs(m['sky_share'] - t['sky_share']),
        crown_start=abs(m['crown_start'] - t['crown_start']),
        asym=abs(m['asym'] - t['asym']),
        offset=abs(m['mass_offset'] - t['mass_offset']),
        wide=abs(m['mass_w_over_h'] - t['mass_w_over_h']))
    sc = sum(w * out[k] / s for k, s, w in TERMS) / sum(w for _, _, w in TERMS)
    return out, sc


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('target'); ap.add_argument('dumps'); ap.add_argument('out')
    ap.add_argument('--seeds', default='1,2,3,4'); ap.add_argument('--views', default='0,90')
    ap.add_argument('--atlas', default=os.path.normpath(os.path.join(HERE, '..', '..', 'Textures', 'Shrub', 'Frond_Pine.png')))
    ap.add_argument('--px', type=int, default=0, help='tree height in px (default: the target\'s)')
    a = ap.parse_args()
    t = json.load(open(a.target, encoding='utf-8'))
    px = a.px or int(t['height_px'])
    os.makedirs(a.out, exist_ok=True)
    rows, scores = [], []
    for seed in a.seeds.split(','):
        for view in a.views.split(','):
            png = os.path.join(a.out, 'side_%s_%s.png' % (seed, view))
            subprocess.run([sys.executable, os.path.join(HERE, 'render_side.py'), os.path.join(a.dumps, 'dump_%s.txt' % seed), a.atlas,
                            view, png, '--px', str(px)], check=True)
            m, vis = tt.trace(png, border=0, label='seed %s view %s' % (seed, view))
            tt.overlay(m, vis, os.path.join(a.out, 'trace_%s_%s.png' % (seed, view)), scale=2)
            tm, sc = terms(m, t)
            m.pop('outline'); rows.append(dict(seed=int(seed), view=int(view), score=sc, terms=tm, metrics=m)); scores.append(sc)
    mean = float(np.mean(scores))
    json.dump(dict(target=a.target, mean=mean, rows=rows, terms=TERMS), open(os.path.join(a.out, 'score.json'), 'w'), indent=1)
    keys = ['mass_count', 'mass_flatness', 'mass_ragged', 'sky_share', 'crown_start', 'asym', 'mass_offset', 'mass_w_over_h', 'mass_under_dark']
    print('%-10s %6s | %s' % ('seed/view', 'score', ' '.join('%8s' % k[-8:] for k in keys)))
    print('%-10s %6s | %s' % ('target', '', ' '.join('%8.3f' % t[k] for k in keys)))
    for r in rows:
        print('%-10s %6.3f | %s | 1-IoU %.3f' % ('%d/%d' % (r['seed'], r['view']), r['score'], ' '.join('%8.3f' % r['metrics'][k] for k in keys), r['terms']['outline']))
    tsum = {k: float(np.mean([r['terms'][k] / s for r in rows])) for k, s, _ in TERMS}
    print('mean term / scale: ' + ' '.join('%s %.2f' % (k, v) for k, v in tsum.items()))
    print('SCORE %.4f' % mean)


if __name__ == '__main__':
    main()
