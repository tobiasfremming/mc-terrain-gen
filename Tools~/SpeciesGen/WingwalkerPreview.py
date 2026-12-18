"""The Wingwalker Skeleton Editor's preview (Wingwalker.preview.json): the FINAL rest data exactly as Wingwalker.py writes
it into Config/Creatures/Wingwalker.asset, after every post-process (the front crouch, the neck drop, the head levelling,
the section resampling / facets / ridges, the tail scaling, the pouch's joint shift and axial rescale, the shoulder
socket, the arm pole override), laid out the way the creature stands in game: spawnPos is CreatureSim's spawn (CreatureRestPose.Sim:
flat ground, facing +Z, scale 1; spine joint i at (0, clearance[i], -ArcToJoint(i))), pos the body after the sim's first
tick re-lays that chain from the head back with each segment its own length between the clearances (what the user sees;
the editor draws the sim's own standing pose and uses these for the mapping); a frame's forward runs along joint i -> i-1
(joint 0: +Z) with up = world up made perpendicular to it (CreatureSim.UpdateFrames), a chain point at its joint plus its
offset turned by the frame the AttachedChain runtime carries it with (PointRotation: the two joints around it blended by
a smoothstep over the offset along the body).

Coordinates: scale 1 metres, x right, y up, z forward; the origin on the ground under the body's middle - z = arcOrigin
- (the arc from the snout tip), so the snout tip is at z = arcOrigin whatever the spine overrides do (they keep the tips).
The sim's spawn layout (joint 0 at its position) = preview - (0, 0, spawnOffsetZ).

Per editable item it also records what the editor needs to turn a drag in this space back into an override value in the
measurement's terms (WingwalkerOverrides.py): a spine joint's override is its arc (= arcOrigin - z); a chain point's is
(joint, height, along) in the final terms, riding its joint (drag_to_chain below; the C# twin is WingwalkerPreview.DragToChain in
Editor/WingwalkerSkeletonEditor.cs). Written by Wingwalker.py on every run: write(generator_module, path).
"""
import json
import math

VERSION = 1


def _v(x):
    return [round(float(c), 6) for c in x]


def smooth(f):
    f = min(1.0, max(0.0, f))
    return f * f * (3.0 - 2.0 * f)


def layout(seg, clear, head_cap, tail_tip):
    """Spine joint positions (preview space), per-joint pitch (rad, of the frame's forward above the horizontal), arcs
    from the snout tip, arcOrigin and spawnOffsetZ."""
    n = len(clear)
    acc = [0.0]
    for L in seg:
        acc.append(acc[-1] + float(L))
    length = float(head_cap) + acc[-1] + float(tail_tip)
    origin = 0.5 * length
    off = origin - float(head_cap)
    # the body as it stands once the sim runs (its first tick re-lays the spawned chain from the head back, each segment its
    # own length between the two joints' clearances - CreatureSim.RestRun's run, a quarter of the length at the least):
    # the spawn lays it out with the ARC as the ground run, so a sloped neck or tail sits further back there than in game
    spawn = [(0.0, float(clear[j]), off - acc[j]) for j in range(n)]
    pos = [(0.0, float(clear[0]), off)]
    for j in range(1, n):
        L, dy = float(seg[j - 1]), float(clear[j]) - float(clear[j - 1])
        pos.append((0.0, float(clear[j]), pos[-1][2] - math.sqrt(max(L * L - dy * dy, 0.0625 * L * L))))
    pitch = [0.0]
    for j in range(1, n):
        dy, dz = pos[j - 1][1] - pos[j][1], pos[j - 1][2] - pos[j][2]
        pitch.append(math.atan2(dy, dz))
    arcs = [float(head_cap) + a for a in acc]
    return pos, pitch, arcs, origin, off, spawn


def frame(p):
    """(right, up, forward) of a frame pitched p up (CreatureSim.Basis(f, u) for f in the midline plane)."""
    return (1.0, 0.0, 0.0), (0.0, math.cos(p), -math.sin(p)), (0.0, math.sin(p), math.cos(p))


