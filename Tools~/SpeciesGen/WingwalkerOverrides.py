"""Wingwalker skeleton overrides: the user's hand edits, applied ON TOP of the measurement (WingwalkerMeasure.json) before
Wingwalker.py builds the asset, so re-measuring never wipes them. Written by the Editor's Wingwalker Skeleton Editor
(Marching Cubes/Wingwalker Skeleton Editor); a missing file, a missing section or a missing entry = the measured value.

Wingwalker.overrides.json (scale 1, metres):
  {
    "spine": {"12": 1.05},                                     joint index -> its arc along the body from the snout tip
    "fin":   {"3": {"arc": 1.10, "height": 0.21, "root": 12}}, chain point index -> where it is
    "pouch": {},
    "keel":  {"4": {"joint": 14, "height": -0.29, "along": 0.01}},   the keel bone's points (final terms only; 2026-10-30)
    "spineHeight": {"12": -0.03},                              joint index -> metres added to its FINAL rest height
    "arm":   {"pole": [0.2, -0.2, -0.3], "socket": [0.25, 0.03, -0.02], "upper": 0.53, "forearm": 0.64,
              "rest": [0.5, 0.28], "clubHeight": 0.16, "clubLean": 21.7, "clubOutward": 0.1},
                                                                 the wing arms (both sides; any field may be left out)
    "hind":  {"pole": [..], "socket": [..], "thigh": 0.27, "shin": 0.33, "hock": 0.217, "rest": [0.18, 0.12]}
  }
The ARC of spine joint j is headCapLength + the segment lengths before it (the measure's diagnostics.jointArc). Moving a
joint changes the two segment lengths beside it; its section (sectionRadii, sectionCentreY) and clearance are re-sampled at
the new arc from the MEASURED profile along the arc (monotone cubic, Fritsch-Carlson: no overshoot; the half outlines stay
half outlines, so the sections stay symmetric). The joint count never changes; joints keep their order (an override is
clamped to at least MIN_GAP from its neighbours). The snout tip and the tail tip stay where they were measured: moving
joint 0 changes headCapLength (= its new arc), moving the last joint changes tailTipLength. bendLimitDeg stays per joint index (it is a limit by region, not a
measured profile).
A chain point (fin / pouch) entry is, since 2026-10-30, in the FINAL terms - the asset's rest point itself:
    "fin": {"3": {"joint": 13, "height": 0.21, "along": -0.05}}
`joint` the spine joint that carries it in the asset (after the pouch's POUCH_JOINT_SHIFT), `height` / `along` its offset
up / forward in that joint's frame (place() below, after every spine edit and the pouch's shift / rescale). So the point
RIDES its joint: moving or lifting a spine joint (spine / spineHeight overrides) carries the drawn shape with it instead of
leaving the point at an absolute arc ("when i edit the spine the fin shape gets fucked"). Order along the body is kept
(clamp_chain on the final arcs). migrate() turns a file of the older entries into these from the current preview.
The OLDER entry (still read; the editor no longer writes it):
A chain point (fin / pouch) is (root, offset): `root` is the spine joint that carries it (its web root rides that joint),
`height` its offset up in that joint's frame (y), `arc` its place along the body (the frame's z is forward, toward the
snout: offset z = the root's arc - arc). Chain points keep their order along the body: an overridden point's arc is
clamped to at least CHAIN_MIN_GAP past the point before it and before the next one (a point dragged past its neighbour
would fold the web; webWidths stay per point index, so a point keeps its own root width wherever it goes). Any
field left out keeps the measured one (a point without an override rides its measured joint at its measured offset).
spineHeight is not on the measurement either: the editor's up / down drag, added to the clearance Wingwalker.py ends with
(after every profile step it applies: crouch, neck drop, head levelling - whatever they become), so it stays the user's
nudge on top of the profile. The limbs ("arm", "hind") replace Wingwalker.py's tuned values in the right side's terms
(attach-joint frame, x out, y up, z forward; the left side mirrors): pole -> ARM_POLE / the hind pole, socket ->
ARM_SOCKET / HIND_SOCKET (the final, pitched one), upper / forearm -> ARM_UPPER / ARM_FOREARM, thigh / shin / hock ->
HIND_THIGH / HIND_SHIN / HIND_HOCK, rest [x, z] -> ARM_REST / HIND_REST (the planted contact before the gait's reach
pull-in), clubHeight -> CLUB_HEIGHT, clubLean -> CLUB_LEAN (deg, 0..60: the wrist back over the contact toward the
shoulder), clubOutward -> CLUB_OUTWARD (m, >= 0: the contact out to the side of the wrist). Missing = the tuned value. The
editor turns joint drags into them (limb). A rest the user set is used as it is (no gait pull-in; the preview warns past the
gait's share), and the derived limb values read the body without the spine edits, so limbs ride a spine edit unchanged.
"""
import json
import math
import os

