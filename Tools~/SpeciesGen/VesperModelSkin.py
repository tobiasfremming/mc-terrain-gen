#!/usr/bin/env python3
"""VesperModelSkin: the WingWalker's own mesh bound to OUR skeleton (the user, 2026-10-28: "bind our skeleton to the mesh,
so that we dont fuck with the model"). The mesh is the model's, vertex for vertex, as it stands in its file (VesperStance's
rigid move into our frame only); our skeleton already stands inside it in the same stance (the stance bind). Every vertex
gets up to four of OUR bones, read through the model's own skin weights:

    model bone            our bones
    Head, eyes            spine joint HEAD_RIGID (rigid: the skull never bends)
    *Shoulder* on a wing  the humerus, on every vertex that is more arm or blade than body (the folded wing is the arm's)
    Neck*, Spine*, Hips,  the spine chain: the vertex's nearest point on our joints' polyline, searched only along the arc
    Pelvis*, Shoulder*,   the model bone itself spans (a curled tail passing near the hips stays on its own joints), split
    Tail*, Root           linearly between the two joints either side (bone i's segment runs from joint i back to i + 1)
    *UpLeg/*Leg/*Foot     the hind limb's thigh / shin / metatarsus, *Arm / *ForeArm / *Hand the wing arm's humerus /
                          forearm / club: the model's limb weight goes to the nearest of OUR segments, blended smoothly
                          across OUR knee, hock, elbow and wrist (the user: the hind legs "deform in a very weird way": the
                          model's weights blend round the model's knee, ours bends elsewhere)
    *ToeBase              the nearest bone of the side's DrakeToes chains
    *Arm / *ForeArm       the arm limb's humerus / forearm
    *Hand / *HandIndex1   the DigitWing's hand bone (the club, one piece, down to the knuckle's contact)
    *WingBlade            the wing's FINGERS (the user: the blades "are actually the folded wings"): folded on the ground
                          the four fingers run from the wrist up along the arm tube, past the elbow and out along the
                          blade (DigitWing.foldLine*, written here in the FOREARM's frame - the user: "the folded wings are
                          NOT part of the body"); the blade's skin is fanned over them - its outer edge on the leading finger, its
                          inner edge on the last, split along the blade between the segments - so opening the wing fans
                          the blade out into it. The blade's vertices are stored pre-moved by the inverse of their blended
                          (fold line x bind^-1) - blended as the renderer does, dual quaternions (Kit/Skin/DualQuatSkin.cs) -
                          so on the fold line they stand exactly where the model has them.

    python VesperModelSkin.py --bones <bones.json from VesperStanceDump> [--export <cached model export .json>] [--out <json>]

Symmetric (SYMMETRIC_FROM, the user: "the creature should be symmetrical. The right side of the vesper looks best"): in a
symmetric pose of our skeleton (the dump's standing pose, every left bone set to the mirror of its right bone) the mesh is
cut at the midplane, the source half kept and mirrored onto the other side's bones, each vertex carried back to the bind
by the inverse of its blend there (so in that pose the two halves are exact mirrors); the folded line mirrored too. Needs
the symmetric skeleton (Vesper.py SYMMETRIC_FROM) in the dump.

Writes VesperModelSkin.json (ImplicitSkin.modelMesh: base64 little-endian arrays); Vesper.py puts it into the asset.
"""
import base64
import json
import os
import sys
import tempfile

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import VesperStance as VS  # noqa: E402
import VesperTail  # noqa: E402  (the tail's clean-up in the symmetric pose)

OUT = os.path.join(HERE, 'VesperModelSkin.json')
FINGERS, SEGS = 4, 4    # the DigitWing's fingers and segments per finger (Vesper.py fingerSegments)
WING_TAIL = 2 + 2 + 1   # after the fingers in a wing's block: thumb segments, claw segments, hand segments (the model rig)
SYMMETRIC_FROM = 'Right'   # the half kept and mirrored (None: the model's own two sides)
LIMB_BLEND = 0.25   # the blend across one of our limb joints: this share of the shorter segment each side of it
UPPER_FROM = 1      # folded segments from this one on ride the upper arm (DigitWing.foldLineUpperFrom; the rest the forearm)
HEAD_RIGID = 1          # the eyes are measured in joint 1's frame (VesperStance: eye); the skull rides it whole
WINDOW_PAD = 0.06       # metres of arc past a model bone's own span that its vertices may still project onto


def ranges(d):
    out = {}
    for r in d['ranges']:
        name = r.split(' ')[0]
        lo, hi = map(int, r.split(' ')[-1].split('..'))
        out[name] = (lo, hi)
    return out


