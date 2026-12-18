#!/usr/bin/env python3
"""VesperModelCompare: Vesper against the WingWalker model, from the same cameras.

    python VesperModelCompare.py <Assets/TerrainGen> <out dir> [--pose stand|walk] [--seconds S] [--prefix ww-compare]
                                 [--no-dump]

1. Our Vesper is posed and skinned as the renderer draws it (refcompare's dump: the creature-kit skill's RefPoseDump;
   CREATURE_KIT_SCRIPTS names the skill's scripts folder).
2. The model's rig is posed onto our skeleton by Blender headless (vesper_model_pose.py): its spine, neck, head and tail
   bones along our spine at the same places (VesperModel.json's joint arcs), its legs and arms along ours, the hips
   moved onto ours. Its bones keep their own lengths, so a proportion that differs shows as an offset.
3. Both are drawn from the same cameras (side, front, top, three-quarter): <prefix>-<view>.png = ours | the model |
   the overlay (our render faded, our body's outline orange - no wing membrane -, the model's outline blue), and
   <prefix>-sheet.png with every view. The model is scaled by VesperModel's modelScale x our species scale.
Needs numpy, scipy, Pillow and Blender (VesperModel.BLENDER).
"""
import json
import math
import os
import subprocess
import sys
import tempfile

import numpy as np
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import VesperModel as VM  # noqa: E402

_ks = os.environ.get('CREATURE_KIT_SCRIPTS') or os.path.join(HERE, '..', '..', '..', '..', '.claude', 'skills', 'creature-kit', 'scripts')
sys.path.insert(0, _ks)
import refcompare as rc  # noqa: E402

SPECIES_SCALE = 4.0     # Vesper.py SCALE: the dump is drawn at it
VIEWS = [('side', 90, 0), ('front', 0, 0), ('top', 0, 89), ('threequarter', 40, 22)]


def to_ours(P, k):
    """model (z up, facing -y, metres) -> ours (x right, y up, z heading) x k."""
    P = np.asarray(P, float)
    return np.stack([-P[..., 0], P[..., 2], -P[..., 1]], axis=-1) * k


def to_model(P, k):
    P = np.asarray(P, float) / k
    return np.stack([-P[..., 0], -P[..., 2], P[..., 1]], axis=-1)


def targets(m, dumpj, k):
    """Each driven bone's direction (and the hips' head) in the model's frame, from our posed skeleton."""
    data = json.load(open(os.path.join(HERE, 'VesperModel.json')))
    arcs = np.array(data['debug']['arcs'])
    axis = VM.Axis(m)
    J = to_model(np.array(dumpj['joints']), k)
    lm = {n: to_model(np.array(p), k) for n, p in dumpj['landmarks'].items()}

    def spine_at(s):
        jf = float(np.interp(s, arcs, np.arange(len(arcs))))
        j0 = int(min(math.floor(jf), len(J) - 2))
        return J[j0] + (J[j0 + 1] - J[j0]) * (jf - j0)
    ups = np.array(data['debug']['ups'])

    def up_at(s):
        jf = float(np.interp(s, arcs, np.arange(len(arcs))))
        j0 = int(min(math.floor(jf), len(ups) - 2))
        return VM.unit(ups[j0] + (ups[j0 + 1] - ups[j0]) * (jf - j0))

    def frame(d, u):
        d = VM.unit(d)
        u = VM.unit(u - d * (u @ d))
        return np.stack([d, u, np.cross(d, u)], axis=1)     # columns
    out = {}
    B = m['B']
    for b in VM.AXIAL:
        sh, st = axis.project(B[b]['head']), axis.project(B[b]['tail'])
        h, t = spine_at(sh), spine_at(st)
        if np.linalg.norm(t - h) > 1e-4:
            # the whole turn (direction and roll): the model's section up there onto our up (the stand: square to the
            # spine in the vertical plane), so a flat neck or an upright tail ribbon keeps its own way up
            d_rest = B[b]['tail'] - B[b]['head']
            u_rest = up_at(0.5 * (sh + st))
            R = frame(t - h, np.array([0.0, 0.0, 1.0])) @ frame(d_rest, u_rest).T
            out[b] = {'dir': list(t - h), 'rot': R.tolist()}
    out['Hips']['head'] = list(spine_at(axis.project(B['Hips']['head'])))
    for side, s in (('Left', 'L'), ('Right', 'R')):
        def d(a, b):
            return list(lm[b] - lm[a])
        if 'hip_' + s in lm:
            out[side + 'UpLeg'] = {'dir': d('hip_' + s, 'knee_' + s)}
            if 'hock_' + s in lm:
                out[side + 'Leg'] = {'dir': d('knee_' + s, 'hock_' + s)}
                out[side + 'Foot'] = {'dir': d('hock_' + s, 'foot_' + s)}
            out[side + 'ToeBase'] = {'dir': [0.0, -1.0, -0.15]}
        if 'shoulder_' + s in lm:
            out[side + 'Arm'] = {'dir': d('shoulder_' + s, 'elbow_' + s)}
            out[side + 'ForeArm'] = {'dir': d('elbow_' + s, 'wrist_' + s)}
            out[side + 'Hand'] = {'dir': [0.0, -0.3, -1.0]}
            out[side + 'HandIndex1'] = {'dir': [0.0, -1.0, -0.3]}
    return out


