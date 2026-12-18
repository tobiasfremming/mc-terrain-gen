#!/usr/bin/env python3
"""VesperStance: Vesper built AROUND the WingWalker model in the model's own default stance (the user, 2026-10-28: "rebuild
it around the default stance of the wing walker"). The model mesh is never moved, bent or re-posed: our skeleton is placed
on and in it as it stands in its file, and that placement is Vesper's bind (ImplicitSkin.stance*).

    python VesperStance.py [--fbx <wing_walker.fbx>] [--export <cached export .json>] [--bones <bind dump .json>]
                           [--keep-grid]

Pass A (always): the stance - the centre line through the mesh's own sections, our 48 spine joints on it at FlowBody's
spacing, the frames (CreatureSim.UpdateFrames' rule), the sockets, each hind leg and each arm placed inside the model's
own limb (each side on its own), the blades, the extrusions' rest points. Pass B (--bones: the bind's bone matrices as
the harness dumps them, VesperStanceDump.cs): every cross-section in the bind's own frames - the spine's polar rings,
the limbs' rings per bone, the chains' rings - and the head grid. Writes VesperStance.json; Vesper.py reads it.

Frames: ours is x right, y up, z forward (Unity), metres at Vesper's scale 1 (the model's metres x MODEL_SCALE). The
model (Blender after the FBX import: z up, facing -y) maps by (x, y, z) -> (-x, z, -y) x MODEL_SCALE, then one turn about
the vertical so the trunk (hips -> shoulders) faces +z, and a shift putting the hips' joint over the origin - a rigid
move of the whole model, nothing else.
"""
import base64
import json
import math
import os
import subprocess
import sys
import tempfile

import numpy as np
from scipy.interpolate import splev, splprep

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import VesperModel as VM  # noqa: E402  (cutting, rays, the head grid, the spacing plan)

FBX = r"C:/Users/tobia/Documents/spacegame/spacegame/Assets/Game/Art/Models/Creatures/Organic/WingWalker/wing_walker.fbx"
BLENDER = VM.BLENDER
OUT = os.path.join(HERE, 'VesperStance.json')
K = VM.MODEL_SCALE
N = VM.N
HEAD_LAST, ARM_JOINT, HIPS = VM.HEAD_LAST, VM.ARM_JOINT, VM.HIPS
ANGLES = 24
INFLATE = VM.INFLATE
AXIAL = VM.AXIAL
unit = VM.unit


def r4(x):
    return [round(float(v), 4) for v in np.ravel(x)]


# ================================================================ the model, in our frame
def to_ours(P):
    P = np.asarray(P, float)
    return np.stack([-P[..., 0], P[..., 2], -P[..., 1]], axis=-1) * K


def load(fbx, export):
    if not os.path.isfile(export):
        cmd = [BLENDER, '-b', '-P', os.path.join(HERE, 'vesper_stance_export.py'), '--', fbx, export]
        p = subprocess.run(cmd, capture_output=True, text=True)
        if p.returncode != 0 or not os.path.isfile(export):
            sys.exit('VesperStance: the Blender export failed:\n' + p.stdout[-2000:] + p.stderr[-2000:])
    with open(export) as f:
        m = json.load(f)
    m['V'] = to_ours(m['verts'])
    m['F'] = np.array(m['tris'], int)[:, [0, 2, 1]]     # the frame change mirrors (det -1): keep the faces outward
    m['B'] = {k: {'head': to_ours(b['head']), 'tail': to_ours(b['tail']), 'parent': b['parent']} for k, b in m['bones'].items()}
    m['main'] = [w[0][0] if w else '' for w in m['weights']]
    m['wdict'] = [dict((n, x) for n, x in w) for w in m['weights']]
    m['axial_w'] = np.array([sum(x[1] for x in w if x[0] in AXIAL) for w in m['weights']])
    m['main_axial'] = [max(((x[1], x[0]) for x in w if x[0] in AXIAL), default=(0, ''))[1] for w in m['weights']]
    m['eyes'] = [o for o in m['others'] if 'Eye' in o['name']]
    for e in m['eyes']:
        e['centre'] = to_ours(e['centre'])
        e['radius'] = e['radius'] * K
    return m


def move(m, Rm, t):
    """Rigid move of the whole model (the yaw and the shift): p -> Rm p + t."""
    f = lambda P: np.asarray(P) @ Rm.T + t
    m['V'] = f(m['V'])
    for b in m['B'].values():
        b['head'], b['tail'] = f(b['head']), f(b['tail'])
    for e in m['eyes']:
        e['centre'] = f(e['centre'])


# ================================================================ frames (CreatureSim.UpdateFrames, SkinField.Axes)
def basis(f, u):
    """Quaternion.LookRotation(f, u)'s axes (right, up, forward): right = u x f."""
    f = unit(f)
    u = unit(u - f * (u @ f))
    return unit(np.cross(u, f)), u, f


def spine_frames(J):
    """The bind's spine frames: joint 0 faces the heading (+z), every other joint forward = toward the joint before it,
    up = world up made square (flat ground, GroundNormals = up)."""
    out = []
    for i in range(len(J)):
        f = np.array([0.0, 0.0, 1.0]) if i == 0 else J[i - 1] - J[i]
        out.append(basis(f, np.array([0.0, 1.0, 0.0])))
    return out


def seg_axes(a, b, up):
    """SkinField.Axes for a segment a -> b: (ax, ay, az), ay = up made square, ax = ay x az; a ring's angle i runs from
    ay toward ax (radius direction sin * ax + cos * ay)."""
    az = unit(b - a)
    u = up - az * (up @ az)
    if u @ u < 1e-8:
        u = np.array([0.0, 1.0, 0.0]) - az * az[1]
    ay = unit(u)
    return np.cross(ay, az), ay, az


# ================================================================ the centre line (through the mesh's own sections)
class Curve:
    """A smooth curve sampled by arc length (scale 1 metres, 0 at the snout's tip)."""

    def __init__(self, P, smooth):
        tck, _ = splprep(np.asarray(P).T, k=3, s=smooth)
        C = np.array(splev(np.linspace(0, 1, 20001), tck)).T
        self.C = C
        self.s = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(C, axis=0), axis=1))])
        self.length = float(self.s[-1])
        self.T = unit(np.gradient(C, axis=0))      # toward the tail

    def at(self, s):
        i = int(np.clip(np.searchsorted(self.s, s), 1, len(self.s) - 1))
        f = (s - self.s[i - 1]) / max(self.s[i] - self.s[i - 1], 1e-12)
        return self.C[i - 1] + (self.C[i] - self.C[i - 1]) * f, unit(self.T[i - 1] + (self.T[i] - self.T[i - 1]) * f)

    def project(self, p):
        return float(self.s[int(np.argmin(np.linalg.norm(self.C - p, axis=1)))])


def bone_curve(m):
    """The first guess: VesperModel.Axis's curve through the axial bones (snout tip .. Tail07's end), in our frame."""
    B, V = m['B'], m['V']
    head = B['Head']
    hd = unit(head['tail'] - head['head'])
    hv = V[[i for i, b in enumerate(m['main']) if b == 'Head']]
    tip = head['head'] + hd * float(((hv - head['head']) @ hd).max())
    t7 = B['Tail07']
    td = unit(t7['tail'] - t7['head'])
    tv = V[[i for i, b in enumerate(m['main']) if b == 'Tail07']]
    end = t7['head'] + td * float(((tv - t7['head']) @ td).max())
    pts = [tip] + [B[n]['head'] for n in VM.AXIAL_HEAD] + [B[n]['head'] for n in VM.TAIL[1:]] + [end]
    return Curve(pts, 0.0005 * K * K * len(pts)), tip, end


def axial_ranges(m, curve):
    rg = {}
    for b in AXIAL:
        bb = m['B'][b]
        s0, s1 = curve.project(bb['head']), curve.project(bb['tail'])
        rg[b] = (min(s0, s1), max(s0, s1))
    rg['Head'] = (0.0, rg['Head'][1])
    return rg


DISTAL = ('ForeArm', 'Hand', 'HandIndex1', 'UpLeg', 'Pelvis', 'Leg', 'Foot', 'ToeBase', 'WingBlade')


def body_cut(m, curve, rg, s, c, n, window=0.15, rmax=0.45):
    """The cut of the body near arc s by the plane (c, n): 3D segments (k, 2, 3). Every triangle counts but the limbs'
    distal bones' (the forearm and the hand, the shin down, the blades) and the axial bones' far from s (a loop of the
    curled tail, the head behind the neck): the shoulders and the hips' flesh, which the arms' and the thighs' bones
    carry, is the body's here. The ring is then read from the axis outward (nearest hits)."""
    ok_v = np.zeros(len(m['V']), bool)
    for i, b in enumerate(m['main']):
        if any(b.endswith(d) for d in DISTAL):
            continue
        ba = m['main_axial'][i]
        if b in rg:
            lo, hi = rg[b]
            ok_v[i] = lo - window <= s <= hi + window
        else:
            ok_v[i] = True
    keep = ok_v[m['F']].sum(axis=1) >= 2
    seg = VM.cut(m['V'], m['F'], keep, c, n)
    if len(seg) == 0:
        return seg
    dist = np.linalg.norm(seg - c, axis=-1).max(axis=1)
    return seg[dist < rmax]