MIN_GAP = 0.01      # m: the closest two spine joints may come along the arc
CHAIN_MIN_GAP = 0.002   # m: the closest two fin / pouch points may come along the arc (a near-vertical edge is allowed)
SECTIONS = ('spine', 'fin', 'pouch', 'spineHeight', 'arm', 'hind', 'keel')
# per limb: field -> how many numbers
LIMB_FIELDS = {
    'arm': {'pole': 3, 'socket': 3, 'upper': 1, 'forearm': 1, 'rest': 2, 'clubHeight': 1, 'clubLean': 1, 'clubOutward': 1},
    'hind': {'pole': 3, 'socket': 3, 'thigh': 1, 'shin': 1, 'hock': 1, 'rest': 2},
}
MIN_BONE = 0.02     # m: a limb length override below this is an error
CLUB_LEAN_MAX = 60.0    # deg: FingerWing.Validate's clubLeanDeg range is 0..60
FINAL_FIELDS = ('joint', 'height', 'along')     # a chain entry in the final terms (all three)
LEGACY_FIELDS = ('arc', 'height', 'root')       # the older entry (any of them)


def is_final(e):
    """A chain override entry in the final terms (joint, height, along)? An entry mixing the two kinds is an error."""
    if not isinstance(e, dict):
        raise ValueError('chain entry %r: an object' % (e,))
    if any(k in e for k in ('joint', 'along')):
        if sorted(e) != sorted(FINAL_FIELDS):
            raise ValueError('chain entry %r: the final terms are exactly %s' % (e, ', '.join(FINAL_FIELDS)))
        return True
    if any(k not in LEGACY_FIELDS for k in e):
        raise ValueError('chain entry %r: unknown field(s) (known: %s or %s)' % (e, FINAL_FIELDS, LEGACY_FIELDS))
    return False


def load(path):
    """The overrides at `path` ({} when there is no file). An unknown section or a malformed entry is an error."""
    if not path or not os.path.isfile(path):
        return {}
    with open(path, encoding='utf-8') as fh:
        ov = json.load(fh)
    if not isinstance(ov, dict):
        raise ValueError('%s: a JSON object' % path)
    bad = [k for k in ov if k not in SECTIONS]
    if bad:
        raise ValueError('%s: unknown section(s) %s (known: %s)' % (path, bad, ', '.join(SECTIONS)))
    return ov


def _isnum(x):
    return isinstance(x, (int, float)) and not isinstance(x, bool)


def limb(ov, key):
    """The limb `key`'s ('arm' / 'hind') overridden fields: {field: float or tuple}; {} when there are none. A malformed
    or unknown field is an error."""
    d = (ov or {}).get(key) or {}
    if not isinstance(d, dict):
        raise ValueError('overrides %s: an object' % key)
    out = {}
    for f, v in d.items():
        want = LIMB_FIELDS[key].get(f)
        if want is None:
            raise ValueError('overrides %s: unknown field %r (known: %s)' % (key, f, ', '.join(LIMB_FIELDS[key])))
        if want == 1:
            if not _isnum(v):
                raise ValueError('overrides %s.%s: %r is not a number' % (key, f, v))
            out[f] = float(v)
        else:
            if not (isinstance(v, list) and len(v) == want and all(_isnum(x) for x in v)):
                raise ValueError('overrides %s.%s: %r is not %d numbers' % (key, f, v, want))
            out[f] = tuple(float(x) for x in v)
    if 'pole' in out and sum(x * x for x in out['pole']) < 1e-12:
        raise ValueError('overrides %s.pole: a zero vector' % key)
    for f in ('upper', 'forearm', 'thigh', 'shin', 'hock', 'clubHeight'):
        if f in out and out[f] < MIN_BONE:
            raise ValueError('overrides %s.%s: %g is under %g m' % (key, f, out[f], MIN_BONE))
    if 'clubLean' in out and not 0.0 <= out['clubLean'] <= CLUB_LEAN_MAX:
        raise ValueError('overrides %s.clubLean: %g is not in 0..%g deg (FingerWing.clubLeanDeg)' % (key, out['clubLean'], CLUB_LEAN_MAX))
    if 'clubOutward' in out and out['clubOutward'] < 0.0:
        raise ValueError('overrides %s.clubOutward: %g is negative (FingerWing.clubOutward)' % (key, out['clubOutward']))
    return out


