"""Light tests for the Wingwalker skeleton overrides (WingwalkerOverrides.apply on the committed measurement):

    python -m pytest Assets/TerrainGen/Tools~/SpeciesGen/test_wingwalker_overrides.py -q
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import WingwalkerOverrides as O  # noqa: E402

with open(os.path.join(HERE, 'WingwalkerMeasure.json'), encoding='utf-8') as _fh:
    M0 = json.load(_fh)


def test_empty_is_the_measurement():
    assert O.apply(M0, {}) is M0
    assert O.apply(M0, {'spine': {}, 'fin': {}, 'pouch': {}}) is M0


def test_spine_joint_moves_its_two_segments_and_resamples_its_section():
    j, d = 20, 0.03
    s0 = O.joint_arcs(M0)
    M = O.apply(M0, {'spine': {str(j): s0[j] + d}})
    L0, L1 = M0['segmentLengths'], M['segmentLengths']
    assert abs(L1[j - 1] - (L0[j - 1] + d)) < 2e-5
    assert abs(L1[j] - (L0[j] - d)) < 2e-5
    assert all(L1[k] == L0[k] for k in range(len(L0)) if k not in (j - 1, j))
    assert M['joints'] == M0['joints'] and len(L1) == len(L0)
    # the section at the new arc: interpolated along the arc, between the two measured neighbours it now lies between
    for i in range(M0['angles']):
        a, b = M0['sectionRadii'][j][i], M0['sectionRadii'][j + 1][i]
        r = M['sectionRadii'][j][i]
        assert min(a, b) - 1e-5 <= r <= max(a, b) + 1e-5
        x = [s0[k] for k in range(len(s0))]
        y = [row[i] for row in M0['sectionRadii']]
        assert abs(r - O.interp(x, y, s0[j] + d)) < 1e-5
    c0, c1 = M0['clearance'][j], M0['clearance'][j + 1]
    assert min(c0, c1) - 1e-5 <= M['clearance'][j] <= max(c0, c1) + 1e-5
    # every other joint keeps its data exactly
    for k in range(M0['joints']):
        if k != j:
            assert M['sectionRadii'][k] == M0['sectionRadii'][k]
            assert M['clearance'][k] == M0['clearance'][k]


def test_spine_joints_cannot_cross():
    s0 = O.joint_arcs(M0)
    M = O.apply(M0, {'spine': {'10': s0[14]}})   # dragged past 11..14: held MIN_GAP before joint 11
    s1 = O.joint_arcs(M)
    assert abs(s1[10] - (s0[11] - O.MIN_GAP)) < 2e-5
    assert all(b > a for a, b in zip(s1, s1[1:]))
    assert all(abs(s1[k] - s0[k]) < 2e-5 for k in range(len(s0)) if k != 10)
    M = O.apply(M0, {'spine': {'0': -5.0, '43': 99.0}})
    s1 = O.joint_arcs(M)
    assert all(b > a for a, b in zip(s1, s1[1:])) and min(M['segmentLengths']) > 0


def test_fin_point_override_changes_that_point():
    s0 = O.joint_arcs(M0)
    k = 4
    j, o = M0['fin']['points'][k]
    M = O.apply(M0, {'fin': {str(k): {'height': o[1] + 0.05, 'root': j + 1}}})
    j1, o1 = M['fin']['points'][k]
    assert j1 == j + 1
    assert abs(o1[1] - (o[1] + 0.05)) < 1e-5
    assert abs((s0[j1] - o1[2]) - (s0[j] - o[2])) < 2e-5     # its place along the body kept
    assert all(M['fin']['points'][i] == M0['fin']['points'][i] for i in range(len(M0['fin']['points'])) if i != k)
    M = O.apply(M0, {'pouch': {'2': {'arc': 0.53}}})
    jp, op = M['pouch']['points'][2]
    assert abs(s0[jp] - op[2] - 0.53) < 1e-5
    # the measured fin's first point lies where the measure says the fin starts (frame z forward, toward the snout)
    jf, of = M0['fin']['points'][0]
    assert abs((s0[jf] - of[2]) - M0['fin']['arc'][0]) < 0.005


def test_joint_arcs_follow_the_overrides_including_the_ends():
    s0 = O.joint_arcs(M0)
    for ov in ({'0': s0[0] + 0.02}, {'0': s0[1] + 1.0}, {'43': s0[43] - 0.05}, {'20': s0[20] + 0.03, '0': 0.0}):
        M = O.apply(M0, {'spine': ov})
        s1 = O.clamp_arcs(s0, {int(k): v for k, v in ov.items()}, M0['tailTipLength'])
        got = O.joint_arcs(M)
        assert all(abs(a - b) < 1e-5 for a, b in zip(got, s1)), ov
        # the snout tip and the tail tip stay where they were measured
        assert abs((got[-1] + M['tailTipLength']) - (s0[-1] + M0['tailTipLength'])) < 1e-5
        assert M['headCapLength'] >= O.MIN_GAP - 1e-9 and M['tailTipLength'] >= O.MIN_GAP - 1e-9
    M = O.apply(M0, {'spine': {'0': s0[0] + 0.02}})
    assert all(abs(a - b) < 1e-5 for a, b in zip(O.joint_arcs(M)[1:], s0[1:]))     # the others stay put


def test_chain_points_keep_their_order():
    s0 = O.joint_arcs(M0)
    pts = M0['fin']['points']
    arcs0 = [s0[j] - o[2] for j, o in pts]
    M = O.apply(M0, {'fin': {'5': {'arc': arcs0[9]}}})    # dragged past points 6..9
    j, o = M['fin']['points'][5]
    assert abs((s0[j] - o[2]) - (arcs0[6] - O.CHAIN_MIN_GAP)) < 1e-5
    M = O.apply(M0, {'fin': {'9': {'arc': 1.32467}, '10': {'arc': 1.32307}}})   # 10 asked for behind 9: held just after it
    a = [s0[j] - o[2] for j, o in M['fin']['points']]
    assert all(b > x for x, b in zip(a, a[1:]))
    assert abs(a[10] - (a[9] + O.CHAIN_MIN_GAP)) < 1e-5


def test_final_terms_entry_rides_its_joint():
    # (the user: "when i edit the spine the fin shape gets fucked") a final-terms entry is the point on its joint at its
    # offset in that joint's frame, wherever the spine overrides put the joint; order along the body still kept
    s0 = O.joint_arcs(M0)
    pts = [(j, tuple(o)) for j, o in M0['fin']['points']]
    j, o = pts[5]
    ov = {'fin': {'5': {'joint': j, 'height': o[1] + 0.03, 'along': o[2]}}}
    for spine in ({}, {str(j): s0[j] + 0.03}, {str(j - 1): s0[j - 1] - 0.02, str(j): s0[j] - 0.01}):
        M = O.apply(M0, dict(ov, spine=spine))
        out = O.place('fin', [(jj, tuple(oo)) for jj, oo in M['fin']['points']], ov, O.joint_arcs(M))
        assert out[5] == (j, (o[0], round(o[1] + 0.03, 5), o[2])), spine
    past = {'fin': {'5': {'joint': pts[9][0], 'height': o[1], 'along': pts[9][1][2]}}}   # asked for past points 6..9
    out = O.place('fin', pts, past, s0)
    a = [s0[jj] - oo[2] for jj, oo in out]
    assert abs(a[5] - (a[6] - O.CHAIN_MIN_GAP)) < 1e-5


def test_chain_entry_kinds_do_not_mix():
    import pytest
    for bad in ({'joint': 3, 'height': 0.1}, {'joint': 3, 'height': 0.1, 'along': 0, 'arc': 1}, {'arc': 1, 'up': 2}):
        with pytest.raises(ValueError):
            O.is_final(bad)
    assert O.is_final({'joint': 3, 'height': 0.1, 'along': 0}) and not O.is_final({'arc': 0.5})


def test_club_angle_fields():
    out = O.limb({'arm': {'clubLean': 30, 'clubOutward': 0.05, 'clubHeight': 0.15}}, 'arm')
    assert out == {'clubLean': 30.0, 'clubOutward': 0.05, 'clubHeight': 0.15}
    for bad in ({'clubLean': -1}, {'clubLean': 61}, {'clubOutward': -0.01}):
        try:
            O.limb({'arm': bad}, 'arm')
        except ValueError:
            continue
        raise AssertionError('%r accepted' % bad)
    try:
        O.limb({'hind': {'clubLean': 10}}, 'hind')
    except ValueError:
        return
    raise AssertionError('a hind club accepted')