class Chain:
    """A polyline of bone origins; bone k's segment runs from origin k to origin k + 1 (the last one is rigid past its end)."""

    def __init__(self, P, bones):
        self.P, self.bones = np.asarray(P, float), list(bones)
        seg = np.linalg.norm(np.diff(self.P, axis=0), axis=1)
        self.S = np.concatenate([[0.0], np.cumsum(seg)])

    def arc(self, p):
        """The arc length of p's nearest point (unclamped search)."""
        return self.project(p, -1e9, 1e9)[0]

    def project(self, p, s0, s1):
        best = (1e18, 0.0, 0, 0.0)
        for k in range(len(self.P) - 1):
            a, b = self.P[k], self.P[k + 1]
            ab = b - a
            L2 = ab @ ab
            t = np.clip((p - a) @ ab / L2, 0.0, 1.0) if L2 > 1e-12 else 0.0
            s = self.S[k] + t * (self.S[k + 1] - self.S[k])
            if s < s0 or s > s1:   # clamp the point into the window along this segment
                lo = max(self.S[k], s0); hi = min(self.S[k + 1], s1)
                if lo > hi:
                    continue
                s = np.clip(s, lo, hi)
                t = (s - self.S[k]) / max(1e-12, self.S[k + 1] - self.S[k])
            q = a + ab * t
            dd = (q - p) @ (q - p)
            if dd < best[0]:
                best = (dd, s, k, t)
        return best[1], best[2], best[3]

    def weights(self, p, s0=-1e9, s1=1e9):
        _, k, t = self.project(p, s0, s1)
        if k == len(self.P) - 2 and t >= 1.0:
            return {self.bones[-1]: 1.0}
        return {self.bones[k]: 1.0 - t, self.bones[k + 1]: t}


def chain_weights(p, chain, cand):
    """A limb vertex's weights on our chain (bone at the start, start, end, bone at the end - the same bone but for a
    segment with no bone of its own, which blends linearly between the two): the nearest segment among the model bones'
    own (and their neighbours), blended across the joint at either end over LIMB_BLEND of the shorter segment each side
    (50 / 50 on the joint itself)."""
    allowed = sorted({c + d for c in cand for d in (-1, 0, 1) if 0 <= c + d < len(chain)})
    k = min(allowed, key=lambda i: seg_dist(p, chain[i][1], chain[i][2]))
    b, a0, a1, b1 = chain[k]
    L = float(np.linalg.norm(a1 - a0))
    t = float(np.clip((p - a0) @ (a1 - a0) / max(1e-12, L * L), 0.0, 1.0)) * L
    smooth = lambda x: x * x * (3 - 2 * x)
    if b1 != b:
        return {b: 1.0 - t / L, b1: t / L}   # (no bone of its own: the two ends' bones, linearly)
    out = {b: 1.0}
    for nb, at_end in ((k + 1, True), (k - 1, False)):
        if not 0 <= nb < len(chain):
            continue
        Ln = float(np.linalg.norm(chain[nb][2] - chain[nb][1]))
        bw = LIMB_BLEND * min(L, Ln)
        d = (L - t) if at_end else t          # the distance to that joint along this segment
        nbone = chain[nb][0] if at_end else chain[nb][3]   # the neighbour's bone at this joint
        if d < bw and nbone != b:
            x = smooth(0.5 * (bw - d) / bw)   # 0 at bw away .. 0.5 on the joint
            out[nbone] = out.get(nbone, 0.0) + x
            out[b] -= x
    return out


def seg_dist(p, a, b):
    ab = b - a
    t = np.clip((p - a) @ ab / max(1e-12, ab @ ab), 0.0, 1.0)
    return np.linalg.norm(a + ab * t - p)


def quat(R):
    """DualQuatSkin.Quat: the unit quaternion (x, y, z, w) of a rotation matrix."""
    m00, m01, m02 = R[0]; m10, m11, m12 = R[1]; m20, m21, m22 = R[2]
    tr = m00 + m11 + m22
    if tr > 0:
        r = np.sqrt(tr + 1) * 2; q = np.array([(m21 - m12) / r, (m02 - m20) / r, (m10 - m01) / r, 0.25 * r])
    elif m00 > m11 and m00 > m22:
        r = np.sqrt(1 + m00 - m11 - m22) * 2; q = np.array([0.25 * r, (m01 + m10) / r, (m02 + m20) / r, (m21 - m12) / r])
    elif m11 > m22:
        r = np.sqrt(1 + m11 - m00 - m22) * 2; q = np.array([(m01 + m10) / r, 0.25 * r, (m12 + m21) / r, (m02 - m20) / r])
    else:
        r = np.sqrt(1 + m22 - m00 - m11) * 2; q = np.array([(m02 + m20) / r, (m12 + m21) / r, 0.25 * r, (m10 - m01) / r])
    return q / np.linalg.norm(q)


def qmul(a, b):
    ax, ay, az, aw = a; bx, by, bz, bw = b
    return np.array([aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
                     aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz])


def qmat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def dq_blend(mw):
    """DualQuatSkin.Skin's blend of (matrix, weight) pairs (heaviest first, scale 1): the rotation and translation."""
    b0, be, q0 = np.zeros(4), np.zeros(4), None
    for k, (Mx, w) in enumerate(mw):
        q = quat(Mx[:3, :3])
        d = 0.5 * qmul(np.array([Mx[0, 3], Mx[1, 3], Mx[2, 3], 0.0]), q)
        if k == 0:
            q0 = q
        wi = -w if q @ q0 < 0 else w
        b0 += wi * q; be += wi * d
    L = np.linalg.norm(b0)
    b0 /= L; be /= L
    tq = 2 * qmul(be, np.array([-b0[0], -b0[1], -b0[2], b0[3]]))
    return qmat(b0), tq[:3]