def our_frame(J, jf):
    """our spine's point and frame at fractional joint jf (the stand: forward toward the head, up square to it in the
    vertical plane, right = up x forward)"""
    j0 = int(min(math.floor(jf), len(J) - 2))
    f = jf - j0
    P = J[j0] + (J[j0 + 1] - J[j0]) * f
    fw = J[j0] - J[j0 + 1]
    fw /= np.linalg.norm(fw)
    u = np.array([0.0, 1.0, 0.0]) - fw * fw[1]
    u /= np.linalg.norm(u)
    return P, np.cross(u, fw), u, fw


def straightened(m, posed, dumpj, k):
    """The model's body vertices moved onto our spine by the slicing's own frames (VesperModel: each vertex's place in
    the section frame at its arc, put at the same place in ours), blended by the vertex's axial weight with the rig-posed
    place (the limbs, the blades): no skinning twist on the spine, neck, head or tail."""
    data = json.load(open(os.path.join(HERE, 'VesperModel.json')))
    arcs, ups, pts = np.array(data['debug']['arcs']), np.array(data['debug']['ups']), np.array(data['debug']['points'])
    axis = VM.Axis(m)
    J = np.array(dumpj['joints'], float)
    V = m['V']
    out = to_ours(posed, k)
    idx = np.arange(len(arcs))
    for i in range(len(V)):
        w = float(np.clip(m['axial_w'][i], 0.0, 1.0))
        if w <= 0.0:
            continue
        s = float(axis.s[int(np.argmin(np.linalg.norm(axis.C - V[i], axis=1)))])
        jf = float(np.interp(s, arcs, idx))
        j0 = int(min(math.floor(jf), len(arcs) - 2))
        f = jf - j0
        Pm = pts[j0] + (pts[j0 + 1] - pts[j0]) * f
        _, tg = axis.at(s)
        fw = -tg
        up = ups[j0] + (ups[j0 + 1] - ups[j0]) * f
        up = VM.unit(up - fw * (up @ fw))
        rt = np.cross(fw, up)
        d = V[i] - Pm
        L = np.array([d @ rt, d @ up, d @ fw]) * k
        P, r, u, fo = our_frame(J, jf)
        q = P + r * L[0] + u * L[1] + fo * L[2]
        out[i] = w * q + (1 - w) * out[i]
    return out


def mesh(V, F, colour):
    V, F = np.asarray(V, float), np.asarray(F, np.int64)
    N = np.zeros_like(V)
    fn = np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]])
    for c in range(3):
        np.add.at(N, F[:, c], fn)
    N /= np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-12)
    return dict(V=V, F=F, N=N, C=np.tile(colour, (len(V), 1)), L=np.zeros(len(V), int))


def sphere(c, r, colour, n=10):
    th, ph = np.meshgrid(np.linspace(0, math.pi, n), np.linspace(0, 2 * math.pi, 2 * n))
    P = np.stack([np.sin(th) * np.cos(ph), np.cos(th), np.sin(th) * np.sin(ph)], -1).reshape(-1, 3) * r + c
    F = []
    for i in range(2 * n - 1):
        for j in range(n - 1):
            a, b = i * n + j, (i + 1) * n + j
            F += [[a, b, a + 1], [b, b + 1, a + 1]]
    return mesh(P, F, colour)