def plane2d(seg, c, ex, ey):
    d = seg - c
    return np.stack([d @ ex, d @ ey], axis=-1)


def area_centroid(s2):
    """A cut's area centroid (2D): the star polygon's about the axis (nearest hits), twice."""
    cen = np.zeros(2)
    a72 = np.arange(72) * 2 * math.pi / 72
    for _ in range(2):
        r = VM.fill_periodic(VM.ray_hits(s2, a72, tuple(cen)))
        if np.isnan(r).all():
            break
        x, y = cen[0] + r * np.sin(a72), cen[1] + r * np.cos(a72)
        cr = x * np.roll(y, -1) - np.roll(x, -1) * y
        A = 0.5 * cr.sum()
        if abs(A) < 1e-9:
            break
        cen = np.array([((x + np.roll(x, -1)) * cr).sum() / (6 * A), ((y + np.roll(y, -1)) * cr).sum() / (6 * A)])
    return np.asarray(cen, float)


def centre_line(m, step=0.02, verbose=True):
    """The mesh's own centre line: on the bone curve, every closed body section's area centroid (a section whose ring
    the rays from the axis do not close - the trunk between the arms, the hips between the thighs - is left out), and a
    smoothing spline through them and the ends (the snout's tip, the tail's end)."""
    curve, tip, end = bone_curve(m)
    rg = axial_ranges(m, curve)
    a72 = np.arange(72) * 2 * math.pi / 72
    P, W, moved = [tip], [10.0], []
    for s in np.arange(step, curve.length - step * 0.5, step):
        c, t = curve.at(s)
        ex = unit(np.cross(np.array([0.0, 1.0, 0.0]), t))
        ey = np.cross(t, ex)
        seg = axial_cut(m, rg, s, c, t)
        if len(seg) < 6:
            continue
        s2 = plane2d(seg, c, ex, ey)
        cen = area_centroid(s2)
        hits = VM.ray_hits(s2, a72, tuple(cen))
        if np.isnan(hits).mean() > 0.04:
            continue
        q = c + ex * cen[0] + ey * cen[1]
        moved.append(float(np.linalg.norm(q - c)))
        P.append(q)
        W.append(1.0)
    P.append(end)
    W.append(10.0)
    P = np.array(P)
    tck, _ = splprep(P.T, w=W, k=3, s=len(P) * 0.004 ** 2)
    C = np.array(splev(np.linspace(0, 1, 2001), tck)).T
    out = Curve(C, 0.0)
    if verbose:
        print('centre line: %d closed sections of %d, moved mean %.4f max %.4f; length %.3f (bones %.3f)'
              % (len(P) - 2, int(curve.length / step), np.mean(moved), np.max(moved), out.length, curve.length))
    return out


def axial_cut(m, rg, s, c, n, window=0.15, rmax=0.45):
    """The axial bones' triangles near arc s, cut by the plane (c, n)."""
    ok_v = np.zeros(len(m['V']), bool)
    for i, (w, b) in enumerate(zip(m['axial_w'], m['main_axial'])):
        if w >= 0.5 and b:
            lo, hi = rg[b]
            ok_v[i] = lo - window <= s <= hi + window
    keep = ok_v[m['F']].sum(axis=1) >= 2
    seg = VM.cut(m['V'], m['F'], keep, c, n)
    if len(seg) == 0:
        return seg
    return seg[np.linalg.norm(seg - c, axis=-1).max(axis=1) < rmax]


# ================================================================ our spine on the centre line
def walk_chords(curve, s0, seg):
    """Joints from arc s0 down the curve, each the next at chord distance seg[i] from the one before (so the bind's
    bone lengths are FlowBody's spacing exactly). Returns the joints and their arcs."""
    p, _ = curve.at(s0)
    J, S = [p], [s0]
    s = s0
    for L in seg:
        lo, hi = s, s + 3 * L
        for _ in range(60):
            mid = 0.5 * (lo + hi)
            q, _ = curve.at(mid)
            if np.linalg.norm(q - J[-1]) < L:
                lo = mid
            else:
                hi = mid
        s = 0.5 * (lo + hi)
        J.append(curve.at(s)[0])
        S.append(s)
    return np.array(J), np.array(S)


CURVE_DENSITY = 0.3      # (the user: "the joint spacing following the model's bends") joints closer where the centre line
                         # curves: the spacing / (1 + CURVE_DENSITY x the curvature (1/m, smoothed))
MAX_STEP = 1.24          # neighbouring segments at most this x apart (FlowBody.MaxSpacingStep is 1.25)


def curvature(curve, sigma=0.2):
    """The centre line's curvature (1/m) at its samples, Gaussian-smoothed over sigma metres of arc."""
    T, s = curve.T, curve.s
    k = np.zeros(len(s))
    k[1:-1] = np.linalg.norm(T[2:] - T[:-2], axis=1) / np.maximum(s[2:] - s[:-2], 1e-9)
    k[0], k[-1] = k[1], k[-2]
    ds = float(np.mean(np.diff(s)))
    w = int(3 * sigma / ds)
    g = np.exp(-0.5 * (np.arange(-w, w + 1) * ds / sigma) ** 2)
    g /= g.sum()
    return np.convolve(np.pad(k, w, mode='edge'), g, mode='valid')


def place_spine(m, curve, verbose=True):
    """Our 48 joints on the model's centre line. The regions keep their joints (head 0..3, neck ..ARM_JOINT, trunk
    ..HIPS, tail ..N-1) between the model's own anchors (the snout's cap, the head bone's root, the arm sockets, the hips
    bone, the tail's end less the tip); inside each the spacing follows the model's bends - the base spacing
    (VesperModel.plan_spacing's smooth ramp between the regions) divided by (1 + CURVE_DENSITY x the curvature), so the
    joints crowd where the line turns - and neighbours stay <= MAX_STEP x apart. Each segment's length is then its chord
    (the bind's bone lengths are FlowBody's spacing: one profile key per segment, Vesper.py)."""
    B = m['B']
    s_head = curve.project(B['Head']['head'])
    s_arm = curve.project(0.5 * (B['LeftArm']['head'] + B['RightArm']['head']))
    s_hips = curve.project(B['Hips']['head'])
    anchors = [VM.HEAD_CAP, s_head, s_arm, s_hips, curve.length - VM.TAIL_TIP]
    marks = [0, HEAD_LAST, ARM_JOINT, HIPS, N - 1]
    _, base, _, plan_s = VM.plan_spacing([a / K for a in anchors])
    plan_s = np.asarray(plan_s) * K
    kap = curvature(curve)
    mid = 0.5 * (plan_s[1:] + plan_s[:-1])
    alpha = CURVE_DENSITY
    for _ in range(30):
        h = np.interp(curve.s, mid, base) / (1 + alpha * kap)          # the wanted spacing along the arc
        arcs = np.zeros(N)
        for (j0, a0), (j1, a1) in zip(zip(marks, anchors), zip(marks[1:], anchors[1:])):
            sel = (curve.s >= a0) & (curve.s <= a1)
            ss, G = curve.s[sel], np.concatenate([[0], np.cumsum(np.diff(curve.s[sel]) / h[sel][1:])])
            for j in range(j0, j1 + 1):
                arcs[j] = float(np.interp(G[-1] * (j - j0) / (j1 - j0), G, ss))
        J = np.array([curve.at(x)[0] for x in arcs])
        seg = np.linalg.norm(np.diff(J, axis=0), axis=1)
        ratio = float(np.max(np.maximum(seg[1:], seg[:-1]) / np.minimum(seg[1:], seg[:-1])))
        if ratio <= MAX_STEP:
            break
        alpha *= 0.85
    J = snap_joints(m, curve, J, verbose=verbose)
    seg = np.linalg.norm(np.diff(J, axis=0), axis=1)
    ratio = float(np.max(np.maximum(seg[1:], seg[:-1]) / np.minimum(seg[1:], seg[:-1])))
    if verbose:
        print('spine: curve density %.3f, segments %s, max step %.3f' % (alpha, r4(seg), ratio))
    return J, arcs, [round(float(x), 4) for x in seg], seg, ratio


def snap_joints(m, curve, J, iters=3, verbose=True):
    """Each joint moved onto the area centroid of its own closed body section (square to the chain there): a thin tail
    ribbon's axis inside the ribbon, not on its edge. Sideways moves: the chords change only to second order."""
    rg = axial_ranges(m, curve)
    a72 = np.arange(72) * 2 * math.pi / 72
    J = J.copy()
    moved = []
    for _ in range(iters):
        for j in range(HEAD_LAST, len(J)):
            az = unit(J[min(j + 1, len(J) - 1)] - J[max(j - 1, 0)])
            ex = unit(np.cross(np.array([0.0, 1.0, 0.0]), az))
            ey = np.cross(az, ex)
            seg = axial_cut(m, rg, curve.project(J[j]), J[j], az)
            if len(seg) < 6:
                continue
            s2 = plane2d(seg, J[j], ex, ey)
            L = np.linalg.norm(s2[:, 1] - s2[:, 0], axis=1)
            cen = (0.5 * (s2[:, 0] + s2[:, 1]) * L[:, None]).sum(0) / max(L.sum(), 1e-12)   # the loop's own centroid
            if np.isnan(VM.ray_hits(s2, a72, tuple(cen))).mean() > 0.04 or np.hypot(*cen) > 0.08:
                continue
            J[j] = J[j] + ex * cen[0] + ey * cen[1]
            moved.append(float(np.hypot(*cen)))
    if verbose and moved:
        print('snapped joints: mean %.4f max %.4f' % (np.mean(moved), np.max(moved)))
    return J