def lift(clearance, ov):
    """The final clearances with the spineHeight overrides added (a new list; the same values without any)."""
    out = list(clearance)
    for k, v in _index_map((ov or {}).get('spineHeight'), len(out), 'spineHeight').items():
        if not _isnum(v):
            raise ValueError('overrides spineHeight.%d: %r is not a number' % (k, v))
        out[k] = round(float(out[k]) + float(v), 5)
    return out


def rest_bends(seg, clearance):
    """Per joint: the signed bend (deg) between its two segments of the body laid out from these heights the way the
    generator / preview lay it (each segment its own length, its run at least a quarter of it; 0 at the ends)."""
    P = [(float(clearance[0]), 0.0)]
    for i in range(1, len(clearance)):
        L, d = float(seg[i - 1]), float(clearance[i]) - float(clearance[i - 1])
        P.append((float(clearance[i]), P[-1][1] - math.sqrt(max(L * L - d * d, 0.0625 * L * L))))
    out = [0.0] * len(P)
    for i in range(1, len(P) - 1):
        a = math.atan2(P[i - 1][0] - P[i][0], P[i - 1][1] - P[i][1])
        b = math.atan2(P[i][0] - P[i + 1][0], P[i][1] - P[i + 1][1])
        out[i] = math.degrees(a - b)
    return out


BEND_MARGIN = 3.0   # deg: an edited joint's bend limit at least its edited rest bend plus this


def fit_bend_limits(seg, before, after, limits, margin=BEND_MARGIN):
    """The bend limits (deg per joint) with every joint the user's height edits bent further than before (the heights
    `before` -> `after`) raised to hold that rest bend plus `margin` - so the running creature keeps the shape the user made
    instead of its chain straightening it. Joints the edits did not bend further keep their limit (no edits = the same
    limits). A new list."""
    b0, b1 = rest_bends(seg, before), rest_bends(seg, after)
    out = [float(x) for x in limits]
    for i in range(len(out)):
        if abs(b1[i]) > abs(b0[i]) + 0.05 and abs(b1[i]) + margin > out[i]:
            out[i] = round(abs(b1[i]) + margin, 5)
    return out


def is_empty(ov):
    return not any(ov.get(k) for k in SECTIONS)


def joint_arcs(M):
    """Per spine joint: its arc from the snout tip (headCapLength + the segments before it)."""
    s = [float(M['headCapLength'])]
    for L in M['segmentLengths']:
        s.append(s[-1] + float(L))
    return s


def _slopes(x, y):
    """Fritsch-Carlson slopes (SectionSpine.MonotoneSlopes): the cubic Hermite through the knots is monotone."""
    n = len(x)
    if n < 2:
        return [0.0] * n
    dl = [(y[k + 1] - y[k]) / max(1e-9, x[k + 1] - x[k]) for k in range(n - 1)]
    d = [0.0] * n
    d[0], d[-1] = dl[0], dl[-1]
    for k in range(1, n - 1):
        if dl[k - 1] * dl[k] <= 0:
            continue
        h0, h1 = x[k] - x[k - 1], x[k + 1] - x[k]
        w1, w2 = 2 * h1 + h0, h1 + 2 * h0
        d[k] = (w1 + w2) / (w1 / dl[k - 1] + w2 / dl[k])
    return d


def interp(x, y, t, d=None):
    """y(t) on the monotone cubic through (x, y); held flat past the ends; exact at a knot."""
    n = len(x)
    if t <= x[0]:
        return y[0]
    if t >= x[-1]:
        return y[-1]
    if d is None:
        d = _slopes(x, y)
    k = 0
    while k < n - 2 and x[k + 1] <= t:
        k += 1
    if t == x[k]:
        return y[k]
    h = x[k + 1] - x[k]
    f = (t - x[k]) / h
    f2, f3 = f * f, f * f * f
    return ((2 * f3 - 3 * f2 + 1) * y[k] + (f3 - 2 * f2 + f) * h * d[k] + (-2 * f3 + 3 * f2) * y[k + 1]
            + (f3 - f2) * h * d[k + 1])