BLADE_TIP_CLEAR = 0.10   # (symmetric) the folded line's far end at least this far out from the shoulder joint's midplane


def sym_line(src, other, fx, pframes, sgn):
    """The source side's folded line made symmetric: each segment's start, forward and up (in its own arm frame) the
    mean of its own and the other side's mirrored (the model's stance is twisted: the two folded wings lean the same
    way); then, in the symmetric pose (pframes: each segment's frame there; sgn: +1 right), the segments on the last
    segment's frame turned out about that frame's origin until the far end clears the midplane by BLADE_TIP_CLEAR."""
    a, b = src['line'], other['line']
    n = len(a['pos'])
    pos = [0.5 * (np.array(a['pos'][j]) + np.array(fx(b['pos'][j]))) for j in range(n)]
    fwd = [unit(0.5 * (np.array(a['fwd'][j]) + np.array(fx(b['fwd'][j])))) for j in range(n)]
    up = [0.5 * (np.array(a['up'][j]) + np.array(fx(b['up'][j]))) for j in range(n)]
    seg = 0.5 * (src['length'] + other['length']) / n
    Fl = pframes[n - 1]
    same = [j for j in range(n) if pframes[j] is Fl or np.allclose(pframes[j], Fl)]
    out = sgn * (Fl[:3, :3].T @ np.array([1.0, 0.0, 0.0]))
    tip = lambda: (Fl @ np.append(pos[n - 1] + fwd[n - 1] * seg, 1.0))[0]
    for _ in range(100):
        if sgn * tip() >= BLADE_TIP_CLEAR:
            break
        ax = unit(np.cross(fwd[n - 1], out))
        c, s_ = np.cos(0.01), np.sin(0.01)
        rot = lambda v: v * c + np.cross(ax, v) * s_ + ax * (ax @ v) * (1 - c)
        for j in same:
            pos[j], fwd[j], up[j] = rot(pos[j]), rot(fwd[j]), rot(up[j])
    r5 = lambda v: [round(float(x), 5) for x in v]
    upo = [unit(up[j] - fwd[j] * (up[j] @ fwd[j])) for j in range(n)]
    return {'joint': a['joint'], 'onArm': a.get('onArm', 0), 'upperFrom': a.get('upperFrom', 0),
            'pos': [r5(q) for q in pos], 'fwd': [r5(f) for f in fwd], 'up': [r5(u) for u in upo]}


def normals(V, F):
    """Smooth vertex normals (area-weighted; the faces wound outward)."""
    T = V[F]
    fn = np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0])
    N = np.zeros_like(V)
    for k in range(3):
        np.add.at(N, F[:, k], fn)
    return N / np.maximum(1e-12, np.linalg.norm(N, axis=1))[:, None]


def mirror_map(rg, nbones):
    """Each bone's mirror: the spine itself, a .L part's bone k <-> the .R part's, the two eyes swapped."""
    mm = list(range(nbones))
    for name, (lo, hi) in rg.items():
        if name.endswith('.L') and name[:-2] + '.R' in rg:
            lo2 = rg[name[:-2] + '.R'][0]
            for k in range(hi - lo + 1):
                mm[lo + k], mm[lo2 + k] = lo2 + k, lo + k
    if 'eyes' in rg:
        a, b = rg['eyes']
        mm[a], mm[b] = b, a
    return mm


def top4(acc):
    top = sorted(acc.items(), key=lambda q: -q[1])[:4]
    tot = sum(x for _, x in top)
    b = [t[0] for t in top] + [top[0][0]] * (4 - len(top))
    w = [t[1] / tot for t in top] + [0.0] * (4 - len(top))
    return b, w


