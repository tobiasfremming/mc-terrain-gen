#!/usr/bin/env python3
"""Vesper: species generator (Vesper step 1 - the skeleton only; rev 2: the humpbacked proportions).

Vesper is the Apex's animal (docs/superpowers/specs/assets/2026-10-20-apex-anatomy.jpg, -reference-hires.jpg) built
skeleton-first (docs/superpowers/specs/2026-10-21-vesper-skeleton-design.md): ONE FlowBody chain from the head's tip to
the tail's tip (the head = its first four joints, stiff but jointed), Leg2Bone wing arms (a short upper arm, a very long
forearm to the ground) carrying DigitWing wings (four long jointed finger chains + a forward thumb claw), DrakeLeg
digitigrade hind legs, Eyes. Skin task 4: an ImplicitSkin body (F3 still shows the skeleton; the per-joint radii below feed the
future skin's).

Rev 2 (docs/superpowers/specs/2026-10-21-vesper-proportions-design.md): high hips, the hump the highest point, the neck
nearly level to a short head (closer joints: the profile's `spacing` channel), a very long tail reaching the ground, a long
metatarsus, the knuckles planted ahead of the chest and out wide, long strides. NOT a pterosaur (the spec's anti-goal list).

THE NUMBERS ARE FOR TUNING: every number below is at scale 1 in metres (lengths x SCALE in the game, times x sqrt SCALE).
Change one, run this file, and the asset is rewritten (editing Config/Creatures/Vesper.asset in play mode respawns
Vesper too, but this file is the source - an asset edit is lost the next time it runs).

Run it:  python Vesper.py <Assets/TerrainGen>    (writes Config/Creatures/Vesper.asset; its .meta and guid are kept)
then     creature_kit.py check Vesper            and   creature_kit.py test CreatureVesperTests

The Vesper Tuner (Unity: Marching Cubes / Vesper Tuner, rev 3 task 5) saves Vesper.tuning.json next to this file: the
tuned values only, keyed by the tunable names below (T(...) / J(...): the constant's own name, or PROFILE_<key>_<field>
for the spine's profile keys). They are loaded as overrides after the defaults; without the file the asset is exactly
the defaults'. An unknown name or a value of the wrong shape is an error. Options:
         --tuning <file>    another tuning file          --no-tuning       ignore Vesper.tuning.json
         --list-tunables    print every tunable and its default (JSON) and exit
(in-process, e.g. tests: the environment variable VESPER_TUNING names the file; empty = none)
"""
import json
import math
import os
import sys

# kityaml (the creature-kit skill's scripts): CREATURE_KIT_SCRIPTS, else the project's .claude/skills above this tree
# (Assets/TerrainGen/Tools~/SpeciesGen -> the project root; a worktree without .claude: set CREATURE_KIT_SCRIPTS)
_here = os.path.dirname(os.path.abspath(__file__))
for _d in [os.environ.get('CREATURE_KIT_SCRIPTS'),
           os.path.join(_here, '..', '..', '..', '..', '.claude', 'skills', 'creature-kit', 'scripts'),
           os.path.join(_here, '..', '..', '..', '..', '..', '..', 'MarchingCubes', '.claude', 'skills', 'creature-kit', 'scripts')]:
    if _d and os.path.isfile(os.path.join(_d, 'kityaml.py')):
        sys.path.insert(0, _d)
        break
import kityaml as K  # noqa: E402


# ================================================================ the tuner's overrides (Vesper.tuning.json)
def _tuning_path():
    if __name__ == '__main__':
        args = sys.argv[1:]
        if '--no-tuning' in args:
            return ''
        if '--tuning' in args:
            i = args.index('--tuning') + 1
            if i >= len(args) or args[i].startswith('--'):
                sys.exit('usage: Vesper.py <Assets/TerrainGen> [--tuning <file> | --no-tuning] [--list-tunables]')
            return args[i]
        return os.path.join(_here, 'Vesper.tuning.json')
    return os.environ.get('VESPER_TUNING', '')


_TUNING_FILE = _tuning_path()
_TUNING = {}
if _TUNING_FILE and os.path.isfile(_TUNING_FILE):
    with open(_TUNING_FILE, encoding='utf-8') as _fh:
        _TUNING = json.load(_fh)
    if not isinstance(_TUNING, dict):
        sys.exit('%s: a JSON object of tunable name -> value' % _TUNING_FILE)
TUNABLES = {}       # every tunable: name -> its default (in declaration order)
_USED, _ERRORS = set(), []


def _isnum(x):
    return isinstance(x, (int, float)) and not isinstance(x, bool)


def T(name, default):
    """A tunable number, or a tuple / list of numbers (the same length): the override if Vesper.tuning.json has one."""
    if name in TUNABLES:
        raise ValueError('tunable %s declared twice' % name)
    TUNABLES[name] = default
    if name not in _TUNING:
        return default
    v = _TUNING[name]
    _USED.add(name)
    if isinstance(default, (tuple, list)):
        if not (isinstance(v, list) and len(v) == len(default) and all(_isnum(x) for x in v)):
            _ERRORS.append('%s: %r is not %d numbers (the default is %r)' % (name, v, len(default), default))
            return default
        return tuple(v) if isinstance(default, tuple) else list(v)
    if not _isnum(v):
        _ERRORS.append('%s: %r is not a number (the default is %r)' % (name, v, default))
        return default
    return v


def J(name, default):
    """A tunable whole number (a spine joint): the override if Vesper.tuning.json has one."""
    v = T(name, default)
    if name in _TUNING and v is not default:
        if float(v) != int(v):
            _ERRORS.append('%s: %r is not a whole number (a joint)' % (name, v))
            return default
        return int(v)
    return v


def _tuning_done():
    """After every tunable is declared: an unknown name or a bad value is an error (nothing is written)."""
    unknown = sorted(k for k in _TUNING if k not in TUNABLES)
    problems = _ERRORS + ['%s: no such tunable in Vesper.py' % k for k in unknown]
    if problems:
        sys.exit('%s:\n  %s' % (_TUNING_FILE, '\n  '.join(problems)))


# (Vesper from the model, 2026-10-28; the user: "take his model, reuse the good parts, and recreate it using our way of
# creating creatures") VesperModel.json, written by VesperModel.py from the coworker's WingWalker model (its bind pose): the
# spine's joint spacing and standing heights, the skin's polar body sections, the hind legs' profiles, the head's signed-
# distance grid, the sockets, the limb lengths and the eyes - all at scale 1 (the model's metres x its modelScale 0.5). The
# defaults below that come from it say so (MODEL[...]); rerun VesperModel.py only when the model or the slicing changes.
with open(os.path.join(_here, 'VesperModel.json'), encoding='utf-8') as _fh:
    MODEL = json.load(_fh)
_SK = MODEL['skeleton']
# (Vesper around the model's stance, 2026-10-28; the user: "rebuild it around the default stance of the wing walker")
# VesperStance.json, written by VesperStance.py from the WingWalker as it stands in its file (nothing re-posed): our spine
# on the mesh's own centre line, each limb on the model's own joints per side, every cross-section cut there, the head.
# It supersedes VesperModel.json's skeleton, spine and sections (MODEL stays for what it alone still holds).
_model_skin = os.path.join(_here, 'VesperModelSkin.json')
MODEL_SKIN = json.load(open(_model_skin, encoding='utf-8')) if os.path.isfile(_model_skin) else None
MODEL_NO_MESH = bool(os.environ.get('VESPER_NO_MODEL'))   # the re-bake's first step: everything but the mesh (its bones may move)
# (2026-10-28; the user: the blades "are actually the folded wings ... it is this folded up skin that it is flying with", and
# the club "as one piece") the WingWalker's rig as the model reads: a one-piece club (HAND_SEGMENTS 1) and no blade chains -
# folded on the ground the wing's fingers lie on the blade's line (DigitWing.foldLine*, VesperModelSkin.json) and the blade's
# skin rides them out into the wing. Re-bake: VESPER_NO_MODEL=1 Vesper.py -> the bind dump -> VesperModelSkin.py -> Vesper.py
MODEL_RIG = True
with open(os.path.join(_here, 'VesperStance.json'), encoding='utf-8') as _fh:
    STANCE = json.load(_fh)
_SK = dict(_SK)
_SK.update(STANCE['skeleton'])
_SIDES = STANCE['sides']          # per side (L, R): sockets, lengths, rests - the model's stance is asymmetric
# (2026-10-28; the user: "the creature should be symmetrical. The right side of the vesper looks best") one side is the
# source: the other side's sockets, lengths and rests are its own (the side values are already outward, x > 0), its stance
# limb points mirrored in their socket joint's bind frame, its folded line and its half of the model mesh mirrored too
# (VesperModelSkin.py). None = each side its own (the model as it stands).
SYMMETRIC_FROM = 'R'
if SYMMETRIC_FROM:
    _SIDES = {t: dict(_SIDES[SYMMETRIC_FROM]) for t in ('L', 'R')}


def _joint_frame(joints, i):
    """The bind's frame of spine joint i (CreatureSim's rule, VesperStance.spine_frames): right, up, forward."""
    f = (0.0, 0.0, 1.0) if i == 0 else tuple(a - b for a, b in zip(joints[i - 1], joints[i]))
    n = math.sqrt(sum(x * x for x in f)); f = tuple(x / n for x in f)
    u = (0.0 - f[0] * f[1], 1.0 - f[1] * f[1], 0.0 - f[2] * f[1])
    n = math.sqrt(sum(x * x for x in u)); u = tuple(x / n for x in u)
    r = (u[1] * f[2] - u[2] * f[1], u[2] * f[0] - u[0] * f[2], u[0] * f[1] - u[1] * f[0])
    return r, u, f


def _mirror_in_joint(joints, i, p):
    """A bind-world point mirrored across spine joint i's own midplane (its local x negated)."""
    r, u, f = _joint_frame(joints, i)
    d = [a - b for a, b in zip(p, joints[i])]
    x, y, z = (sum(a * b for a, b in zip(d, r)), sum(a * b for a, b in zip(d, u)), sum(a * b for a, b in zip(d, f)))
    return [round(joints[i][k] - x * r[k] + y * u[k] + z * f[k], 5) for k in range(3)]


def _side(tag, key, mean):
    """The side's own value from the model as the tunable mean plus the model's side difference (per component)."""
    v = _SIDES[tag][key]
    m = [0.5 * (a + b) for a, b in zip(_SIDES['L'][key], _SIDES['R'][key])] if isinstance(v, list) else 0.5 * (_SIDES['L'][key] + _SIDES['R'][key])
    if isinstance(v, list):
        return tuple(round(float(mm + (x - y)), 4) for mm, x, y in zip(mean, v, m))
    return round(float(mean + (v - m)), 4)


def _mean(key):
    v = _SIDES['L'][key]
    if isinstance(v, list):
        return tuple(round(0.5 * (a + b), 4) for a, b in zip(_SIDES['L'][key], _SIDES['R'][key]))
    return round(0.5 * (_SIDES['L'][key] + _SIDES['R'][key]), 4)

SCALE = 4.0                # the whole animal x this: ~20.9 m from the snout to the tail tip (the long ribbon tail; rev 3: 12.4)

# ================================================================ the spine: ONE chain, head tip .. tail tip (FlowBody)
# Rev 2 (docs/superpowers/specs/2026-10-21-vesper-proportions-design.md; the user: "the backside sits high, there is a
# hump, and then it is quite flat to the head"): a humpbacked build - high hips, the hump the highest point just behind
# the shoulders, the neck to the head nearly level, a short head and neck by CLOSER joints (not fewer: per-joint spacing,
# the profile's `spacing` channel), a very long tail reaching the ground. NOT a pterosaur (the spec's anti-goal list):
# never high shoulders with the back sloping to low hips and the head the peak.
#
#   part                       joints   spacing   length
#   head (snout .. skull)      0..3     0.05      ~0.2 with the cap
#   neck                       4..10    0.06      ~0.42
#   trunk (shoulder..hump..hips) 11..16 0.1       ~0.6
#   tail                       17..47   0.1       ~3.2 with the tip (the user, after the long ribbon tail's 4.0: "a
#                                                 little too long" - ~20 % shorter, 56 -> 48 joints)
# The tail (the user: "make the tail way longer, and have it go thin at the beginning, as it turns into a ribbon, then
# make it thicker (width/height of the ribbon), and then be thinner again towards the tip"): 18 more joints at the same
# 0.1 spacing (more joints, not longer ones: the ribbon bends smoothly). Its profile below: thick at the root, a quick
# narrowing (the tail's neck, 8 joints behind the hips), then a flat VERTICAL ribbon (an eel's or a newt's tail fin;
# the user: taller than wide) deepening to a broad section (half height 0.09 x half width 0.024) two thirds of the way
# down, then tapering to a fine tip trailing on the ground. The ribbon keys carry blade 1 (FlowBody: an oval is at most
# ovalMaxAspect = 2 x as tall as wide; blade stretches it to the full half height); blade runs 0 at the tail's neck to 1
# at the ribbon (the profile's monotone cubic). The keys' half width / half height are tunable (PROFILE_10..12).
N = 48                      # joints, head to tail (56 -> 48: the tail ~20 % shorter, the user)
SPACING = 0.1               # metres between joints where a key gives no spacing of its own (the trunk and tail)
HEAD_CAP = 0.06             # the chain closes this far ahead of joint 0 (the snout's tip)
TAIL_TIP = 0.14             # the tail's last bit behind the last joint
HEAD_JOINTS = 4             # joints 0..3 are the head: stiff (HEAD_BEND) but jointed - not a rigid block
HEAD_BEND = 5               # deg: the head joints' bend limit (cone half-angle; the tests demand <= 6)
SHOULDER = 11               # the chest joint: the wing arms hang here (and the flight's girdle); the neck is 4..10
HIPS = 16                   # the hind legs hang here (the trunk is 11..16: shoulder, hump, hips)
TAIL_ROOT = 17              # the tail starts here: 31 joints + the tip


def at(joint=0, offset=(0, 0, 0), side=0):
    return {'joint': joint, 'side': side, 'offset': K.V(*offset), 'slot': 0}


SIDES = ((-1, 'L'), (1, 'R'))    # (the stance) each limb its own part per side: ids <id>.L / <id>.R, as mirror makes them


def key(j, half_width, half_height, height, bend, spacing):
    """A profile key at joint j (fractional: between joints): the joint's radii (half width, half height - the future
    skin), its height above the ground when standing (metres), its bend limit (deg), and the segment length here
    (metres; each segment takes the curve's value at its midpoint, j + 0.5 for the segment j -> j + 1). Joints and
    segments between keys are interpolated smoothly (a monotone cubic: no overshoot)."""
    return {'t': round(j / (N - 1), 6), 'halfWidth': half_width, 'halfHeight': half_height, 'clearance': height,
            'bendLimitDeg': bend, 'spacing': spacing,
            'hump': 0, 'keel': 0, 'flank': 0, 'blade': 0, 'keelForward': 0}


# The stance: the head carried forward at about the shoulders' height and level (rev 2 ~0.86-0.88; rev 3 HEAD_H), the neck
# nearly flat, the trunk rising from the shoulders (0.85) to the hump (rev 2 ~0.92, joints 12-14; rev 3 HUMP_H at 12) and
# falling to the high hips (0.80), the long tail sweeping down to the ground (its tip ~0.08). The spacing: 0.05 in the head, 0.06 in the neck, then ramped up to
# the trunk's 0.1 over the neck's base and the chest (0.062 -> 0.0765 -> 0.094 -> 0.1: neighbours at most 1.25 x apart,
# FlowBody.MaxSpacingStep - no visible kink), the keys at those segments' midpoints (j + 0.5).
# Rev 3 (docs/superpowers/specs/2026-10-22-vesper-rev3-design.md goal 3; the user: "decrease how humpy the hump is and
# lower it" - the hump's mass comes from the hump bone, Task 2): the spine's hump 0.92 -> HUMP_H, one joint nearer the
# shoulders (SHOULDER + 2 -> + 1), the back nearly level from the shoulders (0.85) to the hips (0.80)
# (CreatureVesperTests.Vesper_Profile_Humpbacked: the peak <= the shoulder + 0.04, no trunk joint > 0.05 above the
# shoulder-to-hips line); the head and neck 0.88 -> HEAD_H so they stay below the lowered peak (no head-high pterosaur cue).
# (from the model) the keys' half widths / half heights, standing heights and spacing are the WingWalker's
# (VesperModel.json spine: its sections at the keys' joints; the heights of its axis straightened into our stand - the
# trunk falling from the shoulders to the hips as the model's does, the head level at the skull's height, the tail
# sweeping down to the ground; the spacing carrying each region's length - head 0.47, neck 0.84, trunk 0.39, tail 2.68
# m - smoothly, neighbours <= 1.16 x apart). The bend limits are ours.
_MS = STANCE['spine']
# (the stance) one key per segment at its midpoint (VesperStance.json: the model's spacing, closer where its spine bends);
# the bend limits are ours, interpolated over the old 13 keys' places
_BEND_AT = ([0, 3, 4.5, 9.5, 10.5, 11, 11.5, 12, 16, 19, 22.5, 33.5, 47], [HEAD_BEND, HEAD_BEND, 14, 12, 11, 10, 10, 10, 12, 18, 20, 24, 28])
_BENDS = [round(float(__import__('numpy').interp(j, *_BEND_AT)), 2) for j in _MS['keyJoints']]
PROFILE = [key(j, w, h, c, b, s) for j, w, h, c, b, s in
           zip(_MS['keyJoints'], _MS['keyHalfWidth'], _MS['keyHalfHeight'], _MS['keyClearance'], _BENDS, _MS['keySpacing'])]
