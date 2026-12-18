"""Light tests for WingwalkerMeasure (run on the committed JSON):

    python -m pytest Assets/TerrainGen/Tools~/SpeciesGen/test_wingwalker_measure.py -q
"""
import json
import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
JSON_PATH = os.path.join(HERE, 'WingwalkerMeasure.json')


def _load():
    with open(JSON_PATH) as f:
        return json.load(f)


def _norm(v):
    return math.sqrt(sum(x * x for x in v))


def test_sections_symmetric_and_complete():
    d = _load()
    assert len(d['sectionRadii']) == d['joints']
    for row in d['sectionRadii']:
        assert len(row) == d['angles']
        assert all(r > 0 for r in row)


def test_profile_kept():
    d = _load()
    a, h = d['arm']['joint'], d['hind']['joint']
    assert d['clearance'][a] > d['clearance'][h]
    assert d['clearance'][0] > d['clearance'][h]


def test_arm_rules():
    arm = _load()['arm']
    assert abs((arm['upper'] + arm['fore']) - arm['modelLength']) < 1e-3
    assert arm['fore'] >= 1.2 * arm['upper'] - 1e-6


def test_finger_rule():
    arm = _load()['arm']
    assert abs(arm['fingerLength'] - arm['modelClubToFoldedTip']) < 1e-3
    assert abs(_norm(arm['foldDir']) - 1) < 1e-6


def test_fin_and_pouch_chains_on_the_midline():
    d = _load()
    for key, sign in (('fin', 1), ('pouch', -1)):
        pts = d[key]['points']
        assert len(pts) >= 3
        for j, off in pts:
            assert 0 <= j < d['joints'] and off[0] == 0.0
        assert len(d[key]['widths']) == len(pts) and all(w > 0 for w in d[key]['widths'])
        # the free edge: away from the body past the clipped section (above the back / below the neck)
        for j, off in pts[1:-1]:
            r = d['sectionRadii'][j]
            surf = d['sectionCentreY'][j] + (r[0] if sign > 0 else -r[-1])
            assert sign * (off[1] - surf) > 0, (key, j, off, surf)


def test_deterministic():
    import WingwalkerMeasure as WM
    a = WM.to_json_text(WM.measure())
    b = WM.to_json_text(WM.measure())
    assert a == b