def symmetric(V, bones4, w4, F, d, rg, Bind):
    """The source half (x >= 0 in the symmetric pose; x < 0 for the left) kept, cut at the midplane, mirrored."""
    Bm = np.array(d['stand']).reshape(-1, 3, 4)
    P = np.zeros((len(Bm), 4, 4)); P[:, :3] = Bm; P[:, 3, 3] = 1.0
    nb = len(P)
    mm = mirror_map(rg, nb)
    Mx = np.diag([-1.0, 1.0, 1.0, 1.0])
    sgn = 1.0 if SYMMETRIC_FROM == 'Right' else -1.0
    # the symmetric pose: each other-side bone the mirror of its source bone (the spine is in the midplane already)
    src_bones = set()
    for name, (lo, hi) in rg.items():
        if name.endswith('.' + ('R' if sgn > 0 else 'L')):
            src_bones |= set(range(lo, hi + 1))
    if 'eyes' in rg:
        src_bones.add(rg['eyes'][1] if sgn > 0 else rg['eyes'][0])
    for b in src_bones:
        P[mm[b]] = Mx @ P[b] @ Mx
    Sk = P @ np.linalg.inv(Bind[:nb])

    def pose_of(b4, w4_):
        return dq_blend([(Sk[int(b)], float(w)) for b, w in zip(b4, w4_) if w > 0])

    nv = len(V)
    PP = np.zeros_like(V)
    for i in range(nv):
        R, t = pose_of(bones4[i], w4[i])
        PP[i] = R @ V[i] + t
    VesperTail.clean_tail(PP, bones4, w4, P, rg['body'][1] + 1, F)   # the tail in the symmetric pose (VesperTail.py)
    x = sgn * PP[:, 0]
    # the half a vertex belongs to by its bones first (an other-side limb's vertex posed in the symmetric pose can land past
    # the midplane - the model's left club - and must not be kept as source geometry), by its place only on the spine
    other_bones = {mm[b] for b in src_bones}
    for i in range(nv):
        ws = sum(float(w4[i, k]) for k in range(4) if int(bones4[i, k]) in src_bones)
        wo = sum(float(w4[i, k]) for k in range(4) if int(bones4[i, k]) in other_bones)
        if wo > ws:
            x[i] = -max(abs(x[i]), 1e-3)
        elif ws > wo:
            x[i] = max(abs(x[i]), 1e-3)
    eps = 1e-5
    out_P, out_b, out_w, center = [], [], [], []
    index = {}

    def sym_weights(b4, w4_):
        acc = {}
        for b, w in zip(b4, w4_):
            if w > 0:
                acc[int(b)] = acc.get(int(b), 0.0) + 0.5 * w
                acc[mm[int(b)]] = acc.get(mm[int(b)], 0.0) + 0.5 * w
        return top4(acc)

    def keep(i):
        if i in index:
            return index[i]
        index[i] = len(out_P)
        if abs(x[i]) <= eps:
            b, w = sym_weights(bones4[i], w4[i])
            q = PP[i].copy(); q[0] = 0.0
            out_P.append(q); out_b.append(b); out_w.append(w); center.append(True)
        else:
            out_P.append(PP[i]); out_b.append([int(v) for v in bones4[i]]); out_w.append([float(v) for v in w4[i]]); center.append(False)
        return index[i]

    edge = {}

    def cut(i, j):
        key = (min(i, j), max(i, j))
        if key in edge:
            return edge[key]
        t = x[i] / (x[i] - x[j])
        q = PP[i] + (PP[j] - PP[i]) * t
        q[0] = 0.0
        r = i if x[i] > 0 else j   # the source side's endpoint's weights, made symmetric
        b, w = sym_weights(bones4[r], w4[r])
        edge[key] = len(out_P)
        out_P.append(q); out_b.append(b); out_w.append(w); center.append(True)
        return edge[key]

    tris = []
    for tri in F:
        inside = [x[v] >= -eps for v in tri]
        if all(inside):
            tris.append([keep(v) for v in tri])
            continue
        if not any(inside):
            continue
        # clip the polygon to x >= 0 (Sutherland-Hodgman on one plane)
        poly = []
        for k in range(3):
            a, b = tri[k], tri[(k + 1) % 3]
            ia, ib = x[a] >= -eps, x[b] >= -eps
            if ia:
                poly.append(keep(a))
            if ia != ib:
                poly.append(cut(a, b))
        for k in range(1, len(poly) - 1):
            tris.append([poly[0], poly[k], poly[k + 1]])
    n_half = len(out_P)
    mirror_of = {}
    for i in range(n_half):
        if center[i]:
            mirror_of[i] = i
        else:
            mirror_of[i] = len(out_P)
            q = out_P[i].copy(); q[0] = -q[0]
            out_P.append(q); out_b.append([mm[b] for b in out_b[i]]); out_w.append(list(out_w[i])); center.append(False)
    # (a triangle with every corner on the midplane mirrors onto itself turned over: kept once; slivers with no area dropped)
    tris = [t for t in tris if len({t[0], t[1], t[2]}) == 3
            and np.linalg.norm(np.cross(out_P[t[1]] - out_P[t[0]], out_P[t[2]] - out_P[t[0]])) > 1e-10]
    all_tris = tris + [[mirror_of[t[0]], mirror_of[t[2]], mirror_of[t[1]]] for t in tris
                       if not (center[t[0]] and center[t[1]] and center[t[2]])]
    PPo = np.array(out_P)
    Fo = np.array(all_tris, np.int32)
    # only the vertices a triangle uses (the cut leaves the dropped half's and degenerate pieces' vertices behind)
    used = np.unique(Fo)
    remap = -np.ones(len(PPo), np.int64); remap[used] = np.arange(len(used))
    PPo, Fo = PPo[used], remap[Fo].astype(np.int32)
    out_b = [out_b[i] for i in used]; out_w = [out_w[i] for i in used]
    Np = normals(PPo, Fo)
    Vo = np.zeros_like(PPo); No = np.zeros_like(PPo)
    for i in range(len(PPo)):
        R, t = pose_of(out_b[i], out_w[i])
        Vo[i] = R.T @ (PPo[i] - t)
        No[i] = R.T @ Np[i]
    No /= np.maximum(1e-12, np.linalg.norm(No, axis=1))[:, None]
    return Vo, No, np.array(out_b, np.uint16), np.array(out_w, np.float32), Fo