# ================================================================ a limb's centre line inside the mesh
def bone_tris(m, names, minw=0.5):
    ok = np.array([m['main'][i] in names and m['wdict'][i].get(m['main'][i], 0) >= minw for i in range(len(m['V']))])
    return ok[m['F']].sum(axis=1) >= 2


def ring_centroid(m, keep, c, n, rmax=0.35):
    """The area centroid (3D) of the cut of the kept triangles by the plane (c, n) about c, or None."""
    seg = VM.cut(m['V'], m['F'], keep, c, n)
    if len(seg) < 4:
        return None
    seg = seg[np.linalg.norm(seg - c, axis=-1).max(axis=1) < rmax]
    if len(seg) < 4:
        return None
    ex = unit(np.cross(n, [0.0, 1.0, 0.0]) if abs(n[1]) < 0.95 else np.cross(n, [1.0, 0.0, 0.0]))
    ey = np.cross(n, ex)
    cen = area_centroid(plane2d(seg, c, ex, ey))
    return c + ex * cen[0] + ey * cen[1]


def bone_line(m, bone, ts=(0.25, 0.4, 0.55, 0.7), names=None):
    """A model bone's line through its own flesh: the centroids of its cuts square to the bone at ts, a least-squares
    line through them (point, unit direction head -> tail)."""
    b = m['B'][bone]
    h, t = b['head'], b['tail']
    d = unit(t - h)
    keep = bone_tris(m, names or {bone})
    P = [q for q in (ring_centroid(m, keep, h + (t - h) * x, d) for x in ts) if q is not None]
    if len(P) < 2:
        return h, d
    P = np.array(P)
    c = P.mean(axis=0)
    u = np.linalg.svd(P - c)[2][0]
    if u @ d < 0:
        u = -u
    return c, u


def meet(l1, l2):
    """The midpoint of the closest approach of two lines (point, direction)."""
    p1, d1 = l1
    p2, d2 = l2
    w = p1 - p2
    a, b, c, dd, e = d1 @ d1, d1 @ d2, d2 @ d2, d1 @ w, d2 @ w
    den = a * c - b * b
    if abs(den) < 1e-9:
        return 0.5 * (p1 + p2)
    s = (b * e - c * dd) / den
    t = (a * e - b * dd) / den
    return 0.5 * (p1 + d1 * s + p2 + d2 * t)


def on_line(l, p):
    c, d = l
    return c + d * ((p - c) @ d)


# ================================================================ pass A: the stance
def local(p, fr, o):
    """p in a frame (right, up, forward) at origin o."""
    d = np.asarray(p) - o
    return np.array([d @ fr[0], d @ fr[1], d @ fr[2]])


def mirrored(pl, pr):
    """a left / right pair in a frame (x right) as one right-side offset: x the mean |x|."""
    return np.array([0.5 * (abs(pl[0]) + abs(pr[0])), 0.5 * (pl[1] + pr[1]), 0.5 * (pl[2] + pr[2])])


SIDES = (('Left', -1), ('Right', 1))


def joint_in_mesh(m, P, d_in, d_out, names, rmax=0.15):
    """A rig joint checked against the flesh round it: the cut of its bones' triangles square to the joint's bisector
    through P; (the section's area centroid, P's offset from it, the section's mean radius). None if no closed cut."""
    n = unit(unit(d_in) + unit(d_out))
    keep = bone_tris(m, set(names), minw=0.2)
    seg = VM.cut(m['V'], m['F'], keep, P, n)
    if len(seg) < 4:
        return None
    seg = seg[np.linalg.norm(seg - P, axis=-1).max(axis=1) < rmax]
    if len(seg) < 4:
        return None
    ex = unit(np.cross(n, [0.0, 1.0, 0.0]) if abs(n[1]) < 0.95 else np.cross(n, [1.0, 0.0, 0.0]))
    ey = np.cross(n, ex)
    s2 = plane2d(seg, P, ex, ey)
    L = np.linalg.norm(s2[:, 1] - s2[:, 0], axis=1)
    cen = (0.5 * (s2[:, 0] + s2[:, 1]) * L[:, None]).sum(0) / max(L.sum(), 1e-12)
    rad = float(np.mean(np.linalg.norm(0.5 * (s2[:, 0] + s2[:, 1]) - cen, axis=1)))
    return P + ex * cen[0] + ey * cen[1], float(np.hypot(*cen)), rad


def rig_joint(m, P, d_in, d_out, names, keep_within=0.6):
    """The rig's joint where it sits inside its flesh (within keep_within x the section's mean radius of its centroid),
    else moved onto that centroid (the mesh's own joint)."""
    r = joint_in_mesh(m, P, d_in, d_out, names)
    if r is None:
        return np.asarray(P, float), 0.0, False
    c, off, rad = r
    if off <= keep_within * rad:
        return np.asarray(P, float), off, False
    return c, off, True


def hind_leg(m, side):
    """One hind leg on the model's own rig joints (the hip ball, the knee, the hock, the ball of the foot), each kept
    where it sits inside the leg's flesh and moved onto its section's centroid where it does not; the foot's contact on
    the ground under the ball."""
    B = m['B']
    nm = lambda *x: [side + y for y in x]
    rS, rE, rA, rb, rt = (B[side + 'UpLeg']['head'], B[side + 'Leg']['head'], B[side + 'Foot']['head'],
                          B[side + 'ToeBase']['head'], B[side + 'ToeBase']['tail'])
    hip = B[side + 'Pelvis']['head']
    S, oS, mS = rig_joint(m, rS, rS - hip, rE - rS, nm('Pelvis', 'UpLeg'))
    E, oE, mE = rig_joint(m, rE, rE - rS, rA - rE, nm('UpLeg', 'Leg'))
    A, oA, mA = rig_joint(m, rA, rA - rE, rb - rA, nm('Leg', 'Foot'))
    ball, ob, mb = rig_joint(m, rb, rb - rA, rt - rb, nm('Foot', 'ToeBase'))
    F = np.array([ball[0], 0.0, ball[2]])
    toe = float(np.linalg.norm(rt - rb))
    rig = {'S': rS, 'E': rE, 'A': rA, 'ball': rb, 'toe': rt}
    return {'S': S, 'E': E, 'A': A, 'F': F, 'ball': ball, 'toe': toe, 'rig': rig, 'moved': {'S': mS, 'E': mE, 'A': mA, 'ball': mb},
            'off': {'S': oS, 'E': oE, 'A': oA, 'ball': ob}, 'toeDir': unit(rt - rb)}


def arm(m, side):
    """One arm on the model's own rig joints (the shoulder ball, the elbow, the wrist, the club's middle joint), each
    kept where it sits inside the tube's flesh and moved onto its section's centroid where it does not; the knuckle's
    contact on the ground under the club's tip."""
    B = m['B']
    nm = lambda *x: [side + y for y in x]
    rS, rE, rW, rM, rT = (B[side + 'Arm']['head'], B[side + 'ForeArm']['head'], B[side + 'Hand']['head'],
                          B[side + 'HandIndex1']['head'], B[side + 'HandIndex1']['tail'])
    sh = B[side + 'Shoulder02']['head']
    # the shoulder ball stays the rig's: it sits in the chest, whose flesh the arm's weights carry (no arm section there)
    S, oS, mS = np.asarray(rS, float), 0.0, False
    E, oE, mE = rig_joint(m, rE, rE - rS, rW - rE, nm('Arm', 'ForeArm', 'Hand'))
    W, oW, mW = rig_joint(m, rW, rW - rE, rM - rW, nm('ForeArm', 'Hand'))
    M, oM, mM = rig_joint(m, rM, rM - rW, rT - rM, nm('Hand', 'HandIndex1'))
    K_ = np.array([rT[0], 0.0, rT[2]])
    rig = {'S': rS, 'E': rE, 'W': rW, 'mid': rM, 'K': rT, 'sh1': B[side + 'Shoulder01']['head'], 'sh2': sh}
    return {'S': S, 'E': E, 'W': W, 'mid': M, 'K': K_, 'rig': rig, 'moved': {'S': mS, 'E': mE, 'W': mW, 'mid': mM},
            'off': {'S': oS, 'E': oE, 'W': oW, 'mid': oM}}


def chain_fit(start, targets, lengths):
    """A chain from start through the model's joints: each next joint along the way to its model joint at our length."""
    out, p = [np.asarray(start, float)], np.asarray(start, float)
    for q, L in zip(targets, lengths):
        p = p + unit(np.asarray(q) - p) * L
        out.append(p)
    return out


def blade(m, side, n=9):
    """A blade's centre line: its own vertices' principal line from where it leaves the shoulder (the rig's root) to its
    tip, n points along it, each the centroid of the blade's cut square to the line there."""
    B = m['B']
    keep = bone_tris(m, {side + 'WingBlade'}, minw=0.3)
    idx = [i for i, b in enumerate(m['main']) if b == side + 'WingBlade']
    P = m['V'][idx]
    c = P.mean(axis=0)
    d = np.linalg.svd(P - c)[2][0]
    root = B[side + 'WingBlade']['head']
    if (P.mean(axis=0) - root) @ d < 0:
        d = -d
    t0 = float((root - c) @ d)
    t1 = float(((P - c) @ d).max())
    pts = []
    for f in np.linspace(0, 1, n):
        q = c + d * (t0 + (t1 - t0) * f)
        if 0 < f < 1:
            r = ring_centroid(m, keep, q, d, rmax=0.15)
            if r is not None:
                q = r
        pts.append(q)
    return {'points': np.array(pts), 'dir': d, 'length': t1 - t0}


