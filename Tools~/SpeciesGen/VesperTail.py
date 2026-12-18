#!/usr/bin/env python3
"""VesperTail: the WingWalker's axial clean-up for VesperModelSkin.py (tail, neck, chest), applied in the symmetric pose (our
skeleton standing, the spine straight in the midplane) BEFORE the mesh is cut at the midplane and its right half mirrored.

    clean_tail(PP, bones4, w4, P, n, F)

PP: (nv, 3) every model vertex as posed in the symmetric pose (modified in place - the bake carries each vertex back to the
bind by the inverse of its own bone blend, so whatever shape PP holds here is what the creature has in that pose); bones4 /
w4: each vertex's four bones and weights (spine bones are 0..n-1, head first, the tail's end at n-1; w4 is changed in place
only for the chest's midline vertices, see symmetric_keel_weights); P: (bones, 4, 4) the symmetric pose's bone matrices
(P[:n, :3, 3] the spine joints); F: (nt, 3) the triangles (read only).

The model stands twisted and shifted about our spine: its midline features (the tail ribbon and end fin, the throat flap,
the chest keel) do not lie in our midplane, so the cut slices them off-centre and the mirror doubles or notches them. Each
step below moves the axial vertices (all weight on spine bones) so those features stand in the midplane before the cut.
"""
import numpy as np

import VesperStance as VS


def unit(v):
    return v / max(1e-12, np.linalg.norm(v))


TAIL_UPRIGHT_FROM = VS.HIPS + 2   # (symmetric) from this spine joint back the tail's slices are turned upright
TAIL_UPRIGHT_FADE = 0.3            # metres of arc over which the turn fades in
MID_FROM = 1                       # the midline is re-centred from this spine joint back
MID_FADE = 0.12                    # metres of arc over which the re-centring fades in behind the head
HEAD_KEEP = (0.7, 0.98)            # a vertex's weight on the skull (joints 0..1) from which the re-centring fades out, and
                                   # at which it is gone: the skull stays as it is, the throat flap under it is moved whole
MID_REACH = 0.3                    # metres: a section's pieces further than this from the spine belong to another part
MID_BAND = 0.012                   # a vertex above or below its section's every crossing takes the section's points this
                                   # close to its height instead (the top ridge, the flap's lowest edge)
MID_SMOOTH = 2                     # neighbour-averaging passes over the centre field (no steps between neighbours)
MID_MAX = 0.08                     # a centre further off than this is a measuring fault, not the model's lean
RIBBON_SNAP = 0.004                # (tail) a re-centred vertex this close to the midplane is put on it: the ribbon's
                                   # edges become centre vertices, so the cut does not notch them
KEEL_JOINTS = (6, 13)              # the chest's keel: the spine joints it spans (the arms sit at VS.ARM_JOINT)
KEEL_HALF = 0.08                   # ... and how far either side of the midline its vertices lie
ARMS = ((48, 51), (49, 52), (50, 53))   # left / right arm bones (VesperModelSkin's ranges: arm.L, arm.R)


def clean_tail(PP, bones4, w4, P, n, F):
    keel = symmetric_keel_weights(PP, bones4, w4, P, n)
    untwist_tail(PP, bones4, w4, P, n)
    centre_midline(PP, bones4, w4, P, n, F, keel)


def spine_frame(P, n):
    J = P[:n, :3, 3]
    seg = np.linalg.norm(np.diff(J, axis=0), axis=1)
    return J, seg, np.concatenate([[0.0], np.cumsum(seg)])


def project(PP, J, seg, S):
    """Each point's nearest place on the spine's polyline (past the tail's end the last segment runs on, so the end fin
    gets its own arc instead of all of it piling onto the last joint): arc s, foot q, and the frame tangent / up / right
    (up the world's up made square to the tangent)."""
    A, AB = J[:-1], np.diff(J, axis=0)
    L2 = np.maximum(1e-12, (AB * AB).sum(axis=1))
    t = np.einsum('ikd,kd->ik', PP[:, None, :] - A[None], AB) / L2
    hi = np.ones(len(AB)); hi[-1] = np.inf
    t = np.clip(t, 0.0, hi)
    Q = A[None] + AB[None] * t[..., None]
    k = ((PP[:, None, :] - Q) ** 2).sum(axis=2).argmin(axis=1)
    r = np.arange(len(PP))
    q, tk = Q[r, k], t[r, k]
    tg = AB[k] / np.sqrt(L2[k])[:, None]
    up = np.array([0.0, 1.0, 0.0])[None] - tg * tg[:, 1:2]
    up /= np.linalg.norm(up, axis=1)[:, None]
    rt = np.cross(up, tg)
    return S[k] + tk * seg[k], q, tg, up, rt


def axial(bones4, w4, n):
    """Vertices with all their weight on spine bones (the only ones moved here; the limbs and wings are left alone)."""
    return np.all((bones4 < n) | (w4 <= 0), axis=1)


