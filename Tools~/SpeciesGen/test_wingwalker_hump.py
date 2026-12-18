"""What the user shapes in the Skeleton Editor is what the creature gets: a hump made with the spine's chain drag (the
flexible-rod bend, WingwalkerPreview.chain_solve) survives the generator (the lifts apply after every profile step; the
bend limits are raised to hold it) and the runtime (the standing sim holds the asset's heights within 2 cm - the harness's
CreatureWingwalkerTests.Stands_AndWalks_HoldingTheModelProfile run on the edited asset), and it walks holding it (no
more than 2 cm under the unedited asset's walk).

    python -m pytest Assets/TerrainGen/Tools~/SpeciesGen/test_wingwalker_hump.py -q

Never touches the real asset, preview or the user's overrides (read only); everything is generated into a temp folder.
"""
import copy
import math
import os
import shutil
import subprocess
import sys

import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import WingwalkerOverrides as O  # noqa: E402
import WingwalkerPreview as P  # noqa: E402
from test_wingwalker_preview import USER_OV, MM, generate, nums  # noqa: E402

TG = os.path.normpath(os.path.join(HERE, '..', '..'))
HUMP_JOINT, HUMP = 12, 0.10


def test_chain_weights_bend_like_a_rod():
    w = P.chain_weights(44, 12, 10, head=7)
    assert w[12] == 1.0 and w[22] == 0.0 and 0.0 < w[21] < w[17] < w[13] < 1.0, 'a smooth falloff over the spread'
    assert all(w[i] == w[6] for i in range(7)), 'the rigid head moves as one body'
    assert w[13] == pytest.approx(w[11]), 'symmetric about the leader'
    pinned = P.chain_weights(44, 12, 10, pins=(17,), head=7)
    assert pinned[17] == 0.0 and all(x == 0.0 for x in pinned[17:]) and 0.0 < pinned[16] < pinned[13], 'a pin holds; the arch reaches 0 there'
    assert P.chain_weights(44, 12, 0) == [1.0 if i == 12 else 0.0 for i in range(44)], 'spread 0: only the joint'
    head = P.chain_weights(44, 3, 10, head=7)
    assert all(head[i] == 1.0 for i in range(7)) and 0.0 < head[8] < 1.0, 'a head joint moves the whole head, the neck follows'


def _hump(tmp_path):
    pv, _ = generate(tmp_path, USER_OV)
    p = pv['spine']['pos'][HUMP_JOINT]
    lifts, joints, over = P.drag_chain(pv, HUMP_JOINT, p[1] + HUMP, p[2])
    ov = copy.deepcopy(USER_OV)
    ov.setdefault('spineHeight', {}).update(lifts)
    return pv, ov, lifts, joints


def test_hump_survives_the_generator(tmp_path):
    pv, ov, lifts, joints = _hump(tmp_path)
    assert len(lifts) >= 15, 'the neck and back follow in an arch, not one joint'
    pv2, sp2 = generate(tmp_path, ov)
    for i, (q, want) in enumerate(zip(pv2['spine']['pos'], joints)):
        assert math.hypot(q[1] - want[0], q[2] - want[1]) < MM, 'joint %d: %s vs the drag %s' % (i, q, want)
    assert pv2['spine']['pos'][HUMP_JOINT][1] - pv['spine']['pos'][HUMP_JOINT][1] == pytest.approx(HUMP, abs=MM)
    body = sp2.part('body').data
    seg, clear, lim = nums(body['segmentLengths']), nums(body['clearance']), nums(body['bendLimitDeg'])
    before = O.rest_bends(seg, nums(pv['spine']['pos'][i][1] for i in range(len(clear))))
    after = O.rest_bends(seg, clear)
    raised = 0
    for i, (b0, b1, L, L0) in enumerate(zip(before, after, lim, pv['spine']['bendLimitDeg'])):
        if abs(b1) > abs(b0) + 0.05:
            assert L >= abs(b1) + O.BEND_MARGIN - 1e-4, 'joint %d: limit %g holds its edited bend %g + margin' % (i, L, b1)
        else:
            assert L == pytest.approx(L0), 'joint %d: not bent further, limit kept' % i
        raised += L > L0 + 1e-6
    assert raised > 0, 'a 10 cm hump bends some joint past its limit (else this test does not bite)'


