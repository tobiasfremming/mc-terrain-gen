"""Light tests for the Skeleton Editor's preview (Wingwalker.preview.json, WingwalkerPreview.py): it carries exactly what the
asset gets, and an override written from a drag in preview space comes back where it was dragged.

    python -m pytest Assets/TerrainGen/Tools~/SpeciesGen/test_wingwalker_preview.py -q

Each test runs Wingwalker.py into a temp folder (never the real asset, preview or the user's Wingwalker.overrides.json,
which is only read) with the user's overrides plus the test's edit.
"""
import copy
import json
import math
import os
import subprocess
import sys

import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import WingwalkerPreview as P  # noqa: E402

sys.path.insert(0, os.path.join(HERE, '..', '..', '..', '..', '.claude', 'skills', 'creature-kit', 'scripts'))
import kityaml as K  # noqa: E402

with open(os.path.join(HERE, 'Wingwalker.overrides.json'), encoding='utf-8') as _fh:
    USER_OV = json.load(_fh)
MM = 1e-3


def generate(tmp, ov):
    tg = os.path.join(str(tmp), 'tg')
    os.makedirs(os.path.join(tg, 'Config', 'Creatures'), exist_ok=True)
    os.makedirs(os.path.join(tg, 'Tools~', 'SpeciesGen'), exist_ok=True)
    ovp = os.path.join(str(tmp), 'overrides.json')
    with open(ovp, 'w', encoding='utf-8') as fh:
        json.dump(ov, fh)
    env = dict(os.environ, WINGWALKER_OVERRIDES=ovp)
    r = subprocess.run([sys.executable, os.path.join(HERE, 'Wingwalker.py'), tg], env=env, capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr
    with open(os.path.join(tg, 'Tools~', 'SpeciesGen', 'Wingwalker.preview.json'), encoding='utf-8') as fh:
        pv = json.load(fh)
    return pv, K.load(os.path.join(tg, 'Config', 'Creatures', 'Wingwalker.asset'))


def nums(x):
    return [float(v) for v in x]


def flowvec(f):
    d = dict(f.items) if hasattr(f, 'items') and not isinstance(f, dict) else f
    return tuple(float(d[k]) for k in ('x', 'y', 'z'))


def test_preview_is_what_the_asset_has(tmp_path):
    pv, sp = generate(tmp_path, USER_OV)
    body = sp.part('body').data
    seg, clear = nums(body['segmentLengths']), nums(body['clearance'])
    n, A = int(body['jointCount']), int(body['sectionAngles'])
    hc, tt = float(body['headCapLength']), float(body['tailTipLength'])
    off = 0.5 * (hc + sum(seg) + tt) - hc
    assert abs(pv['spawnOffsetZ'] - off) < 1e-6 and abs(pv['arcOrigin'] - (off + hc)) < 1e-6
    # CreatureSim's spawn: joint i at (0, clearance[i], -ArcToJoint(i)) - here shifted by spawnOffsetZ
    for j in range(n):
        x, y, z = pv['spine']['spawnPos'][j]
        assert x == 0 and abs(y - clear[j]) < 1e-6 and abs(z - (off - sum(seg[:j]))) < 1e-5, j
    # standing (after the first tick): the same heights, each segment its own length (or a quarter-length run at least)
    pos = pv['spine']['pos']
    for j in range(1, n):
        assert abs(pos[j][1] - clear[j]) < 1e-6
        assert abs(math.dist(pos[j], pos[j - 1]) - seg[j - 1]) < 1e-5 or abs(pos[j - 1][2] - pos[j][2] - 0.25 * seg[j - 1]) < 1e-5
    rad = nums(body['sectionRadii'])
    for j in range(n):
        assert all(abs(a - b) < 1e-6 for a, b in zip(pv['spine']['sectionRadii'][j], rad[j * A:(j + 1) * A])), j
    assert all(abs(a - b) < 1e-6 for a, b in zip(pv['spine']['sectionCentreY'], nums(body['sectionCentreY'])))
    # the chains: the asset's restPoints, after the pouch's shift (joints moved by POUCH_JOINT_SHIFT)
    for name in ('fin', 'pouch'):
        rp = sp.part(name).data['restPoints']
        pts = pv['chains'][name]['points']
        assert len(rp) == len(pts)
        for e, p in zip(rp, pts):
            assert int(e['joint']) == p['joint']
            assert all(abs(a - b) < 1e-6 for a, b in zip(flowvec(e['offset']), p['offset']))
            # its world point: the joint plus the offset turned by the carried frame
            w = P.turn(p['pitch'], p['offset'])
            J = pv['spine']['pos'][p['joint']]
            assert all(abs(J[c] + w[c] - p['pos'][c]) < 1e-5 for c in range(3))
    assert pv['chains']['pouch']['shift'] != 0, 'POUCH_JOINT_SHIFT is on in the generator'
    assert all(p['root'] == p['joint'] - pv['chains']['pouch']['shift'] for p in pv['chains']['pouch']['points'])
    for key, pid in (('arm', 'arm.R'), ('hind', 'hind.R')):
        d = sp.part(pid).data
        assert int(d['at']['joint']) == pv[key]['joint']
        assert all(abs(a - b) < 1e-6 for a, b in zip(flowvec(d['at']['offset']), pv[key]['socket']))
        assert all(abs(a - b) < 1e-6 for a, b in zip(flowvec(d['pole']), pv[key]['pole']))
    # the committed preview is the current one (Wingwalker.py rewrites it on every run)
    with open(os.path.join(HERE, 'Wingwalker.preview.json'), encoding='utf-8') as fh:
        assert json.load(fh) == pv, 'Wingwalker.preview.json is stale: run Wingwalker.py'


@pytest.mark.parametrize('j', [20, 8])
def test_spine_drag_round_trips(tmp_path, j):
    pv, _ = generate(tmp_path, USER_OV)
    p, P0 = pv['spine']['pitch'][j], pv['spine']['pos'][j]
    # 3 cm along the body toward the head (the editor's drag along the joint's forward)
    y, z = P0[1] + 0.03 * math.sin(p), P0[2] + 0.03 * math.cos(p)
    ov = copy.deepcopy(USER_OV)
    q = pv
    for _ in range(3):      # the editor's loop: refine from the new preview while off by > 0.5 mm along the body
        ov.setdefault('spine', {})[str(j)] = round(P.drag_to_spine(q, j, y, z), 5)
        q, _ = generate(tmp_path, ov)
        Q = q['spine']['pos'][j]
        err = abs((Q[1] - y) * math.sin(p) + (Q[2] - z) * math.cos(p))
        if err < 0.5 * MM:
            break
    assert err < MM
    assert abs(q['arcOrigin'] - pv['arcOrigin']) < 1e-6     # the snout tip stays put


def drag(tmp_path, pv, chain, k, y, z, passes=3):
    """The editor's loop: write the override, regenerate, repeat from the new preview while it is off by > 0.5 mm."""
    ov = copy.deepcopy(USER_OV)
    for _ in range(passes):
        ov.setdefault(chain, {})[str(k)] = P.drag_to_chain(pv, chain, k, y, z)
        pv, _ = generate(tmp_path, ov)
        p = pv['chains'][chain]['points'][k]['pos']
        err = math.hypot(p[1] - y, p[2] - z)
        if err < 0.5 * MM:
            break
    return pv, err


@pytest.mark.parametrize('chain,k', [('fin', 6), ('fin', 2), ('pouch', 4), ('pouch', 0), ('pouch', 8)])
def test_chain_drag_round_trips(tmp_path, chain, k):
    pv, _ = generate(tmp_path, USER_OV)
    p = pv['chains'][chain]['points'][k]['pos']
    y, z = p[1] + (0.03 if chain == 'fin' else -0.03), p[2] + 0.01
    pv2, err = drag(tmp_path, pv, chain, k, y, z)
    assert err < MM, '%s %d: %.2f mm off' % (chain, k, err / MM)
    if chain == 'pouch':
        assert pv2['chains']['pouch']['shift'] != 0


def test_one_pass_is_exact_without_a_rescale_change(tmp_path):
    # a fin point (no shift): the first pass already lands
    pv, _ = generate(tmp_path, USER_OV)
    p = pv['chains']['fin']['points'][6]['pos']
    _, err = drag(tmp_path, pv, 'fin', 6, p[1] + 0.02, p[2] - 0.01, passes=1)
    assert err < MM


def test_arm_pole_override(tmp_path):
    ov = copy.deepcopy(USER_OV)
    ov['arm'] = {'pole': [0.31, -0.12, -0.27]}
    pv, sp = generate(tmp_path, ov)
    for pid in ('arm.L', 'arm.R'):
        assert all(abs(a - b) < 1e-6 for a, b in zip(flowvec(sp.part(pid).data['pole']), (0.31, -0.12, -0.27))), pid
    assert pv['arm']['pole'] == [0.31, -0.12, -0.27]
    assert pv['arm']['poleTuned'] != pv['arm']['pole']     # the tuned ARM_POLE is still recorded (the editor's Reset)


def test_spine_height_round_trips(tmp_path):
    pv, _ = generate(tmp_path, USER_OV)
    ov = copy.deepcopy(USER_OV)
    targets = {}
    for j, dy in ((9, -0.04), (25, 0.03)):
        y = pv['spine']['pos'][j][1] + dy
        ov.setdefault('spineHeight', {})[str(j)] = P.drag_to_lift(pv, j, y)
        targets[j] = y
    pv2, _ = generate(tmp_path, ov)
    for j, y in targets.items():
        assert abs(pv2['spine']['pos'][j][1] - y) < MM, j
    # a second drag on top of the first: the nudge accumulates in the preview's terms
    y = pv2['spine']['pos'][9][1] + 0.02
    ov['spineHeight']['9'] = P.drag_to_lift(pv2, 9, y)
    pv3, _ = generate(tmp_path, ov)
    assert abs(pv3['spine']['pos'][9][1] - y) < MM


@pytest.mark.parametrize('chain,end,delta', [('fin', 0, -1), ('fin', -1, 1), ('pouch', 0, -1), ('pouch', -1, 1)])
def test_chain_end_attaches_to_another_joint(tmp_path, chain, end, delta):
    pv, _ = generate(tmp_path, USER_OV)
    pts = pv['chains'][chain]['points']
    k = end % len(pts)
    joint = pts[k]['joint'] + delta
    ov = copy.deepcopy(USER_OV)
    ov.setdefault(chain, {})[str(k)] = P.end_to_override(pv, chain, k, joint)
    pv2, sp = generate(tmp_path, ov)
    d = sp.part(chain).data
    got = int(d['at']['joint']) if k == 0 else int(d['endJoint'])
    assert got == joint and pv2['chains'][chain]['points'][k]['joint'] == joint
    if k == 0:      # the anchor keeps its offset on its new joint exactly
        assert all(abs(a - b) < 1e-5 for a, b in zip(pv2['chains'][chain]['points'][0]['offset'], pts[0]['offset']))
    # the points between kept theirs
    for i in range(1, len(pts) - 1):
        assert pv2['chains'][chain]['points'][i]['joint'] == pts[i]['joint']


def test_limb_overrides_reach_the_asset(tmp_path):
    ov = copy.deepcopy(USER_OV)
    ov['arm'] = {'pole': [0.31, -0.12, -0.27], 'socket': [0.27, 0.05, -0.01], 'upper': 0.62, 'forearm': 0.72,
                 'rest': [0.4, 0.15], 'clubHeight': 0.14}
    ov['hind'] = {'pole': [0.1, 0.1, 1.0], 'socket': [0.13, -0.14, 0.03], 'thigh': 0.29, 'shin': 0.31, 'hock': 0.2,
                  'rest': [0.17, 0.1]}
    pv, sp = generate(tmp_path, ov)
    for side in ('L', 'R'):
        a = sp.part('arm.' + side).data
        assert flowvec(a['pole']) == pytest.approx((0.31, -0.12, -0.27), abs=1e-6)
        assert flowvec(a['at']['offset']) == pytest.approx((0.27, 0.05, -0.01), abs=1e-6)
        assert (float(a['upperLength']), float(a['lowerLength'])) == pytest.approx((0.62, 0.72), abs=1e-6)
        rest = flowvec(a['restOffset'])
        assert (rest[0], rest[2]) == pytest.approx((0.4, 0.15), abs=1e-6), 'within the gait reach: not pulled in'
        w = sp.part('wing.' + side).data
        assert float(w['clubHeight']) == pytest.approx(0.14) and float(w['spec']['groundHandHeight']) == pytest.approx(0.14)
        h = sp.part('hind.' + side).data
        assert flowvec(h['pole']) == pytest.approx((0.1, 0.1, 1.0), abs=1e-6)
        assert flowvec(h['at']['offset']) == pytest.approx((0.13, -0.14, 0.03), abs=1e-6)
        assert (float(h['upperLength']), float(h['lowerLength']), float(h['ankleHeight'])) == pytest.approx((0.29, 0.31, 0.2))
        rest = flowvec(h['restOffset'])
        assert (rest[0], rest[2]) == pytest.approx((0.17, 0.1), abs=1e-6)
    assert pv['arm']['upper'] == pytest.approx(0.62) and pv['hind']['hock'] == pytest.approx(0.2)
    assert pv['arm']['clubHeight'] == pytest.approx(0.14)


def test_migration_is_lossless_and_chains_ride_the_spine(tmp_path):
    # the user's overrides written in the final terms (WingwalkerOverrides.migrate) build the same asset; then moving or
    # lifting spine joints under the fin and the pouch keeps every chain point's offset in its joint's frame (< 1 mm) -
    # the drawn shapes travel with the spine
    import WingwalkerOverrides as O
    pv, sp = generate(tmp_path, USER_OV)
    ov = O.migrate(USER_OV, pv)
    pv1, sp1 = generate(tmp_path, ov)
    for name in ('fin', 'pouch'):
        assert sp1.part(name).data['restPoints'] == sp.part(name).data['restPoints'], name
    a = pv1['spine']['arc']
    ov2 = copy.deepcopy(ov)
    # (moves small enough that no point passes a neighbour carried by another joint - that one is held behind it, the
    # web never folds: WingwalkerOverrides.place)
    ov2.setdefault('spine', {}).update({'15': round(a[15] + 0.015, 5), '5': round(a[5] - 0.015, 5)})
    ov2.setdefault('spineHeight', {})['6'] = 0.03
    pv2, _ = generate(tmp_path, ov2)
    assert abs(pv2['spine']['arc'][15] - a[15] - 0.015) < 1e-4
    for name in ('fin', 'pouch'):
        for p1, p2 in zip(pv1['chains'][name]['points'], pv2['chains'][name]['points']):
            assert p1['joint'] == p2['joint'], name
            assert math.dist(p1['offset'], p2['offset']) < MM, (name, p1, p2)


# ---------------------------------------------------------------- the skeleton editor's chain drag, limbs riding the spine
def hips_bent(pv, ov, dy=0.05):
    """`ov` with the spine bent at the hips the way the editor's chain drag does it: hind joint up dy, the rest following."""
    j = pv['hind']['joint']
    p = pv['spine']['pos'][j]
    lifts, joints, _ = P.drag_chain(pv, j, p[1] + dy, p[2])
    out = copy.deepcopy(ov)
    out.setdefault('spineHeight', {}).update(lifts)
    return out, joints


def test_spine_chain_drag_round_trips(tmp_path):
    pv, _ = generate(tmp_path, USER_OV)
    j = 24
    p = pv['spine']['pos'][j]
    lifts, joints, _ = P.drag_chain(pv, j, p[1] + 0.04, p[2])
    assert len(lifts) > 5, 'the neighbours follow'
    assert abs(joints[j][0] - p[1] - 0.04) < 1e-9
    ov = copy.deepcopy(USER_OV)
    ov.setdefault('spineHeight', {}).update(lifts)
    pv2, _ = generate(tmp_path, ov)
    assert pv2['spine']['segmentLengths'] == pv['spine']['segmentLengths'] and pv2['spine']['arc'] == pv['spine']['arc']
    for i, (q, want) in enumerate(zip(pv2['spine']['pos'], joints)):
        assert math.hypot(q[1] - want[0], q[2] - want[1]) < MM, 'joint %d: %s vs %s' % (i, q, want)


@pytest.mark.parametrize('hind_ov', [True, False])
def test_limbs_ride_a_spine_bend(tmp_path, hind_ov):
    # bend the spine at the hips: every limb value the asset gets (socket offset in its joint's frame, lengths, pole,
    # rest, club / hock) stays as it was - with the user's hind overrides and with the tuned (derived) socket
    ov = copy.deepcopy(USER_OV) if hind_ov else {k: v for k, v in USER_OV.items() if k != 'hind'}
    pv, sp = generate(tmp_path, ov)
    ov2, _ = hips_bent(pv, ov)
    pv2, sp2 = generate(tmp_path, ov2)
    assert abs(pv2['spine']['pos'][pv['hind']['joint']][1] - pv['spine']['pos'][pv['hind']['joint']][1] - 0.05) < MM
    for pid in ('hind.R', 'hind.L', 'arm.R', 'arm.L'):
        a, b = sp.part(pid).data, sp2.part(pid).data
        assert math.dist(flowvec(a['at']['offset']), flowvec(b['at']['offset'])) < MM, pid + ' socket'
        assert math.dist(flowvec(a['restOffset']), flowvec(b['restOffset'])) < MM, pid + ' rest'
        assert math.dist(flowvec(a['pole']), flowvec(b['pole'])) < 1e-6, pid + ' pole'
        for f in ('upperLength', 'lowerLength', 'ankleHeight'):
            assert abs(float(a[f]) - float(b[f])) < MM, pid + ' ' + f


def test_a_rest_the_user_put_is_not_pulled_in(tmp_path):
    # the editor's contact, past the gait's share of the reach: used as it is (the arm stays where it was put), warned
    ov = copy.deepcopy(USER_OV)
    ov['arm'] = {'rest': [0.75, 0.55]}
    pv, sp = generate(tmp_path, ov)
    rest = flowvec(sp.part('arm.R').data['restOffset'])
    assert (rest[0], rest[2]) == pytest.approx((0.75, 0.55), abs=1e-6)
    assert pv['arm']['reachShare'] > pv['arm']['gaitShare']


def test_club_angle_overrides_reach_the_asset(tmp_path):
    ov = copy.deepcopy(USER_OV)
    ov['arm'] = {'clubHeight': 0.15, 'clubLean': 33.5, 'clubOutward': 0.065}
    pv, sp = generate(tmp_path, ov)
    for side in ('L', 'R'):
        w = sp.part('wing.' + side).data
        assert float(w['clubLeanDeg']) == pytest.approx(33.5) and float(w['spec']['groundHandLeanDeg']) == pytest.approx(33.5)
        assert float(w['clubOutward']) == pytest.approx(0.065)
        assert float(w['clubHeight']) == pytest.approx(0.15)
    assert (pv['arm']['clubLeanDeg'], pv['arm']['clubOutward']) == pytest.approx((33.5, 0.065))


def test_a_steep_spine_edit_regenerates(tmp_path):
    # a lift that makes the rise from joint 17 to the hip joint longer than the segment: HIND_SOCKET_PITCH was asin(rise /
    # segment) on the edited heights - a math domain error, the editor's regeneration failed and the edit never applied
    ov = {k: v for k, v in USER_OV.items() if k != 'hind'}
    ov['spineHeight'] = {'17': 0.4}
    pv, sp = generate(tmp_path, ov)
    pv0, sp0 = generate(tmp_path, {k: v for k, v in USER_OV.items() if k not in ('hind', 'spineHeight')})
    assert sp.part('hind.R').data['at']['offset'].v == sp0.part('hind.R').data['at']['offset'].v