def build_a(m, verbose=True):
    curve = centre_line(m, verbose=verbose)
    J, S, keys, seg, ratio = place_spine(m, curve, verbose=verbose)
    # the rigid move: the trunk (hips -> shoulders) facing +z, the hips' joint over the origin
    tr = J[ARM_JOINT] - J[HIPS]
    yaw = math.atan2(tr[0], tr[2])
    c, s_ = math.cos(-yaw), math.sin(-yaw)
    Rm = np.array([[c, 0, s_], [0, 1, 0], [-s_, 0, c]])
    t = -(Rm @ J[HIPS])
    t[1] = 0.0
    move(m, Rm, t)
    J = J @ Rm.T + t
    curve.C = curve.C @ Rm.T + t
    curve.T = curve.T @ Rm.T
    fr = spine_frames(J)
    B = m['B']
    hind = {sd: hind_leg(m, side) for side, sd in SIDES}
    arms = {sd: arm(m, side) for side, sd in SIDES}
    blades = {sd: blade(m, side) for side, sd in SIDES}
    f16, f10, f1 = fr[HIPS], fr[ARM_JOINT], fr[1]
    hip_socket = mirrored(local(hind[-1]['S'], f16, J[HIPS]), local(hind[1]['S'], f16, J[HIPS]))
    arm_socket = mirrored(local(arms[-1]['S'], f10, J[ARM_JOINT]), local(arms[1]['S'], f10, J[ARM_JOINT]))
    L = lambda d, a, b: float(np.mean([np.linalg.norm(d[sd][a] - d[sd][b]) for sd in (-1, 1)]))
    eyes = sorted(m['eyes'], key=lambda e: local(e['centre'], f1, J[1])[0])
    eye = mirrored(local(eyes[0]['centre'], f1, J[1]), local(eyes[1]['centre'], f1, J[1]))
    # (the user: "the skeleton wings and legs should be the same as the model") each side's limb on the model's own
    # joints, as its rig places them inside the mesh (the socket the rig's ball; the knee and the hock where the lines
    # through the thigh's, the shin's and the metatarsus' flesh meet; the elbow and the wrist on the arm tube's line;
    # the foot's contact under the ball): per-side parts, their own sockets and lengths
    for sd in (-1, 1):
        h = hind[sd]
        h['bind'] = [h['S'], h['E'], h['A'], h['F']]
        a_ = arms[sd]
        a_['bind'] = [a_['S'], a_['E'], a_['W'], a_['mid'], a_['K']]
    thigh, shin, met = (L(hind, 'S', 'E'), L(hind, 'E', 'A'), L(hind, 'A', 'F'))
    upper, fore = L(arms, 'S', 'E'), L(arms, 'E', 'W')
    out = {
        'J': J, 'S': S, 'keys': keys, 'seg': seg, 'ratio': ratio, 'frames': fr, 'curve': curve, 'move': (Rm, t),
        'hind': hind, 'arms': arms, 'blades': blades,
        'hipSocket': hip_socket, 'armSocket': arm_socket,
        'thigh': L(hind, 'S', 'E'), 'shin': L(hind, 'E', 'A'), 'met': L(hind, 'A', 'F'),
        'toe': float(np.mean([hind[sd]['toe'] for sd in (-1, 1)])),
        'upper': L(arms, 'S', 'E'), 'fore': L(arms, 'E', 'W'),
        'eye': eye, 'eyeRadius': float(np.mean([e['radius'] for e in m['eyes']])),
    }
    if verbose:
        print('yaw %.1f deg; hips joint %s, shoulders %s, head %s' % (math.degrees(yaw), r4(J[HIPS]), r4(J[ARM_JOINT]), r4(J[0])))
        print('hip socket %s, arm socket %s' % (r4(hip_socket), r4(arm_socket)))
        for sd in (-1, 1):
            h, a = hind[sd], arms[sd]
            print('side %+d hind S %s E %s A %s F %s | arm S %s E %s W %s K %s | blade %.3f'
                  % (sd, r4(h['S']), r4(h['E']), r4(h['A']), r4(h['F']), r4(a['S']), r4(a['E']), r4(a['W']), r4(a['K']), blades[sd]['length']))
        for sd in (-1, 1):
            print('side %+d bind hind %s | arm %s' % (sd, [r4(p) for p in hind[sd]['bind']], [r4(p) for p in arms[sd]['bind']]))
        print('lengths: thigh %.3f shin %.3f met %.3f toe %.3f | upper %.3f fore %.3f'
              % (out['thigh'], out['shin'], out['met'], out['toe'], out['upper'], out['fore']))
        print('joint heights:', r4([p[1] for p in J]))
    return out


# ================================================================ rings (pass B): cross-sections about OUR axes
def ray_ring(s2, n):
    """Radii at n angles (0 = the frame's y, a quarter turn = its x) from the origin to the nearest hit; gaps filled round
    the ring (nan where nothing at all)."""
    th = np.arange(n) * 2 * math.pi / n
    return VM.fill_periodic(VM.ray_hits(s2, th, (0.0, 0.0)))


def ring_axes(az, up):
    """SkinField.Axes: (ax, ay) for an axis az and an up made square to it."""
    az = unit(az)
    u = up - az * (up @ az)
    if u @ u < 1e-8:
        u = np.array([0.0, 1.0, 0.0]) - az * az[1]
    ay = unit(u)
    return np.cross(ay, az), ay


def mesh_ring(m, keep, c, az, up, n=ANGLES, rmax=0.45):
    """The ring of the kept triangles about the axis point c, square to az, angle 0 along up (made square)."""
    ax, ay = ring_axes(az, up)
    seg = VM.cut(m['V'], m['F'], keep, c, unit(az))
    if len(seg) == 0:
        return np.full(n, np.nan), seg
    seg = seg[np.linalg.norm(seg - c, axis=-1).max(axis=1) < rmax]
    return ray_ring(plane2d(seg, c, ax, ay), n), seg


SPINE_EXTRA = ('LeftShoulder01', 'RightShoulder01', 'LeftShoulder02', 'RightShoulder02', 'LeftPelvis', 'RightPelvis')


def spine_keep(m, rg, s, window=0.12, extra=SPINE_EXTRA):
    """The body's triangles near arc s: the axial bones' near it (by their span on the curve) and the girdles'."""
    ok_v = np.zeros(len(m['V']), bool)
    for i, (w, b) in enumerate(zip(m['axial_w'], m['main_axial'])):
        mb = m['main'][i]
        if mb in extra:
            ok_v[i] = True
        elif w >= 0.5 and b:
            lo, hi = rg[b]
            ok_v[i] = lo - window <= s <= hi + window
    return ok_v[m['F']].sum(axis=1) >= 2


def rolled(ay, ax, deg):
    """The ring's angle 0 turned deg toward ax (ImplicitSkin.polarRolls): (ax', ay')."""
    a = math.radians(deg)
    ay2 = ay * math.cos(a) + ax * math.sin(a)
    return ax * math.cos(a) - ay * math.sin(a), ay2


def major_angle(s2):
    """The long axis of a cut (2D segments, length-weighted) as an angle from y toward x, in (-90, 90] deg, and its aspect."""
    P = 0.5 * (s2[:, 0] + s2[:, 1])
    L = np.linalg.norm(s2[:, 1] - s2[:, 0], axis=1)
    c = (P * L[:, None]).sum(0) / max(L.sum(), 1e-12)
    D = P - c
    C = (D * L[:, None]).T @ D
    ev, evec = np.linalg.eigh(C)
    v = evec[:, 1]
    ang = math.degrees(math.atan2(v[0], v[1]))
    ang = (ang + 90.0) % 180.0 - 90.0
    return ang, math.sqrt(max(ev[1], 1e-12) / max(ev[0], 1e-12))


TAIL_ROLL_FROM = HIPS + 3     # the ribbon: its rings rolled onto its long axis from here back


def spine_rings(m, curve, J, fr, n=ANGLES, verbose=True):
    """Every joint's ring about OUR axis, square to the chain there (the chord through its neighbours), angle 0 the
    joint's up (rolled onto a ribbon's long axis on the tail: ImplicitSkin.polarRolls); radii as cut (the inflate is
    taken off by the caller). Returns radii (N, n), rolls (deg), each joint's ring axes (ax, ay, az) after the roll."""
    rg = axial_ranges(m, curve)
    cuts, base, rolls = [], [], []
    for j in range(len(J)):
        az = unit(J[min(j + 1, len(J) - 1)] - J[max(j - 1, 0)])
        ax, ay = ring_axes(az, fr[j][1])
        keep = spine_keep(m, rg, curve.project(J[j]))
        seg = VM.cut(m['V'], m['F'], keep, J[j], az)
        seg = seg[np.linalg.norm(seg - J[j], axis=-1).max(axis=1) < 0.45] if len(seg) else seg
        roll = 0.0
        if j >= TAIL_ROLL_FROM and len(seg) >= 4:
            ang, asp = major_angle(plane2d(seg, J[j], ax, ay))
            if asp > 1.6:
                roll = ang
        cuts.append(seg)
        base.append((ax, ay, az))
        rolls.append(roll)
    for j in range(1, len(J)):     # continuous: a lens is the same rolled 180 deg
        while rolls[j] - rolls[j - 1] > 90:
            rolls[j] -= 180
        while rolls[j] - rolls[j - 1] < -90:
            rolls[j] += 180
    radii, axes = [], []
    for j in range(len(J)):
        ax, ay, az = base[j]
        axr, ayr = rolled(ay, ax, rolls[j])
        seg = cuts[j]
        radii.append(ray_ring(plane2d(seg, J[j], axr, ayr), n) if len(seg) else np.full(n, np.nan))
        axes.append((axr, ayr, az))
    if verbose:
        print('spine rings: tail rolls', r4(rolls[TAIL_ROLL_FROM:]))
    return np.array(radii), np.array(rolls), axes