def merge(ms):
    off, V, F, N, C, L = 0, [], [], [], [], []
    for m in ms:
        V.append(m['V']); F.append(m['F'] + off); N.append(m['N']); C.append(m['C']); L.append(m['L'])
        off += len(m['V'])
    return dict(V=np.concatenate(V), F=np.concatenate(F), N=np.concatenate(N), C=np.concatenate(C), L=np.concatenate(L))


def outline(mask):
    e = mask & ~(np.roll(mask, 1, 0) & np.roll(mask, -1, 0) & np.roll(mask, 1, 1) & np.roll(mask, -1, 1))
    return e | np.roll(e, 1, 0) | np.roll(e, 1, 1)


EXT_VIEWS = {'hump': (('side', 90, 0), ('front', 0, 0)), 'keel': (('side', 90, 0), ('front', 0, 0)),
             'pouch': (('side', 90, 0), ('front', 0, 0)), 'spike': (('side', 90, 0), ('top', 0, 89)),
             'flap': (('side', 90, 0), ('top', 0, 89))}


def chain_points(dumpj, k):
    """Each Vesper chain's rest points (Vesper.py's restPoints) on our posed spine (ours frame): each mother joint's frame
    from the joints (forward toward the head, up square to it in the vertical plane)."""
    import runpy
    g = runpy.run_path(os.path.join(HERE, 'Vesper.py'), run_name='vesper_compare')
    J = np.array(dumpj['joints'], float)
    s = SPECIES_SCALE
    out = {}
    for name in ('hump', 'keel', 'pouch', 'spike', 'flap'):
        pts = g.get(name.upper() + '_POINTS')
        if not pts:
            continue
        P = []
        for j, o in pts:
            Pj, r, u, f = our_frame(J, float(j))
            P.append(Pj + (r * o[0] + u * o[1] + f * o[2]) * s)
        out[name] = np.array(P)
    return out


def extrusion_closeups(out, prefix, ours, model, dumpj, chains):
    W, H = 640, 480
    for name, P in chains.items():
        ctr = P.mean(0)
        span = max(0.6, float(np.ptp(P, axis=0).max()) * 1.8)
        tiles = []
        for view, yaw, pitch in EXT_VIEWS[name]:
            cam = {'yaw': yaw, 'pitch': pitch, 'distance': 6.0 * span, 'fov': 2 * math.degrees(math.atan(0.5 * span / (6.0 * span))) * 1.2,
                   'target': list(ctr)}
            R, C, f = rc.manual_camera(cam, ctr, W, H)
            a, ma, la = rc.render(ours, R, C, f, W, H)
            b, mb, _ = rc.render(model, R, C, f, W, H)
            ov = 0.5 * a + 0.5 * b
            ov[outline(ma)] = [0.95, 0.5, 0.05]
            ov[outline(mb)] = [0.1, 0.35, 0.95]
            row = np.concatenate([a, b, ov], axis=1)
            img = Image.fromarray((np.clip(row, 0, 1) * 255).astype(np.uint8))
            d = ImageDraw.Draw(img)
            uv, _ = rc.project(P, R, C, f, W / 2, H / 2)
            for off in (0, W, 2 * W):
                for q in uv:
                    d.ellipse([q[0] + off - 3, q[1] - 3, q[0] + off + 3, q[1] + 3], fill=(220, 0, 0))
                d.line([(q[0] + off, q[1]) for q in uv], fill=(220, 0, 0))
            d.text((6, 4), '%s %s: ours, rest points red' % (name, view), fill=(0, 0, 0))
            d.text((W + 6, 4), 'WingWalker (posed on ours)', fill=(0, 0, 0))
            d.text((2 * W + 6, 4), 'both: orange ours, blue the model', fill=(0, 0, 0))
            tiles.append(img)
        sheet = Image.new('RGB', (tiles[0].width, sum(x.height for x in tiles)))
        y = 0
        for x in tiles:
            sheet.paste(x, (0, y))
            y += x.height
        sheet.save(os.path.join(out, '%s-ext-%s.png' % (prefix, name)))


