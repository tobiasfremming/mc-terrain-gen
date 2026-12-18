#!/usr/bin/env python3
"""VesperModel: Vesper's measurements, body sections, leg profiles and head taken from the WingWalker model
(the user, 2026-10-28: "take his model, reuse the good parts, and recreate it using our way of creating creatures").

    python VesperModel.py [--blend <wing_walker.blend>] [--export <cached export .json>] [--keep-grid] [--points]

writes VesperModel.json next to this file; Vesper.py reads it (the skeleton's proportions, ImplicitSkin's polar body
sections, the hind legs' limb profiles, the head's signed-distance grid, the eyes). Run it again only when the model or
the slicing changes; it is deterministic.

1. The model's bind pose (the concept-art pose) is exported by Blender headless (vesper_model_export.py; cached in the
   temp folder): the mesh, each vertex's bone weights, the bones.
2. The axis: a smooth curve through the model's axial bones (the snout .. Head .. Neck .. Spine .. Hips .. Tail07's tip).
   Our joints are laid on it by region (head 0..3, neck 3..ARM_JOINT, trunk ..HIPS, tail ..N-1), evenly inside each.
3. The sections: at each of our joints the mesh is cut by the plane square to the curve; only the triangles of the axial
   bones near that place count (not a limb, a blade or a curl of the tail passing by). Each cut is centred sideways on
   itself, its roll found by the best mirror symmetry (smoothed along the body), mirror-symmetrised, and stored as polar
   radii from the axis at ANGLES angles (0 = the joint's up, 90 = its right) in the joint's frame.
4. The legs: the thigh / shin / metatarsus cut square to each bone at five places (both sides averaged): front-back half
   depth and side ratio -> ImplicitSkin.profiles.
5. The head: the model's solid ahead of the neck seam baked to a signed-distance grid in our head joint's frame
   (ImplicitSkin.grids), int8-quantised, base64.
6. The skeleton: socket places, limb lengths, the eyes - in our frames, mirrored left/right, x MODEL_SCALE.
Every length is written at our scale 1 (model metres x MODEL_SCALE). Needs numpy + scipy.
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
BLEND = r"C:/Users/tobia/Documents/spacegame/spacegame/Assets/Game/Art/Models/_Source~/models/creatures/wing_walker/wing_walker.blend"
BLENDER = r"C:/Program Files/Blender Foundation/Blender 5.2/blender.exe"
OUT = os.path.join(HERE, 'VesperModel.json')

# Our size: the model (3.4 m tall, hips 1.55 m up) is drawn at SCALE 4 x scale 1; MODEL_SCALE keeps Vesper's size (its
# hips stood 0.80 at scale 1: the model's 1.55 x 0.5 = 0.78). Proportions are the model's; this is only the overall size.
MODEL_SCALE = 0.5
ANGLES = 24                 # polar samples round each section (15 deg)
N = 48                      # our spine joints (Vesper.py N)
HEAD_LAST = 3               # the head's last joint (the back of the skull: the model's Head bone root)
ARM_JOINT = 10              # the wing arms' joint (Vesper.tuning.json ARM_JOINT)
HIPS = 16
HEAD_CAP = 0.06             # our head cap (scale 1): joint 0 this far behind the snout's tip
TAIL_TIP = 0.14             # our tail tip (scale 1): the last joint this far ahead of the tail's end
GRID_LONG = 64              # head grid samples along its longest side
GRID_JOINT = 1              # the head grid rides this spine joint (the head's middle; the eyes' joint)

AXIAL_HEAD = ['Head', 'Neck03', 'Neck02', 'Neck01', 'Spine4', 'Spine3', 'Spine2', 'Spine1', 'Spine', 'Hips']
TAIL = ['Tail01', 'Tail02', 'Tail03', 'Tail04', 'Tail05', 'Tail06', 'Tail07']
AXIAL = set(AXIAL_HEAD + TAIL)


# ================================================================ the model
def load(blend, export):
    """The model's export (vesper_model_export.py run by Blender headless; cached)."""
    if not os.path.isfile(export):
        cmd = [BLENDER, '-b', blend, '-P', os.path.join(HERE, 'vesper_model_export.py'), '--', export]
        p = subprocess.run(cmd, capture_output=True, text=True)
        if p.returncode != 0 or not os.path.isfile(export):
            sys.exit('VesperModel: the Blender export failed:\n' + p.stdout[-2000:] + p.stderr[-2000:])
    with open(export) as f:
        m = json.load(f)
    m['V'] = np.array(m['verts'], float)
    m['F'] = np.array(m['tris'], int)
    m['B'] = {k: {'head': np.array(b['head']), 'tail': np.array(b['tail']), 'parent': b['parent']} for k, b in m['bones'].items()}
    m['main'] = [w[0][0] if w else '' for w in m['weights']]
    m['axial_w'] = np.array([sum(x[1] for x in w if x[0] in AXIAL) for w in m['weights']])
    m['main_axial'] = [max(((x[1], x[0]) for x in w if x[0] in AXIAL), default=(0, ''))[1] for w in m['weights']]
    return m


def unit(v):
    v = np.asarray(v, float)
    n = np.linalg.norm(v, axis=-1, keepdims=True)
    return v / np.maximum(n, 1e-12)