def turn(p, o):
    r, u, f = frame(p)
    return tuple(o[0] * r[i] + o[1] * u[i] + o[2] * f[i] for i in range(3))


def unturn(p, v):
    r, u, f = frame(p)
    return tuple(sum(v[i] * b[i] for i in range(3)) for b in (r, u, f))


def point_pitch(pitch, seg, j, oz, end):
    """The pitch the AttachedChain runtime carries a point with (PointRotation: segJ / segF; an end point rides its own
    joint): the slerp of two pitch-only frames is the lerp of their pitches."""
    n = len(pitch)
    if end:
        oz = 0.0
    if oz > 0 and j > 0:
        a, f = j - 1, min(1.0, max(0.0, 1.0 - oz / max(1e-5, float(seg[j - 1]))))
    elif oz < 0 and j < n - 1:
        a, f = j, min(1.0, max(0.0, -oz / max(1e-5, float(seg[j]))))
    else:
        a = min(j, n - 2)
        f = 0.0 if j == a else 1.0
    f = smooth(f)
    return pitch[a] + (pitch[a + 1] - pitch[a]) * f


def section_edge(radii, cy, up):
    """The section's top (up) or bottom point height in its joint frame."""
    return cy + radii[0] if up else cy - radii[-1]


def _chain(name, data, pos, pitch, arcs, seg, radii, cy, shift, pre):
    """One AttachedChain's preview: its final points (the asset's restPoints), each with its world position, its carried
    frame's pitch and its mapping back to the override: root (the measured / overridden joint before the shift), and the
    chain's axial rescale about its first point (anchorArc, axialScale: 1 and unused without a shift)."""
    pts = [(int(p['joint']), tuple(float(c) for c in p['offset'].v)) for p in data['restPoints']]
    n = len(pts)
    finals = [arcs[j] - o[2] for j, o in pts]
    a0 = finals[0]
    k = 1.0
    if shift:
        # moved arcs (before the rescale) from the pre-shift points: the moved point keeps its offset on joint + shift
        moved = [arcs[j + shift] - o[2] for j, o in pre]
        best = max(range(n), key=lambda i: abs(moved[i] - a0))
        if abs(moved[best] - a0) > 1e-6:
            k = (finals[best] - a0) / (moved[best] - a0)
    out = []
    for i, (j, o) in enumerate(pts):
        p = point_pitch(pitch, seg, j, o[2], i == 0 or i == n - 1)
        w = turn(p, o)
        P = tuple(pos[j][c] + w[c] for c in range(3))
        r = j - shift
        rp = turn(pitch[j], (0.0, section_edge(radii[j], cy[j], name == 'fin'), 0.0))
        out.append({'joint': j, 'root': r, 'offset': _v(o), 'pos': _v(P), 'pitch': round(p, 8),
                    'rootPos': _v(tuple(pos[j][c] + rp[c] for c in range(3)))})
    return {'shift': shift, 'anchorArc': round(a0, 8), 'axialScale': round(k, 8), 'points': out}