def main():
    args = sys.argv[1:]
    pos = [a for i, a in enumerate(args) if not a.startswith('--') and (i == 0 or not args[i - 1] in ('--pose', '--seconds', '--prefix'))]
    if len(pos) < 2:
        sys.exit(__doc__)
    tg, out = os.path.abspath(pos[0]), os.path.abspath(pos[1])
    opt = lambda k, d: args[args.index(k) + 1] if k in args else d
    pose, seconds, prefix = opt('--pose', 'stand'), opt('--seconds', None), opt('--prefix', 'ww-compare')
    os.makedirs(out, exist_ok=True)
    work = os.path.join(tempfile.gettempdir(), 'vesper_model_compare')
    os.makedirs(work, exist_ok=True)
    if '--no-dump' in args:
        obj, js = os.path.join(work, 'Vesper_ref.obj'), os.path.join(work, 'Vesper_ref.json')
    else:
        obj, js = rc.dump(tg, 'Vesper', work, pose, float(seconds) if seconds else None, 0.0, build_dir=os.path.join(work, '_build'))
    ours = rc.load_obj(obj)
    dumpj = json.load(open(js))
    k = VM.MODEL_SCALE * SPECIES_SCALE

    # the model posed onto our skeleton
    m = VM.load(VM.BLEND, os.path.join(tempfile.gettempdir(), 'vesper_model_export.json'))
    tj, pj = os.path.join(work, 'targets.json'), os.path.join(work, 'posed.json')
    with open(tj, 'w') as f:
        json.dump(targets(m, dumpj, k), f)
    p = subprocess.run([VM.BLENDER, '-b', VM.BLEND, '-P', os.path.join(HERE, 'vesper_model_pose.py'), '--', tj, pj],
                       capture_output=True, text=True)
    if not os.path.isfile(pj) or p.returncode != 0:
        sys.exit('the Blender pose failed:\n' + p.stdout[-2000:] + p.stderr[-2000:])
    posed = json.load(open(pj))
    blue = np.array([0.42, 0.55, 0.62])
    model = merge([mesh(straightened(m, posed['verts'], dumpj, k), posed['tris'], blue)] +
                  [sphere(to_ours(e['centre'], k), e['radius'] * k, np.array([0.9, 0.85, 0.6])) for e in posed['eyes']])

    lo = np.minimum(ours['V'].min(0), model['V'].min(0))
    hi = np.maximum(ours['V'].max(0), model['V'].max(0))
    ctr, size = 0.5 * (lo + hi), float(np.linalg.norm(hi - lo))
    W, H = 900, 560
    tiles = []
    for name, yaw, pitch in VIEWS:
        cam = {'yaw': yaw, 'pitch': pitch, 'distance': 4.0 * size, 'fov': 11.0, 'target': list(ctr)}
        R, C, f = rc.manual_camera(cam, ctr, W, H)
        a, ma, la = rc.render(ours, R, C, f, W, H)
        b, mb, _ = rc.render(model, R, C, f, W, H)
        body = (la >= 0) & (la != dumpj.get('membrane_layer', -99))
        ov = 0.35 * a + 0.65 * np.ones_like(a)
        ov[outline(body)] = [0.95, 0.5, 0.05]
        ov[outline(mb)] = [0.1, 0.35, 0.95]
        row = np.concatenate([a, b, ov], axis=1)
        img = Image.fromarray((np.clip(row, 0, 1) * 255).astype(np.uint8))
        d = ImageDraw.Draw(img)
        d.text((8, 6), 'ours (%s)' % pose, fill=(0, 0, 0))
        d.text((W + 8, 6), 'WingWalker posed on our skeleton', fill=(0, 0, 0))
        d.text((2 * W + 8, 6), 'overlay: orange ours (body, no membrane), blue the model', fill=(0, 0, 0))
        d.text((8, H - 16), name, fill=(0, 0, 0))
        img.save(os.path.join(out, '%s-%s.png' % (prefix, name)))
        tiles.append(img)
        iou = float((body & mb).sum()) / max(1, float((body | mb).sum()))
        print('%-13s silhouette IoU (our body, no membrane, vs the model): %.3f' % (name, iou))
    sheet = Image.new('RGB', (tiles[0].width, sum(t.height for t in tiles)))
    y = 0
    for t in tiles:
        sheet.paste(t, (0, y))
        y += t.height
    sheet.save(os.path.join(out, '%s-sheet.png' % prefix))
    extrusion_closeups(out, prefix, ours, model, dumpj, chain_points(dumpj, k))
    print('wrote', os.path.join(out, '%s-*.png' % prefix))


if __name__ == '__main__':
    main()