def blade_pieces(m):
    """Each blade-weighted vertex's side: the connected piece of blade-weighted vertices it belongs to (through the
    mesh's triangles), given wholly to the side with the most of the piece's blade weight."""
    bl = [any(nm.endswith('WingBlade') for nm, _ in w) for w in m['weights']]
    par = list(range(len(bl)))

    def root(a):
        while par[a] != a:
            par[a] = par[par[a]]
            a = par[a]
        return a
    for t in m['F']:
        for a, b in ((t[0], t[1]), (t[1], t[2]), (t[0], t[2])):
            if bl[a] and bl[b]:
                par[root(a)] = root(b)
    tot = {}
    for i, w in enumerate(m['weights']):
        if bl[i]:
            r = root(i)
            for nm, x in w:
                if nm.endswith('WingBlade'):
                    key = (r, 'Left' if nm.startswith('Left') else 'Right')
                    tot[key] = tot.get(key, 0.0) + x
    return {i: max(('Left', 'Right'), key=lambda sd: tot.get((root(i), sd), 0.0)) for i in range(len(bl)) if bl[i]}


def unit(v):
    return v / max(1e-12, np.linalg.norm(v))


def look(f, u):
    """Quaternion.LookRotation(f, u) as a 3x3 (columns x, y, z): z = f, x = u x z, y = z x x."""
    z = unit(f)
    x = unit(np.cross(u, z))
    return np.stack([x, np.cross(z, x), z], axis=1)


def arm_frame(Mats, al):
    """DigitWing.FoldArmFrame on a pose's bone matrices (scale 1): at the wrist (the arm's third bone), forward up the
    forearm, up square to it and to the shoulder joint's right."""
    wrist, elbow = Mats[al[0] + 2][:3, 3], Mats[al[0] + 1][:3, 3]
    z = unit(elbow - wrist)
    y = unit(np.cross(z, Mats[VS.ARM_JOINT][:3, 0]))
    F = np.eye(4); F[:3, :3] = look(z, y); F[:3, 3] = wrist
    return F


def upper_frame(Mats, al):
    """The humerus bone itself (DigitWing.foldLineUpperFrom: the blade rides it, roll and all, like the shoulder flesh)."""
    return Mats[al[0]].copy()


def seg_frame(Mats, al, j):
    """The frame folded segment j rides: the upper arm's from UPPER_FROM on, else the forearm's."""
    return upper_frame(Mats, al) if UPPER_FROM > 0 and j >= UPPER_FROM else arm_frame(Mats, al)