def build(g):
    """The preview dict from the generator module `g` (after it built its species g.sp)."""
    sp = g.sp
    body = sp.part('body').data
    seg = [float(x) for x in body['segmentLengths']]
    clear = [float(x) for x in body['clearance']]
    head_cap, tail_tip = float(body['headCapLength']), float(body['tailTipLength'])
    n, A = int(body['jointCount']), int(body['sectionAngles'])
    rad = [float(x) for x in body['sectionRadii']]
    radii = [rad[j * A:(j + 1) * A] for j in range(n)]
    cy = [float(x) for x in body['sectionCentreY']]
    pos, pitch, arcs, origin, off, spawn = layout(seg, clear, head_cap, tail_tip)
    shift = int(g.POUCH_JOINT_SHIFT)
    pre_pouch = [(int(j), tuple(float(c) for c in o)) for j, o in g.M['pouch']['points']]
    out = {
        'version': VERSION, 'species': sp.name, 'scale': float(g.SCALE), 'joints': n, 'angles': A,
        'arcOrigin': round(origin, 8), 'spawnOffsetZ': round(off, 8),
        'headCapLength': head_cap, 'tailTipLength': tail_tip,
        'spine': {
            'spawnPos': [_v(p) for p in spawn], 'pos': [_v(p) for p in pos], 'pitch': [round(p, 8) for p in pitch], 'arc': [round(a, 8) for a in arcs],
            'segmentLengths': seg, 'sectionCentreY': cy, 'sectionRadii': radii,
            # the editor's up / down nudge already in clearance (spineHeight overrides): a drag adds its change to this
            'lift': [round(float(((getattr(g, '_OV', None) or {}).get('spineHeight') or {}).get(str(j), 0.0)), 6) for j in range(n)],
            # per joint: the most its two segments may bend against each other (deg; the chain drag holds to it)
            'bendLimitDeg': [float(x) for x in body['bendLimitDeg']],
            # the head's rigid joints (0..n-1): the chain drag moves them as one body
            'rigidHeadJoints': int(body.get('rigidHeadJoints', 0)),
        },
        'chains': {
            'fin': _chain('fin', sp.part('fin').data, pos, pitch, arcs, seg, radii, cy, 0, None),
            'pouch': _chain('pouch', sp.part('pouch').data, pos, pitch, arcs, seg, radii, cy, shift, pre_pouch),
        },
    }
    # (2026-10-30) the keel bone under the chest, when the generator builds one (Wingwalker.py KEEL_BONE)
    if any(p.id == 'keel' for p in sp.parts):
        out['chains']['keel'] = _chain('keel', sp.part('keel').data, pos, pitch, arcs, seg, radii, cy, 0, None)
    for key, pid, extra in (('arm', 'arm.R', {'upper': g.ARM_UPPER, 'forearm': g.ARM_FOREARM,
                                               'poleTuned': _v(g.ARM_POLE_TUNED), 'restAsked': _v(g.ARM_REST),
                                               'clubHeight': g.CLUB_HEIGHT, 'clubLeanDeg': g.CLUB_LEAN,
                                               'clubOutward': g.CLUB_OUTWARD,
                                               # the share of its reach the arm stands at, the gait's share for it
                                               'reachShare': g.ARM_REACH_SHARE, 'gaitShare': g.ARM_GAIT_REACH}),
                            ('hind', 'hind.R', {'thigh': g.HIND_THIGH, 'shin': g.HIND_SHIN, 'hock': g.HIND_HOCK,
                                                'restAsked': _v(g.HIND_REST),
                                                'reachShare': g.HIND_REACH_SHARE, 'gaitShare': g.HIND_GAIT_REACH,
                                                'hockRollDeg': float(sp.part('hind.R').data['hockRollDeg']),
                                                'hockLeanDeg': float(sp.part('hind.R').data['hockLeanDeg'])})):
        d = sp.part(pid).data
        j, sock = int(d['at']['joint']), tuple(float(c) for c in d['at']['offset'].v)
        sides = {}
        for tag, sd in (('L', -1), ('R', 1)):
            w = turn(pitch[j], (sd * sock[0], sock[1], sock[2]))
            sides[tag] = _v(tuple(pos[j][c] + w[c] for c in range(3)))
        out[key] = dict({'joint': j, 'socket': _v(sock), 'socketPos': sides, 'pole': _v(d['pole'].v),
                         'rest': _v(d['restOffset'].v)}, **extra)
    return out


def write(g, path):
    with open(path, 'w', encoding='utf-8', newline='\n') as fh:
        json.dump(build(g), fh, indent=1)
        fh.write('\n')
    return path


# ---------------------------------------------------------------- a drag in preview space -> an override value
def drag_to_spine(pv, j, y, z):
    """Spine joint j dragged to (y, z) on the midline: its override arc - the drag's part along the joint's own forward
    (toward the head) taken off its arc. Exact for a straight run; the editor re-runs the generator and repeats it from the
    new preview while the joint is off by > 0.5 mm along the body."""
    p = pv['spine']['pitch'][j]
    P = pv['spine']['pos'][j]
    return pv['spine']['arc'][j] - ((y - P[1]) * math.sin(p) + (z - P[2]) * math.cos(p))


