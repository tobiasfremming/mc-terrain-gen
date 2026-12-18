#!/usr/bin/env python3
"""WingwalkerMeasure: measure the coworker's WingWalker model into the data the new "Wingwalker" skeleton is built from
(new creature pipeline, step 1 - design docs/superpowers/specs/2026-10-29-creature-pipeline-skeleton-design.md).

    python WingwalkerMeasure.py [--export <cached Blender export .json>] [--out <json>] [--plots <dir>]
                                [--reference-out <path>]

--reference-out also writes the "reference" block in the flat-array form the Unity overlay reads
(Scripts/Creatures/CreatureReferenceOverlay.cs, JsonUtility: no jagged arrays) - the committed
Assets/CreatureModels/WingWalker/Wingwalker.reference.json.

A deliberate do-over: only VesperStance.load() is reused (the Blender export, the model in our frame). The centre line,
the joints, the sections and the limbs are all measured here, fresh.

Frames. Ours: x right, y up, z forward (Unity), metres at scale 1 (= model metres x 0.5), the floor at y = 0. A joint
frame is (right, up, forward) with forward pointing to the head (Unity LookRotation: right = cross(up, forward)). The
model's raw frame (Blender, before VesperStance.to_ours) is used only in the "reference" block.

Steps:
  1. Body triangles: every vertex weighted >= 0.5 on the axial bones (head, neck, spine, hips, tail): limbs, wings out.
  2. Centre line: through the perimeter centroids of the body's square cuts, iterated from the axial bones' polyline,
     a smoothing spline from the snout tip to the tail tip.
  3. Straight stance: each centre-line point keeps its height and its arc length along the ground-projected line; the
     sideways bend (twisted neck, curled tail) is dropped and the up-and-down profile is kept. clearance = height.
  4. Joints: N = 44, closer where the model's centre line bends and over the head/neck (spacing ratio <= 2.5).
  5. Sections: per joint, the body cut square to the centre line; the roll and sideways offset that make it most
     mirror-symmetric (the model's twist) are found, the two halves averaged into one half outline at A = 17 angles
     (0 = dorsal .. 180 = ventral), low-passed round the section (Fourier terms <= 6) and along the body (3 joints),
     and clamped so midline features (keel, throat flap, tail ribbon/fin) stay single.
  6. Limbs, measured on the model's RIGHT side (+x): the hind leg (socket, knee, hock, ball, toe tip) and the arm
     (socket, elbow from the mesh's bend, wrist, club floor contact, folded blade tip). forearm >= 1.2 x upper arm,
     the total kept. foldDir in the FoldArmFrame (Task 3): origin wrist, forward = normalize(elbow - wrist),
     up = normalize(cross(forward, jointRight)), right = cross(up, forward).
  6b. Midline features (the back fin, the throat pouch): their edges as AttachedChain rest points; the sections under
     them cut down to the smooth body (measure_feature, clip_to_cap).
  7. Reference: the joints, frames, sections and limbs in the model's own pose, raw model frame, for the Unity overlay.
"""
import argparse
import json
import math
import os
import sys
import tempfile

import numpy as np
from scipy.interpolate import splev, splprep

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import VesperStance  # noqa: E402  (load() only: the model in our frame)

EXPORT = os.path.join(tempfile.gettempdir(), 'vesper_stance_export.json')
OUT = os.path.join(HERE, 'WingwalkerMeasure.json')
K = 0.5                      # our scale-1 metres per model metre (VesperStance.to_ours)

N = 44                       # spine joints (joint 0 = the snout)
A = 17                       # half-outline angles, 0 = dorsal .. 180 = ventral
FULL = 2 * (A - 1)           # the full-circle sample count (32)
FOURIER_KEEP = 6             # cosine terms kept round each section
SPACING_RATIO = 2.5          # max / min joint spacing
HEAD_CAP = 0.04              # joint 0 this far behind the snout tip
TAIL_TIP = 0.04              # the last joint this far before the tail tip
BEND = {'head': 5.0, 'neck': 12.0, 'trunk': 8.0, 'tail0': 14.0, 'tail1': 24.0}
THUMB_OF_CLUB = 0.35
TIP_ZONE = 10             # the curled tail tip is searched for in the last TIP_ZONE joints
ROLL_JUMP = 10.0          # deg off the previous five joints' median roll = a contaminated cut
END_SCALE = 0.6           # the end joints' sections, x their inner neighbour's
FORE_OVER_UPPER = 1.2

AXIAL = {'Head', 'Neck01', 'Neck02', 'Neck03', 'Spine', 'Spine1', 'Spine2', 'Spine3', 'Spine4', 'Hips',
         'Tail01', 'Tail02', 'Tail03', 'Tail04', 'Tail05', 'Tail06', 'Tail07'}
AXIAL_PATH = ['Head', 'Neck03', 'Neck02', 'Neck01', 'Spine4', 'Spine3', 'Spine2', 'Spine1', 'Spine', 'Hips',
              'Tail02', 'Tail03', 'Tail04', 'Tail05', 'Tail06', 'Tail07']
# the body's own surface: the axial bones plus the clavicles and pelvis bones, which skin the trunk round the shoulders
# and hips (axial alone leaves the trunk open there and the cuts collapse)
BODY_BONES = AXIAL | {'LeftShoulder01', 'RightShoulder01', 'LeftPelvis', 'RightPelvis'}
Y = np.array([0.0, 1.0, 0.0])


def unit(v):
    v = np.asarray(v, float)
    n = np.linalg.norm(v, axis=-1, keepdims=True)
    return v / np.maximum(n, 1e-12)


def to_raw_dir(d):
    """Our direction -> the raw model frame (inverse of to_ours without the scale)."""
    d = np.asarray(d, float)
    return np.stack([-d[..., 0], -d[..., 2], d[..., 1]], axis=-1)


def to_raw(p):
    return to_raw_dir(p) / K


# ================================================================ the model
def load(export):
    m = VesperStance.load(VesperStance.FBX, export)
    V, F = m['V'], m['F']
    axial_w = np.array([sum(x for n, x in w if n in BODY_BONES) for w in m['weights']])
    body_v = axial_w >= 0.5
    m['bodyT'] = F[body_v[F].all(axis=1)]
    m['mainBone'] = np.array([w[0][0] if w else '' for w in m['weights']])
    return m


def bone_verts(m, names):
    return m['V'][np.isin(m['mainBone'], list(names))]


# ================================================================ plane cuts
def cut(V, T, c, n):
    """The triangles T cut by the plane (c, n): (segments (k,2,3), edge keys (k,2,2))."""
    d = (V - c) @ n
    d = np.where(d == 0.0, 1e-12, d)
    dt = d[T]
    hit = (dt.min(axis=1) < 0) & (dt.max(axis=1) > 0)
    T, dt = T[hit], dt[hit]
    segs, keys = [], []
    for e0, e1 in ((0, 1), (1, 2), (2, 0)):
        cross = dt[:, e0] * dt[:, e1] < 0
        a, b = T[:, e0], T[:, e1]
        t = dt[:, e0] / (dt[:, e0] - dt[:, e1])
        p = V[a] + (V[b] - V[a]) * t[:, None]
        segs.append((cross, p))
        keys.append(np.stack([np.minimum(a, b), np.maximum(a, b)], axis=1))
    pts = np.zeros((len(T), 2, 3))
    ks = np.zeros((len(T), 2, 2), int)
    cnt = np.zeros(len(T), int)
    for (cross, p), k in zip(segs, keys):
        for i in np.nonzero(cross)[0]:
            if cnt[i] < 2:
                pts[i, cnt[i]] = p[i]
                ks[i, cnt[i]] = k[i]
                cnt[i] += 1
    ok = cnt == 2
    return pts[ok], ks[ok]


def components(keys):
    """Connected components of the cut segments (segments sharing a mesh edge)."""
    parent = {}

    def find(x):
        while parent.setdefault(x, x) != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    for k in keys:
        a, b = find(tuple(int(x) for x in k[0])), find(tuple(int(x) for x in k[1]))
        if a != b:
            parent[max(a, b)] = min(a, b)
    return [find(tuple(int(x) for x in k[0])) for k in keys]