for _k in PROFILE:
    if _k['t'] * (N - 1) >= 22.5:
        _k['blade'] = 1         # the tail's ribbon: the full half height (not capped at ovalMaxAspect x the half width)
# the tuner's per-key overrides: PROFILE_<i>_<field>, i = the key's place in PROFILE (0 = the snout's tip .. 12 = the
# tail's tip); the keys' places along the spine (t) are fixed. Keys 0..9 keep their places (the user's tuning names
# them); the tail's keys follow from 10.
for _i, _k in enumerate(PROFILE):
    for _f, _n in (('clearance', 'HEIGHT'), ('halfWidth', 'HALF_WIDTH'), ('halfHeight', 'HALF_HEIGHT'),
                   ('spacing', 'SPACING'), ('bendLimitDeg', 'BEND')):
        _k[_f] = T('PROFILE_%d_%s' % (_i, _n), _k[_f])

# (2026-10-29; the user: the walk is "just tiptoeing", strides "way longer") the front carried lower than the model's
# stance: the model stands on fully straight arms (the wrist at full stretch), leaving the walking arm almost no swing
# before it counts as stretched. The shoulders drop FRONT_CROUCH (scale 1), fading to nothing at the hips.
FRONT_CROUCH = T('FRONT_CROUCH', 0.12)
for _k in PROFILE:
    _j = _k['t'] * (N - 1)
    _k['clearance'] = round(_k['clearance'] - FRONT_CROUCH * min(1.0, max(0.0, (HIPS - _j) / (HIPS - 10))), 4)

sp = K.Species('Vesper', scale=SCALE)

sp.add_part('FlowBody', {
    'id': 'body', 'at': at(), 'mirror': 0,
    'spacing': SPACING, 'headCapLength': HEAD_CAP, 'tailTipLength': TAIL_TIP, 'jointCount': N,
    'profile': PROFILE,
    'rigidHeadJoints': 0,   # off: the head is the chain's stiff front (HEAD_BEND), not one rigid block
    'humpSharpness': 8, 'keelSharpness': 6, 'bladeExponent': 4, 'ringSegments': 24, 'ringsPerSegment': 3,
    'tailColourFrom': 1, 'dorsalStripeTo': 0, 'dorsalStripeWidthDeg': 30, 'tailKind': 'tailfan',
    'dorsalStripeKind': 'dorsalstripe', 'ovalMaxAspect': 2,
    'restAtStance': 1,      # bound as it stands (the hump, the high hips, the tail sweeping down)
})

# ================================================================ the wing arms (walked on, folded) - Leg2Bone
# The anatomy picture: a short upper arm, a very long forearm to the ground. Rev 2: the knuckles carry all the front
# weight, planted well AHEAD of the shoulders and out to each side (the chest hangs between the arms: a heavy, broad,
# low-slung front - not a pterosaur's upright narrow stance), the elbow up and back (pole; rev 3: low, below). The forearm grew with the
# shoulders' height (0.52 -> 0.85) so it reaches the ground ahead: 0.9 (the spec's "~0.8"), and the socket sits 0.12 below
# the shoulder joint on the chest's side (0.02 above it in step 1). The planted knuckles' range along the body is what the
# reach leaves ahead of the socket; with the forearm 0.8 and the socket at -0.06 the knuckles could plant at most ~0.47
# ahead (91 % of the reach), too little for knuckles ~0.45 ahead on average AND long strides around them; 0.9 and -0.12
# give ~0.70 (CreatureVesperTests: knuckles 0.46 ahead, 0.38 out; strides 0.55).
# Rev 3 (docs/superpowers/specs/2026-10-22-vesper-rev3-design.md goal 1; the user: "make the upper arm go downwards, not
# upwards from the shoulder - the elbow is way too high up right now"; CreatureVesperTests.Vesper_Elbow_BelowShoulder: the
# elbow >= 0.25 x the upper arm below the socket every tick, standing and in a weaving walk). Rev 2's elbow stood
# 0.45-0.89 x the upper arm ABOVE the socket. Three changes (the controller's rulings, task-1 report):
# - the pole (0.2, 1, -0.4) -> ARM_POLE, back-dominant and a little down. A down / down-back pole lies along a hanging
#   upper arm and the bone's roll (the pole projected off the bone) flips, the hand bone with it, and the thumb plant
#   then put the claw 60-75 mm into the ground. One pole for the ground and the air: in flight the folded elbow points
#   back and slightly down.
# - the upper arm 0.25 -> ARM_UPPER, the forearm 0.9 -> ARM_FOREARM: in turns and at a step's lift-off the knuckles come
#   within ~0.7 m of the socket, and a short upper arm on a long forearm then folds up past level whatever the pole
#   (scanned, least elbow drop x the upper arm / arm stride m: 0.25 / 0.9: -0.50 / 0.47; 0.3 / 0.85: -0.32 / 0.51;
#   0.32 / 0.8 + socket back 0.15: 0.48 / 0.36; 0.38 / 0.95 + back 0.15: -0.07 / 0.54; 0.45 / 0.7 + back 0.1: 0.36 /
#   0.47; 0.45 / 0.75 + back 0.1: 0.33 / 0.51, chosen; 0.48 / 0.72: 0.39 / 0.51)
# - the socket ARM_SOCKET_Z back (0 -> -0.1): the knuckles stay ahead of it; the wing's restTip moves with it, so the
#   flight's stroke circle (wrist - socket) is rev 2's. restOffset unchanged (knuckles ~0.43 ahead, 0.38 out).
# Rev 3 task 2b (the user: "broader shoulders"; CreatureVesperTests.Vesper_Shoulders_Broader: the socket >= 1.3 x task 2's
# 0.1 out): the sockets ARM_SOCKET_X out (0.1 -> 0.15), the knuckles out with them (ARM_REST_X 0.38 -> 0.43: the same
# 0.28 from socket to knuckles across). Broader alone (0.15, knuckles 0.38) the stepping arm passed under its socket in the
# weaving walk's turns and the elbow rose to 0.23 x the upper arm below it (Vesper_Elbow_BelowShoulder wants >= 0.25).
# Scanned (least elbow drop seeds 1/2/3 x the upper arm, the arms' mean stride m): knuckles 0.43: 0.24/0.43/0.30, 0.508;
# + rest z 0.65: 0.35/0.41/0.39, 0.473; socket z -0.13: 0.31/0.33/0.31, 0.430 (13 strides: under 0.45); -0.15: 0.35/0.37/0.37,
# 0.473; -0.15 + rest z 0.62: 0.39/0.44/0.41, 0.475 (chosen; the same with each socket and knuckle 1 mm off: 11 strides,
# not a count on the edge). The wing's restTip moves with the socket (the stroke circle, wrist - socket, is rev 2's).
ARM_POLE = K.V(*T('ARM_POLE', (0.2, -0.3, -1)))
# (from the model) the socket where the WingWalker's arm leaves its shoulder girdle, in the arm joint's frame (both sides
# averaged), the upper arm and the forearm its bones' (our lean arm runs inside its folded-wing tube)
ARM_JOINT = J('ARM_JOINT', 10)   # the wing arms' (and the wings') spine joint (the model: the arm sockets' place on the spine)
ARM_SOCKET_X = T('ARM_SOCKET_X', _mean('armSocket')[0])        # the socket out from the shoulder joint (task 2: 0.1; body slim: 0.17)
ARM_REST_X = T('ARM_REST_X', _mean('armRest')[0])          # the planted knuckles out from the shoulder joint (restOffset x; task 2: 0.38)
ARM_REST_Z = T('ARM_REST_Z', _mean('armRest')[2])          # ... and ahead of it (restOffset z; task 2: 0.6)
ARM_SOCKET_Z = T('ARM_SOCKET_Z', _mean('armSocket')[2])           # the socket along the body from the shoulder joint (rev 2: 0, rev 3 task 1: -0.1)
ARM_SOCKET_Y = T('ARM_SOCKET_Y', _mean('armSocket')[1])       # the socket below the shoulder joint (rev 2: -0.12)
ARM_UPPER = T('ARM_UPPER', _mean('armUpper'))          # upper arm (shoulder -> elbow); rev 2: 0.25, motion pass 2: 0.21
ARM_FOREARM = T('ARM_FOREARM', _mean('armForearm'))         # forearm (elbow -> wrist, which is the foot it walks on); rev 2: 0.9, motion pass 2: 0.43
_ARM_PART = ({
    'id': 'arm', 'at': at(ARM_JOINT, (ARM_SOCKET_X, ARM_SOCKET_Y, ARM_SOCKET_Z)), 'mirror': 1,
    'role': 0, 'gaitGroup': -1,
    'restOffset': K.V(ARM_REST_X, 0, ARM_REST_Z),   # where the planted knuckles rest from the shoulder joint (out, up, forward)
    # the walking step: long strides (step 1: threshold 0.14, 0.3 s, lift 0.06, strides 0.25 m) - the knuckles lift 0.32
    # behind their rest and land a little ahead of it (overshoot). Scanned with the hind legs' (Vesper_Strides_Longer,
    # m at scale 1, arms / legs): rest z 0.45 + no overshoot 0.55 / 0.28 (knuckles 0.25 ahead); z 0.55 0.58 / 0.61 (0.40
    # ahead); z 0.6 + overshoot 0.08 0.55 / 0.59 (0.46 ahead: chosen); z 0.65 0.44 / 0.52 (the reach's end throttles it)
    'stepThreshold': T('ARM_STEP_THRESHOLD', 0.32), 'stepDuration': T('ARM_STEP_DURATION', 0.45),
    'stepLift': T('ARM_STEP_LIFT', 0.1), 'overshoot': T('ARM_OVERSHOOT', 0.08),
    'footLength': 0, 'toeCount': 0,
    'forwardSwingLimitDeg': 0, 'backSwingLimitDeg': 0, 'kneeRangeDeg': 0, 'kneeFlexDeg': 0,
    'upperLength': ARM_UPPER, 'lowerLength': ARM_FOREARM,
    'upperRadius': T('ARM_UPPER_RADIUS', 0.04), 'lowerRadius': T('ARM_LOWER_RADIUS', 0.03),   # joint radii (the future skin)
    'pole': ARM_POLE,                           # which way the elbow points (out, up, forward)
    # (motion pass 2, the user: "make the wingarms shorter so that they go down from the shoulders more") a strut: the planted
    # arm stands nearly straight under the shoulder, at up to this share of its reach; the clocked gait lowers the shoulders
    # over it (Leg2Bone.strutReach: the vault) instead of stepping it at 0.91 of its reach
    'strutReach': T('ARM_STRUT', 0.98),
    'kneeBlend': 0,
    'ankleHeight': 0, 'clawLength': 0, 'clawCurveDeg': 0, 'toeWeb': 0, 'digitigrade': 0, 'thighMass': 0, 'scutes': 0,
    'spurLength': 0,
})


GAIT_REACH = T('GAIT_REACH', 0.9)   # (the stance) a limb's gait rest at most this share of its reach from its socket


GAIT_REACH_HIND = 0.75   # ... the hind legs' (fixed: the model's hind rests are well inside it)


# (2026-10-29) the wing arms' gait rest at most this share of their reach (kept below the gait's 91 % stretch trigger)
ARM_GAIT_REACH = T('ARM_GAIT_REACH', 0.9)   # (0.97 put the rest past the gait's 91 % stretch: the arms re-stepped standing)


def _reachable(sock, rest, reach, joint, lift, share=None):
    """(the stance) a foot's gait rest pulled in toward its socket (along the ground) until the limb - from the socket to
    the rest raised by `lift` (the hock, the held-up wrist) - spans at most GAIT_REACH of its reach (the model's stance
    reaches the left knuckles out at full stretch: the gait would slide them)."""
    clear = STANCE['skeleton']['jointHeights'][joint]
    dy = -clear + lift - sock[1]
    for _ in range(60):
        dx, dz = rest[0] - sock[0], rest[2] - sock[2]
        if (dx * dx + dy * dy + dz * dz) ** 0.5 <= (share or GAIT_REACH) * reach:
            break
        rest = (sock[0] + dx * 0.97, rest[1], sock[2] + dz * 0.97)
    return tuple(round(float(x), 4) for x in rest)


def _arm_side(tag):
    """(the stance) one side's socket, bone lengths and knuckle rest: the tunables' mean plus the model's side."""
    sock = _side(tag, 'armSocket', (ARM_SOCKET_X, ARM_SOCKET_Y, ARM_SOCKET_Z))
    rest = _side(tag, 'armRest', (ARM_REST_X, 0, ARM_REST_Z))
    up, fo = _side(tag, 'armUpper', ARM_UPPER), _side(tag, 'armForearm', ARM_FOREARM)
    return sock, up, fo, _reachable(sock, (rest[0], 0, rest[2]), up + fo, ARM_JOINT, _SK['wristHeight'], ARM_GAIT_REACH)


for _sd, _tag in SIDES:
    _sock, _up, _fo, _rest = _arm_side(_tag)
    sp.add_part('Leg2Bone', dict(_ARM_PART, id='arm.' + _tag, at=at(ARM_JOINT, _sock, _sd), mirror=0,
                                 upperLength=_up, lowerLength=_fo, restOffset=K.V(*_rest)))