def blade_fan(m, side, wl, al, Bind):
    """One side's blade as the folded fingers: its line (the model's WingBlade bone, out to the blade's far tip), its width
    axis (the outer edge away from the shoulder's joint = the leading finger), the four segments' fold frames, and the
    vertex -> finger bones weights."""
    name = side + 'WingBlade'
    B = m['B'][name]
    h = np.asarray(B['head'], float)
    ax = unit(np.asarray(B['tail'], float) - h)
    idx = [i for i, w in enumerate(m['weights']) if w and w[0][0] == name]
    P = m['V'][idx]
    s = (P - h) @ ax
    s0, s1 = 0.0, float(s.max())
    Q = P - h - np.outer(s, ax)
    ev, evec = np.linalg.eigh(Q.T @ Q)
    # (Q is square to the blade's axis: its smallest direction is the axis itself) the width the widest, the thickness the middle
    width, thick = evec[:, 2], evec[:, 1]
    out = P.mean(axis=0) - Bind[VS.ARM_JOINT][:3, 3]
    if width @ out < 0:
        width = -width
    up = thick if thick @ out >= 0 else -thick
    up = unit(up - ax * (up @ ax))
    # the blade's own middle and half width along it (8 bins: the bone runs off the blade's middle)
    nb = 8
    edges = np.linspace(s0, s1, nb + 1)
    cs = Q @ width
    lo_, hi_ = [], []
    for b in range(nb):
        sel = cs[(s >= edges[b]) & (s <= edges[b + 1])]
        lo_.append(sel.min() if len(sel) else 0.0); hi_.append(sel.max() if len(sel) else 0.0)
    cm = 0.5 * (np.array(lo_) + np.array(hi_))
    hw = np.maximum(1e-3, 0.5 * (np.array(hi_) - np.array(lo_)))
    mids = 0.5 * (edges[:-1] + edges[1:])
    # the folded fingers' path (the user: the fingers "go up along the folded wings"): from the wrist up the arm tube to
    # the elbow, on to the blade's root and out along the blade to its far tip; the four segments split it evenly
    wrist, elbow = Bind[wl[1]][:3, 3], Bind[al[0] + 1][:3, 3]
    path = np.array([wrist, elbow, h, h + ax * s1])
    plen = np.linalg.norm(np.diff(path, axis=0), axis=1)
    pS = np.concatenate([[0.0], np.cumsum(plen)])
    Lp = float(pS[-1])

    def at_path(u):
        u = float(np.clip(u, 0.0, Lp))
        k = min(int(np.searchsorted(pS, u, side='right')) - 1, len(plen) - 1)
        return path[k] + (path[k + 1] - path[k]) * ((u - pS[k]) / max(1e-12, plen[k]))
    seg = Lp / SEGS
    flight = (wl[1] - wl[0] + 1) - FINGERS * SEGS - WING_TAIL
    T, line = {}, {'joint': VS.ARM_JOINT, 'onArm': 1, 'upperFrom': UPPER_FROM, 'pos': [], 'fwd': [], 'up': []}
    for j in range(SEGS):
        Fa = seg_frame(Bind, al, j)
        Ji = np.linalg.inv(Fa)
        Rj = Fa[:3, :3]
        o = at_path(j * seg)
        f = unit(at_path((j + 1) * seg) - o)
        u_ = unit(up - f * (up @ f))
        M = np.eye(4); M[:3, :3] = look(f, u_); M[:3, 3] = o
        for k in range(FINGERS):
            T[wl[0] + flight + k * SEGS + j] = M
        line['pos'].append([round(float(x), 5) for x in (Ji @ np.append(o, 1.0))[:3]])
        line['fwd'].append([round(float(x), 5) for x in Rj.T @ f])
        line['up'].append([round(float(x), 5) for x in Rj.T @ u_])
    bstart = float(pS[2])   # the blade's root along the path

    def weights(p):
        sp_ = (p - h) @ ax
        c = ((p - h - ax * sp_) @ width - np.interp(sp_, mids, cm)) / np.interp(sp_, mids, hw)
        f = (1.0 - np.clip(c, -1.0, 1.0)) * 0.5 * (FINGERS - 1)      # 0 = the outer edge (the leading finger) .. 3
        k0 = min(int(f), FINGERS - 2); tf = f - k0
        u = float(np.clip((bstart + sp_ - s0) / seg, 0.0, SEGS))   # the blade's place on the fingers' path
        if u >= SEGS - 1:
            along = {SEGS - 1: 1.0}
        else:
            j0 = int(u); tu = u - j0
            along = {j0: 1.0 - tu, j0 + 1: tu}
        res = {}
        for k, wk in ((k0, 1.0 - tf), (k0 + 1, tf)):
            for j, wj in along.items():
                if wk * wj > 0:
                    b = wl[0] + flight + k * SEGS + j
                    res[b] = res.get(b, 0.0) + wk * wj
        return res

    def dist(p):
        sp_ = float(np.clip((p - h) @ ax, s0, s1))
        return float(np.linalg.norm(p - h - ax * sp_))

    return {'T': T, 'line': line, 'weights': weights, 'length': Lp, 'dist': dist}