def _harness_dll():
    sys.path.insert(0, os.path.join(TG, '..', '..', '.claude', 'skills', 'creature-kit', 'scripts'))
    import creature_kit as CK
    return CK.build(TG, False)     # (incremental: the tests compiled from this tree)


def _tree(tmp_path, name, asset):
    """A harness tree (CREATURE_HARNESS_TG) - the creatures folder with `asset` as its Wingwalker."""
    root = os.path.join(str(tmp_path), name)
    shutil.copytree(os.path.join(TG, 'Config', 'Creatures'), os.path.join(root, 'Config', 'Creatures'))
    # (the script GUIDs the asset YAML names: the .cs.meta files only)
    shutil.copytree(os.path.join(TG, 'Scripts'), os.path.join(root, 'Scripts'),
                    ignore=lambda d, names: [x for x in names if not x.endswith('.cs.meta') and not os.path.isdir(os.path.join(d, x))])
    shutil.copyfile(asset, os.path.join(root, 'Config', 'Creatures', 'Wingwalker.asset'))
    return root


def _walk_range(out):
    """(lo, hi) of 'look-around off, every joint: walking mean height - clearance lo .. hi m' in a harness log."""
    for line in out.splitlines():
        if 'look-around off, every joint: walking mean height - clearance' in line:
            lo, hi = line.split('clearance')[1].split('m (scale 1)')[0].split('..')
            return float(lo), float(hi)
    raise AssertionError('no walking line in:' + chr(10) + out[-3000:])


# The walk with the hump holds the body up: its mean heights stay within WALK_EXTRA of the unedited asset's (the same
# user overrides without the hump) - the wing arms' sockets stay under a raise at the arm joint (Wingwalker.py
# ARM_SOCKET_UNDER_LIFT), so a 10 cm hump does not lift them past the arms' walking reach (it sank the shoulders onto
# the strut vault and throttled the gait)
WALK_EXTRA = 0.02


@pytest.mark.skipif(shutil.which('dotnet') is None, reason='needs dotnet (the creature harness)')
def test_hump_stands_and_walks_in_the_runtime(tmp_path):
    _, ov, _, joints = _hump(tmp_path)
    generate(tmp_path, USER_OV)
    base = _tree(tmp_path, 'base', os.path.join(str(tmp_path), 'tg', 'Config', 'Creatures', 'Wingwalker.asset'))
    generate(tmp_path, ov)
    root = _tree(tmp_path, 'tree', os.path.join(str(tmp_path), 'tg', 'Config', 'Creatures', 'Wingwalker.asset'))
    dll = _harness_dll()

    def run(tree, test):
        r = subprocess.run(['dotnet', dll, 'test', test, '-v'], env=dict(os.environ, CREATURE_HARNESS_TG=tree),
                           capture_output=True, text=True)
        return r.returncode, r.stdout + r.stderr

    # standing: every joint at the asset's (the edited) height within 2 cm
    code, out = run(root, 'CreatureWingwalkerTests.Stands_HoldingTheAssetProfile')
    assert code == 0 and '1 passed, 0 failed' in out, out[-3000:]
    # walking: every joint's mean height within the test's tolerance, and no more than WALK_EXTRA under the unedited walk
    code, out = run(root, 'CreatureWingwalkerTests.Stands_AndWalks_HoldingTheModelProfile')
    assert code == 0 and '1 passed, 0 failed' in out, out[-3000:]
    lo, hi = _walk_range(out)
    _, out0 = run(base, 'CreatureWingwalkerTests.Stands_AndWalks_HoldingTheModelProfile')
    lo0, hi0 = _walk_range(out0)
    print('walking mean height - clearance: hump %.3f .. %.3f m, unedited %.3f .. %.3f m' % (lo, hi, lo0, hi0))
    assert lo >= lo0 - WALK_EXTRA, "the hump sinks the walk %.3f m below the unedited asset's (%.3f)" % (lo, lo0)