def symmetric_keel_weights(PP, bones4, w4, P, n):
    """(chest) The keel's vertices carry some of the model's arm paint, more on its left arm than its right: the bake
    then counts a right-of-midline keel vertex as left-side geometry and drops it, which shaves the keel off. A vertex
    near the midline in the keel's span whose only non-spine weight is on the arms gets its arm weight split evenly
    between the two arms (same total, so it still follows the shoulders; in the symmetric pose the arms are mirrors, so
    its place there does not change) - it is then kept or dropped by where it is, like any spine vertex."""
    J, seg, S = spine_frame(P, n)
    s, q, tg, up, rt = project(PP, J, seg, S)
    ox = ((PP - q) * rt).sum(axis=1)
    s0, s1 = S[KEEL_JOINTS[0]], S[KEEL_JOINTS[1]]
    mirror = {}
    for a, b in ARMS:
        mirror[a], mirror[b] = b, a
    changed = []
    for i in range(len(PP)):
        if not (s0 <= s[i] <= s1 and abs(ox[i]) <= KEEL_HALF):
            continue
        bs = [(int(bones4[i, k]), float(w4[i, k])) for k in range(4) if w4[i, k] > 0]
        arm = [(b, w) for b, w in bs if b >= n]
        if not arm or any(b not in mirror for b, _ in arm) or sum(w for _, w in arm) >= 0.5:
            continue
        acc = {}
        for b, w in bs:
            if b in mirror:
                acc[b] = acc.get(b, 0.0) + 0.5 * w
                acc[mirror[b]] = acc.get(mirror[b], 0.0) + 0.5 * w
            else:
                acc[b] = acc.get(b, 0.0) + w
        top = sorted(acc.items(), key=lambda x: -x[1])[:4]
        # keep the arm pairs whole: a pair cut by the four-bone limit would tip the vertex to one side again
        if any(b in mirror and mirror[b] not in dict(top) for b, _ in top):
            top = [(b, w) for b, w in top if not (b in mirror and mirror[b] not in dict(top))]
        tot = sum(w for _, w in top)
        for k in range(4):
            if k < len(top):
                bones4[i, k], w4[i, k] = top[k][0], top[k][1] / tot
            else:
                bones4[i, k], w4[i, k] = top[0][0], 0.0
        changed.append(i)
    print('VesperModelSkin: keel vertices with their arm weight split evenly: %d' % len(changed))
    return changed


def untwist_tail(PP, bones4, w4, P, n):
    """(symmetric) The model's tail is a ribbon twisted about its spine in the stance (its end fin most): mirrored as it is,
    a tilted ribbon becomes a V. In the symmetric pose each slice of the tail (vertices on spine joints >= TAIL_UPRIGHT_FROM
    only) is turned about the spine until its long axis stands upright (the angle measured per 6 cm slice, smoothed,
    faded in over TAIL_UPRIGHT_FADE)."""
    J, seg, S = spine_frame(P, n)
    ax_ = axial(bones4, w4, n)
    lo = np.array([min(int(bones4[i, k]) for k in range(4) if w4[i, k] > 0) for i in range(len(PP))])
    idx = np.where(ax_ & (lo >= TAIL_UPRIGHT_FROM))[0]
    if not len(idx):
        return
    s, q, tg, up, rt = project(PP[idx], J, seg, S)
    o = PP[idx] - q
    ox, oy = (o * rt).sum(axis=1), (o * up).sum(axis=1)
    s0 = S[TAIL_UPRIGHT_FROM]
    width = 0.06
    edges = np.arange(s.min(), s.max() + width, width)
    mids, ang = [], []
    for b in range(len(edges) - 1):
        sel = (edges[b] <= s) & (s < edges[b + 1])
        if sel.sum() < 4:
            continue
        X = np.stack([ox[sel], oy[sel]], axis=1); X -= X.mean(axis=0)
        ev, evec = np.linalg.eigh(X.T @ X)
        ax2 = evec[:, 1]                       # the long axis (x right, y up)
        phi = np.arctan2(ax2[0], ax2[1])       # from up toward right
        if phi > np.pi / 2: phi -= np.pi
        if phi <= -np.pi / 2: phi += np.pi
        mids.append(0.5 * (edges[b] + edges[b + 1])); ang.append(phi)
    if not mids:
        return
    ang = np.unwrap(np.array(ang) * 2) / 2
    ang = np.convolve(np.pad(ang, 1, mode='edge'), [0.25, 0.5, 0.25], mode='valid')
    print('VesperModelSkin: tail twist (deg) along the tail:', [int(round(np.degrees(a_))) for a_ in ang])
    phi = np.interp(s, mids, ang) * np.clip((s - s0) / TAIL_UPRIGHT_FADE, 0.0, 1.0)
    c, sn = np.cos(phi), np.sin(phi)
    # turn by -phi: the long axis (sin phi, cos phi) onto (0, 1)
    nx, ny = c * ox - sn * oy, sn * ox + c * oy
    PP[idx] += rt * (nx - ox)[:, None] + up * (ny - oy)[:, None]