# ================================================================ the hind legs (digitigrade) - DrakeLeg
# Rev 2: the high hips (0.80) stand on long legs - a longer thigh and shin and a much longer metatarsus (the hock raised
# 0.30 off the toes); the foot plants under the hip (0.1 ahead of the hip joint: its stride runs from ~0.3 ahead to ~0.3
# behind). The socket sits 0.1 below the hip joint (0.05 in step 1): the leg's reach along the body grows with the drop
# it does not have to cover (the stride).
HIND_JOINT = J('HIND_JOINT', HIPS)               # the hind legs' (and their toes') spine joint
HIND_SOCKET = T('HIND_SOCKET', _mean('hipSocket'))  # the hip socket from the hip joint (out, up, forward; from the model)
HIND_REST = T('HIND_REST', (_mean('hindRest')[0], 0, _mean('hindRest')[2]))       # the foot's rest from the hip joint (out, up, forward)
HIND_THIGH_LEN = T('HIND_THIGH', _mean('thigh'))    # thigh (from the model; motion pass 2: 0.28)
HIND_SHIN_LEN = T('HIND_SHIN', _mean('shin'))       # shin (from the model; motion pass 2: 0.38)
_HIND_PART = ({
    'id': 'hind', 'at': at(HIND_JOINT, HIND_SOCKET), 'mirror': 1,
    'role': 0, 'gaitGroup': -1,
    'restOffset': K.V(*HIND_REST),          # where the foot rests from the hip (out, up, forward): under the hip
    # the walking step: long strides (step 1: threshold 0.16, 0.25 s, lift 0.06, strides 0.25 m); it lands well ahead
    # (overshoot 0.2) since the stride's back end is the thigh's swing limit
    # (the motion pass, the user: "hind legs are lifting too much"; the foot skims forward low: lift 0.1 -> 0.05. NOTE the
    # tuner's HIND_STEP_LIFT (0.264) overrides this default until it is removed from Vesper.tuning.json. With the clocked
    # walk (Walk.clockStride below) the step's threshold, duration and overshoot are the clock's, not these)
    'stepThreshold': T('HIND_STEP_THRESHOLD', 0.4), 'stepDuration': T('HIND_STEP_DURATION', 0.45),
    'stepLift': T('HIND_STEP_LIFT', 0.05), 'overshoot': T('HIND_OVERSHOOT', 0.2),
    'footLength': T('HIND_FOOT', 0.12), 'toeCount': 0,
    # the joint limits: the hump falls to the hips, so the hip joint's frame is pitched ~31 deg nose-up and the thigh's
    # rest direction measured in it is already ~39 deg off the flat reference; a 0.3 m stride behind the rest swings it
    # ~60 deg more. At the default 55 deg the swing limit lifted every hind foot ~0.16 behind its rest (strides 0.28 m;
    # back 65, the foot resting 0.05 ahead: 0.34); back 90: 0.59 (chosen; the foot lifts ~0.31 behind, the limb at 85-90 % of its reach); the
    # knee deviates up to ~43 deg there (the default 35 lifted it early too: 60)
    'forwardSwingLimitDeg': 0, 'backSwingLimitDeg': T('HIND_BACK_SWING', 90), 'kneeRangeDeg': T('HIND_KNEE_RANGE', 60), 'kneeFlexDeg': 0,
    # (dragon legs 2026-10-26, the user: "not like actual legs of an animal") a digitigrade Z: a short steep thigh mostly in
    # the haunch (0.28 -> 0.24), the shin the longest bone (0.32 -> 0.36), the metatarsus ~0.6 x the shin (HIND_HOCK
    # 0.30 -> 0.22), the knee forward and in (HIND_POLE x 0.3 -> 0.15: in under the belly, not splayed like a lizard's; 0.08 put the knee against the keel's end)
    'upperLength': HIND_THIGH_LEN, 'lowerLength': HIND_SHIN_LEN,   # thigh, shin (from the model)
    'upperRadius': T('HIND_THIGH_RADIUS', 0.034), 'lowerRadius': T('HIND_SHIN_RADIUS', 0.02),
    'pole': K.V(*T('HIND_POLE', (0.15, 0.1, 1.0))),                # the knee points forward, a little out
    'ankleHeight': T('HIND_HOCK', _mean('metatarsus')),            # the raised hock (digitigrade: the metatarsus; from the model)
    # the gait's limb ends on the hock (DrakeLeg.walkOnHock -> LegSpec.hockInReach): the hip socket stands 0.7 high,
    # more than thigh + shin (0.6); off, the gait (which read the limb ending on the toes) could not reach the ground -
    # the hips drooped to 0.66 and the planted feet slid (CreatureVesperTests.Red_Vesper_HockNotInReach)
    'walkOnHock': 1,
    # the digitigrade roll (the motion pass; the user: the hind legs should push it forward): through the stance the
    # metatarsus leans the hock forward of the toes as the foot goes behind the hip, the heel lifting onto the toes at the
    # push-off (DrakeLeg.hockRollDeg; the gait's hock-in-reach limb rolls with it, so the stance reaches further back)
    'hockRollDeg': T('HIND_HOCK_ROLL', 45),
    # (motion pass 2, the user's theropod reference: "a high ankle; a long, slim metatarsus angled slightly forward-down") the
    # standing metatarsus slanted, the hock behind the toes (DrakeLeg.hockLeanDeg; the roll above is added behind the hip, so
    # the push-off still ends ~30 deg forward)
    'hockLeanDeg': T('HIND_HOCK_LEAN', 15),
    'toes': 3, 'hallux': 1, 'talonLength': 0, 'talonCurveDeg': 110, 'haunch': 1.5,
})


def _hind_side(tag):
    """(the stance) one side's socket, bone lengths and foot rest: the tunables' mean plus the model's side."""
    rest = _side(tag, 'hindRest', HIND_REST)
    sock, th, sh, mt = (_side(tag, 'hipSocket', HIND_SOCKET), _side(tag, 'thigh', HIND_THIGH_LEN), _side(tag, 'shin', HIND_SHIN_LEN),
                        _side(tag, 'metatarsus', _HIND_PART['ankleHeight']))
    return sock, th, sh, mt, _reachable(sock, (rest[0], 0, rest[2]), th + sh, HIND_JOINT, mt, GAIT_REACH_HIND)


for _sd, _tag in SIDES:
    _sock, _th, _sh, _mt, _rest = _hind_side(_tag)
    sp.add_part('DrakeLeg', dict(_HIND_PART, id='hind.' + _tag, at=at(HIND_JOINT, _sock, _sd), mirror=0, upperLength=_th,
                                 lowerLength=_sh, ankleHeight=_mt, restOffset=K.V(*_rest)))

# The hind feet's bones (rev 3 task 2b; the user: "bones for the hind feet"): DrakeToes on each DrakeLeg (the same socket,
# mirrored) - its 3 forward toes and the hallux as chains of TOE_SEGMENTS bones, laid where DrakeLeg's mesh puts the toes
# (the forward toes fanned +-24 deg, lying on the ground; the hallux back and off it), rigid with the foot bone. TOE_RADIUS
# 0 = the mesh's rule (max(0.42 x the shin radius, 0.05 x footLength): 0.0084). CreatureVesperTests.Vesper_HindFeet_Bones.
# Larger feet, the toes straight from the leg (the user: "make the feet skeleton larger, and let the toes be attached
# directly to the leg"): DrakeToes.atLegEnd roots every digit at the leg's end (the foot point F3 draws the metatarsus to;
# before, the toes began at the ball 0.096 m ahead of it), the forward toes rising onto the ground within their first
# third; TOE_LENGTH (the middle toe; was 0.62 x HIND_FOOT = 0.074, the outer 0.058, the hallux 0.031) 0.13 = 1.75 x, and
# TOE_RADIUS (was the mesh's 0.0084) 0.016. CreatureVesperTests.Vesper_Toes_SpringFromLegEnd.
TOE_SEGMENTS = 2
TOE_RADIUS = T('TOE_RADIUS', 0.028)   # (dragon legs: 0.016 -> 0.023, thicker at the base, TOE_TIP_RATIO tapers it)
TOE_TIP_RATIO = T('TOE_TIP_RATIO', 0.45)     # the tip's radius x the root's (DrakeToes.tipRatio; 0 = 0.6)
TOE_KNUCKLE_PAD = T('TOE_KNUCKLE_PAD', 0.35)  # a pad under each toe joint (x its radius; DrakeToes.knucklePad; 0 = off)
TOE_LENGTH = T('TOE_LENGTH', _mean('toe'))     # (from the model: its toe bone)
for _sd, _tag in SIDES:
    sp.add_part('DrakeToes', {'id': 'toes.' + _tag, 'at': at(HIND_JOINT, _hind_side(_tag)[0], _sd), 'mirror': 0,
                              'segments': TOE_SEGMENTS, 'toeRadius': TOE_RADIUS, 'toeLength': _side(_tag, 'toe', TOE_LENGTH),
                              'atLegEnd': 1, 'tipRatio': TOE_TIP_RATIO, 'knucklePad': TOE_KNUCKLE_PAD})

# ================================================================ the wings: four finger chains + a thumb claw (DigitWing)
# The wing IS its fingers: each a jointed chain from the wrist, the four spanning the wing (the membrane comes later,
# between them). DigitWing's own proven defaults (Task 2) - the leading finger longest.
FINGER_LENGTHS = T('FINGER_LENGTHS', [1.6, 1.4, 1.2, 1.0])       # metres, leading finger first
FINGER_SPREAD = T('FINGER_SPREAD', [20, 42, 64, 86])            # deg behind the forearm, wing spread (the fan)
# deg, folded on the ground (back along the forearm). With the raised neck the chest pitches up, and DigitWing's default
# fold (160 .. 167.5) with lift 68 leaned the folded fingers in so far that the tips crossed over the back (a left tip
# 494 mm, scale 1, right of the spine). Scanned (least tip distance on its own side / left-right tip gap, mm at scale 1;
# CreatureVesperTests.Vesper_FoldedWingsStaySeparate wants >= 0 / >= 120): fold 160 lift 68: -494 / -744; lift 82 / 88
# alone: -365 / -311; fold 140 + lift 82: -143 / 65; fold 130 + lift 82: 2 / 363; fold 120 + lift 82: 118 / 520 (chosen);
# fold 125 + lift 88: 149 / 613. Moving the elbow (pole x 0 / 0.5) or the wrist (restOffset x 0 / 0.15) only made it worse.
# Rev 2 (the knuckles 0.6 ahead and 0.38 out, the forearm 0.9, the shoulders 0.85 and a hump behind them): the step-1
# fold 120 + lift 82 crossed again (-1073 / -136: a left tip 679 mm across the spine, walking) - the fingers stood up off
# a forearm that now leans forward from the shoulder, so standing up steeply tipped them in over the back. Rescanned
# (the same measures): fold 120 / 140 / 160 + lift 70: -826 / 223, -697 / -10, -411 / -124; + lift 55: -427 / 656,
# -351 / 368, -183 / 124; + lift 40: 32 / 1082, 44 / 751, 38 / 320; lift 45 with fold 110 / 120 / 130: -125 / 1073,
# -125 / 943, -113 / 791; lift 35: 149 / 1300, 147 / 1174 (chosen: fold 120 + lift 35), 142 / 1015; lift 25: 150 / 1235,
# 148 / 1116, 145 / 968. The fingers lie back along the forearm, standing up 35 deg, their tips behind the shoulders.
# Rev 3 task 2b (the user: the folded wings "lay almost flat, needs to be raised"; task 2's tips rested on the ground
# standing, 6 mm up, the finger roots 4 deg up standing and -4 walking): FOLD_DROOP (droopDeg, 8 -> 3: four joints each
# drooping 8 deg laid the long fingers down onto the ground), FOLD_LIFT (groundLiftDeg 35 -> 50) and the fold 120 -> 130.
# CreatureVesperTests.Vesper_FoldedWings_Raised (the roots' least mean rise >= 10 deg, the tips' mean >= task 2's + 0.1)
# and Vesper_FoldedWingsStaySeparate (>= 0 on its own side, >= 120 mm apart). Scanned (the broader shoulders; least root
# rise deg standing / walking, tips' mean m standing / walking, least on its own side mm): droop 3: 7.8 / -0.3, 0.14 / 0.18,
# 103; droop 0: 10.8 / 1.7, 0.29 / 0.31, 72; lift 45 + droop 3: 14.5 / 5.2, 0.28 / 0.30, 52; lift 50: 17.8 / 7.6, 0.34 /
# 0.36, 22; fold 110 + lift 45: 6.7 / -3.6, 0.11 / 0.16, -2 (crossed); fold 130 + lift 40: 18.7 / 10.1, 0.36 / 0.38, -;
# fold 130 + lift 45 + droop 3: 22.1 / 13.4, 0.43 / 0.45, 89; fold 140 + lift 45: 29.3 / 20.9, 0.58 / 0.59; fold 130 + lift
# 50: 25.5 / 16.5, 0.50 / 0.51. With the final shoulders (socket z -0.15, knuckles 0.62 ahead) lift 45 rose only 10.9 deg
# walking (the test's margin wants 12); lift 50: 28.8 / 13.6, 0.57 / 0.50, 83 (chosen). Higher reads as wings held up off the ground beside the hump; much higher (fold
# 140, lift 50) starts to read as raised sails.
FOLD_LIFT = T('FOLD_LIFT', 10)             # deg: groundLiftDeg, how steeply the folded fan stands up off the forearm (task 2b: 50; the tuck: 10)
FOLD_DROOP = T('FOLD_DROOP', 3)             # deg: droopDeg, how far gravity droops each folded finger joint (task 2: 8)
# The user: "making the wings in folded state curl more in towards the body almost" - FOLD_CURL (DigitWing.foldCurlDeg): each
# folded finger joint bends toward the spine, so the folded fingers wrap in round the body, more toward the tips (eased
# out inside the wrist's line, never across the spine). CreatureVesperTests.Vesper_FoldedWings_CurlIn (seed 1, standing
# + weaving walk; the tips' mean distance out from the spine on their own side, m at scale 1): curl 0: 1.470; 6: 1.297;
# 10: 1.136; 14: 0.946; 16 (chosen): 0.845; 18: 0.741; 22: 0.538 (the tips rise toward the back as they come in:
# 0.66 -> ~1.2 m mean height; the least own-side tip unchanged at -92 mm, the pre-existing walking cross).
# The tuck (the user, after the curl raised the tips onto the back - mean 1.18 m high: "something in the middle. It goes
# along the forearm, tucked under the forearm, but extends longer than the elbow"): the fingers fold almost straight back
# along the forearm (FINGER_FOLD 170..177.5), the fan barely lifted (FOLD_LIFT 10), no curl (FOLD_CURL 0: toward the spine
# is up over the back here), and FOLD_TUCK (DigitWing.foldTuckDeg) pitches every folded finger's root down so the bundle
# runs under the forearm's line instead of rising along it. CreatureVesperTests.Vesper_FoldedWings_Tucked (seed 1, standing
# + weaving walk, the forearm's frame from the elbow; tips' mean behind the elbow / above the forearm's line / out from it,
# m at scale 1, standing then walking; closest finger-to-hind-leg centrelines walking): the curled raise (lift 50, fold
# 130, curl 16): -0.23 / -0.20 (in front of the elbow), +0.94 / +0.85, 0.43, 384 mm; lift 0 + fold 170: 0.43, -0.04, 0.20,
# 6 mm, a tip 21 mm across the spine (turning); lift 1 + fold 175 + tuck 20: 0.38, -0.17, 0.35, a tip 112 mm across; lift
# 10 + fold 170 + droop 3, tuck 0: 0.34, +0.16 / +0.12 (above), 0.46; tuck 12 (chosen): 0.33 / 0.32, -0.105 / -0.140, 0.50
# / 0.48, tips 0.40 / 0.47 high, 5 mm (walking, a hind foot stepping forward under the bundle in a sharp turn; < 50 mm
# on 1.0 % of the walk's ticks; 393 mm standing), least on its own side 105 mm; tuck 20 (droop 0): -0.12 / -0.16, 1.8 %;
# curl 6 / 12 raised the tips back over the forearm (+0.09 / +0.27) and crossed walking.
FOLD_CURL = T('FOLD_CURL', 0)               # deg: foldCurlDeg, how far each folded finger joint curls in toward the body (0 = none; the curled raise: 16)
FOLD_TUCK = T('FOLD_TUCK', 0)              # deg: foldTuckDeg (0 = none; the stance: 12 -> 0, the bundle along the arm's tube, not below it)
FINGER_FOLD = T('FINGER_FOLD', [170, 172.5, 175, 177.5])
# The fold under the forearm (skin task 4; the user, on the skinned fold: "a thick fleshy bundle tucked under the forearm,
# running back past the elbow" - with the hand's knuckle on the ground the flight's folded fan splayed the fingers out from
# the forearm ~25 deg, tips ~0.5 m out, and the thick membrane hung from them like a cape): DigitWing.foldUnderForearm
# turns every folded finger's root onto the forearm's line run back from the knuckle toward the elbow (parallel to the body),
# FOLD_TUCK then pitches the bundle under it, and FOLD_STACK fans the fingers below one another (the leading one nearest the
# forearm) so the membrane between them folds as a narrow pleat. 0 = the earlier fold.
FOLD_UNDER = T('FOLD_UNDER', 1)
FOLD_STACK = T('FOLD_STACK', 0)               # deg: each finger after the leading one further down (the stance: 3 -> 0, one tight bundle, no pleated sail)
FOLD_SPLAY = T('FOLD_SPLAY', 8)               # deg: the bundle's line turned outward from parallel to the body (clears the
                                              # hind legs and the spine in turns: CreatureVesperTests.Vesper_FoldedWings_*)