def despike_rings(radii, first, last=None):
    """A ring whose area jumps off its neighbours' (a fin's root caught in the cut) takes their mean."""
    A = np.array([float(np.nansum(r ** 2)) for r in radii])
    last = len(radii) if last is None else last
    bad = []
    for j in range(first, last):
        nb = [A[k] for k in range(j - 2, j + 3) if k != j and 0 <= k < len(radii)]
        med = float(np.median(nb))
        if A[j] > 1.5 * med or A[j] < 0.5 * med:
            bad.append(j)
    for j in bad:
        lo = max([k for k in range(j - 1, -1, -1) if k not in bad] or [j])
        hi = min([k for k in range(j + 1, len(radii)) if k not in bad] or [lo])
        f = (j - lo) / max(hi - lo, 1)
        radii[j] = radii[lo] * (1 - f) + radii[hi] * f
    return bad


def segment_rings(m, keep, a, b, up, n=ANGLES, rmax=0.3, roll_to_major=False, inner=(False, False)):
    """Five rings (t = 0, 1/4, 1/2, 3/4, 1) of the kept triangles about the axis a -> b (rays from the axis point; ends
    taken just inside: t 0.04 / 0.96), angle 0 = up made square (or, roll_to_major, the cut's long axis there). Returns
    (rings (5, n), the up used)."""
    az = unit(b - a)
    ax, ay = ring_axes(az, up)
    if roll_to_major:
        mid = 0.5 * (a + b)
        seg = VM.cut(m['V'], m['F'], keep, mid, az)
        seg = seg[np.linalg.norm(seg - mid, axis=-1).max(axis=1) < rmax] if len(seg) else seg
        if len(seg) >= 4:
            ang, asp = major_angle(plane2d(seg, mid, ax, ay))
            if asp > 1.4:
                ax, ay = rolled(ay, ax, ang)
    rings = []
    # an inner end (a joint the sweep runs on through) cut exactly there: its neighbour cuts the same joint, and the two
    # prisms meet on the mitre plane between (each cut square to its own axis: consistent to first order)
    for t in (0.0 if inner[0] else 0.04, 0.25, 0.5, 0.75, 1.0 if inner[1] else 0.96):
        c = a + (b - a) * t
        seg = VM.cut(m['V'], m['F'], keep, c, az)
        seg = seg[np.linalg.norm(seg - c, axis=-1).max(axis=1) < rmax] if len(seg) else seg
        rings.append(ray_ring(plane2d(seg, c, ax, ay), n) if len(seg) else np.full(n, np.nan))
    R = np.array(rings)
    # a knot with no cut: its neighbours' (along the segment)
    for k in range(5):
        if np.isnan(R[k]).all():
            ok = [i for i in range(5) if not np.isnan(R[i]).all()]
            if ok:
                R[k] = R[min(ok, key=lambda i: abs(i - k))]
    return R, ay


# ================================================================ the extrusions in the stance
EXTRUSIONS = VM.EXTRUSIONS           # name, sector (0 dorsal, ANGLES / 2 ventral), the joints searched
SECTOR, PROTRUDE_MIN, CHAIN_SEGMENTS = VM.SECTOR, VM.PROTRUDE_MIN, VM.CHAIN_SEGMENTS


def joint_at(J, x):
    j0 = int(min(math.floor(x), len(J) - 2))
    f = x - j0
    return J[j0] * (1 - f) + J[j0 + 1] * f


def ring_dir(axes, x, angle_index, n=ANGLES):
    """The world direction of ring angle i at fractional joint x (the rings' axes interpolated)."""
    j0 = int(min(math.floor(x), len(axes) - 2))
    f = x - j0
    ax = unit(axes[j0][0] * (1 - f) + axes[j0 + 1][0] * f)
    ay = unit(axes[j0][1] * (1 - f) + axes[j0 + 1][1] * f)
    th = 2 * math.pi * angle_index / n
    return unit(ax * math.sin(th) + ay * math.cos(th))


def fit_extrusions(J, fr, axes, radii, verbose=True):
    """The chains on the model's ridges in the stance (rings capped in place where a chain carries the ridge): each
    chain joint on the ridge's edge line less the chain's radius, as a world point, written from its nearest spine joint
    in that joint's frame (AttachedChain.restPoints). Radii: the ridge's half width near its edge."""
    out = {}
    n = ANGLES
    for name, tip, (j0, j1) in EXTRUSIONS:
        a, b = (tip - SECTOR) % n, (tip + SECTOR) % n
        prot = radii[:, tip] - 0.5 * (radii[:, a] + radii[:, b])
        edge = radii[:, tip].copy()
        run = [j for j in range(j0, j1 + 1) if prot[j] > PROTRUDE_MIN]
        if not run:
            continue
        js, je = max(0, run[0] - 1), min(len(J) - 1, run[-1] + 1)
        half = np.array([0.5 * (radii[j, (tip - 1) % n] + radii[j, (tip + 1) % n]) * math.sin(math.pi / 12) for j in range(len(J))])
        for j in range(js, je + 1):
            for k in range(-SECTOR + 1, SECTOR):
                i = (tip + k) % n
                f = (k + SECTOR) / (2.0 * SECTOR)
                line = radii[j, a] * (1 - f) + radii[j, b] * f
                radii[j, i] = min(radii[j, i], line)
        xs = np.linspace(js, je, CHAIN_SEGMENTS + 1)
        rad = [max(0.006, float(np.interp(x, np.arange(len(J)), half))) for x in xs]
        W = []
        for x, rk in zip(xs, rad):
            r_edge = float(np.interp(x, np.arange(len(J)), edge))
            W.append(joint_at(J, x) + ring_dir(axes, x, tip) * (r_edge - rk))
        if name == 'pouch':
            W = slack(W, J, fr, xs, 1.15)
        pts = []
        for x, w in zip(xs, W):
            jm = int(round(x))
            pts.append([jm, r4(local(w, fr[jm], J[jm]))])
        out[name] = {'startJoint': js, 'endJoint': je, 'peak': round(float(prot[js:je + 1].max()), 4), 'radii': r4(rad),
                     'points': pts, 'world': np.array(W)}
        if verbose:
            print('extrusion %s: joints %d..%d, peak %.3f' % (name, js, je, out[name]['peak']))
    return out


def slack(W, J, fr, xs, ratio):
    """A hanging chain's points dipped (down its joints' up) until its line is ratio x its chord (the pouch swings)."""
    W = [np.array(w) for w in W]
    chord = np.linalg.norm(W[-1] - W[0])
    downs = [-fr[int(round(x))][1] for x in xs]
    prof = np.sin(np.linspace(0, math.pi, len(W)))
    d = 0.0
    for _ in range(200):
        Q = [w + dn * d * p for w, dn, p in zip(W, downs, prof)]
        if sum(np.linalg.norm(Q[k + 1] - Q[k]) for k in range(len(Q) - 1)) >= ratio * chord:
            return Q
        d += 0.002
    return Q