def section_centre(T, p, q, tg, up, rt):
    """The sideways centre of the body's section through p (the plane through p square to the spine's tangent) at p's
    height: the midpoint of the section's leftmost and rightmost crossing of the level line through p, measured from
    the spine (q, rt, up). The section is cut from the triangles T (nt, 3, 3)."""
    d = (T - p) @ tg
    pos = d > 0
    cut = pos.any(axis=1) & ~pos.all(axis=1)          # the triangles the plane crosses: two of their edges each
    T, d, pos = T[cut], d[cut], pos[cut]
    if not len(T):
        return 0.0
    ends = []
    for a, b in ((0, 1), (1, 2), (2, 0)):
        m = pos[:, a] != pos[:, b]
        t = np.where(m, d[:, a] / np.where(m, d[:, a] - d[:, b], 1.0), 0.0)
        ends.append((m, T[:, a] + (T[:, b] - T[:, a]) * t[:, None]))
    # each crossed triangle's segment: its first and last crossed edge
    first = np.where(ends[0][0][:, None], ends[0][1], ends[1][1])
    last = np.where(ends[2][0][:, None], ends[2][1], ends[1][1])
    A, B = first - q, last - q
    near = (np.linalg.norm(A, axis=1) <= MID_REACH) & (np.linalg.norm(B, axis=1) <= MID_REACH)
    A, B = A[near], B[near]
    if not len(A):
        return 0.0
    x0, x1, ya, yb = A @ rt, B @ rt, A @ up, B @ up
    x, y = np.concatenate([x0, x1]), np.concatenate([ya, yb])
    y0 = (p - q) @ up
    # the level line's crossings of the segments
    m = (ya - y0) * (yb - y0) <= 0
    if m.any():
        t = np.where(np.abs(yb - ya) > 1e-9, (y0 - ya) / np.where(np.abs(yb - ya) > 1e-9, yb - ya, 1.0), 0.0)
        xs = (x0 + (x1 - x0) * t)[m]
    else:
        xs = x[np.abs(y - y0) <= MID_BAND]
        if not len(xs):
            xs = x[np.abs(y - y0) <= np.abs(y - y0).min() + 1e-6]
    return 0.5 * (xs.min() + xs.max())


def centre_midline(PP, bones4, w4, P, n, F, keel=()):
    """(symmetric) Every axial vertex from MID_FROM back is moved sideways by its section's centre at its own height
    (section_centre). A slice of the neck
    whose throat flap hangs right of the spine, a tail ribbon lying beside it, a cupped end fin - each comes onto the
    midplane at every height, keeping its own width and outline. The centre field is smoothed over the mesh's neighbours
    so neighbouring vertices move alike; the skull's weight fades it out (HEAD_KEEP), the limbs' vertices never move."""
    J, seg, S = spine_frame(P, n)
    ax_ = axial(bones4, w4, n)
    ax_[list(keel)] = True      # the keel's vertices move with the spine's round them (their arm weight is even now)
    s, q, tg, up, rt = project(PP, J, seg, S)
    ox = ((PP - q) * rt).sum(axis=1)
    head = np.where(bones4 <= 1, w4, 0.0).sum(axis=1)
    fade = np.clip((s - S[MID_FROM]) / MID_FADE, 0.0, 1.0) * np.clip((HEAD_KEEP[1] - head) / (HEAD_KEEP[1] - HEAD_KEEP[0]), 0.0, 1.0)
    live = np.where(ax_ & (fade > 0))[0]
    if not len(live):
        return
    # the measure: the body's own triangles only (mostly spine weight; a limb next to the body would pull the centre
    # toward its side)
    sw = np.where(bones4 < n, w4, 0.0).sum(axis=1)
    T = PP[F[(sw[F] >= 0.5).all(axis=1)]]
    c = np.zeros(len(PP))
    for i in live:
        c[i] = np.clip(section_centre(T, PP[i], q[i], tg[i], up[i], rt[i]), -MID_MAX, MID_MAX)
    # smoothed over the triangles' edges among the live vertices (the others hold 0 and are not averaged in)
    on = np.zeros(len(PP), bool); on[live] = True
    E = np.concatenate([F[:, [0, 1]], F[:, [1, 2]], F[:, [2, 0]]])
    E = E[on[E[:, 0]] & on[E[:, 1]]]
    E = np.concatenate([E, E[:, ::-1]])
    deg = np.bincount(E[:, 0], minlength=len(PP)).astype(float)
    for _ in range(MID_SMOOTH):
        acc = np.bincount(E[:, 0], weights=c[E[:, 1]], minlength=len(PP))
        c = np.where(on & (deg > 0), 0.5 * c + 0.5 * acc / np.maximum(1.0, deg), c)
    shift = c * fade
    nx = ox - shift
    # the tail ribbon's edges onto the midplane (see RIBBON_SNAP)
    tail = on & (s >= S[TAIL_UPRIGHT_FROM])
    nx = np.where(tail & (np.abs(nx) < RIBBON_SNAP), 0.0, nx)
    PP[live] += rt[live] * (nx - ox)[live][:, None]
    big = np.abs(shift[live])
    print('VesperModelSkin: midline re-centred: %d vertices, shift mean %.3f max %.3f m' % (len(live), big.mean(), big.max()))