# The landing flare's pose (deg; CreatureVesperTests.Vesper_LandingFlare_*): in the last 0.3 s x sqrt s before the
# touchdown the fan >= 0.9 x its cruise glide width, the wrist ahead of the shoulder, the hand >= 30 deg nose-up to the path.
# Measured (land seeds 1-3, the rock perch): the fan 81-85 deg (1.23-1.29 x the glide's 66), the wrist 0.9-1.4 m ahead,
# the drawn fingers 49-50 deg nose-up to the smoothed path (the cupped finger roots read ~5 deg under the hand's 55). Pitch 50 left 36 deg on
# land seed 1 (the margin wants >= 37.5). The hand is pitched to the descent's path (the velocity low-passed over 0.3 s x
# sqrt s, about one braking stroke): pitched on the body it stood 1-25 deg to the path (the braking strokes swing the
# velocity +-40 deg a beat); pitched to the raw velocity the held hand rocked with every stroke (up to 627 deg/s x sqrt s;
# 122-213 smoothed, the bound 300). Measured against the smoothed path: 49-50 deg. The blend in (CreatureWings, 0.15 s x sqrt s): 0.2 left a 0.82 s flare (land seed 2) half blended at the window's
# start (36 deg); 0.12 moved a finger tip 1.27 x its cruise step (Vesper_LandingFlare_NoPop wants <= 1.2); 0.15: 1.16.
# The thumb claw (rev 3 task 2b; the user: "can't really see it"): it walks on the thumb's tip (thumbPlant), so the thumb
# to the walked contact stays task 2's (thumbLength 0.08: a longer one raised the wrist on it, the elbow rose above the
# bound and the plant slid - 0.16-0.2 scanned with the forearm 0.66-0.75: elbow 0.05-0.32 x the upper arm, the contact
# sliding 1-9 % of the arm in half of them); a claw beyond the contact, CLAW_LENGTH forward along the arm's leading side,
# raised CLAW_RAISE off the ground and curling down CLAW_CURL to its point (a bat's thumb: it walks on the pad, the hooked
# claw held forward), thick (THUMB_RADIUS at the thumb's root, tapering to 0.3 x it at the point).
# CreatureVesperTests.Vesper_ThumbClaw_Visible: thumb + claw >= 2 x task 2's 0.0945, every joint but the point >= the
# leading finger tip's radius (0.0072), drawn by F3.
THUMB_RADIUS = T('THUMB_RADIUS', 0.02)        # the thumb's root joint radius (task 2: 0 = half the leading finger's, 0.009)
CLAW_LENGTH = T('CLAW_LENGTH', 0.12)         # the claw beyond the walked contact (task 2: none)
CLAW_SEGMENTS = 2
CLAW_RAISE = T('CLAW_RAISE', 30)            # deg: its first bone raised off the ground (in the air: off the hand's plane)
CLAW_CURL = T('CLAW_CURL', 70)             # deg: its curl down to the point
# The front feet (the user: "the forearm extends toward the ground, but not quite, and then bones curve down to contact
# the floor, and from there the tucked wings extend up under the forearm" - before, the forearm came down to the ground on
# the thumb claw's tip and the finger roots curved UP from there). DigitWing.handSegments: HAND_SEGMENTS short metacarpal
# bones (a new chain: the fingers' first segments are 0.22-0.38 m, too long for a hand, and the thumb has to stay a
# visible hook) curve down from the wrist - held HAND_HEIGHT above the walked contact and HAND_LEAN back toward the
# shoulder (WingSpec.groundHandHeight / groundHandLeanDeg: the flight draws the arm to it; the gait's planted point is
# still the contact, so the knuckle rest and the strides are unchanged) - bending HAND_CURL from the first bone to the
# last; the four fingers are rooted at the hand's end (the knuckle on the ground) and run back and up under the forearm
# (FOLD_TUCK), the thumb leaves the knuckle forward with the claw beyond it. It supersedes the thumb plant on the ground
# (groundWristLift / thumbPlant stay for the hand bone's flex). CreatureVesperTests.Vesper_FrontFeet_HandDown (seed 1,
# standing + weaving walk, with the user's tuning; the folded tips' mean behind the elbow standing / walking, the hand's
# first / last bone below the ground deg, the elbow's least drop x the upper arm - the thumb plant's: 0.13): height 0.15 +
# lean 25: 0.201 / 0.196 (Vesper_FoldedWings_Tucked wants 0.2), 46 / 76; lean 40: 0.13 / 0.14, 30 / 60; lean 10: 0.256 /
# 0.244, 63 / 87, elbow 0.09; lean 15: 0.238 / 0.229, 57 / 87, 0.08; height 0.12 + lean 10: 0.268 / 0.258, elbow 0.15, the
# fingers within 50 mm of a hind leg on 3.1 % of the walk; height 0.13 + lean 15 (chosen): 0.249 / 0.240, 57 / 87, elbow
# 0.12, the wrist 0.130 above the contact; + tuck 8: the tips only 0.09 / 0.13 under the forearm's line (0.17 / 0.22).
HAND_SEGMENTS = 1 if MODEL_RIG else 2
HAND_HEIGHT = T('HAND_HEIGHT', _SK['wristHeight'])          # the wrist above the contact (m; from the model: its clubbed hand)
HAND_LEAN = T('HAND_LEAN', 30)                # deg: the wrist back from over the contact (the stance: 15 -> 30; the model's clubs lean 49 / 57)
HAND_CURL = T('HAND_CURL', 30)                # deg: the hand's curve down (the stance: 60 -> 30; the model's clubs bend 28 / 35)
HAND_RADIUS = T('HAND_RADIUS', 0.035)         # the hand's joint radius at the wrist (0.7 x it at the knuckle)
# The thick wing membrane (skin task 3; the user: "thick, a little like a manta's wings"): with the ImplicitSkin (task 4)
# DigitWing meshes a fleshy two-sided shell from the four fingers back to the flank and the hind knee, plus the bat web from
# the arm to the chest (ThickMembrane), and the hand, the thumb and its claw. MEMBRANE_ROOT: its full thickness at the root
# (sunk half of it in the body: no seam); MEMBRANE_LEAD: along the leading finger (halving to its tip) and the bat web's
# free edge; MEMBRANE_TAPER: the trailing rim's thickness as a share of the root's; MEMBRANE_RIM_ROUND: the rim's rounded
# bulge past its line, x half its thickness (1 = a half round). Without the skin (SkeletonOnly) none of it is drawn.
MEMBRANE_ROOT = T('MEMBRANE_ROOT', 0.05)
MEMBRANE_LEAD = T('MEMBRANE_LEAD', 0.035)
MEMBRANE_TAPER = T('MEMBRANE_TAPER', 0.3)
MEMBRANE_RIM_ROUND = T('MEMBRANE_RIM_ROUND', 1.0)
# (skin task 4; the user: "narrow where the flying membrane is connected to the body, especially in the front side of the
# wing") MEMBRANE_ATTACH: the share of the flank (shoulder joint -> hip joint) the root runs along - before: all of it, the
# rim ending on the thigh; MEMBRANE_WEB_REACH: the front web's free edge this share of the way from the arm to the chest /
# neck base - before: all the way (a broad sheet to the chest). Its trailing edge: one smooth curve through the fingertips
# to the body (no scallops; the user: "like a manta's wing").
MEMBRANE_ATTACH = T('MEMBRANE_ATTACH', 0.5)
MEMBRANE_WEB_REACH = T('MEMBRANE_WEB_REACH', 0.35)
FLARE_SPREAD = T('FLARE_SPREAD', 20)          # the fan widened: the trailing finger this much further back (66 -> 86 deg leading to trailing)
FLARE_SWEEP = T('FLARE_SWEEP', 35)           # the wrist swept forward about the girdle's up (ahead of the shoulder)
FLARE_RAISE = T('FLARE_RAISE', 45)           # the wings held raised (stroke angle up; rev 3 task 3, the heavy landing's hard flare: rev 2 20)
FLARE_PITCH = T('FLARE_PITCH', 55)           # the hand pitched nose-up to the flight path (the air brake)
FLARE_CUP = T('FLARE_CUP', 8)
WING_WRIST = T('WING_WRIST', (0.5, 0.04, 0.04))   # the glide pose's wrist from the arm's socket (the wing's restTip)
              # each finger joint cups up toward this (deg; softly saturated at flexDeg)
_WING_PART = ({
    'id': 'wing', 'at': at(ARM_JOINT), 'mirror': 1, 'arm': 'arm',
    'spec': {
        'leg': 0,
        # the wrist's rest in the spread glide pose (out, up, forward), from the shoulder joint. Rev 2 lowered the arm's
        # socket 0.14 (0.02 -> -0.12, the knuckles' reach ahead) and the wrist with it, so the wing's stroke circle is the
        # step-1 one (wrist - socket = (0.5, 0.04, 0.04)): left at 0.06 up the circle tilted up (its dihedral 4 -> 20 deg),
        # each downstroke's rise pushed harder and the cruise hung at the glide/beat boundary (one beat in 20 s x sqrt s,
        # Vesper_Bob). The longer arm (1.15 m) is folded more at the elbow in the spread pose.
        'restTip': K.V(ARM_SOCKET_X + WING_WRIST[0], ARM_SOCKET_Y + WING_WRIST[1], ARM_SOCKET_Z + WING_WRIST[2]),
        'comfortUp': T('WING_COMFORT_UP', 0.5), 'comfortDown': T('WING_COMFORT_DOWN', 0.6),
        'strokePlaneDeg': T('WING_STROKE_PLANE', 10), 'pronationDeg': T('WING_PRONATION', 18), 'overshootUp': 0.08,
        'upstrokeDuration': T('WING_UPSTROKE_DURATION', 0.3), 'upstrokeFold': T('WING_UPSTROKE_FOLD', 0.5),
        'foldReach': T('WING_FOLD_REACH', 0.3), 'beatGroup': 0,
        # (skin pass 2, the user: "when flying, the upper arm sinks into the body, making the arms not extend at all")
        # the drawn wrist this far from the socket in flight: restTip's 0.5 on the 1.14 m arm bent the elbow 142 deg and
        # laid the humerus back along the flank, inside the body; 0.9 bends it ~100 deg, the humerus out and back from the
        # shoulder (the stroke's band angles keep restTip's reach: the flight physics is unchanged)
        # (from the model) the same share of the longer arm as motion pass 2's 0.56 of 0.64
        'flightReach': T('WING_FLIGHT_REACH', round(0.56 / 0.64 * (ARM_UPPER + ARM_FOREARM), 3)),
        # (the motion pass, the user: "why does it fly only with the forearm while the upper arm is going straight back?")
        # WingSpec.flightPole: in the air the elbow bends toward this pole (out, up, a little back: the humerus spreads out
        # sideways from the shoulder, a bat's or a bird's glide) instead of the walking crutch's ARM_POLE; blended from
        # ARM_POLE by the launch's / touchdown's hand-over and by the fold (the upstroke's part-fold tucks the elbow back
        # in); the humerus leads the downstroke down and forward (flightPoleLead)
        'flightPole': K.V(*T('WING_FLIGHT_POLE', (0.15, 0, -1))), 'flightPoleFold': T('WING_FLIGHT_POLE_FOLD', 1),
        'flightPoleLead': T('WING_FLIGHT_POLE_LEAD', 0.6),
        # (motion pass 2, the user: "when flying, the arms move really weird") the out-up pole lay in the stroke's sweep: as the
        # wing rose through the pole's own elevation (~26 deg) the IK's elbow flipped from above the arm to below it in ~0.1 s,
        # the humerus dropping 76 deg while the wing rose. Now the elbow points back (the pole along the stroke axis: it never
        # lies in the sweep) and the humerus leads BOTH strokes (WingSpec.flightPoleStroke: the pole tilted down in the
        # downstroke, up in the upstroke, no fold blend back to the ground's pole)
        'flightPoleStroke': 1,
        # the walking gait's arm ends at the held-up wrist (HAND_HEIGHT above the contact; WingSpec.handInReach): the gait
        # plans the stride and the stretch on the arm as drawn, so the strut can stand nearly straight
        'handInReach': 1,
        'fingerLengths': FINGER_LENGTHS, 'fingerSpreadDeg': FINGER_SPREAD, 'fingerFoldDeg': FINGER_FOLD,
        'fingerMinGapDeg': 2, 'fingerFoldGapDeg': 3.5,
        'groundLiftDeg': FOLD_LIFT,          # folded: how steeply the fingers stand up off the forearm (step 1: the Apex's 82; see FINGER_FOLD)
        'groundTallStance': 1, 'flankPatches': 6, 'groundWristLift': T('WING_GROUND_WRIST_LIFT', 0.08),
        'thumbPlant': 1,                     # it walks on the thumb claw's tip
        'fanRearRollsWithFan': 1, 'groundFlankRise': T('WING_GROUND_FLANK_RISE', 0.6),
        'fingerRadius': 0.014, 'thumbLength': 0.08,
        # the (future) membrane's body span: ~0.2 m behind the shoulders to ~0.3 m ahead (the neck's closer joints: 5)
        # (from the model: the neck's joints are longer; the front stays ~0.3 m ahead of the shoulders)
        'membraneRearJoint': SHOULDER + 2, 'membraneFrontJoint': ARM_JOINT - 2,
        'trailingRib': 0.5, 'membraneInset': 0.8,
        'area': T('WING_AREA', 3),                          # aerodynamic wing area factor (lift)
        'scallop': 0, 'scallopByChord': 0, 'membraneBillow': 0, 'membraneDetail': 0, 'fingerKnuckles': 0,
        'wristKnuckle': 0, 'armMuscle': 0, 'forearmTwin': 0, 'thumbRadius': 0,
        # the landing flare (WingSpec.landingFlare, task 3; the user: "make the wings flare when landing"): as the flight's
        # Flare mode runs the drawn wings leave the beat for an air brake - held spread, raised, the wrist swept forward
        # ahead of the shoulder, the four fingers fanned wider and the whole hand pitched nose-up, the fingers cupped
        # (flareCupDeg below) - a bat's / a manta's broad cupped spread of four graded fingers, NOT a pterosaur's single
        # swept spar. Only the drawn pose: the strokes that brake and land it are the flight's, unchanged. Blended in over
        # 0.15 s x sqrt s of the flare, out over the touchdown's first 0.25 s x sqrt s (or 0.15 after a go-around). FLARE_*
        # above.
        'landingFlare': 1,
        'flareSpreadDeg': FLARE_SPREAD, 'flareSweepDeg': FLARE_SWEEP, 'flareRaiseDeg': FLARE_RAISE, 'flarePitchDeg': FLARE_PITCH,
    },
    'fingerSegments': 4,                       # bones per finger
    'fingerRadius': T('FINGER_RADIUS', [0.018, 0.016, 0.014, 0.012]),  # each finger's root joint radius (the future skin)
    'fingerTaper': T('FINGER_TAPER', 0.4),                       # the tip's radius as a fraction of the root's
    'flexDeg': T('WING_FLEX', 10),                            # air: the most the beat bends a finger joint
    'flexHz': T('WING_FLEX_HZ', 2), 'flexDamping': T('WING_FLEX_DAMPING', 0.5),          # air flex / ground droop: how fast and how springy the fingers follow
    'droopDeg': FOLD_DROOP,                    # ground: how far gravity droops a folded finger joint (see FINGER_FOLD)
    'foldCurlDeg': FOLD_CURL,                  # ground: how far a folded finger joint curls in toward the body (see FOLD_CURL)
    'foldTuckDeg': FOLD_TUCK,                  # ground: how far a folded finger's root pitches down under the forearm (see FOLD_TUCK)
    'foldUnderForearm': FOLD_UNDER, 'foldStackDeg': FOLD_STACK, 'foldSplayDeg': FOLD_SPLAY,   # ground: the bundle on the forearm's line, stacked (see FOLD_UNDER)
    'maxBendDeg': T('WING_MAX_BEND', 25),                         # no finger joint ever bends further
    'thumbLength': 0.08, 'thumbCurlDeg': 40, 'thumbSegments': 2,   # the forward thumb (to the walked contact: THUMB_* above)
    'thumbRadius': THUMB_RADIUS,
    'clawLength': CLAW_LENGTH, 'clawSegments': CLAW_SEGMENTS, 'clawRaiseDeg': CLAW_RAISE, 'clawCurlDeg': CLAW_CURL,
    'flareCupDeg': FLARE_CUP,                  # the landing flare: the fingers cup up (the air under the pitched-up hand)
    'handSegments': HAND_SEGMENTS, 'handHeight': HAND_HEIGHT, 'handLeanDeg': HAND_LEAN, 'handCurlDeg': HAND_CURL,
    'handRadius': HAND_RADIUS,                 # the front feet: the hand curving down to the contact (HAND_* above)
    'membraneRootThickness': MEMBRANE_ROOT, 'membraneLeadThickness': MEMBRANE_LEAD,   # the thick membrane (MEMBRANE_* above)
    'membraneTaper': MEMBRANE_TAPER, 'membraneRimRound': MEMBRANE_RIM_ROUND,
    'membraneAttach': MEMBRANE_ATTACH, 'membraneWebReach': MEMBRANE_WEB_REACH,
    # the fold-safe membrane (mesh fix 2026-10-23; the user: the folded wing "weird", inside out; an artifact where the wing
    # meets the body): the plagiopatagium on membrane frames (straight columns from the arm / flank to the trailing edge
    # through the posed finger tips), the front web on the arm alone, the roots smoothed - ThickMembrane / SkinHelpers
    'membraneFoldSafe': 1,
})
for _sd, _tag in SIDES:
    _sock = _arm_side(_tag)[0]
    _spec = dict(_WING_PART['spec'], restTip=K.V(_sock[0] + WING_WRIST[0], _sock[1] + WING_WRIST[1], _sock[2] + WING_WRIST[2]))
    _fold = {}
    if MODEL_SKIN and 'foldLine' in MODEL_SKIN:
        # (the model rig) folded, the fingers on this side's blade line (VesperModelSkin.py)
        _fl = MODEL_SKIN['foldLine'][_tag]
        _fold = {'foldLineJoint': _fl['joint'], 'foldLineOnArm': int(_fl.get('onArm', 0)), 'foldLineUpperFrom': int(_fl.get('upperFrom', 0)),
                 'foldLinePos': [K.V(*q) for q in _fl['pos']],
                 'foldLineFwd': [K.V(*q) for q in _fl['fwd']], 'foldLineUp': [K.V(*q) for q in _fl['up']]}
    sp.add_part('DigitWing', dict(_WING_PART, id='wing.' + _tag, at=at(ARM_JOINT, (0, 0, 0), _sd), mirror=0, arm='arm.' + _tag, spec=_spec, **_fold))