# ================================================================ the axis (head tip .. tail tip)
class Axis:
    """A smooth curve through the axial bones, sampled by arc length s (model metres, 0 at the snout's tip)."""

    def __init__(self, m):
        B, V = m['B'], m['V']
        head = B['Head']
        hd = unit(head['tail'] - head['head'])
        hv = V[[i for i, b in enumerate(m['main']) if b == 'Head']]
        tip = head['head'] + hd * float(((hv - head['head']) @ hd).max())
        t7 = B['Tail07']
        td = unit(t7['tail'] - t7['head'])
        tv = V[[i for i, b in enumerate(m['main']) if b == 'Tail07']]
        end = t7['head'] + td * float(((tv - t7['head']) @ td).max())
        pts = [tip] + [B[n]['head'] for n in AXIAL_HEAD] + [B[n]['head'] for n in TAIL[1:]] + [end]
        P = np.array(pts)
        tck, _ = splprep(P.T, k=3, s=0.0005 * len(P))
        u = np.linspace(0, 1, 20001)
        C = np.array(splev(u, tck)).T
        seg = np.linalg.norm(np.diff(C, axis=0), axis=1)
        self.C = C
        self.s = np.concatenate([[0], np.cumsum(seg)])
        self.length = float(self.s[-1])
        T = np.gradient(C, axis=0)
        self.T = unit(T)          # toward the tail (s increasing)

    def at(self, s):
        """(point, unit tangent toward the tail) at arc s."""
        i = int(np.clip(np.searchsorted(self.s, s), 1, len(self.s) - 1))
        f = (s - self.s[i - 1]) / max(self.s[i] - self.s[i - 1], 1e-12)
        return self.C[i - 1] + (self.C[i] - self.C[i - 1]) * f, unit(self.T[i - 1] + (self.T[i] - self.T[i - 1]) * f)

    def project(self, p):
        """The arc s of the curve's nearest point to p."""
        return float(self.s[int(np.argmin(np.linalg.norm(self.C - p, axis=1)))])

    def transported_ups(self, ss, s0, up0):
        """Rotation-minimising ups at arcs ss (sorted), started from up0 (made square) at s0 (the hips) both ways."""
        ups = {}
        order_fwd = [s for s in ss if s >= s0]
        order_bwd = [s for s in reversed(ss) if s < s0]
        for seq in (order_fwd, order_bwd):
            _, t = self.at(s0)
            u = unit(up0 - t * (up0 @ t))
            prev = s0
            for s in seq:
                # small steps (double reflection)
                for q in np.linspace(prev, s, max(2, int(abs(s - prev) / 0.01) + 1))[1:]:
                    _, t1 = self.at(q)
                    u = unit(u - t1 * (u @ t1))
                prev = s
                ups[s] = u
        return [ups[s] for s in ss]


# ================================================================ cutting
def cut(V, F, keep_tri, c, n):
    """The plane (point c, normal n) through the kept triangles: the cut's segments (k, 2, 3)."""
    d = (V - c) @ n
    tri = F[keep_tri]
    dt = d[tri]
    out = []
    for e0, e1 in ((0, 1), (1, 2), (2, 0)):
        a, b = dt[:, e0], dt[:, e1]
        cross = (a * b) < 0
        f = np.where(cross, a / np.where(cross, a - b, 1), 0)
        p = V[tri[:, e0]] + (V[tri[:, e1]] - V[tri[:, e0]]) * f[:, None]
        out.append((cross, p))
    segs = []
    for k in range(len(tri)):
        ps = [o[1][k] for o in out if o[0][k]]
        if len(ps) == 2:
            segs.append(ps)
    return np.array(segs).reshape(-1, 2, 3)


def ray_hits(seg2, angles, centre=(0.0, 0.0)):
    """The nearest hit of each ray from centre (angle 0 = +y up, 90 = +x right) on the 2D segments (k, 2, 2); nan: none."""
    cx, cy = centre
    r = np.full(len(angles), np.nan)
    if len(seg2) == 0:
        return r
    A, Bp = seg2[:, 0] - [cx, cy], seg2[:, 1] - [cx, cy]
    E = Bp - A
    for i, th in enumerate(angles):
        dx, dy = math.sin(th), math.cos(th)
        den = dx * E[:, 1] - dy * E[:, 0]
        ok = np.abs(den) > 1e-12
        t = np.where(ok, (A[:, 0] * E[:, 1] - A[:, 1] * E[:, 0]) / np.where(ok, den, 1), -1)   # along the ray
        u = np.where(ok, (A[:, 0] * dy - A[:, 1] * dx) / np.where(ok, den, 1), -1)            # along the segment
        hit = ok & (t > 1e-6) & (u >= 0) & (u <= 1)
        if hit.any():
            r[i] = t[hit].min()
    return r


def fill_periodic(r):
    """nan gaps filled by linear interpolation round the ring."""
    r = np.array(r, float)
    ok = ~np.isnan(r)
    if ok.all() or not ok.any():
        return r
    n = len(r)
    idx = np.arange(n)
    xs = np.concatenate([idx[ok] - n, idx[ok], idx[ok] + n])
    ys = np.concatenate([r[ok]] * 3)
    r[~ok] = np.interp(idx[~ok], xs, ys)
    return r


def symmetric(r):
    """mirror-symmetrised about the up axis: r(th) and r(-th) averaged (angles k * 360 / n)."""
    n = len(r)
    return 0.5 * (r + r[(-np.arange(n)) % n])


# ================================================================ the body sections
class Slicer:
    """Cuts of the model square to the axis, from the axial bones' triangles near the cut only."""

    def __init__(self, m, axis):
        self.m, self.axis = m, axis
        self.range = {}
        for b in AXIAL:
            bb = m['B'][b]
            s0, s1 = axis.project(bb['head']), axis.project(bb['tail'])
            self.range[b] = (min(s0, s1), max(s0, s1))
        self.range['Head'] = (0.0, self.range['Head'][1])

    def frame(self, s, up_hint, roll_deg=0.0):
        c, t = self.axis.at(s)
        fwd = -t
        up = unit(up_hint - t * (up_hint @ t))
        right = np.cross(fwd, up)
        a = math.radians(roll_deg)
        up, right = up * math.cos(a) - right * math.sin(a), right * math.cos(a) + up * math.sin(a)
        return c, unit(right), unit(up), fwd

    def segments(self, s, c, right, up, fwd, window=0.3, rmax=0.8):
        m = self.m
        ok_v = np.zeros(len(m['V']), bool)
        for i, (w, b) in enumerate(zip(m['axial_w'], m['main_axial'])):
            if w >= 0.5 and b:
                lo, hi = self.range[b]
                ok_v[i] = lo - window <= s <= hi + window
        keep = ok_v[m['F']].sum(axis=1) >= 2
        seg = cut(m['V'], m['F'], keep, c, fwd)
        if len(seg) == 0:
            return np.zeros((0, 2, 2))
        d = seg - c
        s2 = np.stack([d @ right, d @ up], axis=-1)
        dist = np.linalg.norm(s2, axis=-1).max(axis=1)
        near = dist < rmax
        if s > self.range['Tail01'][0] and near.any():
            # a detail the ring cannot hold (the tail's spike) left out: segments past 3 x the cut's median reach
            near &= dist < 3.0 * float(np.median(dist[near]))
        return s2[near]

    def radii(self, s, up_hint, roll_deg, n, centre=None):
        """(radii at n angles from the up about the section's centre; that centre (x right, y up) from the axis; the
        cut's 2D segments). The centre: the cut's own area centroid (the perimeter's centroid, then twice the star's)."""
        c, right, up, fwd = self.frame(s, up_hint, roll_deg)
        seg = self.segments(s, c, right, up, fwd)
        th = np.arange(n) * 2 * math.pi / n
        if len(seg) == 0:
            return np.full(n, np.nan), (0.0, 0.0), seg
        if centre is None:
            L = np.linalg.norm(seg[:, 1] - seg[:, 0], axis=1)
            centre = tuple((0.5 * (seg[:, 0] + seg[:, 1]) * L[:, None]).sum(0) / max(L.sum(), 1e-12))
            a72 = np.arange(72) * 2 * math.pi / 72
            for _ in range(2):
                r = fill_periodic(ray_hits(seg, a72, centre))
                if np.isnan(r).all():
                    break
                x, y = centre[0] + r * np.sin(a72), centre[1] + r * np.cos(a72)
                cr = x * np.roll(y, -1) - np.roll(x, -1) * y
                A = 0.5 * cr.sum()
                if abs(A) < 1e-9:
                    break
                centre = (float(((x + np.roll(x, -1)) * cr).sum() / (6 * A)), float(((y + np.roll(y, -1)) * cr).sum() / (6 * A)))
        r = fill_periodic(ray_hits(seg, th, centre))
        return r, centre, seg

    def asymmetry(self, s, up_hint, roll_deg):
        r, _, _ = self.radii(s, up_hint, roll_deg, 72)
        if np.isnan(r).all():
            return 1e9
        return float(np.nanmean((r - r[(-np.arange(72)) % 72]) ** 2) / np.nanmean(r ** 2))

    def best_roll(self, s, up_hint, span=30, step=3):
        rolls = np.arange(-span, span + 0.1, step)
        a = [self.asymmetry(s, up_hint, x) for x in rolls]
        return float(rolls[int(np.argmin(a))]), float(min(a))