def drag_to_chain(pv, chain, k, y, z, root=None):
    """Chain `chain` point k dragged to (y, z) on the midline (preview space), carried by spine joint `root` before the
    pouch's shift (None = its present one): its override entry {'joint', 'height', 'along'} in the FINAL terms
    (WingwalkerOverrides.place: the point on final joint root + shift at that offset in its frame - it rides the joint).
    Exact in one pass (no rescale applies to it); the C# twin is WingwalkerPreview.DragToChain."""
    c = pv['chains'][chain]
    sp = pv['spine']
    pt = c['points'][k]
    shift = c['shift']
    r = pt['root'] if root is None else int(root)
    j = r + shift
    n = len(sp['pos'])
    if not 0 <= j < n:
        raise ValueError('%s point %d: root %d + shift %d is off the spine' % (chain, k, r, shift))
    end = k == 0 or k == len(c['points']) - 1
    J = sp['pos'][j]
    d = (0.0, y - J[1], z - J[2])
    oz = pt['offset'][2] if j == pt['joint'] else 0.0
    for _ in range(8):      # the carried frame depends on the offset along the body (point_pitch): a few passes settle it
        o = unturn(point_pitch(sp['pitch'], sp['segmentLengths'], j, oz, end), d)
        oz = o[2]
    return {'joint': j, 'height': round(o[1], 5), 'along': round(o[2], 5)}


STEEPEST_DEG = 75.0     # a segment's slope at most this (the layout's run is at least a quarter of the segment: 75.5 deg)


CHAIN_SPREAD = 10       # joints: how far either way the chain drag's bend spreads (the editor's default: a good part of the body)


def bend_falloff(k, spread):
    """The share of the leader's move joint k joints away is pulled along by (cosine falloff over `spread` joints:
    1 at the leader, 0 at `spread`, flat at both ends - a smooth arch, no corner where it starts)."""
    if spread <= 0 or k >= spread:
        return 0.0
    return 0.5 * (1.0 + math.cos(math.pi * k / float(spread)))


def chain_weights(n, j, spread, pins=(), head=0):
    """Per joint: how much of the leader j's up / down move it takes (the C# twin is WingwalkerPreview.ChainWeights).
    Like bending a flexible rod: 1 at j, falling smoothly to 0 over `spread` joints either way - or sooner, at the nearest
    pinned joint on that side (a pin keeps its height; the falloff reaches 0 exactly there, so the arch is still smooth).
    The rigid head (joints 0..head-1) moves as one body: every head joint takes joint head-1's share (dragging a head joint
    moves the whole head)."""
    in_head = head > 0 and j < head
    lead = head - 1 if in_head else j
    ps = set()
    for p in pins:
        p = int(p)
        if not 0 <= p < n or p == j or (in_head and p < head):
            continue
        ps.add(head - 1 if head > 0 and p < head else p)     # a pinned head joint pins the whole head
    ps.discard(lead)
    lo = max([p for p in ps if p < lead], default=None)
    hi = min([p for p in ps if p > lead], default=None)
    w = [0.0] * n
    for i in range(n):
        if i == lead:
            w[i] = 1.0
        elif i < lead:
            if lo is None or i > lo:
                w[i] = bend_falloff(lead - i, spread if lo is None else min(spread, lead - lo))
        elif hi is None or i < hi:
            w[i] = bend_falloff(i - lead, spread if hi is None else min(spread, hi - lead))
    if head > 0:
        for i in range(head):
            w[i] = w[head - 1]
    return w