def tail_fin(m, J, fr, axes, radii, side, joints=(26.0, 32.0), n=ANGLES):
    """A fin off the model's tail in the stance (side -1: the hooked spike, down and out to its left; +1: the flat flap
    standing up from the ribbon's top edge): the tail's vertices beyond 1.4 x the ring + 1.5 cm that way, between
    `joints`. A one-ended chain from the ring toward the fin to its tip; its line through the fin's centroids."""
    V = m['V']
    sel = []
    for i, b in enumerate(m['main']):
        if not b.startswith('Tail'):
            continue
        d = np.linalg.norm(J - V[i], axis=1)
        j = int(np.argmin(d))
        if not (joints[0] <= j <= joints[1]):
            continue
        ax, ay, az = axes[j]
        q = V[i] - J[j]
        x, y = q @ ax, q @ ay
        ang = math.atan2(x, y) % (2 * math.pi)
        ring = float(np.interp(ang / (2 * math.pi) * n, np.arange(n + 1), np.append(radii[j], radii[j, 0])))
        lx = q @ fr[j][0]
        pick = (lx < 0 and y < 0) if side < 0 else (y > 0)
        if math.hypot(x, y) > 1.4 * ring + 0.015 and pick:
            sel.append(i)
    if len(sel) < 4:
        return None
    P = V[sel]
    dJ = np.array([np.min(np.linalg.norm(J - p, axis=1)) for p in P])
    tip = P[int(np.argmax(dJ))]
    jr = int(np.argmin(np.linalg.norm(J - P[int(np.argmin(dJ))], axis=1)))
    root = J[jr] + unit(tip - J[jr] - fr[jr][2] * ((tip - J[jr]) @ fr[jr][2])) * 0.0
    # the root on the ribbon toward the fin: from the joint toward the tip, at 0.8 of the ring's reach that way
    dvec = unit(tip - J[jr])
    ax, ay, az = axes[jr]
    ang = math.atan2(dvec @ ax, dvec @ ay) % (2 * math.pi)
    rr = float(np.interp(ang / (2 * math.pi) * n, np.arange(n + 1), np.append(radii[jr], radii[jr, 0])))
    root = J[jr] + dvec * rr * 0.8
    L = float(np.linalg.norm(tip - root))
    line = [root]
    for f in np.linspace(0, 1, CHAIN_SEGMENTS + 1)[1:-1]:
        c = root + (tip - root) * f
        near = np.abs((P - root) @ unit(tip - root) - f * L) < 0.12 * L
        line.append(P[near].mean(axis=0) if near.sum() >= 2 else c)
    line.append(tip)
    line = np.array(line)
    arc = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(line, axis=0), axis=1))])
    pts = np.array([[np.interp(s, arc, line[:, c]) for c in range(3)] for s in np.linspace(0, arc[-1], CHAIN_SEGMENTS + 1)])
    placed = []
    for k, q in enumerate(pts):
        jq = jr if k == 0 else int(np.argmin(np.linalg.norm(J - q, axis=1)))
        placed.append([jq, r4(local(q, fr[jq], J[jq]))])
    return {'joint': jr, 'length': round(float(arc[-1]), 4), 'points': placed, 'world': pts, 'verts': sel}


# ================================================================ pass B: every section, the head
def chain_sections(m, keep, W, clamp=None, roll_to_major=True, up=np.array([0.0, 1.0, 0.0])):
    """A chain's rings per segment (W: its joints in the bind), each segment's up; radii less the inflate, clamped."""
    out = []
    if roll_to_major:
        # one roll for the whole chain (its middle segment's long axis): its segments' rings share their angle 0
        mq = (len(W) - 1) // 2
        _, up = segment_rings(m, keep, W[mq], W[mq + 1], up, roll_to_major=True, rmax=0.25)
    for q in range(len(W) - 1):
        R, ay = segment_rings(m, keep, W[q], W[q + 1], up, roll_to_major=False, rmax=0.25, inner=(q > 0, q < len(W) - 2))
        R = np.where(np.isnan(R), np.nanmedian(R) if not np.isnan(R).all() else 0.01, R)
        R = R - INFLATE
        if clamp is not None:
            R = np.minimum(R, clamp[q])
        out.append((np.maximum(R, 0.003), ay))
    return out


def round_ring(r, passes=2):
    """A ring's radii low-passed round it (periodic 1-2-1): the mesh's few edges per section read as facets in a fine skin
    (the model draws them smooth-shaded)."""
    r = np.array(r, float)
    for _ in range(passes):
        r = 0.25 * np.roll(r, 1, axis=-1) + 0.5 * r + 0.25 * np.roll(r, -1, axis=-1)
    return r


def taper_tip(segs, from_share=0.4, tip=0.004):
    """A blade's rings never widening toward its tip past from_share of its knots (another blade's flesh caught near the
    tip, where the two cross), the last knot closed to a point."""
    K = [R for R, _ in segs]
    n = len(K) * 5
    prev = None
    for idx in range(n):
        q, k = divmod(idx, 5)
        if prev is not None and idx >= from_share * n:
            K[q][k] = np.minimum(K[q][k], prev * 1.03)
        prev = K[q][k].copy()
    f = np.linspace(1.0, 0.15, 5)
    K[-1] = np.maximum(K[-1] * f[:, None], tip)
    return [(R, up) for R, (_, up) in zip(K, segs)]


def share_joints(segs):
    """A sweep's inner joints: the ring ending one segment and the one starting the next made one (their mean), so the
    sweep has no step there (both measured about the same up)."""
    for k in range(len(segs) - 1):
        a, b = segs[k][0], segs[k + 1][0]
        avg = 0.5 * (a[4] + b[0])
        a[4] = avg
        b[0] = avg