# ================================================================ the eyes (on the head's middle joint)
# (from the model) where the WingWalker's eyes sit on its head, in joint 1's frame (both sides averaged), and their size
sp.add_part('Eyes', {'id': 'eyes', 'at': at(1, tuple(_SK['eye'])), 'mirror': 0, 'radius': _SK['eyeRadius'], 'cluster': []})

# ================================================================ the hump fin, the chest keel, the throat pouch (rev 3)
# docs/superpowers/specs/2026-10-22-vesper-rev3-design.md goals 4-6. Three AttachedChains on the spine (the kit part for
# extra chains that follow the mother chain: one end or both ends on spine joints, a rest shape carried by those joints,
# a spring toward it, gravity, exact lengths, a bend cone, optional keep-out from the drawn body). Skeleton only: their
# per-joint radii are the future skin, F3 draws them. CreatureVesperTests.Vesper_HumpFin / _ChestKeel / _ThroatPouch.
# Two-ended chains: the rest is an arc from the start point to the end point, chord x (1 + slack) long, bulging toward
# `direction`; `sweep` shears it along the chord (the apex moved sweep x its height toward the end, < 0 toward the
# start), so a fin's peak sits behind its base's middle and a keel's prow ahead.


# (the user, 2026-10-28: "disregard the protrusion chains for now, just make the mesh, and then we can fix the extra
# chains later") the hump, the keel, the pouch, the tail spike and the flap are kept here as data but not added: the
# body's cross-sections carry those shapes as the model has them. True = back on (refit them to the stance first).
EXTRUSION_CHAINS = False


def _extrusion(d):
    if EXTRUSION_CHAINS:
        sp.add_part('AttachedChain', d)


def chain_point(name, default):
    """One chain joint's rest place, tunable as (joint, x, y, z): (mother joint, (x, y, z))."""
    j, o = default
    v = T(name, (j,) + tuple(o))
    return int(round(v[0])), tuple(v[1:])


def chain_from_points(cid, pts, radii, direction, stiffness, damping, two_ended=True, **kw):
    """(from the model) a chain laid on its rest points: its ends the first and the last point; slack / length only
    satisfy the validation (the points rule the lengths and the shape)."""
    d = attached_chain(cid, pts[0][0], pts[0][1], pts[-1][0] if two_ended else -1, pts[-1][1] if two_ended else (0, 0, 0),
                       segments=len(pts) - 1, slack=0.1, direction=direction, sweep=0, radii=radii, stiffness=stiffness,
                       damping=damping, length=0 if two_ended else 0.3, **kw)
    d['restPoints'] = [{'joint': j, 'offset': K.V(*o)} for j, o in pts]
    return d


def attached_chain(cid, joint, offset, end_joint, end_offset, segments, slack, direction, sweep, radii, stiffness,
                   damping, gravity=1, bend=35, collide=0, length=0, curl=0, on_chord=0, air_stiff=1, air_damp=1):
    return {'id': cid, 'at': at(joint, offset), 'mirror': 0,
            'endJoint': end_joint, 'endOffset': K.V(*end_offset), 'segments': segments, 'length': length,
            'slack': slack, 'rootRadius': radii[0], 'tipRadius': radii[-1], 'radii': radii,
            'direction': K.V(*direction), 'curlDeg': curl, 'stiffnessHz': stiffness, 'damping': damping,
            'gravity': gravity, 'maxBendDeg': bend, 'collideRadius': collide, 'sweep': sweep, 'carryOnChord': on_chord,
            'airStiffness': air_stiff, 'airDamping': air_damp}


# The hump (the user: "a mix between a camel hump and a meaty shark fin"): an arch on the back from just behind the
# shoulders (SHOULDER + 1, where the spine's own low hump is) to HUMP_END, the base ~0.39 long over 4 spine joints. Its
# ends sit inside the back's top (HUMP_ROOT_Y, ~2/3 of the joint's half height: rooted in the meat - the base radii reach
# out through the back - and nearer the spine's axis, so the back's flex in flight stretches the base less); it rises
# ~0.19-0.2 above the drawn back (chord x (1 + HUMP_SLACK)) and its peak is swept back (HUMP_SWEEP: ~0.03 behind the
# base's middle, the line base middle -> peak ~11 deg back). Meaty: thick radii, thickest at the base. A stiff bone
# (HUMP_HZ, damped near critically by HUMP_DAMP) carried on its base's chord (carryOnChord: in flight the back flexes
# ~+-18 deg over the base each beat; carried by the two end joints' blend the arch swung and squeezed with it) - it
# stands through the walk and the flight, the arch flexing <= ~4 cm with the back (scale 1).
# Scanned (seed 1; peak above the back / behind the middle / jiggle / the touchdown step vs cruise): ends at the top
# (0.128, 0.107) + slack 0.75: 0.195 / 0.021 / 0.042 / 0.93; (0.11, 0.09) + 0.9: 0.200 / 0.026 / 0.036 / 1.00;
# (0.09, 0.075) + 1.0: 0.194 / 0.031 / 0.036 / 1.06 (chosen); + 1.15: 0.218 / 0.040 / 0.038 / 1.06.
HUMP_ROOT_Y = (0.09, 0.075)         # the base's ends above their joints (front, rear): inside the back's top
# Rev 3 task 2b (the user: "a little less rigid"): soft on the ground, held in the air. On the ground HUMP_HZ / HUMP_DAMP
# (task 2: 40 / 400); in the air - and already in the launch's crouch, so before the vault - x HUMP_AIR_STIFF / x
# HUMP_AIR_DAMP (AttachedChain airStiffness / airDamping): 18 Hz / 160. The vault (it steps the trunk ~4 x a cruise tick)
# is what limits the air: softer there leans the fin over at the vault (fix round 1 ruling: "softer" is judged on the
# steady measures - its peak's give about its carried rest place walking and cruising, CreatureVesperTests.Vesper_HumpFin_Softer
# - and the lean, the flop bound and the vault step must keep 20 % headroom). Scanned (one value for both, before the air
# multipliers: jiggle / lean deg / cruise give m per s x sqrt s, task 2 40 / 400: 0.036 / 11.6 / 0.051): 20 / 200: 0.039 /
# 35 (a resonance with the vault); 15 / 200: 0.040 / 18.9; 16 / 145: 0.058 / 20.8 / 0.070; 12 / 100: 0.079 / 22.8; 10 / 60:
# 0.093 / 23.4, the peak no longer swept back at the vault. With the crouch counted as air, the ground value no longer
# reaches the vault: walking give (task 2: 0.0010) 6 / 30: 0.0056, 8 / 40: 0.0040 (chosen), 10 / 60: 0.0028. In the air
# (ground 8 / 40; lean / cruise give): 16 / 145: 20.8 / 0.070; 12 / 160: 21.4 / 0.071; 15 / 170: 20.3 / 0.067; 15 / 180:
# 19.8 / 0.065; 16 / 180: 19.4 / 0.065; 18 / 160: 19.4 / 0.066 (chosen: ~1.3 x task 2's cruise give - the best with the
# lean's headroom; 1.5 x is not reachable until Task 4's staged launch reworks the vault); 14 / 200: 19.3 / 0.064; 13 / 220:
# 36.8 (the resonance again).
HUMP_HZ, HUMP_DAMP = T('HUMP_HZ', 8), T('HUMP_DAMP', 40)          # Hz, 1/s on the ground (task 2: 40, 400)
HUMP_AIR_STIFF, HUMP_AIR_DAMP = T('HUMP_AIR_STIFF', 2.25), T('HUMP_AIR_DAMP', 4)   # in the air: 18 Hz, 160
HUMP_GRAVITY = T('HUMP_GRAVITY', 1)
HUMP_BEND = T('HUMP_BEND', 35)
# (from the model, 2026-10-28; the user: "the extrusions must match the model, the model made it just right") the hump: the model's low dorsal ridge from the neck base over the shoulders (highest, 6 cm, at joint 8) to joint 14.
# One rest place per chain joint (AttachedChain.restPoints; hand-edit any line, or the tuner's HUMP_POINT_<k>):
# (mother spine joint, (x right, y up, z forward) in that joint's frame, m at scale 1), chain joint 0 = the start.
HUMP_POINTS_DEFAULT = [
    (5, (0.0, 0.0886, 0.0)),
    (6, (0.0, 0.1279, -0.0152)),
    (7, (0.0, 0.1643, -0.0279)),
    (8, (0.0, 0.1457, -0.038)),
    (10, (0.0, 0.1473, 0.0452)),
    (11, (0.0, 0.131, 0.0292)),
    (12, (0.0, 0.1226, 0.0173)),
    (13, (0.0, 0.1124, 0.0078)),
    (14, (0.0, 0.0582, 0.0)),
]
HUMP_POINTS = [chain_point('HUMP_POINT_%d' % _i, _p) for _i, _p in enumerate(HUMP_POINTS_DEFAULT)]
HUMP_RADII = T('HUMP_RADII', [0.0278, 0.0437, 0.0595, 0.0554, 0.0504, 0.0425, 0.0382, 0.0352, 0.0196])
_extrusion(chain_from_points(
    'hump', HUMP_POINTS, HUMP_RADII, (0, 1, 0), HUMP_HZ, HUMP_DAMP, gravity=HUMP_GRAVITY, bend=HUMP_BEND, on_chord=1,
    air_stiff=HUMP_AIR_STIFF, air_damp=HUMP_AIR_DAMP))

# The chest keel (the user: "the bird-like protrusion from the chest"): a blade under the chest between the wing arms,
# both ends on the chest joint (SHOULDER: rigid with the chest - a sternum), 0.12 ahead and behind it just inside the
# underside, bulging down; swept forward (KEEL_SWEEP < 0) so its deepest point - the prow - is ~0.05 ahead of the
# shoulder joint, ~0.14 below the chest's drawn underside. A stiff bone like the fin, carried on its chord.
# (Scanned: ends on joints 9 -> 12 at the underside, slack 1.0 / 1.3: only 0.08 / 0.10 deep; on the chest joint, slack
# 0.8 / 1.0 / 1.1: 0.109 / 0.128 / 0.138.)
KEEL_HZ, KEEL_DAMP = T('KEEL_HZ', 40), T('KEEL_DAMP', 400)
KEEL_AIR_STIFF, KEEL_AIR_DAMP = T('KEEL_AIR_STIFF', 1), T('KEEL_AIR_DAMP', 1)
KEEL_GRAVITY = T('KEEL_GRAVITY', 1)
KEEL_BEND = T('KEEL_BEND', 35)
# (from the model, 2026-10-28; the user: "the extrusions must match the model, the model made it just right") the keel: the model's low ventral ridge under the chest (deepest, 4 cm, at joint 10).
# One rest place per chain joint (AttachedChain.restPoints; hand-edit any line, or the tuner's KEEL_POINT_<k>):
# (mother spine joint, (x right, y up, z forward) in that joint's frame, m at scale 1), chain joint 0 = the start.
KEEL_POINTS_DEFAULT = [
    (8, (0.0, -0.1426, 0.0)),
    (9, (0.0, -0.1569, 0.038)),
    (9, (0.0, -0.1595, -0.0226)),
    (10, (0.0, -0.1444, 0.0113)),
    (10, (0.0, -0.1316, -0.039)),
    (11, (0.0, -0.1199, -0.0086)),
    (12, (0.0, -0.1102, 0.0173)),
    (12, (0.0, -0.1021, -0.0233)),
    (13, (0.0, -0.095, 0.0)),
]
KEEL_POINTS = [chain_point('KEEL_POINT_%d' % _i, _p) for _i, _p in enumerate(KEEL_POINTS_DEFAULT)]
KEEL_RADII = T('KEEL_RADII', [0.0498, 0.0548, 0.0551, 0.0484, 0.0438, 0.04, 0.0378, 0.0356, 0.0334])
_extrusion(chain_from_points(
    'keel', KEEL_POINTS, KEEL_RADII, (0, -1, 0), KEEL_HZ, KEEL_DAMP, gravity=KEEL_GRAVITY, bend=KEEL_BEND, on_chord=1,
    air_stiff=KEEL_AIR_STIFF, air_damp=KEEL_AIR_DAMP))

# The throat pouch (the user: "a chain that goes underneath the head that is the skin pouch"): loose skin from under the
# jaw (joint 1, the head's middle) to the throat (joint 7, mid-neck), POUCH_SLACK longer than the distance so it hangs
# ~0.1 below that line; limp (a weak spring, light damping, full gravity) so it lags and swings when the head turns;
# kept out of the head and neck (collideRadius). Thin at the ends, fuller in the middle (the future skin).
# Rev 3 task 2b (the user: it "looks incredible while walking, but moves a lot while flying"): held in the air - the
# spring x POUCH_AIR_STIFF and the damping x POUCH_AIR_DAMP while the flight's mode is not Ground (AttachedChain
# airStiffness / airDamping, eased over 0.3 s x sqrt s), the walking pouch untouched to the bit. In flight the beat heaves
# the body ~0.4 Hz at scale 4, right at the limp pouch's own 0.4 Hz: it rang. CreatureVesperTests.Vesper_ThroatPouch_StillInFlight
# (in steady flight its middle joint's motion about its ends' midpoint <= 0.5 x task 2's). Scanned (its path per s x
# sqrt s / its extent, x task 2's, seeds 1 / 2): x2 x4: 0.48 / 0.56, 0.61 / 0.63; x4 x8: 0.37 / 0.48, 0.54 / 0.38; x6 x12:
# 0.30 / 0.28, 0.46 / 0.39 (chosen); x10 x40: -, 0.42 / 0.31. What is left of the extent is mostly the pouch hanging
# sideways in banked turns (gravity is world down), not a swing.
POUCH_HZ, POUCH_DAMP = T('POUCH_HZ', 0.8), T('POUCH_DAMP', 2)
POUCH_AIR_STIFF, POUCH_AIR_DAMP = T('POUCH_AIR_STIFF', 6), T('POUCH_AIR_DAMP', 12)
POUCH_GRAVITY = T('POUCH_GRAVITY', 1)
POUCH_BEND = T('POUCH_BEND', 35)
POUCH_COLLIDE = T('POUCH_COLLIDE', 0.005)
# (from the model, 2026-10-28; the user: "the extrusions must match the model, the model made it just right") the pouch: the model's deep keeled throat under the upper neck, from behind the jaw (joint 2) to joint 7, deepest (13 cm below the ring) at joint 4.
# One rest place per chain joint (AttachedChain.restPoints; hand-edit any line, or the tuner's POUCH_POINT_<k>):
# (mother spine joint, (x right, y up, z forward) in that joint's frame, m at scale 1), chain joint 0 = the start.
POUCH_POINTS_DEFAULT = [
    (2, (0.0, -0.056, 0.0)),
    (3, (0.0, -0.1679, 0.0427)),
    (4, (0.0, -0.2214, 0.0799)),
    (4, (0.0, -0.2189, -0.028)),
    (5, (0.0, -0.1627, 0.0041)),
    (6, (0.0, -0.1284, 0.0348)),
    (6, (0.0, -0.1788, -0.0573)),
    (7, (0.0, -0.216, -0.0238)),
    (8, (0.0, -0.1426, 0.0)),
]
POUCH_POINTS = [chain_point('POUCH_POINT_%d' % _i, _p) for _i, _p in enumerate(POUCH_POINTS_DEFAULT)]
POUCH_RADII = T('POUCH_RADII', [0.0185, 0.0242, 0.0272, 0.0285, 0.0291, 0.0357, 0.0522, 0.0623, 0.0498])
_extrusion(chain_from_points(
    'pouch', POUCH_POINTS, POUCH_RADII, (0, -1, 0), POUCH_HZ, POUCH_DAMP, gravity=POUCH_GRAVITY, bend=POUCH_BEND,
    collide=POUCH_COLLIDE, air_stiff=POUCH_AIR_STIFF, air_damp=POUCH_AIR_DAMP))