def clamp_arcs(measured, wanted, tail_tip):
    """`wanted` (joint -> arc) laid over `measured`: a joint without an override stays where it was measured; an
    overridden one is clamped between its neighbours (MIN_GAP after the one before it, room for MIN_GAP steps before the
    next joint that is not overridden; joint 0 at least MIN_GAP behind the snout tip, the last at least MIN_GAP ahead of
    the tail tip), so none cross."""
    n = len(measured)
    out = list(measured)
    end = measured[-1] + tail_tip
    for j in range(n):
        if j not in wanted:
            continue
        m = next((i for i in range(j + 1, n) if i not in wanted), None)
        hi = measured[m] - MIN_GAP * (m - j) if m is not None else end - MIN_GAP * (n - j)
        lo = out[j - 1] + MIN_GAP if j > 0 else MIN_GAP
        out[j] = max(lo, min(float(wanted[j]), hi))
    return out


def clamp_chain(arcs, wanted):
    """Chain point arcs `arcs` (as measured / carried), the overridden ones (`wanted`: index -> arc) clamped so no point
    passes its neighbours: CHAIN_MIN_GAP after the point before it, room before the next point that is not overridden."""
    n = len(arcs)
    out = list(arcs)
    for k in range(n):
        if k not in wanted:
            continue
        m = next((i for i in range(k + 1, n) if i not in wanted), None)
        hi = arcs[m] - CHAIN_MIN_GAP * (m - k) if m is not None else float('inf')
        lo = out[k - 1] + CHAIN_MIN_GAP if k > 0 else float('-inf')
        out[k] = max(lo, min(float(wanted[k]), hi))
    return out


def _r5(x):
    return round(float(x), 5)


def _index_map(sec, n, what):
    out = {}
    for k, v in (sec or {}).items():
        i = int(k)
        if not 0 <= i < n:
            raise ValueError('overrides %s: index %d out of range 0..%d' % (what, i, n - 1))
        out[i] = v
    return out


def apply(M, ov):
    """The measurement M with the overrides `ov` laid on it (a new dict; M itself when there are none)."""
    if not ov or is_empty(ov):
        return M
    M = json.loads(json.dumps(M))       # deep copy: the caller's measurement untouched
    n = M['joints']
    s0 = joint_arcs(M)
    spine = {j: float(v) for j, v in _index_map(ov.get('spine'), n, 'spine').items()}
    s1 = clamp_arcs(s0, spine, float(M['tailTipLength'])) if spine else list(s0)
    if spine:
        # the snout tip and the tail tip stay put: joint_arcs(M) == s1 for every joint (each segment rounded against the
        # running sum, so the rounding never accumulates along the body)
        M['headCapLength'] = _r5(s1[0])
        seg, acc = [], M['headCapLength']
        for j in range(n - 1):
            seg.append(_r5(s1[j + 1] - acc))
            acc += seg[-1]
        M['segmentLengths'] = seg
        M['tailTipLength'] = _r5(s0[-1] + float(M['tailTipLength']) - s1[-1])
        moved = [j for j in range(n) if s1[j] != s0[j]]
        # per-joint profiles re-sampled at the moved joints' new arcs (every other joint keeps its values exactly)
        for key in ('clearance', 'sectionCentreY'):
            y = [float(v) for v in M[key]]
            d = _slopes(s0, y)
            for j in moved:
                M[key][j] = _r5(interp(s0, y, s1[j], d))
        rows = [list(map(float, r)) for r in M['sectionRadii']]
        for i in range(len(rows[0])):
            y = [r[i] for r in rows]
            d = _slopes(s0, y)
            for j in moved:
                M['sectionRadii'][j][i] = _r5(max(1e-4, interp(s0, y, s1[j], d)))
        M.setdefault('diagnostics', {})['jointArc'] = [_r5(x) for x in s1]
    for key in ('fin', 'pouch'):
        pts = M[key]['points']
        # (entries in the final terms are laid on the final points by place(), after the pouch's shift)
        ovk = {k: e for k, e in _index_map(ov.get(key), len(pts), key).items() if not is_final(e)}
        if not ovk:
            continue
        # every point's (root, height, arc): the override's fields, else the measured point riding its joint
        cur = []
        for k, (j, o) in enumerate(pts):
            e = ovk.get(k, {})
            root = int(e.get('root', j))
            if not 0 <= root < n:
                raise ValueError('overrides %s.%d: root %d out of range' % (key, k, root))
            cur.append((root, float(e.get('height', o[1])), float(e.get('arc', s1[j] - o[2]))))
        arcs = clamp_chain([c[2] for c in cur], {k: cur[k][2] for k in ovk})
        for k in ovk:
            root, height, _ = cur[k]
            pts[k] = [root, [pts[k][1][0], _r5(height), _r5(s1[root] - arcs[k])]]
    return M


