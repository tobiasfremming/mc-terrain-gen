#!/usr/bin/env python3
"""Vesper.tuning.json (the Vesper Tuner's overrides, rev 3 task 5): Vesper.py loads it after its defaults.

  python test_vesper_tuning.py            (from anywhere; needs the creature-kit scripts as Vesper.py finds them)

- the default run (the checked-in Vesper.tuning.json applied, when there is one) is byte-identical to the checked-in
  Config/Creatures/Vesper.asset; without a tuning file (or with an empty one) the asset is Vesper.py's defaults
- with one, each override lands in the asset where Vesper.py uses the constant (derived values follow: the wing's
  restTip moves with ARM_SOCKET_*)
- every tunable Vesper.py declares changes the asset when it is overridden (none is declared but unused)
- an unknown name, or a value of the wrong shape, is an error (never silently ignored)
- every name the C# tuner writes (Editor/VesperTuner/Core/VesperTunables.cs) is a tunable Vesper.py declares
"""
import json
import os
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.abspath(os.path.join(HERE, '..', '..'))
GEN = os.path.join(HERE, 'Vesper.py')
ASSET = os.path.join(TG, 'Config', 'Creatures', 'Vesper.asset')
TUNABLES_CS = os.path.join(TG, 'Editor', 'VesperTuner', 'Core', 'VesperTunables.cs')
TUNING = os.path.join(HERE, 'Vesper.tuning.json')


def run_gen(tg, *args):
    return subprocess.run([sys.executable, GEN, tg] + list(args), capture_output=True, text=True)


def gen_dump(tuning):
    """Vesper.py run in-process with these overrides (None = no tuning file): the asset text it would write."""
    old = os.environ.get('VESPER_TUNING')
    with tempfile.TemporaryDirectory() as d:
        path = ''
        if tuning is not None:
            path = os.path.join(d, 't.json')
            with open(path, 'w', encoding='utf-8') as fh:
                json.dump(tuning, fh)
        os.environ['VESPER_TUNING'] = path
        try:
            g = runpy.run_path(GEN, run_name='vesper_tuning_test')
        finally:
            if old is None:
                os.environ.pop('VESPER_TUNING', None)
            else:
                os.environ['VESPER_TUNING'] = old
    return g['sp'].dump(), g


def kit():
    g = runpy.run_path(GEN, run_name='vesper_tuning_test_kit')
    return g['K']


def num(s):
    return float(s)


def ASSET_TEXT():
    with open(ASSET, encoding='utf-8') as fh:
        return fh.read()


CHAIN_PREFIXES = ('HUMP_', 'KEEL_', 'POUCH_', 'SPIKE_', 'FLAP_', 'SKIN_BLEND_HUMP', 'SKIN_BLEND_KEEL', 'SKIN_BLEND_POUCH',
                  'SKIN_BLEND_SPIKE', 'SKIN_WEB_', 'SKIN_RADIUS_HUMP', 'SKIN_RADIUS_KEEL', 'SKIN_RADIUS_POUCH', 'SKIN_CONNECTOR_')


def chain_off(g, name):
    return not g.get('EXTRUSION_CHAINS', True) and name.startswith(CHAIN_PREFIXES)


class VesperTuningTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix='vesper_tuning_')
        os.makedirs(os.path.join(self.tmp, 'Config', 'Creatures'))
        shutil.copy(ASSET + '.meta', os.path.join(self.tmp, 'Config', 'Creatures', 'Vesper.asset.meta'))
        self.out = os.path.join(self.tmp, 'Config', 'Creatures', 'Vesper.asset')

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def read(self, path):
        with open(path, 'rb') as fh:
            return fh.read()

    def tuning_file(self, d):
        p = os.path.join(self.tmp, 'Vesper.tuning.json')
        with open(p, 'w', encoding='utf-8') as fh:
            json.dump(d, fh)
        return p

    # ------------------------------------------------------------ the checked-in asset, to the byte
    # The checked-in asset is the default run's: with the checked-in Vesper.tuning.json applied when there is one (the
    # user's tuning, rev 3 task 5), else Vesper.py's defaults. Without a tuning file (--no-tuning) or with an empty one the
    # asset is the defaults' - the checked-in asset itself only when no tuning file is checked in.
    def untuned(self):
        r = run_gen(self.tmp, '--no-tuning')
        self.assertEqual(r.returncode, 0, r.stderr)
        return self.read(self.out)

    def test_no_tuning_is_byte_identical(self):
        text = self.untuned()
        if not os.path.exists(TUNING):
            self.assertEqual(text, self.read(ASSET))
        else:
            # (the defaults' asset differs from the tuned one by the tuned values only: at least one line, and the
            # tuning applied to it is the checked-in asset - test_default_run_is_byte_identical)
            self.assertNotEqual(text, self.read(ASSET), 'the checked-in tuning changes nothing')

    def test_default_run_is_byte_identical(self):
        r = run_gen(self.tmp)
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(self.read(self.out), self.read(ASSET))

    def test_empty_tuning_file_is_byte_identical(self):
        text = self.untuned()
        r = run_gen(self.tmp, '--tuning', self.tuning_file({}))
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(self.read(self.out), text)

    # ------------------------------------------------------------ overrides land
    def test_overrides_land_in_the_asset(self):
        # (Vesper stance 2026-10-28) the limbs are per-side parts (arm.L / arm.R, ...): a per-side tunable is the two sides'
        # mean (each side keeps the model's own difference from it); the extrusion chains are off (EXTRUSION_CHAINS)
        K = kit()
        r = run_gen(self.tmp, '--tuning', self.tuning_file({
            'ARM_SOCKET_X': 0.2, 'ARM_REST_X': 0.25,
            'PROFILE_7_HEIGHT': 0.9, 'PROFILE_5_HALF_WIDTH': 0.13, 'PROFILE_3_SPACING': 0.064,
            'HIND_SOCKET': [0.09, -0.11, 0.01], 'HIND_JOINT': 15,
            'FINGER_FOLD': [128, 131, 134, 137], 'FLY_CRUISE_SPEED': 3.5, 'FLARE_PITCH': 50,
            'CLAW_LENGTH': 0.15, 'ARM_STEP_THRESHOLD': 0.35,
        }))
        self.assertEqual(r.returncode, 0, r.stderr)
        with open(self.out, encoding='utf-8') as fh:
            sp = K.loads(fh.read())
        mean = lambda a, b: 0.5 * (a + b)
        armL, armR = sp.part('arm.L'), sp.part('arm.R')
        wingL, wingR = sp.part('wing.L'), sp.part('wing.R')
        hindL, hindR, toesR = sp.part('hind.L'), sp.part('hind.R'), sp.part('toes.R')
        self.assertAlmostEqual(mean(num(armL['at']['offset']['x']), num(armR['at']['offset']['x'])), 0.2, 4)
        self.assertAlmostEqual(num(armR['stepThreshold']), 0.35, 6)
        self.assertAlmostEqual(num(armL['stepThreshold']), 0.35, 6)
        # derived: each wing's restTip moves with its arm's socket (wrist - socket kept)
        for a, w in ((armL, wingL), (armR, wingR)):
            self.assertAlmostEqual(num(w['spec']['restTip']['x']) - num(a['at']['offset']['x']), 0.5, 4)
        prof = sp.part('body')['profile']
        self.assertAlmostEqual(num(prof[7]['clearance']), 0.9, 6)
        self.assertAlmostEqual(num(prof[5]['halfWidth']), 0.13, 6)
        self.assertAlmostEqual(num(prof[3]['spacing']), 0.064, 6)
        # the toes share the hind leg's socket (DrakeToes finds its DrakeLeg by it)
        for p in (hindL, hindR, toesR):
            self.assertEqual(int(p['at']['joint']), 15)
        self.assertAlmostEqual(mean(num(hindL['at']['offset']['x']), num(hindR['at']['offset']['x'])), 0.09, 4)
        self.assertAlmostEqual(mean(num(hindL['at']['offset']['y']), num(hindR['at']['offset']['y'])), -0.11, 4)
        self.assertAlmostEqual(num(toesR['at']['offset']['x']), num(hindR['at']['offset']['x']), 6)
        self.assertEqual([round(num(x), 6) for x in wingR['spec']['fingerFoldDeg']], [128, 131, 134, 137])
        self.assertAlmostEqual(num(sp.module('Fly')['spec']['cruiseSpeed']), 3.5, 6)
        self.assertAlmostEqual(num(wingR['spec']['flarePitchDeg']), 50, 6)
        self.assertAlmostEqual(num(wingR['clawLength']), 0.15, 6)

    def test_skin_tunables_land_in_the_asset(self):
        # skin task 4: the ImplicitSkin's knobs - cell, inflate, a blend, a web, a muscle mass's offset / radii / blend
        K = kit()
        r = run_gen(self.tmp, '--tuning', self.tuning_file({
            'SKIN_CELL': 0.012, 'SKIN_INFLATE': 0.02, 'SKIN_BLEND_ARM': 0.2, 'SKIN_WEB_KEEL': 1.5,
            'MASS_THIGH_OFFSET': [0.01, 0.02, 0.15], 'MASS_THIGH_RADII': [0.08, 0.07, 0.15], 'MASS_CHEST_BLEND': 0.09,
        }))
        self.assertEqual(r.returncode, 0, r.stderr)
        with open(self.out, encoding='utf-8') as fh:
            sp = K.loads(fh.read())
        skin = sp.part('skin')
        self.assertAlmostEqual(num(skin['cell']), 0.012, 6)
        self.assertAlmostEqual(num(skin['inflate']), 0.02, 6)
        self.assertAlmostEqual(num([b for b in skin['blends'] if b['part'] == 'arm'][0]['blend']), 0.2, 6)
        # (the extrusion chains are off: no keel web to tune)
        thigh = [q for q in skin['masses'] if q['part'] == 'hind'][0]
        self.assertEqual([round(num(thigh['offset'][c]), 6) for c in 'xyz'], [0.01, 0.02, 0.15])
        self.assertEqual([round(num(thigh['radii'][c]), 6) for c in 'xyz'], [0.08, 0.07, 0.15])
        chest = skin['masses'][5]   # (mesh fix: the hip mass is a mirrored body mass too now - the chest is the sixth)
        self.assertAlmostEqual(num(chest['blend']), 0.09, 6)
        # the default asset: drawn (no SkeletonOnly), the skin on
        with open(ASSET, encoding='utf-8') as fh:
            shipped = K.loads(fh.read())
        self.assertIsNotNone(shipped.part('skin'))
        self.assertNotIn('SkeletonOnly', ASSET_TEXT())

    def test_csharp_tuner_has_every_skin_tunable(self):
        # every SKIN_ / MASS_ tunable Vesper.py declares has a slider in the C# tuner
        with open(TUNABLES_CS, encoding='utf-8') as fh:
            src = fh.read()
        _, g = gen_dump(None)
        missing = sorted(n for n in g['TUNABLES'] if (n.startswith('SKIN_') or n.startswith('MASS_')) and '"%s"' % n not in src)
        self.assertGreater(len([n for n in g['TUNABLES'] if n.startswith('MASS_')]), 0)
        self.assertEqual(missing, [], 'skin tunables without a tuner slider')

    def test_every_tunable_changes_the_asset(self):
        # (Vesper stance 2026-10-28: the extrusion chains' tunables are dead while EXTRUSION_CHAINS is off)
        base, g = gen_dump(None)
        tunables = g['TUNABLES']
        self.assertGreater(len(tunables), 100)
        dead = []
        for name, default in tunables.items():
            if isinstance(default, bool):
                v = not default
            elif isinstance(default, int):
                v = default + 1
            elif isinstance(default, (list, tuple)):
                v = [x + 0.01 for x in default]
            elif hasattr(default, 'v'):
                v = [x + 0.01 for x in default.v]
            else:
                v = default + 0.01
            text, _ = gen_dump({name: v})
            if text == base and not chain_off(g, name):
                dead.append(name)
        self.assertEqual(dead, [], 'tunables that do not reach the asset')

    def test_list_tunables(self):
        r = subprocess.run([sys.executable, GEN, '--list-tunables'], capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stderr)
        d = json.loads(r.stdout)
        self.assertGreater(d['ARM_SOCKET_X'], 0.1)     # (from the model: VesperModel.json's arm socket)
        self.assertEqual(len(d['POUCH_POINT_0']), 4)    # (mother joint, x, y, z)
        self.assertEqual(len(d['HUMP_RADII']), 9)

    # ------------------------------------------------------------ errors are loud
    def test_unknown_name_is_an_error(self):
        r = run_gen(self.tmp, '--tuning', self.tuning_file({'ARM_SOCKET_Q': 0.2}))
        self.assertNotEqual(r.returncode, 0)
        self.assertIn('ARM_SOCKET_Q', r.stderr + r.stdout)
        self.assertFalse(os.path.exists(self.out), 'nothing is written on an error')

    def test_wrong_shape_is_an_error(self):
        for bad in ({'ARM_SOCKET_X': [1, 2]}, {'HUMP_RADII': [0.1, 0.2]}, {'POUCH_POINT_0': [2, 0, 0]}, {'HIND_SOCKET': 1}):
            r = run_gen(self.tmp, '--tuning', self.tuning_file(bad))
            self.assertNotEqual(r.returncode, 0, bad)
            self.assertIn(list(bad)[0], r.stderr + r.stdout)

    # ------------------------------------------------------------ the C# tuner's names
    def test_csharp_tuner_names_are_tunables(self):
        self.assertTrue(os.path.isfile(TUNABLES_CS), TUNABLES_CS)
        with open(TUNABLES_CS, encoding='utf-8') as fh:
            src = fh.read()
        names = set(re.findall(r'"([A-Z][A-Z0-9_]*[A-Z0-9])"', src))
        for pattern in re.findall(r'"([A-Z][A-Z0-9_]*\{0\}[A-Z0-9_]*)"', src):
            for i in range(12):
                names.add(pattern.replace('{0}', str(i)))
        _, g = gen_dump(None)
        unknown = sorted(n for n in names if n not in g['TUNABLES'])
        self.assertGreater(len(names), 100)
        self.assertEqual(unknown, [], 'names the C# tuner writes that Vesper.py does not declare')


if __name__ == '__main__':
    unittest.main(verbosity=2)