# (from the model, 2026-10-28; the user: "the extrusions must match the model, the model made it just right") the tail spike (new): the model's one hooked spike off the left side of the tail, down and back from joint 28; a stiff one-ended chain, drawn as cones (no web).
# One rest place per chain joint (AttachedChain.restPoints; hand-edit any line, or the tuner's SPIKE_POINT_<k>):
# (mother spine joint, (x right, y up, z forward) in that joint's frame, m at scale 1), chain joint 0 = the start.
SPIKE_POINTS_DEFAULT = [
    (29, (-0.0095, -0.0157, 0.0)),
    (29, (-0.0283, -0.0413, 0.0281)),
    (29, (-0.0354, -0.0688, 0.0315)),
    (29, (-0.0347, -0.0964, 0.002)),
    (29, (-0.0508, -0.1248, -0.0223)),
    (29, (-0.0663, -0.1613, -0.0364)),
    (30, (-0.0924, -0.1921, 0.0401)),
    (30, (-0.121, -0.2215, 0.0296)),
    (30, (-0.1507, -0.2504, 0.021)),
]
SPIKE_POINTS = [chain_point('SPIKE_POINT_%d' % _i, _p) for _i, _p in enumerate(SPIKE_POINTS_DEFAULT)]
SPIKE_RADII = T('SPIKE_RADII', [0.004, 0.014, 0.0146, 0.0079, 0.0082, 0.0081, 0.0058, 0.004, 0.004])
SPIKE_HZ, SPIKE_DAMP = T('SPIKE_HZ', 30), T('SPIKE_DAMP', 300)
SPIKE_AIR_STIFF, SPIKE_AIR_DAMP = T('SPIKE_AIR_STIFF', 1), T('SPIKE_AIR_DAMP', 1)
SPIKE_GRAVITY = T('SPIKE_GRAVITY', 0)
SPIKE_BEND = T('SPIKE_BEND', 35)
_extrusion(chain_from_points(
    'spike', SPIKE_POINTS, SPIKE_RADII, (0, -1, 0), SPIKE_HZ, SPIKE_DAMP, two_ended=False, gravity=SPIKE_GRAVITY,
    bend=SPIKE_BEND, air_stiff=SPIKE_AIR_STIFF, air_damp=SPIKE_AIR_DAMP))

# (from the model, 2026-10-28) the tail flap (new): the model's flat fin standing up from the tail ribbon's top edge just
# ahead of the spike, leaning a little to its right and swept back; a stiff one-ended chain, its sheet down to the spine
# (the skin's web: a ball per joint and a connector to the axis). Rest places as the other chains' (hand-edit a line).
FLAP_POINTS_DEFAULT = [
    (28, (0.0058, 0.0453, 0.0)),
    (28, (0.0083, 0.0646, -0.0105)),
    (28, (0.0108, 0.0838, -0.0211)),
    (28, (0.0132, 0.1031, -0.0316)),
    (28, (0.0157, 0.1223, -0.0421)),
    (29, (0.0182, 0.1416, 0.0334)),
    (29, (0.0206, 0.1608, 0.0228)),
    (29, (0.0231, 0.1801, 0.0123)),
    (29, (0.0256, 0.1994, 0.0018)),
]
FLAP_POINTS = [chain_point('FLAP_POINT_%d' % _i, _p) for _i, _p in enumerate(FLAP_POINTS_DEFAULT)]
FLAP_RADII = T('FLAP_RADII', [0.0111, 0.0111, 0.0163, 0.0149, 0.0135, 0.0121, 0.0121, 0.0121, 0.004])
FLAP_HZ, FLAP_DAMP = T('FLAP_HZ', 30), T('FLAP_DAMP', 300)
FLAP_AIR_STIFF, FLAP_AIR_DAMP = T('FLAP_AIR_STIFF', 1), T('FLAP_AIR_DAMP', 1)
FLAP_GRAVITY = T('FLAP_GRAVITY', 0)
FLAP_BEND = T('FLAP_BEND', 35)
_extrusion(chain_from_points(
    'flap', FLAP_POINTS, FLAP_RADII, (0, 1, 0), FLAP_HZ, FLAP_DAMP, two_ended=False, gravity=FLAP_GRAVITY,
    bend=FLAP_BEND, air_stiff=FLAP_AIR_STIFF, air_damp=FLAP_AIR_DAMP))

# ================================================================ the blades (the model's two long blades)
# (the stance; the user: "the skeleton wings and legs should be the same as the model") the WingWalker's two blades leave
# its shoulder girdle (its rig: WingBlade on Shoulder02) and run up and back over the body, ~1.1 m (scale 1). Each is a
# one-ended stiff chain on its own centre line through the mesh (VesperStance.json blades: one rest point per chain
# joint, from its nearest spine joint, as it stands), drawn from its cross-sections; rigid on the body in the walk and
# the flight (no gravity). The model's two differ (its stance is asymmetric): one chain per side.
BLADE_HZ, BLADE_DAMP = T('BLADE_HZ', 30), T('BLADE_DAMP', 300)
BLADE_BEND = T('BLADE_BEND', 35)
for _sd, _tag in (() if MODEL_RIG else SIDES):
    _pts = [(int(j), tuple(o)) for j, o in STANCE['blades'][_tag]['points']]
    sp.add_part('AttachedChain', chain_from_points(
        'blade' + _tag, _pts, [0.03] * len(_pts), (0, 1, 0), BLADE_HZ, BLADE_DAMP, two_ended=False, gravity=0,
        bend=BLADE_BEND))

# ================================================================ the skin (Vesper skin task 4): one blended body
# docs/superpowers/specs/2026-10-22-vesper-skin-design.md. ImplicitSkin: one signed-distance field from the bones above -
# the spine's elliptic sections, round cones on the limb bones and the three AttachedChains, webs from those chains to the
# spine (the chain is the web's free edge), muscle-mass ellipsoids - smooth-unioned with a blend radius per part, pushed out
# by SKIN_INFLATE, meshed once at the bind by surface nets (SKIN_CELL) and four-bone skinned. The parts listed stop drawing
# their own tubes. The blends are the skin spike's (Tools~/SkinSpike/sdf_skin.py K_BLEND) times the user's picks: the arms
# x 2.5 (the forearms web into the chest like a bat, the spike's image C), the hind legs x 1.5, the chains x 1.
# The bulk (the reference, docs/superpowers/specs/assets/2026-10-20-apex-reference-hires.jpg: a heavy, deep chest between
# thick wing-arm columns, a muscular neck base, meaty thighs): SKIN_INFLATE over the whole surface plus the muscle masses.
SKIN_CELL = T('SKIN_CELL', 0.01)              # the mesher's grid cell (m; smaller: finer and slower to bake)
SKIN_INFLATE = T('SKIN_INFLATE', 0.012)       # the whole surface pushed out (m)
SKIN_BLEND_BODY = T('SKIN_BLEND_BODY', 0)     # the spine's own segments (0: they already join smoothly)
SKIN_BLEND_ARM = T('SKIN_BLEND_ARM', 0.05)    # the shoulder's fillet (the spike's 2.5 x 0.07 = 0.175 read too fat - the user,
                                              # on task 3's render: "fat sausages"; task 4's 0.12, skin pass 2: "the arms are
                                              # extremely heavy" - a small fillet at the socket only, SKIN_REACH_ARM)
# (skin pass 2) the arm's blend fades from the shoulder socket to a crease this far out (the arm fuses with the chest at
# the socket only; beyond it the upper arm is its own limb)
SKIN_REACH_ARM = T('SKIN_REACH_ARM', 0.12)
SKIN_BLEND_HIND = T('SKIN_BLEND_HIND', 0.09)  # 1.5 x 0.06: the thigh into the flank
# (mesh fix, the user: "mesh between the hind legs and the body that shouldn't be there") SKIN_REACH_HIND: the thigh's
# blend (its cone and the masses on it) fades from full at the hip socket to a crease this far from it - the thigh blends
# into the hip only; beyond it the leg is free of the belly (before: the 0.09 blend ran the whole thigh into the belly)
SKIN_REACH_HIND = T('SKIN_REACH_HIND', 0.2)
SKIN_BLEND_HUMP = T('SKIN_BLEND_HUMP', 0.04)  # (0.06: the fin dominated the back)
SKIN_BLEND_KEEL = T('SKIN_BLEND_KEEL', 0.05)
SKIN_BLEND_POUCH = T('SKIN_BLEND_POUCH', 0.025)
SKIN_BLEND_SPIKE = T('SKIN_BLEND_SPIKE', 0.02)   # (from the model) the tail spike's and flap's root fillet
SKIN_WEB_HUMP = T('SKIN_WEB_HUMP', 0.8)       # the web to the spine: its thickness there x the chain joint's radius
SKIN_WEB_KEEL = T('SKIN_WEB_KEEL', 1.0)
SKIN_WEB_POUCH = T('SKIN_WEB_POUCH', 1.0)
# The skin's radius of a limb's / a chain's primitives as a share of its joint radii (the skeleton and F3 keep the part's
# own radii; ARM_*_RADIUS are the user's tuning). The user, on task 3's render: the wing-arm "fat sausages" -> about half,
# a lean muscular wing-arm (0.063 / 0.075 -> 0.032 / 0.038 in the skin); the hump fin too large -> 0.6 (its base 0.07 -> 0.042).
# skin pass 2 (the user: "the arms are extremely heavy"; a lean, bony strut): 0.5 -> 0.35 (0.063 / 0.075 -> 0.022 / 0.026,
# plus the inflate)
SKIN_RADIUS_ARM = T('SKIN_RADIUS_ARM', 0.35)
SKIN_RADIUS_HIND = T('SKIN_RADIUS_HIND', 1.5)   # the hind legs thicker in the skin (thigh 0.034 -> 0.051, shin 0.02 -> 0.03)
SKIN_RADIUS_HUMP = T('SKIN_RADIUS_HUMP', 1.0)    # (from the model: the radii are the model's ridge; was 0.6)
SKIN_RADIUS_KEEL = T('SKIN_RADIUS_KEEL', 1.0)
SKIN_RADIUS_POUCH = T('SKIN_RADIUS_POUCH', 1.0)


def mass(name, part, bone, offset, radii, blend, mirror=0, euler=(0, 0, 0)):
    """A muscle mass: an ellipsoid on `part`'s bone `bone` (a limb: 0 = upper, 1 = lower; the body: the spine joint),
    centred at `offset` in the bone's frame (+Z along a limb bone; the body: x right, y up, z forward), semi-axes `radii`.
    A mirrored part gets one per side (mirrored on the left); `mirror` also adds a mirror copy on an unmirrored part.
    Tunable as MASS_<name>_OFFSET, MASS_<name>_RADII, MASS_<name>_BLEND (the tuner's handles: position = bone + offset,
    scale = the radii)."""
    off = T('MASS_%s_OFFSET' % name, offset)
    rad = T('MASS_%s_RADII' % name, radii)
    bl = T('MASS_%s_BLEND' % name, blend)
    return {'bone': bone, 'part': part, 'mirror': mirror, 'offset': K.V(*off), 'radii': K.V(*rad),
            'eulerDeg': K.V(*euler), 'blend': bl, 'subtract': 0}


SKIN_MASSES = [
    # the shoulder: the deltoid mass over the upper arm's root, bulging the bat-webbed fillet
    # (skin pass 2: lean - task 4's (0.06, 0.055, 0.1) / 0.05 and the upper arm's (0.045, 0.045, 0.14) / 0.04 read as a
    # muscled limb; the wing-arm is a bony strut with a ropy forearm)
    # (from the model) the socket stands 0.22 out from the spine: the deltoid bridges it into the chest (the model's
    # shoulder girdle, its tube's root) - centred on the socket, reaching in along the bone
    mass('SHOULDER', 'arm', 0, (0, 0, 0), (0.07, 0.07, 0.14), 0.04),
    # the upper arm: a lean biceps / triceps down the humerus
    mass('UPPER_ARM', 'arm', 0, (0, 0, 0.2), (0.026, 0.024, 0.12), 0.02),
    # the hind legs (the user: "the legs look way too skinny, they should have muscles" - a strong launching leg, it powers
    # the takeoff kick): a big quadriceps / hamstring mass on the femur, a hip mass blending it into the haunch and the flank,
    # a meaty calf on the shin tapering toward the hock; the long metatarsus stays lean (the cones only)
    # (dragon legs 2026-10-26, the user: "the current legs look clunky and weird") the round thigh and calf balls are now
    # shaped muscles on the profiled bones (SKIN_PROFILE_*; +y = front, the knee's side; -y = behind the bone): THIGH the
    # glute / hamstring mass high and to the rear (the teardrop's wide end), CALF the gastrocnemius behind the top of the
    # shin; QUAD, KNEE and HOCK are appended below (the tuner counts the masses by position)
    # (from the model) the haunch: the WingWalker's hips are narrow, its thighs' tops make the haunch - the thigh profile
    # now carries it; THIGH and HIP stay as smaller fillers round the socket (HIND_SOCKET moved down and out)
    mass('THIGH', 'hind', 0, (0.015, -0.03, 0.06), (0.05, 0.065, 0.1), 0.04),
    mass('HIP', 'body', HIPS, (0.08, -0.09, 0.02), (0.075, 0.08, 0.11), 0.06, mirror=1),   # bridges the narrow hips to the sockets (the model's pelvis)
    mass('CALF', 'hind', 1, (0, -0.03, 0.07), (0.035, 0.045, 0.085), 0.025),
    # (from the model) the chest and the neck base are the model's own sections now: these two masses (the tuner counts
    # the masses by place) are small and buried at their joints' axes
    mass('CHEST', 'body', SHOULDER, (0.02, 0, 0), (0.02, 0.02, 0.02), 0.01, mirror=1),
    mass('NECK', 'body', SHOULDER - 2, (0, 0, 0), (0.02, 0.02, 0.02), 0.01),
    # (dragon legs) the quadriceps line down the front of the thigh, a bony knee cap, the hock's heel point behind the
    # shin's end (the ankle joint)
    mass('QUAD', 'hind', 0, (0.005, 0.04, 0.09), (0.035, 0.026, 0.08), 0.03),
    # (from the model) at the new bones' ends: the knee cap at the thigh's (0.252), the heel point at the shin's (0.305)
    mass('KNEE', 'hind', 0, (0, 0.03, round(HIND_THIGH_LEN - 0.007, 3)), (0.022, 0.016, 0.026), 0.022),
    mass('HOCK', 'hind', 1, (0, -0.014, round(HIND_SHIN_LEN - 0.008, 3)), (0.014, 0.018, 0.026), 0.012),
]
# (the stance; the brief: "no extra bridging masses") every limb and the body are the model's own cross-sections now:
# the masses (kept for the tuner, which counts them by place) are made small and buried at their bones
_MASS_NAMES = ['SHOULDER', 'UPPER_ARM', 'THIGH', 'HIP', 'CALF', 'CHEST', 'NECK', 'QUAD', 'KNEE', 'HOCK']
for _m, _nm in zip(SKIN_MASSES, _MASS_NAMES):
    # (a mass the user tunes stays as tuned)
    if not any(('MASS_%s_%s' % (_nm, _f)) in _TUNING for _f in ('OFFSET', 'RADII', 'BLEND')):
        _m['offset'], _m['radii'], _m['blend'] = K.V(0, 0, 0), K.V(0.002, 0.002, 0.002), 0