def body_section(m, c, n, rmax=0.45):
    """The body's own segments in the cut at c: the component nearest c plus the fragments of the same ring."""
    segs, keys = cut(m['V'], m['bodyT'], c, n)
    if len(segs) == 0:
        return segs
    mid = segs.mean(axis=1)
    near = np.linalg.norm(mid - c, axis=1) < rmax
    segs, keys = segs[near], keys[near]
    if len(segs) == 0:
        return segs
    lab = components(keys)
    ids = sorted(set(lab))
    labm = {i: np.array([l == i for l in lab]) for i in ids}
    dist = {i: np.linalg.norm(segs[labm[i]].reshape(-1, 3) - c, axis=1) for i in ids}
    first = min(ids, key=lambda i: (dist[i].min(), i))
    r0 = dist[first].max()
    keep = np.array([dist[i].min() < 1.3 * r0 + 0.02 for i in lab])
    return segs[keep]


def perimeter_centroid(segs):
    l = np.linalg.norm(segs[:, 1] - segs[:, 0], axis=1)
    return (segs.mean(axis=1) * l[:, None]).sum(axis=0) / max(l.sum(), 1e-12)


# ================================================================ the centre line
def spline(P, smooth):
    P = np.asarray(P, float)
    keep = np.r_[True, np.linalg.norm(np.diff(P, axis=0), axis=1) > 1e-6]
    P = P[keep]
    tck, _ = splprep(P.T, s=smooth * len(P), k=3)
    return tck


def sample_arc(tck, step):
    """Dense samples of the spline, re-parameterised by arc length: (s, points)."""
    u = np.linspace(0, 1, 4000)
    P = np.array(splev(u, tck)).T
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(P, axis=0), axis=1))]
    S = np.arange(0, s[-1], step)
    S = np.r_[S, s[-1]] if s[-1] - S[-1] > 1e-6 else S
    Q = np.stack([np.interp(S, s, P[:, i]) for i in range(3)], axis=1)
    return S, Q


def tips(m):
    B = m['B']
    hd = unit(B['Head']['tail'] - B['Head']['head'])
    hv = bone_verts(m, ['Head'])
    snout = hv[np.argmax((hv - B['Head']['head']) @ hd)]
    td = unit(B['Tail07']['tail'] - B['Tail07']['head'])
    tv = bone_verts(m, ['Tail07'])
    tail = tv[np.argmax((tv - B['Tail07']['head']) @ td)]
    return snout, tail


def centre_line(m, iters=6, step=0.03):
    snout, tail = tips(m)
    P = [snout] + [m['B'][b]['head'] for b in AXIAL_PATH] + [tail]
    tck = spline(P, 0.0)
    for _ in range(iters):
        S, Q = sample_arc(tck, step)
        T = unit(np.gradient(Q, axis=0))
        pts = [snout]
        for s, q, t in zip(S, Q, T):
            if s < 0.03 or s > S[-1] - 0.03:
                continue
            seg = body_section(m, q, t)
            c = perimeter_centroid(seg) if len(seg) >= 3 else q
            if np.linalg.norm(c - q) > 0.06:      # a stray cut (another body part): keep the point
                c = q
            pts.append(q + 0.6 * (c - q))        # damped
        pts.append(tail)
        tck = spline(pts, 0.015 ** 2)
    S, Q = sample_arc(tck, 0.002)
    return S, Q


PROFILE_STEP = 0.01          # m: the raw centre-line profile's sample spacing along the arc


def centre_line_profile(m, S, Q, step=PROFILE_STEP):
    """The centre line's raw heights, as measured: per cut square to the (smoothed) centre line every `step` along its
    arc, the body section's perimeter centroid height, undamped and unsmoothed (NaN where the cut found no body or a
    stray part). Beside it the smoothing spline's height there (the clearance's source). Wingwalker.py rebuilds the
    side profile from this with less smoothing than the spline (the user: "it has some more interesting curves on how
    the spine flows when you look at it straight from the side")."""
    T = unit(np.gradient(Q, axis=0))
    arc, raw, spl = [], [], []
    for s in np.arange(step, S[-1] - step / 2, step):
        i = int(np.argmin(np.abs(S - s)))
        q, t = Q[i], T[i]
        seg = body_section(m, q, t)
        c = perimeter_centroid(seg) if len(seg) >= 3 else None
        h = float(c[1]) if c is not None and np.linalg.norm(c - q) <= 0.08 else float('nan')
        arc.append(round(float(S[i]), 5))
        raw.append(h if h != h else round(h, 5))
        spl.append(round(float(q[1]), 5))
    return {'step': step, 'arc': arc, 'height': [None if h != h else h for h in raw], 'splineHeight': spl}


def project_arc(S, Q, p):
    return float(S[np.argmin(np.linalg.norm(Q - p, axis=1))])


# ================================================================ straight stance + joints
def straighten(S, Q):
    """Our stance: (z, y) per centre-line sample: height kept, z = minus the ground-projected arc length."""
    sh = np.r_[0, np.cumsum(np.linalg.norm(np.diff(Q[:, [0, 2]], axis=0), axis=1))]
    return np.stack([np.zeros_like(sh), Q[:, 1], -sh], axis=1)


def curvature(S, Q, sigma=0.05):
    T = unit(np.gradient(Q, S, axis=0))
    k = np.linalg.norm(np.gradient(T, S, axis=0), axis=1)
    ds = S[1] - S[0]
    r = int(3 * sigma / ds)
    w = np.exp(-0.5 * (np.arange(-r, r + 1) * ds / sigma) ** 2)
    kp = np.pad(k, r, mode='edge')
    return np.convolve(kp, w / w.sum(), mode='valid')


def place_joints(S, Q, s_neck_end):
    """N joint arc positions: density ~ 1 + curvature, x1.6 over the head/neck; clamped to the spacing ratio."""
    kap = curvature(S, Q)
    rho = 1.0 + kap / max(np.median(kap), 1e-6) * 0.35
    rho = rho * np.where(S < s_neck_end, 1.6, 1.0)
    rho = np.clip(rho, rho.max() / SPACING_RATIO, None)
    a, b = HEAD_CAP, S[-1] - TAIL_TIP
    sel = (S >= a) & (S <= b)
    ss, rr = S[sel], rho[sel]
    cum = np.r_[0, np.cumsum(0.5 * (rr[1:] + rr[:-1]) * np.diff(ss))]
    return np.interp(np.linspace(0, cum[-1], N), cum, ss)


def at(S, X, s):
    return np.stack([np.interp(s, S, X[:, i]) for i in range(X.shape[1])], axis=-1)


def model_frames(S, Q, sj):
    """Unrolled model-pose frames at the joints: forward to the head, up = world up made square, right = up x fwd."""
    T = unit(np.gradient(Q, S, axis=0))
    f = -unit(at(S, T, sj))
    up = square_ups(f)
    right = np.cross(up, f)
    return right, up, f


def square_ups(f, steep=0.95):
    """World up made square to each forward; where the forward is near vertical (|f.y| > steep) the previous joint's
    up (or, at joint 0, horizontal z) is the reference instead, so the frame doesn't spin."""
    ups = np.zeros_like(f)
    prev = np.array([0.0, 0.0, 1.0])
    for j, fj in enumerate(f):
        ref = Y if abs(fj @ Y) <= steep else prev
        u = ref - (fj @ ref) * fj
        if np.linalg.norm(u) < 1e-6:
            u = prev - (fj @ prev) * fj
        prev = unit(u)
        ups[j] = prev
    return ups


# ================================================================ sections
def polar(segs2, centre, alphas, rmax=0.45):
    """Outermost hit radius of rays from centre at angles alpha (from +v toward +u); NaN where nothing is hit."""
    if len(segs2) == 0:
        return np.full(len(alphas), np.nan)
    a, b = segs2[:, 0] - centre, segs2[:, 1] - centre
    d = np.stack([np.sin(alphas), np.cos(alphas)], axis=1)
    e = b - a
    den = d[:, None, 0] * e[None, :, 1] - d[:, None, 1] * e[None, :, 0]
    den = np.where(np.abs(den) < 1e-12, 1e-12, den)
    t = (a[None, :, 0] * e[None, :, 1] - a[None, :, 1] * e[None, :, 0]) / den
    w = (a[None, :, 0] * d[:, None, 1] - a[None, :, 1] * d[:, None, 0]) / den
    ok = (w >= 0) & (w <= 1) & (t > 0) & (t < rmax)
    r = np.where(ok, t, -1).max(axis=1)
    return np.where(r > 0, r, np.nan)