def place(key, pts, ov, arcs):
    """The chain `key`'s FINAL rest points `pts` ([(joint, (x, y, z))], after the pouch's shift / rescale) with the
    final-terms entries of `ov` laid on them: each such point on its own joint at (its x, height, along) - it rides that
    joint wherever the spine overrides put it. `arcs` = joint_arcs of the final spine. Order along the body kept: an entry's
    place (arcs[joint] - along) is clamped between its neighbours like clamp_chain. A new list."""
    out = [(int(j), tuple(float(c) for c in o)) for j, o in pts]
    n = len(arcs)
    fin = {}
    for k, e in _index_map((ov or {}).get(key), len(out), key).items():
        if not is_final(e):
            continue
        j = e['joint']
        if not (isinstance(j, int) and not isinstance(j, bool) and 0 <= j < n):
            raise ValueError('overrides %s.%d: joint %r out of range 0..%d' % (key, k, j, n - 1))
        if not (_isnum(e['height']) and _isnum(e['along'])):
            raise ValueError('overrides %s.%d: height / along must be numbers' % (key, k))
        fin[k] = e
    if not fin:
        return out
    want = {k: arcs[e['joint']] - float(e['along']) for k, e in fin.items()}
    got = clamp_chain([arcs[j] - o[2] for j, o in out], want)
    for k, e in fin.items():
        j = e['joint']
        a = float(e['along']) if got[k] == want[k] else arcs[j] - got[k]
        out[k] = (j, (out[k][1][0], _r5(e['height']), _r5(a)))
    return out


def migrate(ov, preview):
    """`ov` with every fin / pouch point written in the final terms from `preview` (Wingwalker.preview.json of a run with
    `ov`): each point exactly where the asset has it now, so the shape is unchanged - but from then on riding its joint.
    Every point, not only the overridden ones: a measured pouch point's place comes out of the shift's axial rescale, which
    the edited points' old values fed. The other sections are kept as they are. A new dict."""
    out = json.loads(json.dumps(ov or {}))
    for key in ('fin', 'pouch'):
        pts = preview['chains'][key]['points']
        out[key] = {str(k): {'joint': int(p['joint']), 'height': _r5(p['offset'][1]), 'along': _r5(p['offset'][2])}
                    for k, p in enumerate(pts)}
    return out


def dumps(ov):
    """The overrides file's text (the editor's layout: one entry per line)."""
    keys = [k for k in SECTIONS if k in ov] + [k for k in ov if k not in SECTIONS]
    parts = []
    for key in keys:
        v = ov[key]
        if isinstance(v, dict) and v and key not in LIMB_FIELDS:
            body = ',\n'.join('    %s: %s' % (json.dumps(k), json.dumps(e)) for k, e in v.items())
            parts.append('  %s: {\n%s\n  }' % (json.dumps(key), body))
        else:
            parts.append('  %s: %s' % (json.dumps(key), json.dumps(v)))
    return '{\n' + ',\n'.join(parts) + '\n}\n'


if __name__ == '__main__':
    # python WingwalkerOverrides.py --migrate [overrides.json [preview.json]]: back the file up byte for byte next to it
    # (Wingwalker.overrides.backup-<date>.json), then rewrite its chain entries in the final terms (migrate()). The preview
    # must come from a run with this very file (run Wingwalker.py first).
    import datetime
    import shutil
    import sys
    if '--migrate' not in sys.argv[1:]:
        sys.exit('usage: python WingwalkerOverrides.py --migrate [overrides.json [preview.json]]')
    args = [a for a in sys.argv[1:] if a != '--migrate']
    here = os.path.dirname(os.path.abspath(__file__))
    ovp = args[0] if args else os.path.join(here, 'Wingwalker.overrides.json')
    pvp = args[1] if len(args) > 1 else os.path.join(here, 'Wingwalker.preview.json')
    with open(pvp, encoding='utf-8') as fh:
        pv = json.load(fh)
    backup = os.path.join(os.path.dirname(os.path.abspath(ovp)), 'Wingwalker.overrides.backup-%s.json' % datetime.date.today().isoformat())
    if os.path.exists(backup):
        sys.exit('%s exists already: not overwriting a backup' % backup)
    shutil.copyfile(ovp, backup)
    with open(backup, 'rb') as a, open(ovp, 'rb') as b:
        if a.read() != b.read():
            sys.exit('the backup differs from the original: stopped')
    new = migrate(load(ovp), pv)
    with open(ovp, 'w', encoding='utf-8', newline='\n') as fh:
        fh.write(dumps(new))
    print('backed up', backup, '- wrote', ovp)