def chain_solve(start, seg, j, target, limit_deg, spread=CHAIN_SPREAD, pins=(), head=0):
    """The spine as a flexible rod (the C# twin is WingwalkerPreview.ChainDrag): joint j goes to the target's height
    (target = (y, z); the z is not used - Wingwalker.py lays the body from the snout back with every segment its own length,
    so a joint's place along the body follows from the heights; sliding along is the spacing drag's job), every other
    joint moves up / down by its share of that move (chain_weights: a smooth falloff over `spread` joints, a pin holds),
    each segment at most STEEPEST_DEG steep (held outward from j), then the joints laid out from joint 0's z back with each
    segment its own length - so the result is exactly what the generator lays out from these heights. `start`: [(y, z)]
    per joint. Returns (the joints [(y, z)], [(joint, bend deg, limit deg)] for each joint bent past its limit and further
    than it was - Wingwalker.py raises those limits to fit the shape)."""
    n = len(start)
    dy = float(target[0]) - start[j][0]
    w = chain_weights(n, j, spread, pins, head)
    y = [start[i][0] + dy * w[i] for i in range(n)]
    steep = math.sin(math.radians(STEEPEST_DEG))
    for i in range(j - 1, -1, -1):
        m = seg[i] * steep
        y[i] = y[i + 1] + min(m, max(-m, y[i] - y[i + 1]))
    for i in range(j + 1, n):
        m = seg[i - 1] * steep
        y[i] = y[i - 1] + min(m, max(-m, y[i] - y[i - 1]))
    P = [(y[0], float(start[0][1]))]
    for i in range(1, n):
        L, d = float(seg[i - 1]), y[i] - y[i - 1]
        P.append((y[i], P[-1][1] - math.sqrt(max(L * L - d * d, 0.0625 * L * L))))
    return P, over_limit(start, P, limit_deg)


def bends(P):
    """Per joint: the signed angle (deg) between its two segments (0 at the ends)."""
    out = [0.0] * len(P)
    for i in range(1, len(P) - 1):
        a = math.atan2(P[i - 1][0] - P[i][0], P[i - 1][1] - P[i][1])
        b = math.atan2(P[i][0] - P[i + 1][0], P[i][1] - P[i + 1][1])
        out[i] = math.degrees(a - b)
    return out


def over_limit(start, P, limit_deg):
    """[(joint, bend, limit)] for the joints of P bent past their limit and further than they were in `start`."""
    b0, b1 = bends(start), bends(P)
    return [(i, round(b1[i], 2), float(limit_deg[i])) for i in range(len(P))
            if abs(b1[i]) > limit_deg[i] + 0.05 and abs(b1[i]) > abs(b0[i]) + 0.05]


def chain_drag(start, seg, j, target, limit_deg, spread=CHAIN_SPREAD, pins=(), head=0):
    """chain_solve for a drag (kept for its callers: the same thing)."""
    return chain_solve(start, seg, j, target, limit_deg, spread, pins, head)


def drag_chain(pv, j, y, z, spread=CHAIN_SPREAD, pins=()):
    """Spine joint j dragged to height y as a flexible rod (chain_solve on the preview's standing joints): the spineHeight
    overrides that make it - every joint whose height changed, its nudge plus the change ({joint: dy}; the segment
    lengths and arcs are untouched, so the layout lays the joints exactly there) - the joints, and those bent past their
    limit. The rigid head moves as one body (the preview's rigidHeadJoints)."""
    sp = pv['spine']
    start = [(p[1], p[2]) for p in sp['pos']]
    P, held = chain_drag(start, sp['segmentLengths'], j, (y, z), sp['bendLimitDeg'], spread, pins, int(sp.get('rigidHeadJoints', 0)))
    lifts = {}
    for i, (q, s0) in enumerate(zip(P, start)):
        if abs(q[0] - s0[0]) > 1e-6:
            lifts[str(i)] = round(sp['lift'][i] + q[0] - s0[0], 5)
    return lifts, P, held


def drag_to_lift(pv, j, y):
    """A spine joint dragged up / down to preview height y: its spineHeight override (the nudge added to the final
    clearance)."""
    return round(pv['spine']['lift'][j] + (y - pv['spine']['pos'][j][1]), 5)


def end_to_override(pv, chain, k, joint):
    """Chain end k (0 or the last point) attached to final spine joint `joint` instead: its override entry (final terms)
    - the end keeps its offset in its joint's frame, so it moves with the attachment."""
    pt = pv['chains'][chain]['points'][k]
    return {'joint': int(joint), 'height': round(pt['offset'][1], 5), 'along': round(pt['offset'][2], 5)}