def joint_arcs(axis, m):
    """Our joints' arcs on the model's axis (model metres): even inside each region."""
    B = m['B']
    s_head = axis.project(B['Head']['head'])
    s_arm = axis.project(0.5 * (B['LeftArm']['head'] + B['RightArm']['head']))
    s_hips = axis.project(B['Hips']['head'])
    s0, s_end = HEAD_CAP / MODEL_SCALE, axis.length - TAIL_TIP / MODEL_SCALE
    anchors = [(0, s0), (HEAD_LAST, s_head), (ARM_JOINT, s_arm), (HIPS, s_hips), (N - 1, s_end)]
    s = np.zeros(N)
    for (j0, a0), (j1, a1) in zip(anchors, anchors[1:]):
        for j in range(j0, j1 + 1):
            s[j] = a0 + (a1 - a0) * (j - j0) / (j1 - j0)
    return s, dict(head=s_head, arm=s_arm, hips=s_hips)


def principal_roll(r, n):
    """The roll (deg, the same sense as Slicer.frame's) that puts the star polygon's major axis along the up, and its
    aspect (major / minor)."""
    th = np.arange(n) * 2 * math.pi / n
    x, y = r * np.sin(th), r * np.cos(th)
    w = r ** 2           # area weights of the fan's triangles (~ r^2)
    cxx, cyy, cxy = (w * x * x).sum(), (w * y * y).sum(), (w * x * y).sum()
    ev, evec = np.linalg.eigh(np.array([[cxx, cxy], [cxy, cyy]]))
    major = evec[:, 1]
    ang = math.degrees(math.atan2(major[0], major[1]))      # from up toward right
    ang = (ang + 90) % 180 - 90
    return ang, math.sqrt(ev[1] / max(ev[0], 1e-12))


TAIL_ROOT = HIPS + 1


def sections(m, axis, sl, s, anc, verbose=False):
    """Every joint's polar radii (model metres, symmetric, angle 0 = up), its roll and its centre (x, y) off the axis."""
    ups = axis.transported_ups(list(s), anc['hips'], np.array([0.0, 0.0, 1.0]))
    rolls = [sl.best_roll(s[j], ups[j], span=45)[0] for j in range(N)]
    # head to hips: a roll far off its neighbours' (a section the symmetry misreads: the neck's base between the
    # shoulders) takes their median
    raw = list(rolls)
    for j in range(N):
        lo, hi = (0, TAIL_ROOT) if j < TAIL_ROOT else (TAIL_ROOT, N)
        med = float(np.median(raw[max(lo, j - 3):min(hi, j + 4)]))
        if abs(raw[j] - med) > 15:
            rolls[j] = med
    out = []
    for j in range(N):
        roll = rolls[j]
        r72, _, _ = sl.radii(s[j], ups[j], roll, 72)
        if j > TAIL_ROOT + 2 and not np.isnan(r72).all():
            # the tail's ribbon: its major axis up (a lens is mirror-symmetric both ways; the symmetry alone cannot tell)
            a, asp = principal_roll(fill_periodic(r72), 72)
            if asp > 1.4:
                roll = roll - a
        r, cen, _ = sl.radii(s[j], ups[j], roll, ANGLES)
        out.append({'roll': roll, 'r': symmetric(r), 'centre': cen, 'up': ups[j]})
        if verbose:
            print('joint %d s %.3f roll %.0f centre (%.3f, %.3f)' % (j, s[j], roll, cen[0], cen[1]))
    return out


def despike(S, first):
    """A tail section whose area jumps off its neighbours' (the spike's root caught in the cut) is replaced by the mean
    of the two beside it."""
    A = np.array([float(np.sum(x['r'] ** 2)) for x in S])
    bad = []
    for j in range(first, len(S)):
        nb = [A[k] for k in range(j - 2, j + 3) if k != j and 0 <= k < len(S)]
        med = float(np.median(nb))
        if A[j] > 1.5 * med or A[j] < 0.5 * med:
            bad.append(j)
    for j in bad:
        lo = max(k for k in range(j - 1, -1, -1) if k not in bad)
        hi = min([k for k in range(j + 1, len(S)) if k not in bad] or [lo])
        f = (j - lo) / max(hi - lo, 1)
        S[j]['r'] = S[lo]['r'] * (1 - f) + S[hi]['r'] * f
        S[j]['despiked'] = True
    return bad