def limb_sections(m, pts, bones_per_seg, up, fin_cap=False, inner_start=False, inner_end=False):
    """A limb's rings per segment about the model's own limb line (pts: its joints), from that segment's bones'
    triangles; radii less the inflate. fin_cap (the arm in its folded-wing tube): the rings rolled onto the cut's long
    axis, the arm the round end (angle 0) and the folded wing's thin trailing edge (angle 180) capped at the arm's side
    reach - that fin is our folded membrane's, it must open with the wing."""
    out = []
    n = ANGLES
    for k, names in enumerate(bones_per_seg):
        keep = bone_tris(m, set(names), minw=0.35)
        R, ay = segment_rings(m, keep, pts[k], pts[k + 1], up, rmax=0.3, roll_to_major=fin_cap,
                              inner=(k > 0 or inner_start, k < len(bones_per_seg) - 1 or inner_end))
        R = np.where(np.isnan(R), np.nanmedian(R), R)
        if fin_cap:
            w0 = R[:, [n // 8, n - n // 8]].mean()
            w1 = R[:, [3 * n // 8, 5 * n // 8]].mean()
            if w1 > w0:     # the round end on angle 0
                R = np.roll(R, n // 2, axis=1)
                ay = -ay
            for kk in range(5):
                side = 0.5 * (R[kk, n // 4] + R[kk, 3 * n // 4])
                for i in range(n // 4 + 1, 3 * n // 4):
                    R[kk, i] = min(R[kk, i], side)
        R = round_ring(R) - INFLATE
        out.append((np.maximum(R, 0.004), ay))
    return out


def build_b(m, a, keep_grid=None, verbose=True):
    J, fr, curve = a['J'], a['frames'], a['curve']
    radii, rolls, axes = spine_rings(m, curve, J, fr, verbose=verbose)
    bad = despike_rings(radii, HIPS + 2)
    if verbose:
        print('despiked tail rings:', bad)
    # (the user, 2026-10-28: "disregard the protrusion chains for now, just make the mesh") no chains fitted: the rings
    # keep the keel, the throat and the back's ridge as the model has them
    ext, spike, flap = {}, None, None
    radii[:HIPS + 3] = round_ring(np.nan_to_num(radii[:HIPS + 3], nan=0.01))   # the body rounded; the ribbon keeps its edges
    radii = radii - INFLATE
    radii[:HEAD_LAST] *= VM.HEAD_SECTION
    radii = np.maximum(np.nan_to_num(radii, nan=0.01), 0.004)
    secs = {}
    # the extrusion chains: rings about their own line from the body's triangles near it, clamped at 2 x the ridge's
    # half width (the body-facing half is inside the body)
    rg = axial_ranges(m, curve)
    for name, e in ext.items():
        js = range(max(0, e['startJoint'] - 1), min(len(J), e['endJoint'] + 2))
        keep = np.zeros(len(m['F']), bool)
        for j in js:
            keep |= spine_keep(m, rg, curve.project(J[j]))
        secs[name] = chain_sections(m, keep, e['world'], clamp=[2.0 * max(e['radii'][q], e['radii'][q + 1]) for q in range(len(e['world']) - 1)])
    for name, fin in (('spike', spike), ('flap', flap)):
        if fin is None:
            continue
        keep = np.zeros(len(m['V']), bool)
        keep[fin['verts']] = True
        tri = keep[m['F']].sum(axis=1) >= 1
        secs[name] = chain_sections(m, tri, fin['world'])
    blades = {}
    for side, sd in SIDES:
        bl = a['blades'][sd]
        keep = bone_tris(m, {side + 'WingBlade'}, minw=0.3)
        blades[sd] = taper_tip(chain_sections(m, keep, bl['points']))
    limbs = {}
    for side, sd in SIDES:
        h = a['hind'][sd]
        limbs[('hind', sd)] = limb_sections(m, [h['S'], h['E'], h['A'], h['ball']],
                                            [[side + 'UpLeg', side + 'Pelvis'], [side + 'Leg'], [side + 'Foot']], np.array([0.0, 0.0, 1.0]))
        ar = a['arms'][sd]
        tube = [side + 'Arm', side + 'ForeArm', side + 'Hand', side + 'Shoulder01', side + 'Shoulder02']
        limbs[('arm', sd)] = limb_sections(m, [ar['S'], ar['E'], ar['W']], [tube, tube], np.array([0.0, 1.0, 0.0]), fin_cap=True, inner_end=True)
        # the club: the DigitWing's two hand bones, the wrist -> the middle joint -> the knuckle's contact
        club = [side + 'Hand', side + 'HandIndex1']
        limbs[('wing', sd)] = limb_sections(m, [ar['W'], ar['mid'], ar['K']], [club, club], np.array([0.0, 1.0, 0.0]), inner_start=True)
    # the head: a signed-distance grid in joint 1's frame (the head as it sits, raised), cut at the head's last joint
    if keep_grid is not None:
        grid = keep_grid
    else:
        o1 = fr[1]
        z_seam = float(local(J[HEAD_LAST], o1, J[1])[2])
        lo, cell, dims, d = VM.head_grid(m, J[1], o1[0], o1[1], o1[2], z_seam)
        step = cell / 12.0
        qv = np.clip(np.round((d + INFLATE) / step), -127, 127).astype(np.int8)
        grid = {'joint': 1, 'origin': r4(lo), 'cell': round(cell, 6), 'nx': int(dims[0]), 'ny': int(dims[1]),
                'nz': int(dims[2]), 'step': round(step, 7), 'data': base64.b64encode(qv.tobytes()).decode('ascii')}
        if verbose:
            print('head grid %s cell %.4f, inside %.1f %%' % (list(dims), cell, 100.0 * float((d < 0).mean())))
    sweeps = build_sweeps(m, a)
    return {'sweeps': sweeps, 'radii': radii, 'rolls': rolls, 'axes': axes, 'extrusions': ext, 'spike': spike, 'flap': flap,
            'chainSections': secs, 'blades': blades, 'limbs': limbs, 'headGrid': grid}


# ================================================================ sweeps (ImplicitSkin.sweeps): limbs, the hands, the blades
KNOTS_PER_SEG = 6


def transport(T, up0):
    """Rotation-minimising ups along tangents T from up0."""
    out = []
    u = np.asarray(up0, float)
    for t in T:
        u = u - t * (u @ t)
        if u @ u < 1e-10:
            u = np.array([1.0, 0.0, 0.0]) - t * t[0]
        u = unit(u)
        out.append(u)
    return out


def fin_cap(r, i0=None):
    """An arm ring in its folded-wing tube: the lobe on its long side (the folded wing's thin trailing edge - the
    membrane's at runtime; at angle i0, the same for the whole sweep) capped at the arm's own reach across it."""
    n = len(r)
    i0 = int(np.argmax(r)) if i0 is None else i0
    side = 0.5 * (r[(i0 + n // 4) % n] + r[(i0 - n // 4) % n])
    out = r.copy()
    for d in range(-n // 4 + 1, n // 4):
        i = (i0 + d) % n
        out[i] = min(out[i], side)
    return out


def sweep(m, pts, codes_of, keeps, up0, per=KNOTS_PER_SEG, cap=None, end_dome=False, taper=False, root_in=None, rmax=0.3,
          rounding=2):
    """Knots along the polyline pts (per knots per segment, the joints included), each one's ring cut square to the
    sweep there about the knot, from that segment's triangles (both segments' at a joint), its up transported from up0.
    codes_of(segment, t) -> the knot's bone code. Radii less the inflate, rounded; cap(ring, segment) optional."""
    P, codes, segs = [], [], []
    for sgi in range(len(pts) - 1):
        a, b = np.asarray(pts[sgi], float), np.asarray(pts[sgi + 1], float)
        for k in range(per):
            t = k / per
            P.append(a + (b - a) * t)
            codes.append(codes_of(sgi, t))
            segs.append((sgi, t))
    P.append(np.asarray(pts[-1], float))
    codes.append(codes_of(len(pts) - 2, 1.0))
    segs.append((len(pts) - 2, 1.0))
    P = np.array(P)
    # the knots onto their sections' own centroids (the rig's bone line can run along the flesh's edge - the arm's along
    # the tube's leading edge - and a ring about a point on the surface is no ring), the line then smoothed; the bones
    # stay where they are: a knot only says which bone its piece's weights follow
    ends = (P[0].copy(), P[-1].copy())
    for _ in range(2):
        T = [unit(P[min(i + 1, len(P) - 1)] - P[max(i - 1, 0)]) for i in range(len(P))]
        Q = P.copy()
        for i in range(len(P)):
            sgi, tt = segs[i]
            keep = keeps[sgi].copy()
            if tt == 0.0 and sgi > 0:
                keep |= keeps[sgi - 1]
            seg = VM.cut(m['V'], m['F'], keep, P[i], T[i])
            if len(seg) < 3:
                continue
            seg = seg[np.linalg.norm(seg - P[i], axis=-1).max(axis=1) < 0.2]
            if len(seg) < 3:
                continue
            L = np.linalg.norm(seg[:, 1] - seg[:, 0], axis=1)
            c = (0.5 * (seg[:, 0] + seg[:, 1]) * L[:, None]).sum(0) / max(L.sum(), 1e-12)
            Q[i] = c
        P = Q
        P[1:-1] = 0.25 * P[:-2] + 0.5 * P[1:-1] + 0.25 * P[2:]
    T = [unit(P[min(i + 1, len(P) - 1)] - P[max(i - 1, 0)]) for i in range(len(P))]
    U = transport(T, up0)
    R = []
    for i, (p, t, u) in enumerate(zip(P, T, U)):
        sgi, tt = segs[i]
        keep = keeps[sgi].copy()
        if tt == 0.0 and sgi > 0:
            keep |= keeps[sgi - 1]
        ax, ay = ring_axes(t, u)
        seg = VM.cut(m['V'], m['F'], keep, p, t)
        seg = seg[np.linalg.norm(seg - p, axis=-1).max(axis=1) < rmax] if len(seg) else seg
        r = ray_ring(plane2d(seg, p, ax, ay), ANGLES) if len(seg) else np.full(ANGLES, np.nan)
        R.append(r)
    R = np.array(R)
    for i in range(len(R)):      # a knot with no cut: its nearest's
        if np.isnan(R[i]).all():
            ok = [k for k in range(len(R)) if not np.isnan(R[k]).all()]
            R[i] = R[min(ok, key=lambda k: abs(k - i))]
        R[i] = np.where(np.isnan(R[i]), np.nanmedian(R[i]), R[i])
    if cap is not None:
        # the capped lobe's angle: one for the whole sweep (the circular mean of its knots' longest rays)
        idx = [int(np.argmax(R[i])) for i in range(len(R)) if cap(None, segs[i][0])]
        if idx:
            ang = np.angle(np.mean(np.exp(2j * np.pi * np.array(idx) / ANGLES)))
            i0 = int(round(ang / (2 * np.pi) * ANGLES)) % ANGLES
            for i in range(len(R)):
                if cap(None, segs[i][0]):
                    R[i] = fin_cap(R[i], i0)
    # smooth along the sweep (1-2-1, twice; the ends kept): a knot's own cut jitters against its neighbours'
    for _ in range(2):
        Q = R.copy()
        Q[1:-1] = 0.25 * R[:-2] + 0.5 * R[1:-1] + 0.25 * R[2:]
        R = Q
    R = (round_ring(R, rounding) if rounding else R) - INFLATE
    R = np.maximum(R, 0.004)
    U = list(U)
    codes = list(codes)
    if taper:
        n = len(R)
        for i in range(int(0.4 * n), n):
            R[i] = np.minimum(R[i], R[i - 1] * 1.03)
        R[-1] = np.maximum(R[-1] * 0.15, 0.004)
        R[-2] = np.maximum(R[-2] * 0.6, 0.004)
    if root_in is not None:
        # its root carried on into the body (a blade leaves the shoulder's flesh, which the body's rings hold): one knot
        # at root_in (a point inside the body), the root's ring
        P = np.vstack([np.asarray(root_in, float), P])
        R = np.vstack([R[0], R])
        U = [U[0]] + U
        codes = [codes[0]] + codes
    if end_dome:
        # a rounded end past the last knot: two knots closing over about the end ring's mean radius
        rm = float(R[-1].mean())
        end, d, r0 = P[-1], T[-1], R[-1].copy()
        for f, s_ in ((0.55, 0.8), (0.95, 0.3)):
            P = np.vstack([P, end + d * rm * f])
            R = np.vstack([R, np.maximum(r0 * s_, 0.004)])
            U.append(U[-1])
            codes.append(codes[-1])
    return {'points': P, 'ups': np.array(U), 'codes': codes, 'radii': R}


def long_axis(m, keep, c, n):
    """The long axis (3D, square to n) of the cut of the kept triangles through c: a flat blade's width."""
    ax, ay = ring_axes(n, np.array([0.0, 1.0, 0.0]))
    seg = VM.cut(m['V'], m['F'], keep, c, n)
    seg = seg[np.linalg.norm(seg - c, axis=-1).max(axis=1) < 0.3] if len(seg) else seg
    if len(seg) < 3:
        return ay
    ang, _ = major_angle(plane2d(seg, c, ax, ay))
    return unit(ay * math.cos(math.radians(ang)) + ax * math.sin(math.radians(ang)))


def into_body(a, p, share=0.6):
    """A point inside the body toward p: share of the way from p to the nearest spine joint."""
    J = a['J']
    j = J[int(np.argmin(np.linalg.norm(J - p, axis=1)))]
    return np.asarray(p) + (j - np.asarray(p)) * share


def build_sweeps(m, a):
    out = []
    for side, sd in SIDES:
        tag = 'L' if sd < 0 else 'R'
        nm = lambda *x: bone_tris(m, {side + y for y in x}, minw=0.35)
        h = a['hind'][sd]
        hpts = [h['S'], h['E'], h['A'], h['ball']]
        hcode = lambda s_, t: 0 if (s_ == 0 and t < 1.0) else (1 if s_ <= 1 or t <= 0.5 else 2)
        out.append(('hind.' + tag, '', sweep(m, hpts, hcode, [nm('UpLeg', 'Pelvis'), nm('Leg'), nm('Foot')], np.array([0.0, 0.0, 1.0]))))
        ar = a['arms'][sd]
        apts = [ar['S'], ar['E'], ar['W'], ar['mid'], ar['K']]
        acode = lambda s_, t: [0, 1, 100, 101][s_] if t < 1.0 else [1, 100, 101, 101][s_]
        tube = nm('Arm', 'ForeArm', 'Hand', 'Shoulder01', 'Shoulder02')
        club = nm('Hand', 'HandIndex1')
        acap = lambda r, s_: s_ < 2      # the arm's own segments (not the club)
        # (the whole folded-wing tube: its thin trailing edge kept - capped, the arm read as a strut beside the model's
        # thick tube; set cap=acap to leave that edge to the folded membrane)
        # angle 0 on the tube's long axis (its folded-wing trailing edge: a thin fin between the rays otherwise)
        aup = long_axis(m, tube, 0.5 * (np.asarray(ar['E']) + np.asarray(ar['W'])), unit(np.asarray(ar['W']) - np.asarray(ar['E'])))
        out.append(('arm.' + tag, 'wing.' + tag, sweep(m, apts, acode, [tube, tube, club, club], aup, cap=None, end_dome=True,
                                                         rmax=0.5, rounding=0)))
        bl = a['blades'][sd]['points']
        bcode = lambda s_, t: s_ if t < 0.5 else s_ + 1
        bk = bone_tris(m, {side + 'WingBlade'}, minw=0.3)
        bup = long_axis(m, bk, bl[len(bl) // 2], unit(bl[len(bl) // 2 + 1] - bl[len(bl) // 2 - 1]))   # angle 0 on the flat blade's width
        out.append(('blade' + tag, '', sweep(m, bl, bcode, [bk] * (len(bl) - 1), bup, per=3, taper=True, root_in=into_body(a, bl[0]),
                                          rounding=0)))   # (a flat blade: rounding the ring would shrink its width)
    return out

# ================================================================ the output
def ground_offset(p, o, fr):
    """A foot's rest as LegSpec.restOffset: (x, 0, z) in the joint's frame whose place, dropped to the ground, is p's
    (the runtime casts down from joint + R offset)."""
    d = np.asarray(p) - o
    rx, rz = fr[0], fr[2]
    A = np.array([[rx[0], rz[0]], [rx[2], rz[2]]])
    x, z = np.linalg.solve(A, [d[0], d[2]])
    return np.array([x, 0.0, z])


def sweeps_out(sw):
    out = {'sweeps': [], 'points': [], 'ups': [], 'bones': [], 'radii': []}
    for part, part2, d in sw:
        out['sweeps'].append({'part': part, 'part2': part2, 'first': len(out['points']), 'count': len(d['points'])})
        out['points'] += [r4(p) for p in d['points']]
        out['ups'] += [r4(u) for u in d['ups']]
        out['bones'] += [int(c) for c in d['codes']]
        out['radii'] += r4(d['radii'])
    return out


def key_at(arr, x):
    j0 = int(min(math.floor(x), len(arr) - 2))
    f = x - j0
    return arr[j0] * (1 - f) + arr[j0 + 1] * f


def output(m, a, b):
    J, fr = a['J'], a['frames']
    radii = b['radii']
    n = ANGLES
    q = n // 4
    # one profile key per segment at its midpoint (its own spacing), plus the two ends (FlowBody: t 0 .. 1)
    KJ = [0] + [j + 0.5 for j in range(len(J) - 1)] + [len(J) - 1]
    clear = [float(key_at(J[:, 1], kj)) for kj in KJ]
    hw = [float(0.5 * (key_at(radii[:, q], kj) + key_at(radii[:, 3 * q], kj)) + INFLATE) for kj in KJ]
    hh = [float(0.5 * (key_at(radii[:, 0], kj) + key_at(radii[:, 2 * q], kj)) + INFLATE) for kj in KJ]
    limbs = []
    for name, key in (('hind', 'hind'), ('arm', 'arms')):
        for sd, tag in ((-1, 'L'), (1, 'R')):
            pts = list(a[key][sd]['bind'])
            pts = pts + [pts[-1]] * (5 - len(pts))
            limbs.append({'part': '%s.%s' % (name, tag), 'points': [r4(p) for p in pts[:5]]})
    sections = []
    for (name, sd), segs in b['limbs'].items():
        for k, (R, up) in enumerate(segs):
            sections.append({'part': '%s.%s' % (name, 'L' if sd < 0 else 'R'), 'segment': k, 'up': r4(up), 'radii': r4(R)})
    for name, segs in b['chainSections'].items():
        for k, (R, up) in enumerate(segs):
            sections.append({'part': name, 'segment': k, 'up': r4(up), 'radii': r4(R)})
    for sd, segs in b['blades'].items():
        for k, (R, up) in enumerate(segs):
            sections.append({'part': 'blade%s' % ('L' if sd < 0 else 'R'), 'segment': k, 'up': r4(up), 'radii': r4(R)})
    f16, f10 = fr[HIPS], fr[ARM_JOINT]
    sides = {}
    for sd, tag in ((-1, 'L'), (1, 'R')):
        h, ar = a['hind'][sd]['bind'], a['arms'][sd]['bind']
        out_x = lambda v: [float(v[0] * sd), float(v[1]), float(v[2])]     # x outward (the runtime mirrors x by side)
        sides[tag] = {
            'hipSocket': r4(out_x(local(h[0], f16, J[HIPS]))), 'thigh': round(float(np.linalg.norm(h[1] - h[0])), 4),
            'shin': round(float(np.linalg.norm(h[2] - h[1])), 4), 'metatarsus': round(float(np.linalg.norm(h[3] - h[2])), 4),
            'toe': round(float(a['hind'][sd]['toe']), 4), 'hindRest': r4(out_x(ground_offset(h[3], J[HIPS], f16))),
            'armSocket': r4(out_x(local(ar[0], f10, J[ARM_JOINT]))), 'armUpper': round(float(np.linalg.norm(ar[1] - ar[0])), 4),
            'armForearm': round(float(np.linalg.norm(ar[2] - ar[1])), 4), 'wristHeight': round(float(ar[2][1]), 4),
            'armRest': r4(out_x(ground_offset(ar[4], J[ARM_JOINT], f10))),
        }
    hrest = 0.5 * (np.array(sides['L']['hindRest']) + np.array(sides['R']['hindRest']))
    arest = 0.5 * (np.array(sides['L']['armRest']) + np.array(sides['R']['armRest']))
    wrist = float(np.mean([a['arms'][sd]['bind'][2][1] for sd in (-1, 1)]))
    blades = {}
    for sd in (-1, 1):
        P = a['blades'][sd]['points']
        pts = []
        jq = int(np.argmin(np.linalg.norm(J - P[0], axis=1)))    # every point on the root's joint: the blade rigid on it
        for k, p in enumerate(P):
            pts.append([jq, r4(local(p, fr[jq], J[jq]))])
        blades['L' if sd < 0 else 'R'] = {'points': pts, 'length': round(float(a['blades'][sd]['length']), 4)}
    chains = {k: {'points': v['points'], 'radii': v['radii']} for k, v in b['extrusions'].items()}
    for k in ('spike', 'flap'):
        if b.get(k):
            chains[k] = {'points': b[k]['points']}
    return {
        'source': os.path.basename(FBX), 'modelScale': K, 'inflate': INFLATE, 'angles': n,
        'spine': {'keyJoints': KJ, 'keySpacing': [a['keys'][0]] + list(a['keys']) + [a['keys'][-1]], 'keyClearance': r4(clear), 'keyHalfWidth': r4(hw),
                  'keyHalfHeight': r4(hh), 'segments': r4(a['seg']), 'maxStep': round(a['ratio'], 4)},
        'stanceJoints': [r4(p) for p in J],
        'stanceLimbs': limbs,
        'polar': {'joints': list(range(len(J))), 'radii': r4(radii), 'rolls': r4(b['rolls'])},
        'sections': sections,
        'skeleton': {'hipSocket': r4(a['hipSocket']), 'armSocket': r4(a['armSocket']), 'thigh': round(a['thigh'], 4),
                     'shin': round(a['shin'], 4), 'metatarsus': round(a['met'], 4), 'toe': round(a['toe'], 4),
                     'armUpper': round(a['upper'], 4), 'armForearm': round(a['fore'], 4), 'wristHeight': round(wrist, 4),
                     'eye': r4(a['eye']), 'eyeRadius': round(a['eyeRadius'], 4), 'hindRest': r4(hrest), 'armRest': r4(arest),
                     'jointHeights': r4(J[:, 1])},
        'sides': sides,
        'chains': chains, 'blades': blades, 'headGrid': b['headGrid'],
        'sweeps': sweeps_out(b['sweeps']),
    }


def main():
    args = sys.argv[1:]
    fbx = args[args.index('--fbx') + 1] if '--fbx' in args else FBX
    export = args[args.index('--export') + 1] if '--export' in args else os.path.join(tempfile.gettempdir(), 'vesper_stance_export.json')
    m = load(fbx, export)
    keep = None
    if '--keep-grid' in args and os.path.isfile(OUT):
        with open(OUT, encoding='utf-8') as f:
            keep = json.load(f)['headGrid']
    a = build_a(m)
    b = build_b(m, a, keep_grid=keep)
    data = output(m, a, b)
    with open(OUT, 'w', encoding='utf-8') as f:
        json.dump(data, f, indent=1)
        f.write('\n')
    print('wrote', OUT)


if __name__ == '__main__':
    main()