def fill_periodic(r):
    r = np.asarray(r, float).copy()
    good = ~np.isnan(r)
    if good.all() or not good.any():
        return np.nan_to_num(r, nan=0.01)
    n = len(r)
    idx = np.nonzero(good)[0]
    xs = np.r_[idx - n, idx, idx + n]
    ys = np.tile(r[idx], 3)
    r[~good] = np.interp(np.nonzero(~good)[0], xs, ys)
    return r


THETA = np.arange(FULL) * 2 * np.pi / FULL      # 0 = dorsal, + toward the right


def full_outline(segs2, centre_u, roll, delta, cy=0.0):
    """Polar radii round the full circle about the axis point (delta along, cy up the rolled frame)."""
    ru = np.array([math.cos(roll), -math.sin(roll)])
    uu = np.array([math.sin(roll), math.cos(roll)])
    c = centre_u + delta * ru + cy * uu
    return fill_periodic(polar(segs2, c, THETA + roll)), c


def asymmetry(r):
    return float(np.abs(r - r[(-np.arange(FULL)) % FULL]).sum())


def fit_symmetry(segs2, centre_u, lo=-80.0, hi=80.0):
    """The roll (degrees searched in [lo, hi]) and sideways offset making the section most mirror-symmetric (a grid,
    then a finer grid)."""
    def cost(roll, delta):
        r, _ = full_outline(segs2, centre_u, roll, delta)
        return asymmetry(r) + 0.004 * abs(roll) + 0.05 * abs(delta)

    best = min(((cost(math.radians(ph), dl), ph, dl) for ph in np.arange(lo, hi + 0.01, 4.0)
                for dl in np.round(np.arange(-0.06, 0.0601, 0.01), 4)))
    _, ph0, dl0 = best
    best = min(((cost(math.radians(ph), dl), ph, dl) for ph in np.arange(ph0 - 4, ph0 + 4.01, 1.0)
                for dl in np.round(np.arange(dl0 - 0.01, dl0 + 0.0101, 0.0025), 5)))
    return math.radians(best[1]), float(best[2])


ROLL_ONTO_APEX = True
ROLL_WINDOW = 20.0           # second pass: roll searched within this of the neighbours' median (a thin ribbon is
                             # mirror-symmetric about both its axes: the trend picks the one that continues the body)


def lowpass_round(half):
    """Even outline -> keep cosine terms <= FOURIER_KEEP."""
    full = np.r_[half, half[-2:0:-1]]
    c = np.fft.rfft(full)
    c[FOURIER_KEEP + 1:] = 0
    return np.fft.irfft(c, FULL)[:A]


def midline_single(r, window=4):
    """Midline features stay single: near the dorsal (index 0) and ventral (A-1) midlines no off-midline lobe with a
    dip between it and the midline. If the midline is the window's peak, the outline is made non-increasing away from
    it (kills ringing); otherwise the dip between the midline and the off-midline peak is filled."""
    r = r.copy()
    for idx in (np.arange(0, window + 1), np.arange(A - 1, A - 2 - window, -1)):
        w = r[idx]
        k = int(np.argmax(w))
        if k == 0:
            w = np.minimum.accumulate(w)
        else:
            w[:k] = w[k]
        r[idx] = w
    return r


def ribbon_single(r, aspect=3.0):
    """A thin ribbon (the tail's fin: tall and narrow, its radius min round the flank) keeps one valley: non-increasing
    from the dorsal tip down to the narrowest angle, non-decreasing on to the ventral tip, so the polar ringing doesn't
    pinch it into two stacked lobes."""
    k = int(np.argmin(r))
    if r.max() < aspect * r[k] or k in (0, A - 1):
        return r
    r = r.copy()
    r[:k + 1] = np.maximum.accumulate(r[:k + 1][::-1])[::-1]
    r[k:] = np.maximum.accumulate(r[k:])
    # the flank's half width (r sin theta) also rises to the narrowest angle from both tips: no notch at the edge
    th = np.radians(np.linspace(0, 180, A))
    x = r * np.sin(th)
    x[1:k + 1] = np.maximum.accumulate(x[1:k + 1])
    x[k:A - 1] = np.maximum.accumulate(x[k:A - 1][::-1])[::-1]
    r[1:A - 1] = np.maximum(r[1:A - 1], x[1:A - 1] / np.sin(th[1:A - 1]))
    return r


def measure_sections(m, S, Q, sj, frames, tail_from=N, clip=None):
    """clip (optional): per joint (dorsal, ventral) - that midline's feature (the back fin, the throat pouch) is clipped to
    the round cap through its root (clip_to_cap; the section rolled onto its apex) before the halves are averaged, so the body carries no fin or pouch there."""
    right0, up0, f = frames
    cuts = []
    for j in range(N):
        c = at(S, Q, sj[j])
        segs = body_section(m, c, f[j])
        segs2 = np.stack([(segs - c) @ right0[j], (segs - c) @ up0[j]], axis=-1)
        cen = perimeter_centroid(segs) - c if len(segs) else np.zeros(3)
        cuts.append((c, segs2, np.array([cen @ right0[j], cen @ up0[j]])))
    first = np.degrees([fit_symmetry(s2, cu)[0] for _, s2, cu in cuts])
    trend = np.array([np.median(first[max(0, j - 3):j + 4]) for j in range(N)])
    rolls, deltas, resid, halves, cys, axis_pts, empty = [], [], [], [], [], [], []
    for j in range(N):
        c, segs2, cu = cuts[j]
        empty.append(len(segs2) < 3)
        if empty[-1]:
            roll, delta = math.radians(trend[j]), 0.0
        else:
            roll, delta = fit_symmetry(segs2, cu, trend[j] - ROLL_WINDOW, trend[j] + ROLL_WINDOW)
        ru = np.array([math.cos(roll), -math.sin(roll)])
        uu = np.array([math.sin(roll), math.cos(roll)])
        # the axis point: the centroid moved onto the symmetry axis; the polar centre sits on the axis at the joint's
        # height-along-axis of the centroid (cy measured from the axis foot of the joint)
        axis_c = cu + delta * ru
        foot = axis_c - (axis_c @ uu) * uu            # the point of the axis nearest the joint (the 2D origin)
        cy = float(axis_c @ uu)
        if ROLL_ONTO_APEX and clip is not None and not empty[-1] and any(clip[j]):
            # rolled onto the feature's apex (the dorsal one first; the symmetry fit is skewed by the arm roots over the
            # shoulders), the polar centre kept
            k0 = 0 if clip[j][0] else 1
            cen = foot + cy * uu
            prof = apex_profile(segs2, cen, roll, 0.0 if k0 == 0 else math.pi)
            if prof is not None:
                roll += prof[0]
                ru = np.array([math.cos(roll), -math.sin(roll)])
                uu = np.array([math.sin(roll), math.cos(roll)])
                cy = float(cen @ uu)
                foot = cen - cy * uu
        r, cpol = full_outline(segs2, foot, roll, 0.0, cy)
        if clip is not None and not empty[-1]:
            for k, on in enumerate(clip[j]):
                if on:
                    r = clip_to_cap(r, segs2, cpol, roll, 0.0 if k == 0 else math.pi)
        rolls.append(roll)
        deltas.append(float(np.linalg.norm(foot)) * (1 if foot @ ru >= 0 else -1))
        resid.append(asymmetry(r) / FULL)
        halves.append(0.5 * (r[:A] + r[(-np.arange(A)) % FULL]))
        cys.append(cy)
        axis_pts.append(c + foot[0] * right0[j] + foot[1] * up0[j])
    halves = np.array([lowpass_round(np.nan_to_num(h, nan=0.01)) for h in halves])
    cys = np.array(cys)
    rolls, resid, deltas, axis_pts = np.array(rolls), np.array(resid), np.array(deltas), np.array(axis_pts)
    # an empty cut (nothing of the body there) takes its nearest non-empty neighbour's section
    ok = np.nonzero(~np.array(empty))[0]
    for j in np.nonzero(empty)[0]:
        k = ok[np.argmin(np.abs(ok - j))]
        halves[j], cys[j] = halves[k], cys[k]
    # the curled tail tip: the model's tail runs through its own cut planes near the end, so those sections (and their
    # roll) are contaminated. The last clean joint is the first in the tip zone whose roll jumps off the trend of the
    # five before it or whose asymmetry rises over twice the tail's median, minus one; the rest taper from it.
    last = last_clean_joint(np.degrees(rolls), resid, tail_from)
    for j in range(last + 1, N):
        k = 1 - (1 - END_SCALE) * (j - last) / (N - 1 - last)
        halves[j], cys[j] = k * halves[last], k * cys[last]
        rolls[j], deltas[j] = rolls[last], 0.0
        axis_pts[j] = at(S, Q, sj[j])
    # along the body: a 3-joint median (a stray cut - a grazed tip, an open shoulder - is outvoted by its neighbours;
    # the ends reflect), then a 3-joint weighted average (ends kept)
    hp = np.concatenate([halves[1:2], halves, halves[-2:-1]])
    cp = np.r_[cys[1], cys, cys[-2]]
    med = np.median(np.stack([hp[:-2], hp[1:-1], hp[2:]]), axis=0)
    cmed = np.median(np.stack([cp[:-2], cp[1:-1], cp[2:]]), axis=0)
    sm, cs = med.copy(), cmed.copy()
    sm[1:-1] = 0.25 * med[:-2] + 0.5 * med[1:-1] + 0.25 * med[2:]
    cs[1:-1] = 0.25 * cmed[:-2] + 0.5 * cmed[1:-1] + 0.25 * cmed[2:]
    # the tail (from the hips back) is one ribbon/fin: one valley per section, any aspect over 1.5
    sm = np.array([np.maximum(ribbon_single(midline_single(h), 1.5 if j >= tail_from else 3.0), 0.004)
                   for j, h in enumerate(sm)])
    # the two end joints sit where the cut grazes the snout / the curled tail tip: they close the chain at END_SCALE of
    # their inner neighbour instead (the head cap and the tail tip go on from them)
    sm[0], cs[0] = END_SCALE * sm[1], END_SCALE * cs[1]
    # the tapered tip: the along-body passes leave it a clean continuation, but re-impose the taper so the
    # contaminated joints can't leak back through the median/average
    for j in range(last + 1, N):
        k = 1 - (1 - END_SCALE) * (j - last) / (N - 1 - last)
        sm[j], cs[j] = k * sm[last], k * cs[last]
    return {'radii': sm, 'centreY': cs, 'roll': rolls, 'offset': deltas, 'residual': resid, 'axis': axis_pts,
            'raw': halves, 'lastClean': last}