# ================================================================ the head: a signed-distance grid
def point_tri_dist(P, A, B, C):
    """Distances from points P (n, 3) to triangles (A, B, C each (t, 3)): (n, t), Ericson's closest point."""
    p = P[:, None, :]
    a, b, c = A[None], B[None], C[None]
    ab, ac, ap = b - a, c - a, p - a
    d1, d2 = (ab * ap).sum(-1), (ac * ap).sum(-1)
    bp = p - b
    d3, d4 = (ab * bp).sum(-1), (ac * bp).sum(-1)
    cp = p - c
    d5, d6 = (ab * cp).sum(-1), (ac * cp).sum(-1)
    va = d3 * d6 - d5 * d4
    vb = d5 * d2 - d1 * d6
    vc = d1 * d4 - d3 * d2
    den = np.where(np.abs(va + vb + vc) > 1e-30, va + vb + vc, 1e-30)
    v, w = vb / den, vc / den
    q = a + ab * v[..., None] + ac * w[..., None]                      # inside the face
    def pick(cond, val):
        nonlocal q
        q = np.where(cond[..., None], val, q)
    # edges then vertices (later picks win: the vertex regions are the most specific)
    t_bc = (d4 - d3) / np.where((d4 - d3) + (d5 - d6) != 0, (d4 - d3) + (d5 - d6), 1)
    pick((va <= 0) & ((d4 - d3) >= 0) & ((d5 - d6) >= 0), b + (c - b) * t_bc[..., None])
    t_ac = d2 / np.where(d2 - d6 != 0, d2 - d6, 1)
    pick((vb <= 0) & (d2 >= 0) & (d6 <= 0), a + ac * t_ac[..., None])
    t_ab = d1 / np.where(d1 - d3 != 0, d1 - d3, 1)
    pick((vc <= 0) & (d1 >= 0) & (d3 <= 0), a + ab * t_ab[..., None])
    pick((d6 >= 0) & (d5 <= d6), np.broadcast_to(c, q.shape))
    pick((d3 >= 0) & (d4 <= d3), np.broadcast_to(b, q.shape))
    pick((d1 <= 0) & (d2 <= 0), np.broadcast_to(a, q.shape))
    return np.linalg.norm(p - q, axis=-1)


def winding(P, A, B, C):
    """The generalised winding number of the triangles at P (van Oosterom - Strackee): ~1 inside a closed mesh."""
    a, b, c = A[None] - P[:, None], B[None] - P[:, None], C[None] - P[:, None]
    la, lb, lc = np.linalg.norm(a, axis=-1), np.linalg.norm(b, axis=-1), np.linalg.norm(c, axis=-1)
    num = (a * np.cross(b, c)).sum(-1)
    den = la * lb * lc + (a * b).sum(-1) * lc + (b * c).sum(-1) * la + (c * a).sum(-1) * lb
    return (2 * np.arctan2(num, den)).sum(-1) / (4 * math.pi)


def head_grid(m, origin, right, up, fwd, z_seam):
    """The model's solid ahead of the seam (local z >= z_seam) in the frame (origin; right, up, fwd), sampled on a grid:
    (min corner local, cell, dims, values) - model metres."""
    V, F = m['V'], m['F']
    hv = V[[i for i, b in enumerate(m['main']) if b == 'Head']]
    L = np.stack([(hv - origin) @ right, (hv - origin) @ up, (hv - origin) @ fwd], axis=1)
    lo, hi = L.min(0), L.max(0)
    lo[2] = z_seam
    cell = float((hi - lo).max()) / (GRID_LONG - 7)
    lo, hi = lo - 3 * cell, hi + 3 * cell
    dims = np.ceil((hi - lo) / cell).astype(int) + 1
    gx, gy, gz = [lo[k] + cell * np.arange(dims[k]) for k in range(3)]
    X, Y, Z = np.meshgrid(gx, gy, gz, indexing='ij')
    loc = np.stack([X.ravel(), Y.ravel(), Z.ravel()], axis=1)
    P = origin + loc[:, :1] * right + loc[:, 1:2] * up + loc[:, 2:3] * fwd
    A, B, C = V[F[:, 0]], V[F[:, 1]], V[F[:, 2]]
    band = 14 * cell
    pmin, pmax = P.min(0) - band, P.max(0) + band
    near = ((np.maximum(np.maximum(A, B), C) >= pmin) & (np.minimum(np.minimum(A, B), C) <= pmax)).all(axis=1)
    An, Bn, Cn = A[near], B[near], C[near]
    # the winding number: the near triangles exactly, the far ones (smooth over the box) on a coarse lattice, trilinear
    wide = ((np.maximum(np.maximum(A, B), C) >= P.min(0) - 0.3) & (np.minimum(np.minimum(A, B), C) <= P.max(0) + 0.3)).all(axis=1)
    from scipy.interpolate import RegularGridInterpolator
    coarse = [np.unique(np.concatenate([np.arange(0, dims[k], 6), [dims[k] - 1]])) for k in range(3)]
    CX, CY, CZ = np.meshgrid(*[g[c] for g, c in zip((gx, gy, gz), coarse)], indexing='ij')
    cl = np.stack([CX.ravel(), CY.ravel(), CZ.ravel()], axis=1)
    cp = origin + cl[:, :1] * right + cl[:, 1:2] * up + cl[:, 2:3] * fwd
    wfar = np.concatenate([winding(cp[k:k + 256], A[~wide], B[~wide], C[~wide]) for k in range(0, len(cp), 256)])
    far = RegularGridInterpolator([g[c] for g, c in zip((gx, gy, gz), coarse)], wfar.reshape(CX.shape))(loc)
    Aw, Bw, Cw = A[wide], B[wide], C[wide]
    d = np.empty(len(P))
    for k in range(0, len(P), 512):
        q = P[k:k + 512]
        dist = point_tri_dist(q, An, Bn, Cn).min(axis=1)
        inside = winding(q, Aw, Bw, Cw) + far[k:k + 512] > 0.5
        d[k:k + 512] = np.where(inside, -dist, dist)
    d = np.maximum(d, z_seam - loc[:, 2])          # cut at the neck's seam
    return lo, cell, dims, d.reshape(dims)


# ================================================================ our spine's spacing (FlowBody's profile keys)
KEY_JOINTS = [0, 3, 4.5, 9.5, 10.5, 11, 11.5, 12, 16, 19, 22.5, 33.5, 47]   # Vesper.py PROFILE's keys (fixed places)