# (dragon legs 2026-10-26) the hind legs' bones in the skin as PROFILES (ImplicitSkin.profiles, SkinPrim.ProfiledSegment) in
# place of round cones: each segment an oval section whose front-back half depth follows a smooth curve through five knots
# (the upper end, 1/4, 1/2, 3/4, the lower end; metres at scale 1, SKIN_INFLATE on top) and whose side half width is the
# depth x SIDE (upper end, lower end): the thigh widest high (one mass with the haunch) tapering into the knee, deeper than
# wide; the shin lean under the calf mass, thinning to a tendon at the hock; the metatarsus lean and flattened front to back,
# widening a little into the foot. BLEND: the segment's smooth union (0 = SKIN_BLEND_HIND; the thigh keeps it and its
# SKIN_REACH_HIND fade) - small, so the knee and the hock read as joints instead of beads
# (from the model) the WingWalker's thigh, shin and metatarsus cut square to each bone at 0.1 / 0.25 / 0.5 / 0.75 / 0.9 of it
# (both sides averaged, less the inflate): VesperModel.json legs
_ML = MODEL['legs']
SKIN_PROFILE_THIGH = T('SKIN_PROFILE_THIGH', _ML['thigh']['depth'])
SKIN_SIDE_THIGH = T('SKIN_SIDE_THIGH', tuple(_ML['thigh']['side']))
SKIN_PROFILE_SHIN = T('SKIN_PROFILE_SHIN', _ML['shin']['depth'])
SKIN_SIDE_SHIN = T('SKIN_SIDE_SHIN', tuple(_ML['shin']['side']))
SKIN_BLEND_SHIN = T('SKIN_BLEND_SHIN', 0.018)
SKIN_PROFILE_MET = T('SKIN_PROFILE_MET', _ML['met']['depth'])
SKIN_SIDE_MET = T('SKIN_SIDE_MET', tuple(_ML['met']['side']))
SKIN_BLEND_MET = T('SKIN_BLEND_MET', 0.012)


def profile(segment, depths, side, blend):
    return {'part': 'hind', 'segment': segment, 'start': depths[0], 'mid': K.V(*depths[1:4]), 'end': depths[4],
            'sideStart': side[0], 'sideEnd': side[1], 'blend': blend}


SKIN_PROFILES = [profile(0, SKIN_PROFILE_THIGH, SKIN_SIDE_THIGH, 0), profile(1, SKIN_PROFILE_SHIN, SKIN_SIDE_SHIN, SKIN_BLEND_SHIN),
                 profile(2, SKIN_PROFILE_MET, SKIN_SIDE_MET, SKIN_BLEND_MET)]
# (skin pass 2, the coordinator's direction after the user's look) the STAR BIND: the skin is meshed and bound with the wing
# arms spread in their glide (WING_FLIGHT_REACH: the arm extended from the shoulder) and the hind legs swung out from their
# sockets, so a limb meets the body only at its socket (the fillet) and never fuses with the belly or the flank it lies
# against standing; dual-quaternion skinning keeps the volume at the shoulder, hip and elbow (the helpers carry nothing)
# the hind legs swung back (trailing, as they fly) - scanned seed 1, inverted body triangles standing / walk / glide /
# downstroke: out 0 back 0: 28 / 274 / 1286 / 1002; out 20: 34 / 338 / 3121 / 2743; out 30: 1368 / 1799 / 2503 / 2096;
# out 20 back 20: 89 / 281 / 3173 / 2861; back -20: 34 / 277 / 1362 / 1007; back 30: 46 / 175 / 1253 / 931 (chosen). A
# leg swung out turns ~90 deg to its flight tuck and the inner thigh folds through the belly
SKIN_STAR_HIND_OUT = T('SKIN_STAR_HIND_OUT', 0)     # deg: each hind leg swung out about the body's forward axis
SKIN_STAR_HIND_BACK = T('SKIN_STAR_HIND_BACK', 30)  # deg: ... then back about its right axis
SKIN_DQS = T('SKIN_DQS', 1)
# (skin pass 2, the user: "draw the spheres of their chains, but have something that extends to the spine") the hump fin,
# the keel and the pouch: a ball per chain joint with a connector cone from it to the spine's axis - CONNECTOR_RADIUS x
# the joint's radius at the joint, x CONNECTOR_TAPER at the spine
SKIN_CONNECTOR_RADIUS = T('SKIN_CONNECTOR_RADIUS', 0.8)
SKIN_CONNECTOR_TAPER = T('SKIN_CONNECTOR_TAPER', 0.6)
# (body slim 2026-10-27; the user: "tune the sizes of the spine so that the body is slimmer. Also make them elliptical", the
# target ref-vesper-concept.jpg: a slim chest, taller than wide, high between the shoulders; the belly tucking up behind it
# into a waist before the haunches; a long flat neck, wider than tall toward the head; tight skin) ImplicitSkin.bodySections:
# the spine's section in the skin at these joints, (width x, height x, lift m) on the body's own section (FlowBody's drawn
# half width / half height; the skeleton, F3 and the sim keep theirs), smooth along the body (a monotone cubic), held
# beyond the first and the last key. SKIN_BODY_<i>, i = the key's place below; the joints are fixed.
SKIN_BODY_JOINTS = [2, 5, 8, 10, 11.5, 13.5, 15, 16.5, 19, 22]
# (from the model) the sections are now the WingWalker's own (SKIN_POLAR below): every key (1, 1, 0) - the model's shape;
# the tuner's sliders scale and lift the polar sections from there (body slim's ellipse keys were (1.3, 0.9, 0) skull,
# (1.85, 0.58, 0) upper neck, (1.6, 0.62, 0) mid neck, (0.85, 1.15, -0.01) neck base, (0.62, 1.35, -0.03) chest,
# (0.58, 0.85, 0.02) behind it, (0.6, 0.62, 0.045) waist, (0.75, 0.85, 0.01) hips, (0.95, 1, 0) tail root, (1, 1, 0) tail)
SKIN_BODY_DEFAULTS = [(1.0, 1.0, 0.0)] * 10
SKIN_BODY = [T('SKIN_BODY_%d' % i, d) for i, d in enumerate(SKIN_BODY_DEFAULTS)]
SKIN_BLEND_HEAD = T('SKIN_BLEND_HEAD', 0.03)      # the head grid's fillet into the neck
SKIN_BLEND_BLADE = T('SKIN_BLEND_BLADE', 0.02)    # (the stance) the blades' root fillet into the shoulders
SKIN_POLAR_SMOOTH = 4                             # (the stance) polar pieces per spine segment along the smooth curve
_SECTIONS, _SECTION_RADII = [], []
_SWEPT = {q['part'] for q in STANCE['sweeps']['sweeps']} | {q['part2'] for q in STANCE['sweeps']['sweeps']}
for _q in STANCE['sections']:
    if (not EXTRUSION_CHAINS and _q['part'] in ('hump', 'keel', 'pouch', 'spike', 'flap')) or _q['part'] in _SWEPT:
        continue
    if MODEL_RIG and (_q['part'].startswith('blade') or _q['part'].startswith('wing')):
        continue   # (the model rig: no blade chains; the club is one bone)
    _SECTIONS.append({'part': _q['part'], 'segment': _q['segment'], 'first': len(_SECTION_RADII), 'up': K.V(*_q['up'])})
    _SECTION_RADII.extend(_q['radii'])
# (SYMMETRIC_FROM) the other side's stance limbs: the source side's points mirrored in the socket joint's bind frame
_STANCE_LIMBS = STANCE['stanceLimbs']
if SYMMETRIC_FROM:
    _src = {q['part']: q for q in _STANCE_LIMBS}
    _STANCE_LIMBS = []
    for _q in STANCE['stanceLimbs']:
        _base, _t = _q['part'].split('.')
        if _t != SYMMETRIC_FROM:
            _j = ARM_JOINT if _base == 'arm' else HIND_JOINT
            _q = {'part': _q['part'], 'points': [_mirror_in_joint(STANCE['stanceJoints'], _j, pt)
                                                 for pt in _src[_base + '.' + SYMMETRIC_FROM]['points']]}
        _STANCE_LIMBS.append(_q)
sp.add_part('ImplicitSkin', {
    'id': 'skin', 'at': at(), 'mirror': 0,
    'cell': SKIN_CELL, 'inflate': SKIN_INFLATE,
    'starBind': 0, 'starHindOutDeg': SKIN_STAR_HIND_OUT, 'starHindBackDeg': SKIN_STAR_HIND_BACK, 'dualQuaternion': SKIN_DQS,
    'blends': [{'part': 'body', 'blend': SKIN_BLEND_BODY, 'radiusScale': 1},
               {'part': 'arm', 'blend': SKIN_BLEND_ARM, 'radiusScale': SKIN_RADIUS_ARM, 'blendReach': SKIN_REACH_ARM},
               {'part': 'hind', 'blend': SKIN_BLEND_HIND, 'radiusScale': SKIN_RADIUS_HIND, 'blendReach': SKIN_REACH_HIND},
               ] + ([] if MODEL_RIG else [{'part': 'bladeL', 'blend': SKIN_BLEND_BLADE, 'radiusScale': 1},
                                          {'part': 'bladeR', 'blend': SKIN_BLEND_BLADE, 'radiusScale': 1}])
              + ([{'part': 'hump', 'blend': SKIN_BLEND_HUMP, 'radiusScale': SKIN_RADIUS_HUMP},
                  {'part': 'keel', 'blend': SKIN_BLEND_KEEL, 'radiusScale': SKIN_RADIUS_KEEL},
                  {'part': 'pouch', 'blend': SKIN_BLEND_POUCH, 'radiusScale': SKIN_RADIUS_POUCH},
                  {'part': 'spike', 'blend': SKIN_BLEND_SPIKE, 'radiusScale': 1},
                  {'part': 'flap', 'blend': SKIN_BLEND_SPIKE, 'radiusScale': 1}] if EXTRUSION_CHAINS else []),
    'masses': SKIN_MASSES,
    'profiles': SKIN_PROFILES,
    'bodySections': [{'joint': j, 'width': k[0], 'height': k[1], 'lift': k[2]} for j, k in zip(SKIN_BODY_JOINTS, SKIN_BODY)],
    # (from the model) the spine's sections: the WingWalker cut square to its spine at each of our joints, 24 radii round
    # the axis per joint (VesperModel.json polar, capped where a chain carries a ridge), and its head ahead of the neck's seam as a
    # signed-distance grid on joint 1 (smooth-unioned into the neck by SKIN_BLEND_HEAD)
    # (the stance) the spine's rings cut square to OUR centre line in the model's own stance, 24 radii per joint, the
    # tail's rolled onto the ribbon's long axis (polarRolls), split along a smooth curve (polarSmooth: no bands at the
    # joints); the head grid in the raised head's own frame
    'polarAngles': STANCE['angles'], 'polarJoints': STANCE['polar']['joints'],
    'polarRadii': STANCE['polar']['radii'], 'polarRolls': STANCE['polar']['rolls'], 'polarSmooth': SKIN_POLAR_SMOOTH,
    'grids': [dict(STANCE['headGrid'], origin=K.V(*STANCE['headGrid']['origin']), blend=SKIN_BLEND_HEAD)],
    'webs': ([{'chain': c, 'web': wb, 'spheres': 1, 'connectorRadius': SKIN_CONNECTOR_RADIUS, 'connectorTaper': SKIN_CONNECTOR_TAPER}
              for c, wb in (('hump', SKIN_WEB_HUMP), ('keel', SKIN_WEB_KEEL), ('pouch', SKIN_WEB_POUCH), ('flap', 1.0))]
             if EXTRUSION_CHAINS else []),
    # (the stance) the bind in the model's own stance: every spine joint on its centre line, each limb on the model's
    # joints (ImplicitSkin.stanceJoints / stanceLimbs) - the skin is built around the model, nothing re-posed
    'stanceJoints': [K.V(*p) for p in STANCE['stanceJoints']],
    'stanceLimbs': [{'part': q['part'], 'a': K.V(*q['points'][0]), 'b': K.V(*q['points'][1]), 'c': K.V(*q['points'][2]),
                     'd': K.V(*q['points'][3]), 'e': K.V(*q['points'][4])} for q in _STANCE_LIMBS],
    # (the stance; the user: "dont use circles for building the mesh, but cross section") every limb segment and every
    # blade segment drawn from the model's own cross-sections (five rings each, ImplicitSkin.sections)
    'sections': _SECTIONS, 'sectionRadii': _SECTION_RADII,
    # (the stance) the limbs, each arm on into its wing's hand (the club), and the blades as sweeps of the model's own
    # cross-sections: knots along each, rings cut square to it in the stance (ImplicitSkin.sweeps)
    # (the model rig: none - they name the blade chains and the two-bone club; the field only roots the membrane)
    **({} if MODEL_RIG else {
        'sweeps': STANCE['sweeps']['sweeps'], 'sweepPoints': [K.V(*p) for p in STANCE['sweeps']['points']],
        'sweepUps': [K.V(*u) for u in STANCE['sweeps']['ups']], 'sweepBones': STANCE['sweeps']['bones'],
        'sweepRadii': STANCE['sweeps']['radii']}),
    # (the user, 2026-10-28: "bind our skeleton to the mesh, so that we dont fuck with the model") the drawn skin is the
    # WingWalker's own mesh, untouched, bound to our bones in the stance (VesperModelSkin.json, VesperModelSkin.py); the field
    # above still roots the membrane but is not meshed. No file = the field meshed as before.
    **({'modelMesh': {k: MODEL_SKIN[k] for k in ('vertices', 'triangles', 'positions', 'normals', 'bones', 'weights', 'indices')}}
       if MODEL_SKIN and not MODEL_NO_MESH else {}),
})

# ================================================================ modules
sp.add_module('Walk', {
    'speed': T('WALK_SPEED', 0.55),                         # walking speed (m/s at scale 1)
    'turnRateDeg': T('WALK_TURN_RATE', 60), 'accel': T('WALK_ACCEL', 1.5), 'turnSlowdown': 0.5,
    # the motion pass (2026-10-26; the user: the walk "stiff / robotic", "wrong rhythm", "doesn't look very fluent"): the
    # clocked lateral-sequence walk - pattern Wave (5) over 4 groups run tail to head lays the limbs out as left hind, left
    # fore, right hind, right fore, and Walk.clockStride drives them from one gait clock (a steady four-beat, one foot in
    # the air at a time, each landing so its stance is centred on its rest point) instead of the event gait, whose long
    # wing-arm steps stopped the body dead every stride (0 -> 0.75 m/s and back). The spine swings toward the girdle's
    # forward-reaching limb (gaitSwayDeg: the S-wave at the shoulders and hips; the user: "the spine should go a bit to the
    # sides where the limbs are connected"), and the hind legs drive (push*; the user: "it should look like the hind legs are
    # pushing it forwards more"): the dragon legs' short reach behind puts their stance a little ahead (WALK_PUSH_SHIFT < 0; the hock rolls forward over the toes, HIND_HOCK_ROLL), and through each push-off the body
    # surges and the hips rise (the trunk pitching forward a little)
    'gaitSwayDeg': T('WALK_SWAY', 12), 'gaitRollDeg': T('WALK_ROLL', 3), 'subSteps': 2, 'pattern': 5, 'waveGroups': 4, 'waveTailToHead': 1,
    'clockStride': T('WALK_STRIDE', 0.6), 'clockDuty': T('WALK_DUTY', 0.75),
    'pushSurge': T('WALK_PUSH_SURGE', 0.15), 'pushRise': T('WALK_PUSH_RISE', 0.02), 'pushShift': T('WALK_PUSH_SHIFT', -0.04),
    'pushShare': T('WALK_PUSH_SHARE', 0.35),
    'bob': {'amplitude': 0, 'hz': 0, 'damping': 0},
    'burst': {'factor': 0, 'every': 0, 'seconds': 0},
    'travel': 0, 'forwardFactor': 0,
})