def last_clean_joint(roll_deg, resid, tail_from, zone=TIP_ZONE, jump=ROLL_JUMP):
    """The last clean tail joint (see measure_sections). Never before tail_from + 2."""
    tail_res = np.median(resid[tail_from:])
    for j in range(max(N - zone, tail_from + 5), N):
        ref = np.median(roll_deg[j - 5:j])
        if abs(roll_deg[j] - ref) > jump or resid[j] > 2 * tail_res:
            return max(j - 1, tail_from + 2)
    return N - 2


# ================================================================ midline features: the back fin, the throat pouch
# The model's two midline protrusions become AttachedChains (Wingwalker.py) instead of body: the back fin (the narrow
# gable-roofed ridge on the back over the shoulders, ending in a steep rear edge) and the throat's hanging skin (the narrow
# keel of skin under the head and the neck). Per station along the centre line (every FEATURE_STEP of arc, the cut square to
# it, centred as the sections are): the feature's apex - the farthest point within FEATURE_APEX of the section's midline
# (the measured roll is off by up to ~30 deg over the shoulders, where the arm roots skew the symmetry fit) - and, about
# that apex, the two halves averaged; then the feature's ROOT: going down from the apex, the first point where the section
# is FEATURE_FRAC of its widest half width wide (a fin is narrow, the body is wide). The smooth body under it is a round cap
# through that root: its top (1 - sqrt(1 - FEATURE_FRAC^2)) x the widest half width above the root. The feature's height =
# apex - that top; its thickness at the root = twice the root's half width. The feature is where that height, smoothed
# along the body (FEATURE_SMOOTH), is over `threshold` inside the anatomical `window` (bone heads, or (a, b, t): t of the
# way from a's to b's; None = the snout): the run holding the tallest, joined to further runs less than `bridge` m of arc
# away. Its edge (the apex line; the two ends on the smooth top, lightly smoothed inside), in our straight stance (height
# and arc kept), resampled to `joints` points on the midline evenly spaced along the body, each written as (nearest spine joint, offset in
# its frame: x right = 0, y up, z forward), with the root's full width at each. The sections at the joints inside the run
# are then measured rolled onto the apex and with the feature cut down to the cap (clip_to_cap), so the body is the smooth
# body under it and the feature is not doubled.
FEATURE_APEX = 45.0
FEATURE_FRAC = 0.5
FEATURE_STEP = 0.01
FEATURE_SMOOTH = 0.05
FEATURE_EDGE_SIGMA = 0.015
FEATURE_WIDTH_PER_HEIGHT = 2.5   # the model's gable: ~0.2 m wide at its root where it stands ~0.09 m
FEATURE_WIDTH_MIN = 0.06       # m: the root width where the feature meets the body (its ends)
FEATURES = {
    # the back fin: the ridge over the shoulders, from the lower neck (Neck02) back; ends at its steep rear edge
    'fin': {'side': 0, 'window': ('Neck02', 'Hips'), 'threshold': 0.03, 'bridge': 0.05, 'joints': 13},
    # the throat's hanging skin: under the head and the neck, from the snout to halfway between Neck02 and Neck01 (the
    # chest's keel, from there back between the arms, is not it); one run
    'pouch': {'side': 1, 'window': (None, ('Neck02', 'Neck01', 0.5)), 'threshold': 0.03, 'bridge': 0.0, 'joints': 13},
}
_PHI_APEX = np.radians(np.arange(-FEATURE_APEX, FEATURE_APEX + 0.01, 1.0))
_PHI_HALF = np.radians(np.arange(0.0, 180.01, 2.0))


def apex_profile(segs2, c, roll, base):
    """The feature at a midline (base 0 = dorsal, pi = ventral) of a cut about c (2D, unrolled frame): (phi, apex, top,
    root x, root y, root angle) - phi the apex's angle off the midline, apex its distance from c, top the smooth cap's,
    root the point FEATURE_FRAC of the widest half width wide (x across, y toward the feature; angle from the apex). None
    when the rays hit too little."""
    ra = polar(segs2, c, roll + base + _PHI_APEX)
    if np.all(np.isnan(ra)):
        return None
    ph = float(_PHI_APEX[int(np.nanargmax(ra))])
    rp = polar(segs2, c, roll + base + ph + _PHI_HALF)
    rn = polar(segs2, c, roll + base + ph - _PHI_HALF)
    r = np.where(np.isnan(rp), rn, np.where(np.isnan(rn), rp, 0.5 * (rp + rn)))
    if np.isnan(r).sum() > len(r) // 3:
        return None
    r = fill_periodic(np.r_[r, r[-2:0:-1]])[:len(_PHI_HALF)]
    x, y = r * np.sin(_PHI_HALF), r * np.cos(_PHI_HALF)
    W = float(x.max())
    i = int(np.nonzero(x >= FEATURE_FRAC * W)[0][0])
    apex = float(r[0])
    top = float(y[i] + (1.0 - math.sqrt(1.0 - FEATURE_FRAC ** 2)) * W)
    return ph, apex, min(top, apex), float(x[i]), float(y[i]), float(_PHI_HALF[i])