def monotone(xs, ys, t):
    """MonotoneCubic.Eval (Parts.cs): the profile's curve through (xs, ys) at t."""
    n = len(xs)
    if t <= xs[0]:
        return ys[0]
    if t >= xs[-1]:
        return ys[-1]
    i = 0
    while i < n - 2 and t >= xs[i + 1]:
        i += 1

    def tan(k):
        dp = (ys[k] - ys[k - 1]) / (xs[k] - xs[k - 1]) if k > 0 else 0.0
        dn = (ys[k + 1] - ys[k]) / (xs[k + 1] - xs[k]) if k < n - 1 else 0.0
        if k == 0:
            return dn
        if k == n - 1:
            return dp
        if dp * dn <= 0:
            return 0.0
        lim = 3 * min(abs(dp), abs(dn))
        return max(-lim, min(lim, 0.5 * (dp + dn)))
    h = xs[i + 1] - xs[i]
    s = (t - xs[i]) / h
    return ((2 * s ** 3 - 3 * s ** 2 + 1) * ys[i] + (s ** 3 - 2 * s ** 2 + s) * h * tan(i)
            + (-2 * s ** 3 + 3 * s ** 2) * ys[i + 1] + (s ** 3 - s ** 2) * h * tan(i + 1))


def segment_lengths(key_spacing):
    xs = [j / (N - 1) for j in KEY_JOINTS]
    return np.array([monotone(xs, key_spacing, (i + 0.5) / (N - 1)) for i in range(N - 1)])


def plan_spacing(anchors_model):
    """The profile keys' spacing (scale 1) whose segments carry each region's length (head 0..3, neck ..ARM_JOINT, trunk
    ..HIPS, tail ..N-1, from the model) smoothly (neighbours <= 1.2 x apart), and the joints' arcs on the model (each
    region's own segments mapped onto its model length)."""
    from scipy.optimize import least_squares
    marks = [0, HEAD_LAST, ARM_JOINT, HIPS, N - 1]
    target = np.zeros(N - 1)
    for (j0, a0), (j1, a1) in zip(zip(marks, anchors_model), zip(marks[1:], anchors_model[1:])):
        target[j0:j1] = (a1 - a0) * MODEL_SCALE / (j1 - j0)
    want = target.copy()
    for _ in range(400):    # smoothed, each region's sum kept
        sm = want.copy()
        sm[1:-1] = 0.25 * want[:-2] + 0.5 * want[1:-1] + 0.25 * want[2:]
        for j0, j1 in zip(marks, marks[1:]):
            sm[j0:j1] *= target[j0:j1].sum() / sm[j0:j1].sum()
        want = sm
    ks0 = [float(np.interp(j - 0.5, np.arange(N - 1), want)) for j in KEY_JOINTS]
    fit = least_squares(lambda k: (segment_lengths(list(k)) - want) / want, ks0, bounds=(0.01, 1.0))
    ks = [round(float(x), 4) for x in fit.x]
    seg = segment_lengths(ks)
    ratio = float(np.max(np.maximum(seg[1:], seg[:-1]) / np.minimum(seg[1:], seg[:-1])))
    # our joints on the model: inside each region, our own cumulative arc stretched onto the model's region
    cum = np.concatenate([[0], np.cumsum(seg)])
    s = np.zeros(N)
    for (j0, a0), (j1, a1) in zip(zip(marks, anchors_model), zip(marks[1:], anchors_model[1:])):
        for j in range(j0, j1 + 1):
            s[j] = a0 + (a1 - a0) * (cum[j] - cum[j0]) / (cum[j1] - cum[j0])
    return ks, seg, ratio, s


# ================================================================ the legs
LEG_T = [0.1, 0.25, 0.5, 0.75, 0.9]          # where each bone is cut (its ends blend into the next: just inside them)
INFLATE = 0.012                              # Vesper.py SKIN_INFLATE: the skin pushes every surface out by this (scale 1)


def leg_profiles(m, fwd_ref):
    """thigh / shin / metatarsus: the half depth front-back at LEG_T and the side ratios (both sides averaged; model m)."""
    out = {}
    for seg, bone, near in (('thigh', 'UpLeg', ('UpLeg',)), ('shin', 'Leg', ('Leg',)), ('met', 'Foot', ('Foot',))):
        depth, ratio = [], []
        for side in ('Left', 'Right'):
            b = m['B'][side + bone]
            h, e = b['head'], b['tail']
            ax = unit(e - h)
            front = unit(fwd_ref - ax * (fwd_ref @ ax))
            sd = np.cross(ax, front)
            names = {side + x for x in near}
            ok_v = np.array([nm in names for nm in m['main']])
            keep = ok_v[m['F']].sum(axis=1) >= 2
            dd, rr = [], []
            for t in LEG_T:
                c = h + (e - h) * t
                sg = cut(m['V'], m['F'], keep, c, ax).reshape(-1, 3) - c
                f, s = sg @ front, sg @ sd
                fine = np.hypot(f, s) < 0.5
                f, s = f[fine], s[fine]
                dd.append(0.5 * (f.max() - f.min()))
                rr.append((0.5 * (s.max() - s.min())) / max(dd[-1], 1e-6))
            depth.append(dd)
            ratio.append(rr)
        d = np.mean(depth, axis=0)
        r = np.mean(ratio, axis=0)
        if seg == 'met':
            # the metatarsus' lower end is the broad foot the toes leave (our toes are their own part): no club
            d[3:] = np.minimum(d[3:], 1.15 * d[2])
        r25, r75 = r[1], r[3]
        out[seg] = {'depth': d, 'side': (float(np.clip(r25 - 0.5 * (r75 - r25), 0.4, 2.0)), float(np.clip(r75 + 0.5 * (r75 - r25), 0.4, 2.0)))}
    return out


# ================================================================ the skeleton's measurements
def local(p, origin, right, up, fwd):
    d = np.asarray(p) - origin
    return np.array([d @ right, d @ up, d @ fwd])


def mirrored(pl, pr):
    """a left / right pair in a frame (x right): one right-side offset, x = the mean |x|."""
    return np.array([0.5 * (abs(pl[0]) + abs(pr[0])), 0.5 * (pl[1] + pr[1]), 0.5 * (pl[2] + pr[2])])


def length(b):
    return float(np.linalg.norm(b['tail'] - b['head']))


KEEP_GRID = None
HEAD_SECTION = 0.8      # the head's own joints (0 .. HEAD_LAST - 1): their sections x this, inside the head grid's surface


def r4(x):
    return [round(float(v), 4) for v in np.ravel(x)]