# The flight: the Apex's proven heavy flyer (Tools~/SpeciesGen/Apex.py, its task-10 report). It must beat to stay up
# (weak glide lift kLift 0.1), so the body heaves with every stroke - the travelling bob; it glides descending and on the
# approach. airLevel 0.8 keeps the trunk from pitching each beat (the head rides steadier than the girdle). The four
# stance-bound flags (airNeckStance .. launchTailBySegment) keep the raised neck and the tail from flipping in launch and
# touchdown.
sp.add_module('Fly', {
    'spec': {
        'cruiseSpeed': T('FLY_CRUISE_SPEED', 3), 'minSpeed': T('FLY_MIN_SPEED', 2), 'maxSpeed': T('FLY_MAX_SPEED', 6),        # m/s at scale 1
        'kGrip': 1, 'vGripMin': 2.2,                            # how hard a beat pushes
        'kLift': T('FLY_K_LIFT', 0.1),                                          # glide lift: low = it must beat (the bob)
        'kDrag': 0.01,
        'upstrokeArea': 0.15, 'featherDeg': 8.6,
        'climbGain': 0.6, 'climbDamping': 0.5, 'climbIntegral': 0.8, 'climbIntegralLimit': 0.3,
        'thrustGain': 0.5, 'demandFloor': 0.12, 'descendCutoff': -0.3, 'glideDemand': 0.14,
        # the weakest beat's amplitude. Rev 2 (0.4 -> 0.3): the neck is 0.64 m, not 1.1, and the head stabiliser keeps
        # the head within a quarter of the neck's length of the girdle (AirChain.kMaxOffset); at 0.4 the girdle bobbed
        # 1.99 m p-p (14.5 % of the body) and the head 0.47 x that (Vesper_Bob: <= 1/3; headStabilise 1.2 .. 2.5 changed
        # nothing: 0.45-0.47; a faster beat - strokeRateMin 2 / 2.5 / 3 - glided instead: 0 beats). 0.3: girdle 1.31 m
        # (9.6 %), head 0.18 x; 0.25: 9.3 %, 0.15 x; 0.2 never held its cruise altitude
        'amplitudeMin': T('FLY_AMPLITUDE_MIN', 0.3),
        'strokeRateMin': T('FLY_STROKE_RATE_MIN', 1.5), 'strokeRateMax': 10,             # wingbeat rate range (Hz at scale 1)
        'glideRelax': 6,
        'maxBankDeg': T('FLY_MAX_BANK', 35), 'bankGain': 3, 'bankDamping': 0.5, 'maxAsymmetry': 0.4, 'rollGain': 0.7, 'rollDamping': 4,
        'glideAlphaDeg': T('FLY_GLIDE_ALPHA', 6), 'flareAlphaDeg': T('FLY_FLARE_ALPHA', 45),
        'launchSpeed': T('FLY_LAUNCH_SPEED', 2.5), 'flareDistance': T('FLY_FLARE_DISTANCE', 1.6),
        'minAltitude': T('FLY_MIN_ALTITUDE', 1.2), 'cruiseAltitudeFrac': T('FLY_CRUISE_ALTITUDE', 0.6),
        'airUndulationDeg': 0, 'airUndulationHz': 0, 'tailSag': 0,
        # the head's steadiness in the air: the time (s) over which its target smooths out the girdle's bob. Vesper's beat
        # is slower than the Apex's (period ~1.3 s at scale 1) and its 0.6 left the head bobbing 0.46 x the girdle;
        # scanned 0.6 / 1.0 / 1.2 / 1.5: 0.46 / 0.32 / 0.29 / 0.30 (the test: <= 1/3). Higher = steadier but laggier in turns.
        # If the head lags in turns, the cheaper lever is a faster beat (raise strokeRateMin): the low-pass then filters
        # a shorter bob period, and headStabilise can come back down toward 0.6.
        'headStabilise': T('FLY_HEAD_STABILISE', 1.2),
        # the stabiliser held near the girdle (FlightSpec.headStabiliseBounded): only the bob is filtered over
        # headStabilise, the turns over 0.15 s, the trunk's lead direction too. Off, the long filter trailed every turn
        # by metres (the target 14 m behind a 4.4 m neck) and the containment's cut of the outward speed swung the trunk
        # up to 62 deg in a tick: the bend-limited neck flipped and the head jumped up to 7.45 m in one tick
        # (CreatureVesperTests.Vesper_Flight_NoHeadJump).
        # (task F: it also keeps each neck joint's aim half a segment ahead - a head target swept past the head made
        # the neck's front flip side to side, 0.5-0.7 m a tick)
        'headStabiliseBounded': 1,
        # the trunk turning at most 1.5 x the fastest coordinated turn (FlightSpec.trunkTurnBounded): only the impossible
        # reversal at the wall is slowed - the head's swing there 3 m -> 0.5 m in a tick (Vesper_Aviary_NoHeadPop)
        'trunkTurnBounded': 1,
        'airNeckStance': T('FLY_AIR_NECK_STANCE', 0.3),
        'launchHeadOnNeck': 1, 'touchdownAtStance': 1, 'launchTailBySegment': 1,
        # a touchdown's first frame is the hovering body (FlightSpec.touchdownFromHover): begun on a tick's last sub-step
        # the walking restart's body was shown for a tick - on a rock perch the girdle jumped 1.6-2.9 m there and back,
        # on open ground the head 2.1 m (CreatureVesperTests.Vesper_Touchdown_NoGirdleJump)
        # (task F: with it the touchdown's shown body and, with drapeOwnHeading, the draped run move at most 3 body
        # lengths per second x sqrt s - the tail swung down over a rock's edge 0.5-1.2 m a tick)
        'touchdownFromHover': 1,
        # a rock perch (CommandBrain's Land without an axis) keeps the avoidance's perch tube along its approach heading
        # (FlightSpec.perchTubeOnApproach); off, the tube was cleared every sub-step and the rock could turn the final away
        'perchTubeOnApproach': 1,
        # perched on a rock (task E): the tail hanging over an edge pitches down in each segment's own vertical plane
        # (FlightSpec.drapeOwnHeading; off, the whole hanging run was laid in the plane of the one segment before the
        # edge and swung about it when the edge moved: the tail tip whipped 5.7-7.3 m in a tick), and standing, the head
        # and neck held out past the edge keep the rock's ground (FlightSpec.perchFrontLevel; off, the head was grounded
        # on the floor, the neck followed and the body sank into the rock: the girdle from 4.07 to 1.72 m)
        # (CreatureVesperTests.Vesper_Touchdown_NoGirdleJump, Vesper_Perched_StaysOnTheRock)
        # (rev 2, FlightSpec.drapeCapKeepsLength: the drape's step cap keeps the hanging run's lengths - the long tail,
        # hanging from the rock's edge to the floor, whipped its tip 0.75-0.96 m in a tick as the edge moved a joint:
        # the length restore after the drape relaid the capped run; 0.36-0.53 m with it. Red_Vesper_DrapeCapLength)
        'drapeOwnHeading': 1, 'perchFrontLevel': 1, 'drapeCapKeepsLength': 1,
        # flown low past a rock's edge (a launch beside it), the air floor lifts the girdle at most 4 m/s x sqrt s
        # (FlightSpec.floorLiftEased); off, it snapped up by the rock's height in one sub-step: 1.4-1.5 m in a tick
        # (CreatureVesperTests.Vesper_LowOverRock_NoGirdleJump)
        'floorLiftEased': 1,
        # the containment turning the flight along the wall instead of cutting its outward speed (FlightSpec.containTurns)
        # is the cure for the wall's sideways flight and head swing (Vesper_Aviary_ContainTurns), but NOT ON YET: the
        # command brain's perch line-up and open-ground landing lean on the cut's instant reversal (perched 43 -> 34 of 48
        # in VesperLab's aviary; 4-10 CommandBrain tests fail with it on) - a CommandBrain perch line-up rework first
        # (follow-up). Meanwhile trunkTurnBounded mitigates the head swing
        'containTurns': 0,
        'avoidLookahead': 2.4, 'avoidMargin': 0.35, 'perchGrip': 0, 'perchMinRadius': 0.06, 'pursuitGain': 0,
        'legTuckOut': 0, 'legTuckDown': 0, 'legTuckReach': 0,
        # the hind legs in the air (FlightSpec.legTrail; the user: "trail, then reach to land"): trailing straight back along
        # the tail line in cruise, glide and beat (the hip extended, the knee nearly straight, the feet pointed), swung forward
        # and spread to reach for the ground over the flare (in front by the touchdown), back to the trail after the kick
        'legTrail': 1, 'legTrailReach': T('FLY_LEG_TRAIL_REACH', 0.97), 'legTrailOut': T('FLY_LEG_TRAIL_OUT', 0.12),
        'legTrailDown': T('FLY_LEG_TRAIL_DOWN', 0.08), 'legTrailPointDeg': T('FLY_LEG_TRAIL_POINT', 40),
        'legLandAngleDeg': T('FLY_LEG_LAND_ANGLE', 35), 'legLandSpread': T('FLY_LEG_LAND_SPREAD', 0.35),
        'legLandReach': T('FLY_LEG_LAND_REACH', 0.9), 'legReachTime': T('FLY_LEG_REACH_TIME', 0.5),
        # (motion pass 2, the user: "let the legs not be as rigid when flying, having a preferred position that it goes back to
        # but let the legs move around a bit due to the weight") FlightSpec.legSwingHz: each foot a damped spring about the
        # trail / reach pose (a pendulum about the hip), swung by the body's turns, pitch and beat heave, settling back
        'legSwingHz': T('FLY_LEG_SWING_HZ', 0.8), 'legSwingDamping': T('FLY_LEG_SWING_DAMPING', 0.3),
        'legSwingMax': T('FLY_LEG_SWING_MAX', 0.35), 'legSwingGain': T('FLY_LEG_SWING_GAIN', 1),
        'touchdownTogether': 1,
        'airLevel': T('FLY_AIR_LEVEL', 0.8),                                       # 0 = the trunk pitches with each beat, 1 = level
        'glideEnergy': 0, 'approachBleedsSpeed': 0,
        # a planned final's racetrack flown as it is planned (CreatureVesperTests.Vesper_FlightBrain_EveryLandingTouchesDown):
        # sized for the turn the L1 guidance flies (FlightSpec.holdAtFlownTurn, ~1.7 x the ideal radius; off, the turn in
        # overshot the final's line and went back out, lap after lap), and turning in steadily (FlightSpec.laneTurnInSteady:
        # Vesper sinks 2-3 m under its approach height in the racetrack's banked turns; off, with the wall near it was sent
        # out and turned back in every tick - the lane's stricter height gate judged the turned-in final). Off, FlightBrain's
        # landing could search for its final for the whole 90 s x sqrt s timeout
        'laneTurnInSteady': 1, 'holdAtFlownTurn': 1,
        # rev 3 task 3 (the user: "really flare up the wings and brake the speed, then land on the hind legs and then fall
        # heavily on the front leg/wing wrist"): FlightSpec.heavyLanding - the flare brakes hard (an air brake of
        # LAND_BRAKE m/s^2; the touchdown waits for <= 0.35 x the final's speed), the hind body and feet come down first
        # with the chest held LAND_RISE above its stance and the wings still raised, then the front falls under gravity
        # onto the wing wrists (the wings fold in the fall), the chest dips LAND_DIP below its stance and settles back
        'heavyLanding': 1, 'heavyRise': T('LAND_RISE', 0.25), 'heavyDip': T('LAND_DIP', 0.07), 'heavyBrake': T('LAND_BRAKE', 5),
    },
    'twist': {
        'swimAmplitude': 0, 'swimHz': 0, 'swimVertical': 0, 'swimRollDeg': 0,
        'corkscrewAmplitude': 0, 'corkscrewHz': 0, 'corkscrewTurns': 0, 'corkscrewRolls': 0,
        'barrelRadius': 0, 'barrelTime': 0, 'loopRadius': 0, 'loopSpin': 0, 'slowRollTime': 0,
        'intervalMin': 0, 'intervalMax': 0, 'uprightRateDeg': 0,
        'girdleBob': 0, 'bobHead': 0, 'bobTail': 0, 'bobInPhase': 0, 'bobHighPass': 0,
    },
})

# the launch off all fours. Rev 3 task 4 (the user: "push really hard with the forearms to get momentum, then push back
# even further with the hind legs while the wings start flapping"; "maybe if it starts running for a few steps it would make
# it easier for it to take off"): the staged, struggling launch (QuadLaunch staged; vaultSpeed is then unused). From open
# ground with room ahead a run-up first - LAUNCH_RUN_STRIDES wing-arm strides, accelerating to LAUNCH_RUN_SPEED x the walk,
# wings folded; on a perch or facing a wall a crouch instead. Then the forearm push (the chest up at LAUNCH_PUSH_UP and
# forward at LAUNCH_PUSH_FORWARD + the run's speed; the hind feet stay planted, the trunk pitches about the hips), the hind
# kick half way to LAUNCH_HIND_DELAY (+ LAUNCH_KICK_UP / LAUNCH_KICK_FORWARD over it) with the wings starting, the hind feet
# leaving stretched behind at LAUNCH_HIND_DELAY; the first beats LAUNCH_BEAT_BOOST x as fast, each stroke's area / its
# square (labouring: the climb slow), easing back to cruise by LAUNCH_BEAT_BOOST_SECONDS (all m/s and s at scale 1). An
# obstacle low ahead (a rock) makes the push and kick steeper. Values: rev 3 task 4's first pass; the user tunes the look.
sp.add_module('QuadLaunch', {'crouchSeconds': T('LAUNCH_CROUCH_SECONDS', 0.4), 'crouchDepth': T('LAUNCH_CROUCH_DEPTH', 0.12),
                             'vaultSpeed': T('LAUNCH_VAULT_SPEED', 4),
                             'staged': 1,
                             'pushUp': T('LAUNCH_PUSH_UP', 1.8), 'pushForward': T('LAUNCH_PUSH_FORWARD', 0.8),
                             'kickUp': T('LAUNCH_KICK_UP', 1.2), 'kickForward': T('LAUNCH_KICK_FORWARD', 1.4),
                             'hindDelay': T('LAUNCH_HIND_DELAY', 0.4),
                             'beatBoost': T('LAUNCH_BEAT_BOOST', 2), 'beatBoostSeconds': T('LAUNCH_BEAT_BOOST_SECONDS', 1.5),
                             'runStrides': int(round(T('LAUNCH_RUN_STRIDES', 3))), 'runSpeed': T('LAUNCH_RUN_SPEED', 2.5)})
sp.add_module('Wander', {'arriveRadius': 0, 'pauseMin': 0, 'pauseMax': 0})
sp.add_module('FlightExcursion', None)   # its own brain (FlightBrain) until the command brain (Vesper step 1, task 4)
# (skin task 4: no SkeletonOnly - the ImplicitSkin above draws the body, DigitWing its thick membrane; F3 still shows the skeleton)

# The look (the skin drew black without these: a species with no Skin / Membrane / Layers module shades with zero colours).
# A starting palette from the Apex (same animal, spec §4): dorsal maroon-plum with teal mottling, cream belly / throat, a teal
# membrane, near-black claws. The user tunes the look later.
sp.add_module('Skin', {
    'dorsal': K.C(0.29, 0.118, 0.2, 1), 'flank': K.C(0.36, 0.16, 0.24, 1), 'belly': K.C(0.851, 0.804, 0.722, 1),
    'pattern': K.C(0.12, 0.33, 0.32, 1), 'patternType': 2, 'patternScale': 4, 'patternContrast': 0.3,
    'patternSoftness': 0.7, 'spotScale': 0.6,
    'smoothness': 0.4, 'rimStrength': 0.35, 'subsurface': 0.3,
    'sizeJitter': 0.08, 'hueJitter': 0.015, 'valueJitter': 0.05,
})
sp.add_module('Membrane', {'colour': K.C(0.122, 0.42, 0.4, 1), 'translucency': 0.3, 'veinContrast': 0.1, 'rim': 0.2, 'inner': 0})
sp.add_module('Layers', {'rows': [{'partId': 2, 'kind': '', 'model': 4, 'noPattern': 1, 'limbPattern': 0, 'noGrain': 1,
                                   'fineGrain': 0, 'noSheen': 0, 'noShimmer': 0, 'tintSource': 0,
                                   'tint': K.C(0.05, 0.035, 0.04, 1), 'tintAmount': 1, 'smoothnessScale': 0}]})

_tuning_done()


if __name__ == '__main__':
    if '--list-tunables' in sys.argv[1:]:
        print(json.dumps({k: list(v) if isinstance(v, (tuple, list)) else v for k, v in TUNABLES.items()}, indent=1))
        sys.exit(0)
    _pos = [a for i, a in enumerate(sys.argv[1:]) if not a.startswith('--') and (i == 0 or sys.argv[i] != '--tuning')]
    tg = _pos[0] if _pos else os.environ.get('CREATURE_TG')
    if _TUNING:
        print('tuning: %s (%d values)' % (_TUNING_FILE, len(_TUNING)))
    if not tg:
        sys.exit('usage: %s <Assets/TerrainGen> (or set CREATURE_TG)' % sys.argv[0])
    print('wrote', sp.save(os.path.join(tg, 'Config', 'Creatures', sp.name + '.asset')))