def clip_to_cap(r, segs2, c, roll, base, prof=None):
    """The full outline r (THETA, about c in the frame rolled by roll) with the feature at `base` cut down to the round cap
    through its root: within the root's angle of the apex, the cap y = top - (top - root y) (x / root x)^2."""
    prof = prof or apex_profile(segs2, c, roll, base)
    if prof is None:
        return r
    ph, apex, top, xr, yr, phr = prof
    if top >= apex - 1e-6 or xr < 1e-5:
        return r
    xs = np.linspace(0.0, xr, 64)
    ys = top - (top - yr) * (xs / xr) ** 2
    ca, cr = np.arctan2(xs, ys), np.hypot(xs, ys)        # the cap's angle from the apex (0 .. phr) and radius
    r = r.copy()
    phi = (THETA - base - ph + np.pi) % (2 * np.pi) - np.pi
    near = np.abs(phi) < phr
    r[near] = np.minimum(r[near], np.interp(np.abs(phi[near]), ca, cr))
    return r


def station_cuts(m, S, Q, sj, sec, stations):
    """Per station (arc s): the body's cut in the unrolled frame about the centre-line point, the polar centre (2D), the
    roll and the centre height cy (both interpolated between the joints, as the sections were measured)."""
    T = unit(np.gradient(Q, S, axis=0))
    jf = np.interp(stations, sj, np.arange(N))
    out = []
    for s, x in zip(stations, jf):
        j0 = min(int(x), N - 2)
        t = x - j0
        roll = (1 - t) * sec['roll'][j0] + t * sec['roll'][j0 + 1]
        cy = (1 - t) * sec['centreY'][j0] + t * sec['centreY'][j0 + 1]
        q = at(S, Q, s)
        fw = -unit(at(S, T, s))
        up = square_ups(fw[None])[0]
        rt = np.cross(up, fw)
        uu = math.sin(roll) * rt + math.cos(roll) * up
        axis = (1 - t) * sec['axis'][j0] + t * sec['axis'][j0 + 1]
        cen = axis + cy * uu - q
        segs = body_section(m, q, -fw)
        segs2 = np.stack([(segs - q) @ rt, (segs - q) @ up], axis=-1) if len(segs) else np.zeros((0, 2, 2))
        out.append((segs2, np.array([cen @ rt, cen @ up]), roll, cy))
    return out


def find_runs(mask):
    runs, start = [], None
    for i, v in enumerate(mask):
        if v and start is None:
            start = i
        if not v and start is not None:
            runs.append((start, i - 1))
            start = None
    if start is not None:
        runs.append((start, len(mask) - 1))
    return runs