def build(m, verbose=True):
    K = MODEL_SCALE
    axis = Axis(m)
    B = m['B']
    _, anc = joint_arcs(axis, m)
    anchors = [HEAD_CAP / K, anc['head'], anc['arm'], anc['hips'], axis.length - TAIL_TIP / K]
    keys, seg, ratio, s = plan_spacing(anchors)
    sl = Slicer(m, axis)
    S = sections(m, axis, sl, s, anc)
    bad = despike(S, TAIL_ROOT)
    frames = []
    for j in range(N):
        c, right, up, fwd = sl.frame(s[j], S[j]['up'], S[j]['roll'])
        frames.append((c + right * S[j]['centre'][0] + up * S[j]['centre'][1], right, up, fwd))
    if verbose:
        print('axis %.3f m (model); spine segments (scale 1): head %.3f, neck %.3f .. %.3f, trunk %.3f, tail %.3f; max step %.3f'
              % (axis.length, seg[0], seg[HEAD_LAST], seg[ARM_JOINT - 1], seg[ARM_JOINT + 2], seg[30], ratio))
        print('despiked tail sections:', bad)

    # the sections at scale 1, less the skin's inflate
    radii = np.array([x['r'] for x in S]) * K - INFLATE
    radii[:HEAD_LAST] *= HEAD_SECTION
    radii = np.maximum(radii, 0.004)

    def at_joint(arr, j):
        j0 = int(min(math.floor(j), N - 2))
        f = j - j0
        return arr[j0] * (1 - f) + arr[j0 + 1] * f
    extrusions = fit_extrusions(radii, seg)
    spike = tail_fin(m, axis, s, frames, radii, seg, -1)
    flap = tail_fin(m, axis, s, frames, radii, seg, 1)
    q = ANGLES // 4
    heights = np.array([fr[0][2] for fr in frames]) * K
    clear = []
    for kj in KEY_JOINTS:
        if kj <= HEAD_LAST:
            clear.append(heights[HEAD_LAST])                 # the head level
        elif kj <= HIPS:
            clear.append(float(at_joint(heights, kj)))
        else:
            h16 = heights[HIPS]
            clear.append(float(np.interp(kj, [HIPS, 19, 22.5, 33.5, 47], [h16, h16 - 0.08, 0.50, 0.15, 0.07])))
    hwk = [float(at_joint(radii[:, q], kj) + INFLATE) for kj in KEY_JOINTS]
    hhk = [float(0.5 * (at_joint(radii[:, 0], kj) + at_joint(radii[:, 2 * q], kj)) + INFLATE) for kj in KEY_JOINTS]

    # the skeleton: sockets in their joints' frames, the limb lengths (both sides averaged)
    o10, o16, o1 = frames[ARM_JOINT], frames[HIPS], frames[GRID_JOINT]
    arm_socket = mirrored(local(B['LeftArm']['head'], *o10), local(B['RightArm']['head'], *o10)) * K
    hip_socket = mirrored(local(B['LeftUpLeg']['head'], *o16), local(B['RightUpLeg']['head'], *o16)) * K
    avg = lambda name: 0.5 * (length(B['Left' + name]) + length(B['Right' + name])) * K
    ground = float(m['V'][:, 2].min())
    wrist = 0.5 * (B['LeftHand']['head'][2] + B['RightHand']['head'][2]) - ground
    eyes = {e['name']: e for e in m['eyes']}
    el = local(eyes['Mesh_WingWalker_EyeL']['centre'], *o1)
    er = local(eyes['Mesh_WingWalker_EyeR']['centre'], *o1)
    eye = mirrored(er, el) * K
    skeleton = {
        'armSocket': r4(arm_socket), 'hipSocket': r4(hip_socket),
        'armUpper': round(avg('Arm'), 4), 'armForearm': round(avg('ForeArm'), 4), 'hand': round(avg('Hand'), 4),
        'finger': round(avg('HandIndex1'), 4), 'wristHeight': round(wrist * K, 4),
        'thigh': round(avg('UpLeg'), 4), 'shin': round(avg('Leg'), 4), 'metatarsus': round(avg('Foot'), 4),
        'toe': round(avg('ToeBase'), 4), 'blade': round(avg('WingBlade'), 4),
        'eye': r4(eye), 'eyeRadius': round(float(np.mean([e['radius'] for e in m['eyes']])) * K, 4),
        'jointHeights': r4(heights),
        'regions': {'head': round(float(seg[:HEAD_LAST].sum()), 4), 'neck': round(float(seg[HEAD_LAST:ARM_JOINT].sum()), 4),
                    'trunk': round(float(seg[ARM_JOINT:HIPS].sum()), 4), 'tail': round(float(seg[HIPS:].sum()), 4)},
    }
    legs = leg_profiles(m, o16[3])
    legs = {k: {'depth': r4(np.maximum(np.array(v['depth']) * K - INFLATE, 0.004)), 'side': r4(v['side'])} for k, v in legs.items()}

    # the head: a signed-distance grid in joint GRID_JOINT's frame, cut at the head's last joint (the neck's seam)
    z_seam = float(local(frames[HEAD_LAST][0], *o1)[2])
    if KEEP_GRID is not None:
        grid = KEEP_GRID      # --keep-grid: the head grid of the last run (it takes ~2 min)
    else:
        lo, cell, dims, d = head_grid(m, *o1, z_seam)
        step = cell * K / 12.0
        qv = np.clip(np.round((d * K + INFLATE) / step), -127, 127).astype(np.int8)
        grid = {'joint': GRID_JOINT, 'origin': r4(lo * K), 'cell': round(cell * K, 6), 'nx': int(dims[0]), 'ny': int(dims[1]),
                'nz': int(dims[2]), 'step': round(step, 7), 'data': base64.b64encode(qv.tobytes()).decode('ascii')}
        if verbose:
            print('head grid %s cell %.4f (scale 1), inside %.1f %%' % (list(dims), cell * K, 100.0 * float((d < 0).mean())))
    return {
        'source': os.path.basename(m['source']), 'modelScale': K, 'inflate': INFLATE, 'angles': ANGLES,
        'spine': {'keyJoints': KEY_JOINTS, 'keySpacing': keys, 'keyClearance': r4(clear), 'keyHalfWidth': r4(hwk),
                  'keyHalfHeight': r4(hhk), 'segments': r4(seg), 'maxStep': round(ratio, 4)},
        'polar': {'joints': list(range(N)), 'radii': r4(radii)},
        'legs': legs, 'skeleton': skeleton, 'headGrid': grid, 'extrusions': extrusions, 'tailSpike': spike, 'tailFlap': flap,
        'debug': {'arcs': r4(s), 'rolls': r4([x['roll'] for x in S]), 'despiked': bad,
                  'ups': [r4(fr[2]) for fr in frames], 'points': [r4(fr[0]) for fr in frames]},
    }