def main():
    args = sys.argv[1:]
    if '--bones' not in args:
        sys.exit(__doc__)
    bones_path = args[args.index('--bones') + 1]
    out_path = args[args.index('--out') + 1] if '--out' in args else OUT
    export = args[args.index('--export') + 1] if '--export' in args else os.path.join(tempfile.gettempdir(), 'vesper_stance_export.json')
    m = VS.load(VS.FBX, export)
    a = VS.build_a(m, verbose=False)
    d = json.load(open(bones_path))
    Bm = np.array(d['bind']).reshape(-1, 3, 4)
    O, Z = Bm[:, :, 3], Bm[:, :, 2]
    rg = ranges(d)
    n = d['joints']
    if np.abs(O[:n] - a['J']).max() > 1e-3:
        sys.exit('VesperModelSkin: the dump\'s spine is not VesperStance\'s (re-run the dump on the current asset)')

    spine = Chain(O[:n], range(n))
    Bind = np.zeros((len(Bm), 4, 4)); Bind[:, :3] = Bm; Bind[:, 3, 3] = 1.0
    side_key = {'Left': 'L', 'Right': 'R'}

    # our bone nearest a model joint (the stance put ours on the model's rig joints: within a millimetre)
    def at(p, lo, hi, tol=2e-3):
        dd = np.linalg.norm(O[lo:hi + 1] - p, axis=1)
        k = int(dd.argmin())
        if dd[k] > tol:
            sys.exit('VesperModelSkin: no bone of %d..%d on %s (nearest %.4f m)' % (lo, hi, p, dd[k]))
        return lo + k

    B = m['B']
    limb, hand, toes, chains = {}, {}, {}, {}
    with open(os.path.join(HERE, 'VesperStance.json'), encoding='utf-8') as fh:
        VS_SIDES = json.load(fh)['sides'][side_key[SYMMETRIC_FROM] if SYMMETRIC_FROM else 'R']
    seg_of = {'UpLeg': ('leg', 0), 'Leg': ('leg', 1), 'Foot': ('leg', 2), 'Arm': ('arm', 0), 'ForeArm': ('arm', 1),
              'Hand': ('arm', 2), 'HandIndex1': ('arm', 2)}
    for side in ('Left', 'Right'):
        s = side_key[side]
        hl, al, wl, tl = rg['hind.' + s], rg['arm.' + s], rg['wing.' + s], rg['toes.' + s]
        # the limbs' bones in order (the stance fitted the knee and the hock to the flesh, not to the rig's joints)
        limb[side + 'UpLeg'], limb[side + 'Leg'], limb[side + 'Foot'] = hl[0], hl[0] + 1, hl[0] + 2
        limb[side + 'Arm'], limb[side + 'ForeArm'] = al[0], al[0] + 1
        # the club: the wing's hand bone (one piece, the last of the wing's range), from the wrist
        h0 = wl[1]
        if not SYMMETRIC_FROM or side == SYMMETRIC_FROM:   # (the mirrored side's bones stand where the source's mirror puts them)
            at(B[side + 'Hand']['head'], h0, h0)
        hand[side + 'Hand'], hand[side + 'HandIndex1'] = h0, h0
        # the toe chains: each bone's segment from its origin along its forward axis to the next origin of its toe
        segs = []
        lo, hi = tl
        per = 2
        for t0 in range(lo, hi + 1, per):
            for j in range(per):
                b = t0 + j
                end = O[b + 1] if j + 1 < per else O[b] + Z[b] * np.linalg.norm(O[b] - O[b - 1])
                segs.append((b, O[b], end))
        toes[side] = segs
        # our limb chains (bone, start, end) in the bind: the leg's foot ends on its toes' base, the club on its length
        hand_len = float(np.linalg.norm(np.array(m['B'][side + 'HandIndex1']['tail']) - np.array(m['B'][side + 'Hand']['head'])))
        # (the DrakeLeg: the thigh at the hip, the shin from the knee to the hock, the foot bone on the ground at the foot -
        # no metatarsus bone: the metatarsus blends from the shin at the hock to the foot bone at the foot)
        hock = O[hl[0] + 1] + Z[hl[0] + 1] * float(VS_SIDES['shin'])
        chains[(side, 'leg')] = [(hl[0], O[hl[0]], O[hl[0] + 1], hl[0]), (hl[0] + 1, O[hl[0] + 1], hock, hl[0] + 1),
                                 (hl[0] + 1, hock, O[hl[0] + 2], hl[0] + 2)]
        chains[(side, 'arm')] = [(al[0], O[al[0]], O[al[0] + 1], al[0]), (al[0] + 1, O[al[0] + 1], O[al[0] + 2], al[0] + 1),
                                 (h0, O[h0], O[h0] + Z[h0] * hand_len, h0)]

    fans = {side: blade_fan(m, side, rg['wing.' + side_key[side]], rg['arm.' + side_key[side]], Bind) for side in ('Left', 'Right')}
    fold_t = {}
    for f in fans.values():
        fold_t.update(f['T'])

    blade_side = blade_pieces(m)

    spans = {}
    for name, b in B.items():
        if name in VS.AXIAL or 'Pelvis' in name or 'Shoulder' in name or name in ('Hips', 'Root'):
            s0, s1 = sorted((spine.arc(b['head']), spine.arc(b['tail'])))
            spans[name] = (s0 - WINDOW_PAD, s1 + WINDOW_PAD)

    V = m['V']
    nv = len(V)
    bones4 = np.zeros((nv, 4), np.uint16)
    w4 = np.zeros((nv, 4), np.float32)
    unknown = set()
    for i in range(nv):
        p = V[i]
        acc = {}
        # the model's paint bleeds between the two blades where they pass close (a right-blade vertex 40 % on the left
        # blade): all blade weight goes to the blade whose mesh piece the vertex is on
        wts = m['weights'][i]
        bw = sum(w for nm, w in wts if nm.endswith('WingBlade'))
        if bw > 0:
            wts = [(nm, w) for nm, w in wts if not nm.endswith('WingBlade')] + [(blade_side[i] + 'WingBlade', bw)]
        # (the user: "the folded wings are NOT part of the body") a vertex more arm or blade than body: its shoulder
        # weight rides that side's humerus, not the spine
        wing_w = {sd: sum(w for nm, w in wts if nm.startswith(sd) and ('Arm' in nm or 'WingBlade' in nm or 'Hand' in nm))
                  for sd in ('Left', 'Right')}
        axial_w = sum(w for nm, w in wts if nm in VS.AXIAL or nm in ('Hips', 'Root') or nm.startswith('Spine') or nm.startswith('Neck'))
        wts = [((nm[:-len('Shoulder01')] if nm.endswith('Shoulder01') else nm[:-len('Shoulder02')]) + 'Arm', w)
               if 'Shoulder' in nm and wing_w['Left' if nm.startswith('Left') else 'Right'] >= axial_w else (nm, w)
               for nm, w in wts]
        limb_acc = {}
        for name, w in wts:
            sd_ = 'Left' if name.startswith('Left') else 'Right'
            base = name[len(sd_):] if name.startswith(sd_) else None
            if base in seg_of and (name in limb or name in hand):
                key = (sd_, seg_of[base][0])
                tot_, cand = limb_acc.get(key, (0.0, set()))
                limb_acc[key] = (tot_ + w, cand | {seg_of[base][1]})
                continue
            if name == 'Head' or 'Eye' in name:
                dist = {HEAD_RIGID: 1.0}
            elif name in spans:
                dist = spine.weights(p, *spans[name])
            elif name in limb:
                dist = {limb[name]: 1.0}
            elif name in hand:
                dist = {hand[name]: 1.0}
            elif name.endswith('ToeBase'):
                side = 'Left' if name.startswith('Left') else 'Right'
                b = min(toes[side], key=lambda q: seg_dist(p, q[1], q[2]))[0]
                dist = {b: 1.0}
            elif name.endswith('WingBlade'):
                dist = fans['Left' if name.startswith('Left') else 'Right']['weights'](p)
            else:
                unknown.add(name)
                continue
            for b, x in dist.items():
                acc[b] = acc.get(b, 0.0) + w * x
        for key, (w, cand) in limb_acc.items():
            for b, x in chain_weights(p, chains[key], cand).items():
                acc[b] = acc.get(b, 0.0) + w * x
        top = sorted(acc.items(), key=lambda q: -q[1])[:4]
        tot = sum(x for _, x in top)
        for k, (b, x) in enumerate(top):
            bones4[i, k] = b
            w4[i, k] = x / tot
        for k in range(len(top), 4):
            bones4[i, k] = top[0][0]
    if unknown:
        sys.exit('VesperModelSkin: model bones without a mapping: %s' % sorted(unknown))

    F = np.asarray(m['F'], np.int32)
    N = normals(V, F)
    # the blade's vertices pre-moved: v' = D^-1 v, D the dual-quaternion blend (the renderer's, Vesper skins with
    # ImplicitSkin.dualQuaternion) of each bone's fold x bind^-1 (identity for the bones off the fold line)
    moved = 0
    for i in range(nv):
        bs = [(int(bones4[i, k]), float(w4[i, k])) for k in range(4) if w4[i, k] > 0]
        if not any(b in fold_t for b, _ in bs):
            continue
        R, t = dq_blend([(fold_t[b] @ np.linalg.inv(Bind[b]) if b in fold_t else np.eye(4), w) for b, w in bs])
        V[i] = R.T @ (V[i] - t)
        nn = R.T @ N[i]
        N[i] = nn / max(1e-12, np.linalg.norm(nn))
        moved += 1
    if SYMMETRIC_FROM:
        # the source half mirrored (normals rebuilt in the symmetric pose), and the other side's folded line its mirror
        V, N, bones4, w4, F = symmetric(V, bones4, w4, F, d, rg, Bind)
        nv = len(V)
        other = 'Left' if SYMMETRIC_FROM == 'Right' else 'Right'
        fx = lambda q: [-q[0], q[1], q[2]]
        Pst = np.zeros((len(d['stand']), 4, 4)); Pst[:, :3] = np.array(d['stand']).reshape(-1, 3, 4); Pst[:, 3, 3] = 1.0
        alr = rg['arm.' + side_key[SYMMETRIC_FROM]]
        pframes = [seg_frame(Pst, alr, j) for j in range(SEGS)]
        ln = sym_line(fans[SYMMETRIC_FROM], fans[other], fx, pframes, 1.0 if SYMMETRIC_FROM == 'Right' else -1.0)
        fans[SYMMETRIC_FROM]['line'] = ln
        fans[other]['line'] = {'joint': ln['joint'], 'onArm': ln.get('onArm', 0), 'upperFrom': ln.get('upperFrom', 0), 'pos': [fx(q) for q in ln['pos']],
                               'fwd': [fx(q) for q in ln['fwd']], 'up': [fx(q) for q in ln['up']]}

    b64 = lambda x: base64.b64encode(np.ascontiguousarray(x).astype(x.dtype.newbyteorder('<')).tobytes()).decode('ascii')
    out = {'source': os.path.basename(VS.FBX), 'vertices': nv, 'triangles': len(F),
           'positions': b64(V.astype(np.float32)), 'normals': b64(N.astype(np.float32)),
           'bones': b64(bones4), 'weights': b64(w4), 'indices': b64(F),
           'foldLine': {side_key[sd]: fans[sd]['line'] for sd in fans}}
    with open(out_path, 'w', encoding='utf-8') as f:
        json.dump(out, f, indent=1)
        f.write('\n')
    used = sorted(set(bones4[w4 > 0].tolist()))
    print('VesperModelSkin: blade vertices on the fingers, pre-moved: %d; blade lengths L %.3f R %.3f'
          % (moved, fans['Left']['length'], fans['Right']['length']))
    print('VesperModelSkin: %d vertices, %d triangles, %d of our bones used -> %s' % (nv, len(F), len(used), out_path))


if __name__ == '__main__':
    main()