def measure_feature(m, B, S, Q, sj, sec, straight, spec):
    """One midline feature (FEATURES): its run along the body, its edge, its root widths and the chain points."""
    base = 0.0 if spec['side'] == 0 else math.pi
    sgn = 1.0 if spec['side'] == 0 else -1.0

    def arc_of(w):
        if w is None:
            return 0.0
        if isinstance(w, tuple):
            a, b = project_arc(S, Q, B[w[0]]['head']), project_arc(S, Q, B[w[1]]['head'])
            return a + (b - a) * w[2]
        return project_arc(S, Q, B[w]['head'])

    lo, hi = arc_of(spec['window'][0]), arc_of(spec['window'][1])
    lo, hi = max(lo, sj[0]), min(hi, sj[-1])
    st = np.arange(lo, hi + 1e-9, FEATURE_STEP)
    cuts = station_cuts(m, S, Q, sj, sec, st)
    prof = [apex_profile(s2, c, rl, base) if len(s2) else None for s2, c, rl, _ in cuts]
    apex = np.array([p[1] if p else np.nan for p in prof])
    top = np.array([p[2] if p else np.nan for p in prof])
    xr = np.array([p[3] if p else np.nan for p in prof])
    cy = np.array([cy for _, _, _, cy in cuts])
    exc = apex - top
    w = max(1, int(round(FEATURE_SMOOTH / FEATURE_STEP)) // 2)
    sm = np.full(len(exc), np.nan)
    for i in range(len(exc)):
        win = exc[max(0, i - w):i + w + 1]
        if np.any(~np.isnan(win)):
            sm[i] = np.nanmean(win)
    runs = find_runs(np.nan_to_num(sm, nan=-1.0) >= spec['threshold'])
    if not runs:
        raise RuntimeError('feature: no excess over the threshold in the window')
    peak = int(np.nanargmax(sm))
    i0, i1 = next((a, b) for a, b in runs if a <= peak <= b)
    grown = True
    while grown:
        grown = False
        for a, b in runs:
            if b < i0 and st[i0] - st[b] <= spec['bridge'] + 1e-9:
                i0, grown = a, True
            if a > i1 and st[a] - st[i1] <= spec['bridge'] + 1e-9:
                i1, grown = b, True
    s0, s1 = float(st[i0]), float(st[i1])
    # the edge's height along the up (above the centre line): the apex line, the ends on the smooth top
    def filled(v):
        good = ~np.isnan(v)
        return np.interp(np.arange(len(v)), np.nonzero(good)[0], v[good])
    hgt = filled(cy[i0:i1 + 1] + sgn * apex[i0:i1 + 1])
    k = max(1, int(3 * FEATURE_EDGE_SIGMA / FEATURE_STEP))
    g = np.exp(-0.5 * (np.arange(-k, k + 1) * FEATURE_STEP / FEATURE_EDGE_SIGMA) ** 2)
    hs = np.convolve(np.pad(hgt, k, mode='edge'), g / g.sum(), mode='valid')
    tp = filled(top[i0:i1 + 1])
    hs[0], hs[-1] = cy[i0] + sgn * tp[0], cy[i1] + sgn * tp[-1]
    wid = 2.0 * filled(xr[i0:i1 + 1])
    # our straight stance: the centre line straightened (arc and height kept), the edge up its own up
    ss = st[i0:i1 + 1]
    Ts = unit(np.gradient(straight, S, axis=0))
    fsd = -unit(at(S, Ts, ss))
    upd = unit(np.cross(fsd, np.array([1.0, 0.0, 0.0])))
    P = at(S, straight, ss) + hs[:, None] * upd
    arc = np.r_[0, np.cumsum(np.linalg.norm(np.diff(P, axis=0), axis=1))]
    # evenly spaced along the body (not along the edge: where the edge falls steeply - the fin's rear edge - edge-even joints
    # crowded over one spine segment, and the web's rings there sheared over each other in a turn)
    sp_ = np.linspace(ss[0], ss[-1], spec['joints'])
    pts = np.stack([np.interp(sp_, ss, P[:, i]) for i in range(3)], axis=1)
    # the root width, no wider than FEATURE_WIDTH_PER_HEIGHT x the feature's height there (+ FEATURE_WIDTH_MIN): toward its ends, where the
    # feature sinks into the body, the wedge narrows with it instead of lying as a wide flat plate on the body
    above = sgn * (hs - (cy[i0:i1 + 1] + sgn * tp))
    wp = np.minimum(np.interp(sp_, ss, wid), FEATURE_WIDTH_PER_HEIGHT * np.maximum(np.interp(sp_, ss, above), 0.0) + FEATURE_WIDTH_MIN)
    # each point from its nearest spine joint, in that joint's straight frame (right = +x, up, forward to the head)
    J = at(S, straight, sj)
    fj = -unit(at(S, Ts, sj))
    uj = unit(np.cross(fj, np.array([1.0, 0.0, 0.0])))
    points = []
    for p, s in zip(pts, sp_):
        j = int(np.argmin(np.abs(sj - s)))
        d = p - J[j]
        points.append([j, [0.0, round(float(d @ uj[j]), 5), round(float(d @ fj[j]), 5)]])
    pk = i0 + int(np.nanargmax(exc[i0:i1 + 1]))
    return {
        'points': points,
        'widths': [round(float(x), 5) for x in wp],
        'arc': [round(s0, 5), round(s1, 5)],
        'spineJoints': [round(float(np.interp(s0, sj, np.arange(N))), 3), round(float(np.interp(s1, sj, np.arange(N))), 3)],
        'edgeLength': round(float(arc[-1]), 5),
        'peakHeight': round(float(exc[pk]), 5),
        'peakJoint': round(float(np.interp(st[pk], sj, np.arange(N))), 3),
        'clipJoints': [int(j) for j in range(N) if s0 - 1e-9 <= sj[j] <= s1 + 1e-9],
        # the profile along the run (for checks and plots): arc, height above the smooth top, root width
        'profile': {'arc': [round(float(x), 4) for x in ss[::5]],
                    'height': [round(float(x), 4) for x in np.nan_to_num(exc[i0:i1 + 1])[::5]],
                    'width': [round(float(x), 4) for x in wid[::5]]},
    }


# ================================================================ limbs
def snap(m, p, bones, r=0.06):
    v = bone_verts(m, bones)
    near = v[np.linalg.norm(v - p, axis=1) < r]
    return near.mean(axis=0) if len(near) >= 4 else np.asarray(p, float)


def arm_tube_elbow(m, side, S_, W):
    """The elbow from the mesh: the arm tube's centre line (the arm, forearm and hand vertices near the shoulder-wrist
    chord, binned along it, centroids), then the bend = the tube point whose two-segment polyline S-E-W fits the tube
    best (least summed distance)."""
    v = bone_verts(m, [side + 'Arm', side + 'ForeArm', side + 'Hand'])
    ax = W - S_
    L = np.linalg.norm(ax)
    t = (v - S_) @ ax / L ** 2
    off = np.linalg.norm((v - S_) - np.outer(t, ax), axis=1)
    pts = []
    for a in np.arange(0.05, 0.9501, 0.05):
        sel = (np.abs(t - a) < 0.05) & (off < 0.25 * L)
        if sel.sum() >= 4:
            pts.append(v[sel].mean(axis=0))
    pts = np.array(pts)
    sm = pts.copy()
    sm[1:-1] = 0.25 * pts[:-2] + 0.5 * pts[1:-1] + 0.25 * pts[2:]

    def seg_dist(P, a, b):
        d = b - a
        u = np.clip((P - a) @ d / (d @ d), 0, 1)
        return np.linalg.norm(P - (a + np.outer(u, d)), axis=1)

    cost = [np.minimum(seg_dist(sm, S_, e), seg_dist(sm, e, W)).sum() for e in sm[1:-1]]
    return sm[1 + int(np.argmin(cost))], sm


def measure_arm(m, side):
    B = m['B']
    S_ = np.asarray(B[side + 'Arm']['head'], float)
    W = snap(m, B[side + 'Hand']['head'], [side + 'ForeArm', side + 'Hand'], r=0.05)
    E, tube = arm_tube_elbow(m, side, S_, W)
    hv = bone_verts(m, [side + 'Hand', side + 'HandIndex1'])
    low = hv[hv[:, 1] < hv[:, 1].min() + 0.01]
    Kc = low.mean(axis=0)
    Kc[1] = 0.0
    bv = bone_verts(m, [side + 'WingBlade'])
    dw = np.linalg.norm(bv - W, axis=1)
    tip = bv[int(np.argmax(dw))]
    root = bv[np.argsort(dw)[:6]].mean(axis=0)
    return {'S': S_, 'E': E, 'W': W, 'K': Kc, 'tip': tip, 'root': root, 'tube': tube}


def measure_hind(m, side):
    B = m['B']
    S_ = np.asarray(B[side + 'UpLeg']['head'], float)
    E = snap(m, B[side + 'Leg']['head'], [side + 'UpLeg', side + 'Leg'])
    A_ = snap(m, B[side + 'Foot']['head'], [side + 'Leg', side + 'Foot'])
    F_ = snap(m, B[side + 'ToeBase']['head'], [side + 'Foot', side + 'ToeBase'], r=0.05)
    tv = bone_verts(m, [side + 'ToeBase'])
    td = unit(B[side + 'ToeBase']['tail'] - B[side + 'ToeBase']['head'])
    toe = tv[int(np.argmax((tv - F_) @ td))]
    return {'S': S_, 'E': E, 'A': A_, 'F': F_, 'toe': toe}


def elbow_in_plane(S_, E, W, upper, fore):
    """The elbow at |E'-S| = upper and |W-E'| = fore, in the plane of S, E, W on E's side of the chord."""
    ax = W - S_
    L = np.linalg.norm(ax)
    a = unit(ax)
    L = min(L, (upper + fore) * 0.999)
    x = (upper ** 2 - fore ** 2 + L ** 2) / (2 * L)
    h = math.sqrt(max(upper ** 2 - x ** 2, 0.0))
    side = (E - S_) - ((E - S_) @ a) * a
    return S_ + a * x + unit(side) * h


def fold_arm_frame(W, E, joint_right):
    fwd = unit(E - W)
    up = unit(np.cross(fwd, joint_right))
    right = np.cross(up, fwd)
    return right, up, fwd


def local(p, o, fr):
    d = np.asarray(p, float) - o
    return np.array([d @ fr[0], d @ fr[1], d @ fr[2]])


def world(l, o, fr):
    return o + l[0] * fr[0] + l[1] * fr[1] + l[2] * fr[2]


def on_floor(l, clearance, up_s, f_s):
    """Local y of a joint-frame point so that it lies on the floor in our straight stance."""
    l = l.copy()
    if abs(up_s[1]) > 0.2:
        l[1] = -(clearance + l[2] * f_s[1]) / up_s[1]
    else:                                          # a near-vertical joint frame: move along its forward instead
        l[2] = -(clearance + l[1] * up_s[1]) / f_s[1]
    return l


# ================================================================ measure
def r5(x):
    return [round(float(v), 5) for v in np.ravel(x)]


def measure(export_path=EXPORT, plots=None):
    m = load(export_path)
    B = m['B']
    S, Q = centre_line(m)
    straight = straighten(S, Q)

    s_head_end = project_arc(S, Q, B['Head']['head'])
    s_neck_end = project_arc(S, Q, B['Neck01']['head'])
    s_tail = project_arc(S, Q, B['Tail01']['head'])
    sj = place_joints(S, Q, s_neck_end)

    # the model-pose frames, then the sections (and their roll)
    right0, up0, f = model_frames(S, Q, sj)
    tail_from = int(np.searchsorted(sj, s_tail))
    sec = measure_sections(m, S, Q, sj, (right0, up0, f), tail_from)
    # the back fin and the throat pouch (midline features: AttachedChains), then the sections again with them clipped
    feats = {name: measure_feature(m, B, S, Q, sj, sec, straight, spec) for name, spec in FEATURES.items()}
    clip = [[False, False] for _ in range(N)]
    for name, spec in FEATURES.items():
        for j in feats[name]['clipJoints']:
            clip[j][spec['side']] = True
    sec1 = sec
    sec = measure_sections(m, S, Q, sj, (right0, up0, f), tail_from, clip)

    def frames_of(sc):
        ru = np.cos(sc['roll'])[:, None] * right0 - np.sin(sc['roll'])[:, None] * up0
        uu = np.sin(sc['roll'])[:, None] * right0 + np.cos(sc['roll'])[:, None] * up0
        return [np.array([ru[j], uu[j], f[j]]) for j in range(N)]

    # the limbs, the eye (and the overlay's limbs) are measured in the first pass's frames: the clipped pass rolls the
    # feature joints onto the fin's apex (up to 30 deg over the shoulders), which would move the arm socket's offset
    roll = sec1['roll']
    mframes = frames_of(sec1)
    mjoints = sec1['axis']
    # the overlay's joints and frames: the clipped pass's (its sections are symmetric about them)
    rframes, rjoints = frames_of(sec), sec['axis']

    # our straight stance
    J = at(S, straight, sj)
    Ts = unit(np.gradient(straight, S, axis=0))
    fs = -unit(at(S, Ts, sj))
    ups = unit(np.cross(fs, np.array([1.0, 0.0, 0.0])))   # the straight stance has right = +x: up = fwd x right
    clearance = J[:, 1]
    seg = np.linalg.norm(np.diff(J, axis=0), axis=1)

    # bend limits by region
    bend = np.zeros(N)
    for j in range(N):
        s = sj[j]
        if s < s_head_end:
            bend[j] = BEND['head']
        elif s < s_neck_end:
            bend[j] = BEND['neck']
        elif s < s_tail:
            bend[j] = BEND['trunk']
        else:
            u = (s - s_tail) / max(sj[-1] - s_tail, 1e-6)
            bend[j] = BEND['tail0'] + (BEND['tail1'] - BEND['tail0']) * u
    rigid_head = int((sj < s_head_end).sum())

    # ---------------------------------------------------------------- hind leg (right side)
    hR = measure_hind(m, 'Right')
    hj = int(np.argmin(np.abs(sj - project_arc(S, Q, B['RightPelvis']['head']))))
    thigh = float(np.linalg.norm(hR['E'] - hR['S']))
    shin = float(np.linalg.norm(hR['A'] - hR['E']))
    meta = float(np.linalg.norm(hR['F'] - hR['A']))
    toe = float(np.linalg.norm(hR['toe'] - hR['F']))
    h_sock = local(hR['S'], mjoints[hj], mframes[hj])
    # rest points stand on the flat floor: measured in the unrolled frame (world up kept), as our straight stance has
    # no roll; the sockets ride the body, so they use the rolled (twist-removed) frame
    uframes = [np.array([right0[j], up0[j], f[j]]) for j in range(N)]
    h_rest = local(hR['F'] * [1, 0, 1], mjoints[hj], uframes[hj])
    h_rest = on_floor(h_rest, clearance[hj], ups[hj], fs[hj])

    # ---------------------------------------------------------------- arm (right side)
    aR = measure_arm(m, 'Right')
    aj = int(np.argmin(np.abs(sj - project_arc(S, Q, B['RightShoulder01']['head']))))
    up_m = float(np.linalg.norm(aR['E'] - aR['S']))
    fo_m = float(np.linalg.norm(aR['W'] - aR['E']))
    total = up_m + fo_m
    if fo_m < FORE_OVER_UPPER * up_m:
        upper = total / (1 + FORE_OVER_UPPER)
        fore = total - upper
    else:
        upper, fore = up_m, fo_m
    E2 = elbow_in_plane(aR['S'], aR['E'], aR['W'], upper, fore)
    club = float(np.linalg.norm(aR['K'] - aR['W']))
    fh = unit(mframes[aj][2] * [1, 0, 1])
    cd = aR['K'] - aR['W']
    lean = math.degrees(math.atan2(cd @ fh, -cd[1]))
    finger = float(np.linalg.norm(aR['tip'] - aR['W']))
    ffr = fold_arm_frame(aR['W'], E2, mframes[aj][0])
    fold = unit(local(aR['tip'], aR['W'], ffr))
    a_sock = local(aR['S'], mjoints[aj], mframes[aj])
    a_rest = on_floor(local(aR['K'], mjoints[aj], uframes[aj]), clearance[aj], ups[aj], fs[aj])

    # ---------------------------------------------------------------- eye (both eyes averaged, mirrored)
    eyes = sorted(m['eyes'], key=lambda e: e['name'])
    ec = np.mean([e['centre'] for e in eyes], axis=0)
    ej = int(np.argmin(np.abs(sj - project_arc(S, Q, ec))))
    ls = [local(e['centre'], mjoints[ej], mframes[ej]) for e in eyes]
    eye_off = np.array([np.mean([abs(l[0]) for l in ls]), np.mean([l[1] for l in ls]), np.mean([l[2] for l in ls])])
    eye_r = float(np.mean([e['radius'] for e in eyes]))

    # ---------------------------------------------------------------- reference (model pose, both sides)
    def mirror_local(l):
        return np.array([-l[0], l[1], l[2]])

    ref_hind, ref_arm, ref_fold = {}, {}, {}
    for side, key in (('Right', 'R'), ('Left', 'L')):
        h = hR if side == 'Right' else measure_hind(m, side)
        s0 = world(h_sock if side == 'Right' else mirror_local(h_sock), mjoints[hj], mframes[hj])
        e = s0 + thigh * unit(h['E'] - h['S'])
        a = e + shin * unit(h['A'] - h['E'])
        ft = a + meta * unit(h['F'] - h['A'])
        ref_hind[key] = [r5(to_raw(p)) for p in (s0, e, a, ft)]
        ar = aR if side == 'Right' else measure_arm(m, side)
        s0 = world(a_sock if side == 'Right' else mirror_local(a_sock), mjoints[aj], mframes[aj])
        chord = min(float(np.linalg.norm(ar['W'] - ar['S'])), (upper + fore) * 0.999)
        w = s0 + chord * unit(ar['W'] - ar['S'])
        e = elbow_in_plane(s0, s0 + (ar['E'] - ar['S']), w, upper, fore)
        k = w + club * unit(ar['K'] - ar['W'])
        ref_arm[key] = [r5(to_raw(p)) for p in (s0, e, w, k)]
        ref_fold[key] = [r5(to_raw(w)), r5(to_raw(w + finger * unit(ar['tip'] - ar['W'])))]

    sections_out = {'sectionCentreY': r5(sec['centreY']), 'sectionRadii': [r5(r) for r in sec['radii']]}
    out = {
        'joints': N, 'angles': A,
        'segmentLengths': r5(seg), 'clearance': r5(clearance), 'bendLimitDeg': r5(bend),
        'sectionCentreY': sections_out['sectionCentreY'], 'sectionRadii': sections_out['sectionRadii'],
        'headCapLength': HEAD_CAP, 'tailTipLength': TAIL_TIP, 'rigidHeadJoints': rigid_head,
        'hind': {'joint': hj, 'socket': r5([abs(h_sock[0]), h_sock[1], h_sock[2]]),
                 'thigh': round(thigh, 5), 'shin': round(shin, 5), 'metatarsus': round(meta, 5), 'toe': round(toe, 5),
                 'rest': r5([abs(h_rest[0]), h_rest[1], h_rest[2]])},
        'arm': {'joint': aj, 'socket': r5([abs(a_sock[0]), a_sock[1], a_sock[2]]),
                'upper': round(upper, 5), 'fore': round(fore, 5), 'modelLength': round(total, 5),
                'modelUpper': round(up_m, 5), 'modelFore': round(fo_m, 5),
                'club': round(club, 5), 'clubLeanDeg': round(lean, 3),
                'rest': r5([abs(a_rest[0]), a_rest[1], a_rest[2]]),
                'fingerLength': round(finger, 5), 'modelClubToFoldedTip': round(finger, 5),
                'foldDir': [float(v) for v in fold], 'thumbLength': round(club * THUMB_OF_CLUB, 5)},
        'eye': {'joint': ej, 'offset': r5(eye_off), 'radius': round(eye_r, 5)},
        'fin': feats['fin'], 'pouch': feats['pouch'],
        'centreLineProfile': centre_line_profile(m, S, Q),
        'diagnostics': {'symmetryRollDeg': r5(np.degrees(roll)), 'symmetryOffset': r5(sec['offset']),
                        'asymmetryMean': r5(sec['residual']), 'jointArc': r5(sj),
                        'bodyLength': round(float(S[-1]), 5),
                        'lastCleanTailJoint': int(sec['lastClean'])},
        'reference': {
            'note': 'raw model frame (Blender, before to_ours), model metres; frames rows = right, up, forward '
                    '(our joint axes mapped to raw); section radii and centreY in model metres (ours / modelScale)',
            'modelScale': K,
            'bones': {b: r5(np.asarray(v['head'], float)) for b, v in sorted(m['bones'].items())},
            'joints': [r5(to_raw(p)) for p in rjoints],
            'frames': [[r5(to_raw_dir(ax)) for ax in fr] for fr in rframes],
            'sections': {'sectionCentreY': r5(sec['centreY'] / K), 'sectionRadii': [r5(r / K) for r in sec['radii']]},
            'hind': ref_hind, 'arm': ref_arm, 'folded': ref_fold,
        },
    }
    # foldDir: unit to 1e-6 after the JSON round trip (rounded to 9 places, then renormalised)
    fd = np.round(fold, 9)
    out['arm']['foldDir'] = [float(v) for v in np.round(fd / np.linalg.norm(fd), 9)]

    if plots:
        draw(plots, m, S, Q, sj, sec, mjoints, mframes, J, aR, E2, hR)
    return out


def to_json_text(d):
    return json.dumps(d, indent=1, sort_keys=False) + '\n'


def reference_flat(ref, angles=A):
    """The "reference" block flattened for CreatureReferenceOverlay.Data (JsonUtility reads flat float arrays only):
    boneNames sorted with boneHeads 3 per bone, joints 3 per joint, frames 9 per joint (right, up, forward rows),
    sectionCentreY / sectionRadii (angleCount per joint), and the limbs' points 3 each per side."""
    def flat(rows):
        out = []
        for r in rows:
            out.extend(flat(r) if isinstance(r, (list, tuple)) else [r])
        return out
    names = sorted(ref['bones'])
    return {
        'modelScale': ref['modelScale'], 'angleCount': angles,
        'boneNames': names, 'boneHeads': flat(ref['bones'][b] for b in names),
        'joints': flat(ref['joints']), 'frames': flat(ref['frames']),
        'sectionCentreY': flat(ref['sections']['sectionCentreY']),
        'sectionRadii': flat(ref['sections']['sectionRadii']),
        'hindL': flat(ref['hind']['L']), 'hindR': flat(ref['hind']['R']),
        'armL': flat(ref['arm']['L']), 'armR': flat(ref['arm']['R']),
        'foldedL': flat(ref['folded']['L']), 'foldedR': flat(ref['folded']['R']),
    }


def reference_json_text(d):
    """The overlay file's text: compact, no trailing newline (as committed)."""
    return json.dumps(reference_flat(d['reference'], d['angles']), separators=(',', ':'))


# ================================================================ sanity plots (optional)
def draw(folder, m, S, Q, sj, sec, mjoints, mframes, J, aR, E2, hR):
    import matplotlib
    matplotlib.use('Agg')
    import matplotlib.pyplot as plt
    os.makedirs(folder, exist_ok=True)
    V = m['V']
    fig, ax = plt.subplots(1, 3, figsize=(18, 6))
    ax[0].scatter(V[:, 0], V[:, 2], s=0.3, c='0.7')
    ax[0].plot(Q[:, 0], Q[:, 2], 'r-')
    ax[0].plot(mjoints[:, 0], mjoints[:, 2], 'k.')
    for p in (aR['S'], E2, aR['W'], aR['K']):
        ax[0].plot(p[0], p[2], 'bo')
    ax[0].plot(aR['tube'][:, 0], aR['tube'][:, 2], 'c-')
    ax[0].plot([aR['W'][0], aR['tip'][0]], [aR['W'][2], aR['tip'][2]], 'g-')
    ax[0].set_aspect('equal'); ax[0].set_title('model top (x, z)')
    ax[1].scatter(V[:, 2], V[:, 1], s=0.3, c='0.7')
    ax[1].plot(Q[:, 2], Q[:, 1], 'r-')
    ax[1].plot([aR['S'][2], E2[2], aR['W'][2], aR['K'][2]], [aR['S'][1], E2[1], aR['W'][1], aR['K'][1]], 'bo-')
    ax[1].plot([aR['E'][2]], [aR['E'][1]], 'mx')
    ax[1].plot([hR['S'][2], hR['E'][2], hR['A'][2], hR['F'][2], hR['toe'][2]],
               [hR['S'][1], hR['E'][1], hR['A'][1], hR['F'][1], hR['toe'][1]], 'go-')
    ax[1].set_aspect('equal'); ax[1].set_title('model side (z, y)')
    ax[2].plot(J[:, 2], J[:, 1], 'k.-')
    th = np.radians(np.linspace(0, 180, A))
    for j in range(N):
        r = sec['radii'][j]
        up = np.array([0, 1.0]) if j == 0 else None
        ax[2].plot(J[j, 2] + 0 * th, J[j, 1] + sec['centreY'][j] + r * np.cos(th), 'b-', lw=0.4)
    ax[2].set_aspect('equal'); ax[2].set_title('our straight stance (z, y) + dorsal/ventral extents')
    fig.savefig(os.path.join(folder, 'overview.png'), dpi=110)
    plt.close(fig)

    cols = 11
    rows = int(math.ceil(N / cols))
    fig, axs = plt.subplots(rows, cols, figsize=(cols * 2.2, rows * 2.4))
    for j in range(N):
        a = axs.flat[j]
        r_raw, r = sec['raw'][j], sec['radii'][j]
        th = np.radians(np.linspace(0, 180, A))
        for rr, st in ((r_raw, 'c-'), (r, 'k-')):
            x, y = rr * np.sin(th), rr * np.cos(th) + sec['centreY'][j]
            a.plot(np.r_[x, -x[::-1]], np.r_[y, y[::-1]], st, lw=0.8)
        # the model's own cut, in the rolled frame
        segs = body_section(m, mjoints[j] - 0, mframes[j][2])
        fr = mframes[j]
        for sgm in segs:
            d = sgm - mjoints[j]
            a.plot(d @ fr[0], d @ fr[1], 'r-', lw=0.5)
        a.set_aspect('equal'); a.set_title('%d roll %.0f' % (j, math.degrees(sec['roll'][j])), fontsize=7)
        a.tick_params(labelsize=5)
    for k in range(N, rows * cols):
        axs.flat[k].axis('off')
    fig.tight_layout()
    fig.savefig(os.path.join(folder, 'sections.png'), dpi=100)
    plt.close(fig)


def summary(d):
    a, h = d['arm'], d['hind']
    dg = d['diagnostics']
    roll = np.abs(dg['symmetryRollDeg'])
    off = np.abs(dg['symmetryOffset'])
    sl = d['segmentLengths']
    return '\n'.join([
        'WingwalkerMeasure: %d joints x %d angles, body %.3f m, spacing %.4f..%.4f (ratio %.2f), rigid head %d' % (
            d['joints'], d['angles'], dg['bodyLength'], min(sl), max(sl), max(sl) / min(sl), d['rigidHeadJoints']),
        'clearance: snout %.3f, arm joint %d %.3f, hind joint %d %.3f, tail tip %.3f' % (
            d['clearance'][0], a['joint'], d['clearance'][a['joint']], h['joint'], d['clearance'][h['joint']],
            d['clearance'][-1]),
        'arm: model upper %.3f fore %.3f (total %.3f) -> upper %.3f fore %.3f; club %.3f lean %.1f deg; thumb %.3f' % (
            a['modelUpper'], a['modelFore'], a['modelLength'], a['upper'], a['fore'], a['club'], a['clubLeanDeg'],
            a['thumbLength']),
        'fingers: length %.3f (club to folded tip), foldDir %s' % (a['fingerLength'], [round(v, 3) for v in a['foldDir']]),
        'hind: thigh %.3f shin %.3f metatarsus %.3f toe %.3f; socket %s rest %s' % (
            h['thigh'], h['shin'], h['metatarsus'], h['toe'], h['socket'], h['rest']),
        'symmetry: largest roll correction %.1f deg (joint %d), largest sideways offset %.4f m (joint %d), '
        'mean asymmetry %.4f m' % (roll.max(), int(roll.argmax()), off.max(), int(off.argmax()),
                                   float(np.mean(dg['asymmetryMean']))),
    ] + ['%s: spine joints %.2f..%.2f (arc %.3f..%.3f), edge %.3f m, %d chain joints, peak %.3f over the smooth body at '
         'joint %.2f; sections clipped at %s' % (k, d[k]['spineJoints'][0], d[k]['spineJoints'][1], d[k]['arc'][0],
                                                d[k]['arc'][1], d[k]['edgeLength'], len(d[k]['points']),
                                                d[k]['peakHeight'], d[k]['peakJoint'], d[k]['clipJoints'])
         for k in FEATURES])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--export', default=EXPORT)
    ap.add_argument('--out', default=OUT)
    ap.add_argument('--plots', default=None)
    ap.add_argument('--reference-out', default=None,
                    help='also write the flat-array reference JSON for CreatureReferenceOverlay to this path')
    args = ap.parse_args()
    d = measure(args.export, args.plots)
    with open(args.out, 'w', newline='\n') as f:
        f.write(to_json_text(d))
    print(summary(d))
    print('wrote', args.out)
    if args.reference_out:
        with open(args.reference_out, 'w', newline='\n') as f:
            f.write(reference_json_text(d))
        print('wrote', args.reference_out)


if __name__ == '__main__':
    main()