# ================================================================ the extrusions (the user: "they must match the model")
# Vesper's chains that stick out of the body - the throat pouch, the chest keel, the hump - fitted to what the model
# shows beyond its body ring: at each joint the protrusion along the section's down (ventral) or up (dorsal) is its
# radius there less the ring's across the sector (the mean of the radii 45 deg either side). Where a chain carries the
# protrusion, the ring is capped there (no radius beyond the ring across the sector), so nothing doubles up. Each chain:
# one rest point per chain joint (AttachedChain.restPoints) on the ridge's edge line less the chain's radius, from the
# first to the last joint around the run (its ends on the capped ring); radii = the ridge's half width near its edge.
EXTRUSIONS = [  # name, sector (0 = dorsal, ANGLES / 2 = ventral), the joints searched
    ('pouch', ANGLES // 2, (2, 8)),
    ('keel', ANGLES // 2, (8, 14)),
    ('hump', 0, (6, 15)),
]
SECTOR = 3          # the ring across the protrusion: the radii this many samples either side (45 deg)
PROTRUDE_MIN = 0.01  # m (scale 1): a protrusion counts from here
CHAIN_SEGMENTS = 8


# a hanging chain's least length over its chord (the throat pouch swings: pinned at both ends, a stretching neck must
# never pull it taut - CreatureVesperTests.Vesper_ThroatPouch wants >= 1.05 through a launch): its points dipped
# further from the chord, evenly, until the line is this much longer than it
MIN_SLACK = {'pouch': 1.15}


def with_slack(pts, seg, ratio):
    cum = np.concatenate([[0], np.cumsum(seg)])
    P = np.array([[cum[j] - o[2], o[1]] for j, o in pts])      # along the body (toward the tail), up
    a, b = P[0], P[-1]
    e = (b - a) / np.linalg.norm(b - a)
    nrm = np.array([-e[1], e[0]])
    base = a + np.outer((P - a) @ e, e)
    dev = (P - base) @ nrm
    for _ in range(60):
        Q = base + np.outer(dev, nrm)
        if np.sum(np.linalg.norm(np.diff(Q, axis=0), axis=1)) >= ratio * np.linalg.norm(b - a):
            break
        dev = dev * 1.05 + 0.002 * np.sign(dev.sum() or -1.0) * np.sin(np.linspace(0, math.pi, len(dev)))
    Q = base + np.outer(dev, nrm)
    return [[j, [o[0], round(float(q[1]), 4), round(float(cum[j] - q[0]), 4)]] for (j, o), q in zip(pts, Q)]


def extrusion_profile(radii, tip):
    a, b = (tip - SECTOR) % ANGLES, (tip + SECTOR) % ANGLES
    base = 0.5 * (radii[:, a] + radii[:, b])
    return radii[:, tip] - base, base


def fit_extrusions(radii, seg):
    """the chains fitted to the model (scale 1), and the rings capped where they carry the protrusion (in place)."""
    out = {}
    for name, tip, (j0, j1) in EXTRUSIONS:
        p, base = extrusion_profile(radii, tip)
        edge = radii[:, tip].copy()          # the model's edge (before the ring is capped)
        run = [j for j in range(j0, j1 + 1) if p[j] > PROTRUDE_MIN]
        if not run:
            continue
        js, je = max(0, run[0] - 1), min(N - 1, run[-1] + 1)
        jp = max(run, key=lambda j: p[j])
        # the ridge's half width near its edge: the ring's sideways reach 15 deg off the tip
        half = np.array([0.5 * (radii[j, (tip - 1) % ANGLES] + radii[j, (tip + 1) % ANGLES]) * math.sin(math.pi / 12)
                         for j in range(N)])
        # cap the ring along the run: inside the sector no radius beyond the straight line across it
        for j in range(js, je + 1):
            for k in range(-SECTOR + 1, SECTOR):
                i = (tip + k) % ANGLES
                f = (k + SECTOR) / (2.0 * SECTOR)
                line = radii[j, (tip - SECTOR) % ANGLES] * (1 - f) + radii[j, (tip + SECTOR) % ANGLES] * f
                radii[j, i] = min(radii[j, i], line)     # a round cap: the ring's own curvature across the sector
        # the chain: one rest point per chain joint (AttachedChain.restPoints) on the protrusion's edge line less the
        # chain's radius there, each placed from its nearest spine joint (z along the body between joints)
        sign = 1 if tip == 0 else -1
        ts = np.linspace(js, je, CHAIN_SEGMENTS + 1)
        rad = [max(0.006, float(np.interp(x, np.arange(N), half))) for x in ts]
        pts = []
        for x, rk in zip(ts, rad):
            jm = int(round(x))
            sgl = seg[min(jm, N - 2)] if x >= jm else seg[max(jm - 1, 0)]
            r_edge = float(np.interp(x, np.arange(N), edge))
            pts.append([jm, [0.0, round(sign * (r_edge - rk), 4), round((jm - x) * sgl, 4)]])
        if name in MIN_SLACK:
            pts = with_slack(pts, seg, MIN_SLACK[name])
        out[name] = {
            'startJoint': js, 'endJoint': je, 'peakJoint': jp, 'direction': [0, sign, 0], 'radii': r4(rad), 'points': pts,
            'protrusion': r4(p[js:je + 1]), 'peakProtrusion': round(float(p[jp]), 4),
        }
    return out


def straight_coords(axis, s, frames, seg, P, j):
    """Model points P in our straightened tail, relative to joint j (scale 1; x right, y up, z forward): each point's
    place in the section frame at its own arc (the slicing's frames, interpolated), laid along our straight spine - the
    same mapping VesperModelCompare draws the model with."""
    K = MODEL_SCALE
    cum = np.concatenate([[0], np.cumsum(seg)])
    out = []
    for p in P:
        sv = axis.project(p)
        jf = float(np.interp(sv, s, np.arange(N)))
        j0 = int(min(math.floor(jf), N - 2))
        f = jf - j0
        o = frames[j0][0] * (1 - f) + frames[j0 + 1][0] * f
        _, tg = axis.at(sv)
        fw = -tg
        up = frames[j0][2] * (1 - f) + frames[j0 + 1][2] * f
        up = unit(up - fw * (up @ fw))
        rt = np.cross(fw, up)
        d = p - o
        c = float(np.interp(jf, np.arange(N), cum))
        out.append([d @ rt * K, d @ up * K, d @ fw * K - (c - cum[j])])
    return np.array(out)


def tail_fin(m, axis, s, frames, radii, seg, side, joints=(26.5, 31.5)):
    """A fin off the model's tail (side -1: the hooked spike, down and out to its left; +1: the flat flap standing up
    from the ribbon's top edge): the tail's vertices between `joints` well outside the ring that way (beyond 1.4 x its
    radius + 3 cm, model m), straightened as the comparison draws the model. A one-ended chain: its root on the ring
    toward the fin, rest points at even steps along the fin's centre line to its tip, each placed from its nearest spine
    joint; radii from the fin's spread (scale 1)."""
    K = MODEL_SCALE
    V = m['V']
    cum = np.concatenate([[0], np.cumsum(seg)])
    sel = []
    for i, b in enumerate(m['main']):
        if not b.startswith('Tail'):
            continue
        k = int(np.argmin(np.linalg.norm(axis.C - V[i], axis=1)))
        jf = float(np.interp(axis.s[k], s, np.arange(N)))
        if not (joints[0] <= jf <= joints[1]):
            continue
        jj = int(round(jf))
        L = local(V[i], *frames[jj])
        ang = math.atan2(L[0], L[1]) % (2 * math.pi)
        ring = float(np.interp(ang / (2 * math.pi) * ANGLES, np.arange(ANGLES + 1), np.append(radii[jj], radii[jj, 0]))) / K
        pick = (L[0] < 0 and L[1] < 0) if side < 0 else L[1] > 0
        if np.hypot(L[0], L[1]) > 1.4 * ring + 0.03 and pick:
            sel.append((jf, i))
    if len(sel) < 4:
        return None
    sel = np.array(sel)
    j = int(math.floor(float(sel[:, 0].min())) + 1)      # the joint just behind where it leaves the ribbon
    Q = straight_coords(axis, s, frames, seg, V[sel[:, 1].astype(int)], j)
    rho = np.hypot(Q[:, 0], Q[:, 1])
    tip = Q[int(np.argmax(rho))]
    d2 = np.array([tip[0], tip[1], 0.0])
    d2 /= np.linalg.norm(d2)
    ang = math.atan2(d2[0], d2[1]) % (2 * math.pi)
    rr = float(np.interp(ang / (2 * math.pi) * ANGLES, np.arange(ANGLES + 1), np.append(radii[j], radii[j, 0])))
    root = d2 * rr * 0.8
    length = float(np.linalg.norm(tip - root))
    dirv = unit(tip - root)
    proj = (Q - root) @ dirv
    line, rad = [root], []
    for f in np.linspace(0, 1, CHAIN_SEGMENTS + 1):
        want = f * length
        near = np.abs(proj - want) < 0.12 * length
        # (the spike follows its hook through the centroids; the flap is a flat triangle - its leading edge, root to tip,
        # is the chain, the skin's web fills down to the spine)
        if side < 0 and 0 < f < 1 and near.sum() >= 2:
            c = Q[near].mean(axis=0)
            if np.linalg.norm(c - line[-1]) > 1e-3:
                line.append(c)
        if near.sum() >= 3:
            Z = Q[near] - (root + dirv * want)
            Z = Z - np.outer(Z @ dirv, dirv)
            rad.append(0.25 * float(np.sort(np.ptp(Z, axis=0))[1]))
        else:
            rad.append(np.nan)
    line.append(tip)
    line = np.array(line)
    arc = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(line, axis=0), axis=1))])
    pts = [np.array([np.interp(a, arc, line[:, c]) for c in range(3)]) for a in np.linspace(0, arc[-1], CHAIN_SEGMENTS + 1)]
    rad = np.array(rad)
    ok = ~np.isnan(rad)
    rad = np.interp(np.arange(len(rad)), np.nonzero(ok)[0], rad[ok]) if ok.any() else np.full(len(rad), 0.01)
    rad = np.clip(rad, 0.004, 0.04)
    rad[-1] = 0.004
    placed = []
    for k, q in enumerate(pts):
        # from its nearest joint along our straight tail (z: forward of joint j)
        jq = j if k == 0 else int(np.argmin(np.abs((cum[j] - q[2]) - cum)))
        placed.append([jq, r4([q[0], q[1], q[2] + (cum[jq] - cum[j])])])
    return {'joint': j, 'side': 'left' if side < 0 else 'right', 'length': round(float(arc[-1]), 4),
            'radii': r4(rad), 'points': placed}


def write_points(data, vesper_py):
    """--points: Vesper.py's chain blocks (<NAME>_POINTS_DEFAULT = [...] one line per joint, <NAME>_RADII) rewritten
    from the fit (the user hand-edits them afterwards; rerun only to start over from the model)."""
    import re
    with open(vesper_py, encoding='utf-8') as f:
        src = f.read()
    chains = dict(data['extrusions'])
    if data.get('tailSpike'):
        chains['spike'] = data['tailSpike']
    if data.get('tailFlap'):
        chains['flap'] = data['tailFlap']
    for name, e in chains.items():
        N_ = name.upper()
        body = ''.join('    (%d, (%r, %r, %r)),' % (j, float(o[0]), float(o[1]), float(o[2])) + chr(10) for j, o in e['points'])
        src, k = re.subn(r'(%s_POINTS_DEFAULT = \[\n)(?:    \(.*\n)*(\])' % N_, lambda m: m.group(1) + body + m.group(2), src)
        src, k2 = re.subn(r"%s_RADII = T\('%s_RADII', \[[^\]]*\]\)" % (N_, N_),
                          "%s_RADII = T('%s_RADII', %r)" % (N_, N_, [float(x) for x in e['radii']]), src)
        if k != 1 or k2 != 1:
            sys.exit('VesperModel --points: no %s block in %s' % (N_, vesper_py))
    with open(vesper_py, 'w', encoding='utf-8', newline='') as f:
        f.write(src)
    print('wrote the chain points into', vesper_py)


def main():
    args = sys.argv[1:]
    blend = args[args.index('--blend') + 1] if '--blend' in args else BLEND
    export = args[args.index('--export') + 1] if '--export' in args else os.path.join(tempfile.gettempdir(), 'vesper_model_export.json')
    m = load(blend, export)
    global KEEP_GRID
    if '--keep-grid' in args and os.path.isfile(OUT):
        with open(OUT, encoding='utf-8') as f:
            KEEP_GRID = json.load(f)['headGrid']
    data = build(m)
    with open(OUT, 'w', encoding='utf-8') as f:
        json.dump(data, f, indent=1)
        f.write('\n')
    print('wrote', OUT)
    if '--points' in args:
        write_points(data, os.path.join(HERE, 'Vesper.py'))



if __name__ == '__main__':
    main()
