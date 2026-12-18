#!/usr/bin/env python3
"""Wingwalker: species generator (the new creature pipeline, step 1 - the skeleton).

Design: docs/superpowers/specs/2026-10-29-creature-pipeline-skeleton-design.md. Built skeleton-first from the WingWalker
model as measured by WingwalkerMeasure.py (WingwalkerMeasure.json, scale 1 metres, symmetric, limbs measured on the
model's right side with x outward): a SectionSpine (44 joints, each with its measured symmetric cross-section), Leg2Bone
wing arms (upper arm, a longer forearm) carrying FingerWings (the club down to the floor, the thumb claw, four long
fingers folded straight up the forearm's line), DrakeLeg digitigrade hind legs with DrakeToes, Eyes. The first skin
(step 2): the SectionSpine's loft through its sections, the FingerWings' placeholder tubes (arm, fingers, club, heel,
thumb; no membrane yet) and the DrakeLegs' own meshes; the look (Skin, Layers) starts from Vesper.py's. Walk + Fly with the command brain (Wander, FlightExcursion,
QuadLaunch). The motion modules start from Vesper.py's values (the same animal, the same scale 4).

THE NUMBERS ARE FOR TUNING: every number is at scale 1 in metres (lengths x SCALE in the game, times x sqrt SCALE).
Change one, run this file, and the asset is rewritten (the asset is generated: an edit to it is lost on the next run).

Run it:  python Wingwalker.py <Assets/TerrainGen>   (writes Config/Creatures/Wingwalker.asset; its .meta and guid are kept)
then     creature_kit.py test CreatureWingwalkerTests "CreatureKitTests(Wingwalker)"

Wingwalker.tuning.json next to this file holds tuned values only, keyed by the tunable names below (T(...): the
constant's own name); without the file (or with {}) the asset is exactly the defaults. An unknown name or a value of the
wrong shape is an error. Options: --tuning <file> | --no-tuning | --list-tunables
(in-process: the environment variable WINGWALKER_TUNING names the file; empty = none)
"""
import json
import math
import os
import sys

# kityaml (the creature-kit skill's scripts): CREATURE_KIT_SCRIPTS, else the project's .claude/skills above this tree
_here = os.path.dirname(os.path.abspath(__file__))
for _d in [os.environ.get('CREATURE_KIT_SCRIPTS'),
           os.path.join(_here, '..', '..', '..', '..', '.claude', 'skills', 'creature-kit', 'scripts'),
           os.path.join(_here, '..', '..', '..', '..', '..', '..', 'MarchingCubes', '.claude', 'skills', 'creature-kit', 'scripts')]:
    if _d and os.path.isfile(os.path.join(_d, 'kityaml.py')):
        sys.path.insert(0, _d)
        break
import kityaml as K  # noqa: E402

USAGE = 'usage: Wingwalker.py <Assets/TerrainGen> [--tuning <file> | --no-tuning] [--list-tunables]'


# ================================================================ tunables (Wingwalker.tuning.json)
def _tuning_path():
    if __name__ == '__main__':
        args = sys.argv[1:]
        if '--no-tuning' in args:
            return ''
        if '--tuning' in args:
            i = args.index('--tuning') + 1
            if i >= len(args) or args[i].startswith('--'):
                sys.exit(USAGE)
            return args[i]
        return os.path.join(_here, 'Wingwalker.tuning.json')
    return os.environ.get('WINGWALKER_TUNING', '')


_TUNING_FILE = _tuning_path()
_TUNING = {}
if _TUNING_FILE and os.path.isfile(_TUNING_FILE):
    with open(_TUNING_FILE, encoding='utf-8') as _fh:
        _TUNING = json.load(_fh)
    if not isinstance(_TUNING, dict):
        sys.exit('%s: a JSON object of tunable name -> value' % _TUNING_FILE)
TUNABLES = {}
_ERRORS = []


def _isnum(x):
    return isinstance(x, (int, float)) and not isinstance(x, bool)


def T(name, default):
    """A tunable number, or a tuple / list of numbers: the override from the tuning file if it has one."""
    if name in TUNABLES:
        raise ValueError('tunable %s declared twice' % name)
    TUNABLES[name] = default
    if name not in _TUNING:
        return default
    v = _TUNING[name]
    if isinstance(default, (tuple, list)):
        if not (isinstance(v, list) and len(v) == len(default) and all(_isnum(x) for x in v)):
            _ERRORS.append('%s: %r is not %d numbers (the default is %r)' % (name, v, len(default), default))
            return default
        return tuple(v) if isinstance(default, tuple) else list(v)
    if not _isnum(v):
        _ERRORS.append('%s: %r is not a number (the default is %r)' % (name, v, default))
        return default
    return v


def _tuning_done():
    problems = _ERRORS + ['%s: no such tunable in Wingwalker.py' % k for k in sorted(k for k in _TUNING if k not in TUNABLES)]
    if problems:
        sys.exit('%s:\n  %s' % (_TUNING_FILE, '\n  '.join(problems)))


# ================================================================ the measured model
with open(os.path.join(_here, 'WingwalkerMeasure.json'), encoding='utf-8') as _fh:
    M = json.load(_fh)
# the user's skeleton edits (Wingwalker.overrides.json, written by the Editor's Wingwalker Skeleton Editor) laid on the
# measurement: spine joints moved along the arc (sections re-sampled), fin / pouch points and roots. No file / {} = the
# measurement as it is. WINGWALKER_OVERRIDES names another file (empty = none). See WingwalkerOverrides.py
sys.path.insert(0, _here)
import WingwalkerOverrides  # noqa: E402
_OV = WingwalkerOverrides.load(os.environ.get('WINGWALKER_OVERRIDES', os.path.join(_here, 'Wingwalker.overrides.json')))
_M_MEASURED = M     # the measurement before the user's edits (the limbs' derived values read the body it makes)
M = WingwalkerOverrides.apply(M, _OV)
_ARM, _HIND, _EYE = M['arm'], M['hind'], M['eye']

SCALE = 4.0                 # the whole animal x this (Vesper's: the same animal)
N = M['joints']             # spine joints, snout to tail tip (44)
A = M['angles']             # angles per section, up to down (17)
# the wing arms' (and the wings') spine joint. (Fix 1, the user in the lab: "the shoulders are way too far behind, push
# them forwards") the model's 14 -> 13, the socket's forward offset -0.238 -> +0.10 (ARM_SOCKET below): ~0.46 m forward
# along the body, the socket still on the chest's side under the shoulders' bulk (joints 12-14 carry the widest sections)
ARM_JOINT = int(T('ARM_JOINT', 13))
HIND_JOINT = _HIND['joint']  # the hind legs' (and their toes') spine joint (18)
SIDES = ((-1, 'L'), (1, 'R'))   # each limb its own part per side (ids <id>.L / <id>.R); the measured right side mirrored


def at(joint=0, offset=(0, 0, 0), side=0):
    return {'joint': joint, 'side': side, 'offset': K.V(*offset), 'slot': 0}


def r5(x):
    return round(float(x), 5)


# ================================================================ the spine (SectionSpine)
# The measured chain as it is: per-segment lengths, per-joint standing heights (the model's side profile: the raised
# neck, the hump, the tail's droop), our bend limits by region, the symmetric sections (one half each, A radii from
# straight up round to straight down, about a centre height). The standing heights (CLEARANCE) are built in four steps,
# all BEFORE the user's skeleton-editor height overrides: the model's profile (less smoothed), the front crouch, the head,
# the hump and the neck's S.
#
# (The user, 2026-10-30: "for the spine of the creature, why isn't it the same as the model we were comparing from? Ours
# doesn't have the same slopes. the one we're comparing from isn't perfect, but it has some more interesting curves on
# how the spine flows when you look at it straight from the side that adds a lot more interest." and "we want to keep
# the model's curvature except for the head which is quite good right now".) What had flattened it: FRONT_CROUCH 0.15
# and NECK_DROP 0.10 (joints 0-13 came out 1.03 -> 0.96 m, nearly level, where the model's neck climbs 1.11 -> 1.27 m;
# the crouch's linear fade also bent the hips 13.9 deg at joint 18) - not the measurement, whose smoothing spline holds
# the raw centre line within ~2.4 cm everywhere but one stray cut.
#
# 1. The model's profile. The measured clearance is the centre line's smoothing spline at the joints; the raw centroid
# heights (WingwalkerMeasure.json centreLineProfile, one cut per cm) carry a little more shape: the dip at the neck's
# base and the hump ahead of the shoulders (joints 7-10, up to 2.4 cm), the tail root's swell and the dip before the
# tail's last rise (joints 29-41, ~1 cm). Their difference from the spline, smoothed along the arc with a Gaussian of
# PROFILE_SIGMA, is added back. Smaller sigmas follow the cut's own noise: one joint's height moved 1 cm tilts its
# 0.1 m segments ~6 deg, and at 0.03 / 0.08 / 0.12 / 0.16 m the trunk joint 14 bent 21 / 14 / 10 / 8.2 deg (its limit
# 8), the tail tip 55 / 18 deg; 0.18 keeps every joint behind the head inside its bend limit (joint 14: 7.8). A cut that
# jumps more than PROFILE_JUMP between neighbouring samples has caught another part (the hind thighs under the tail
# root: raw 0.36 -> 0.42 m in 1 cm at arc 2.71): the run on the side off the spline is dropped back to where it is
# within PROFILE_SETTLE of it (arc 2.40-2.70), and the spline is used there.
PROFILE_SIGMA = T('PROFILE_SIGMA', 0.18)
PROFILE_JUMP = T('PROFILE_JUMP', 0.03)
PROFILE_SETTLE = T('PROFILE_SETTLE', 0.01)


def _profile_offsets(m, sigma, jump, settle):
    """Per joint: the raw centre line's height minus the spline's, smoothed along the arc (0 without a profile)."""
    p = m.get('centreLineProfile')
    if not p:
        return [0.0] * m['joints']
    a, spl, h = p['arc'], p['splineHeight'], p['height']
    bad = [v is None for v in h]
    dev = [0.0 if bad[i] else h[i] - spl[i] for i in range(len(a))]
    for i in range(1, len(a)):
        if bad[i] or bad[i - 1] or abs(h[i] - h[i - 1]) <= jump:
            continue
        k, step = (i - 1, -1) if abs(dev[i - 1]) > abs(dev[i]) else (i, 1)
        while 0 <= k < len(a) and not bad[k] and abs(dev[k]) > settle:
            bad[k] = True
            k += step
    out = []
    for s in m['diagnostics']['jointArc']:
        w = [math.exp(-0.5 * ((ai - s) / sigma) ** 2) for ai in a]
        out.append(sum(wi * (0.0 if bi else di) for wi, bi, di in zip(w, bad, dev)) / sum(w))
    return out



# 2. The front crouch: the front carried FRONT_CROUCH lower (the head and neck with it), fading to nothing over the
# trunk from the arm joint to the hind joint. History: the model's own 0.902 m arm could not reach the floor from its
# 1.06 m shoulders, so the first build crouched 0.15; with ARM_SCALE's longer arms only the hind strides needed it then
# (crouch 0: hind 0.27 / 0.29 m against the old 0.45 m stride test). The strides now come from the landing lead
# (kMinStride 0.95 m). 2026-10-30 (the user: "keep the model's curvature"), the profile above + the head below, the hip
# socket's pitch following the profile (HIND_SOCKET_PITCH), one seed each (strides at scale 1, arm 0 / 1, hind 2 / 3):
#   crouch 0:     0.89 / 0.94 / 0.69 / 0.63; Gait slides a foot, Walk_CommitsToItsPlants re-steps standing
#   crouch 0.05:  0.90 / 0.95 / 0.73 / 0.87; Gait, Wander, Walk_CommitsToItsPlants pass       <- the smallest that does
#   crouch 0.1:   0.88 / 0.93 / 0.92 / 0.91; Walk_CommitsToItsPlants re-steps standing
#   crouch 0.125: 0.92 / 0.99 / 0.94 / 0.96; Gait slides, Walk re-steps;  0.15: 0.96 / 1.10 (1 stride) / 0.76 / 0.67, both
#   (BODY_DROP 0.03 on top of 0 / 0.05 / 0.1 / 0.125: no better.) No value meets Strides_HaveRoom's 0.95 on every limb (the
#   build before this change did not either: hind 2 at 0.895). The arms stand at 97 % of their reach with no crouch (socket
#   1.135 m vs reach 1.172): they barely step, and the hinds follow the throttled walk.
# 2026-10-30 (the user approved "on the spine stuff, do all of the fixes, except for making the tail shorter. all issues
# that may come from this can be fixed"): 0.05 -> 0, the model's own heights from the shoulders forward (0.05 kept joints
# 7-17 3-6 cm under the model). What the crouch was buying the arms is now bought in the arm itself (ARM_SOCKET's
# height, ARM_REST, ARM_SCALE below).
# 2026-10-30 (the user: "since my changes to the spine the hind legs got really stretched, maybe we can lower the body a
# bit so that the feet have more room"): with the user's spine edits the arms stood at 96 % of their reach (wrist, the sim
# standing) and the walk stalled (0 strides, 0.67 m of hip travel in 6 s), the hinds at 90 % (socket -> hock). FRONT_CROUCH
# 0 -> 0.08 + BODY_DROP 0 -> 0.035 (probe, scale 1, standing): arms 96 -> 86 %, hinds 90 -> 82 % (the hip 0.735 -> 0.695 m),
# the knee 0.464 -> 0.427 m above the ground (with the hind pole the user's file now has); the walk goes again (2.8 m of hip
# travel). (Tried: drop 0.035 alone - arms 93 %, walk stalls; crouch 0.05 - arms 88 %, the arms' strides 0.6-0.9 m.)
FRONT_CROUCH = T('FRONT_CROUCH', 0.08)
# BODY_DROP: the whole body lowered evenly (every slope, so the model's curvature, kept), snout to tail tip.
BODY_DROP = T('BODY_DROP', 0.035)
# HIP_DROP: the hips and the tail lowered on top, faded in from nothing at the arm joint to all of it at the hind joint
# (a smoothstep: no added bend at either girdle), the front as it was. (The user, 2026-10-30: "since my changes to the spine
# the hind legs got really stretched, maybe we can lower the body a bit so that the feet have more room" and "make the knee
# go lower".) The user's spine edits are relative nudges on top, so their shape stays. 0 -> 0.045 (probe, scale 1, standing,
# with the knees-out hind pole of the same day): the hip socket 0.695 -> 0.652 m, socket -> hock 82 -> 77 % of the reach,
# the knee 0.459 -> 0.434 m (0.464 before the first drop; the pole swings it 14 cm further out, which lifts it) - lower
# drops took the hind strides down again (0.12: hind 0.68 / 0.70 m over four seeds): the hip's back swing and the reach
# behind it, not its height, end the hind stance. (Known: Shoulders_ArmRootStaysOnTheBody then counts 8 rim vertices on
# the body for wing 0, it wants more than 8; a fade starting a joint later passed it but turned the loft 22 deg at joint 15.)
HIP_DROP = T('HIP_DROP', 0.045)


def _smooth(x):
    x = min(1.0, max(0.0, x))
    return x * x * (3.0 - 2.0 * x)


# 3. The head. (The user: "why is the head bending up like that? Dont like that." - the model's head pitches 34 deg up
# off a 15 deg neck - then 2026-10-30: "we don't necessarily need the lower neck, it was just that at the head the spine
# of the model tilts upwards ... the head gets an unnatural curve, but we want to keep the model's curvature except for
# the head which is quite good right now".) NECK_DROP is gone (was 0.10: the neck carried lower, fading to 0 at the arm
# joint; "could you also drop the neck down a little bit?" - superseded by keeping the model's neck). The head keeps the
# line it has today: joints 0..HEAD_JOINTS on one straight line rising HEAD_SLOPE per metre of arc toward the snout
# (0.06712 = 3.84 deg: the old neck-line slope after the 0.15 crouch and the 0.10 drop, at HEAD_PITCH_DEG 0), turned
# HEAD_PITCH_DEG up from it. It joins the model's neck curve over HEAD_BLEND_JOINTS segments behind joint HEAD_JOINTS
# (smoothstep weights from the head's slope to the model's, per segment): the joints from HEAD_JOINTS +
# HEAD_BLEND_JOINTS back keep the model's heights, and the head rides on the end of the model's neck (higher than
# before by the neck's own rise). The bends at the join stay inside the neck's 12 deg limit.
HEAD_JOINTS = M['rigidHeadJoints']   # 7: joints 0..6 are the head
HEAD_SLOPE = T('HEAD_SLOPE', 0.06712)
HEAD_PITCH_DEG = T('HEAD_PITCH_DEG', 0)
HEAD_BLEND_JOINTS = int(T('HEAD_BLEND_JOINTS', 2))
# HEAD_FOLLOW 0..1 (2026-10-30, the user approved the spine fixes): how far the head line follows the model's neck up.
# 0 = HEAD_SLOPE as above (today's near-level head, 10-31 cm under the model's). 1 = the head line carries the model's
# neck on straight: its slope is the mean slope of the model's neck over HEAD_NECK_SEGMENTS segments behind the head
# (joints HEAD_JOINTS .. HEAD_JOINTS + HEAD_NECK_SEGMENTS, after the profile and the crouch), so the head rides the neck's
# rise and continues it as ONE straight, rigid line - it never takes the model's own extra upward tilt at the head (the
# user: "at the head the spine of the model tilts upwards ... the head gets an unnatural curve"; and "why is the head
# bending up like that? Dont like that."). Between: the two slopes blended. HEAD_PITCH_DEG still turns the line on top.
# Dial back toward 0 if the head reads too high.
HEAD_FOLLOW = T('HEAD_FOLLOW', 1.0)
HEAD_NECK_SEGMENTS = int(T('HEAD_NECK_SEGMENTS', 3))


def _head_line_slope(c, seg):
    """The head line's slope (rise per metre of arc toward the snout) on the heights c (before the head step)."""
    k0, k1 = HEAD_JOINTS, HEAD_JOINTS + HEAD_NECK_SEGMENTS
    neck = (c[k0] - c[k1]) / sum(seg[k0:k1])
    base = HEAD_SLOPE + HEAD_FOLLOW * (neck - HEAD_SLOPE)
    return math.tan(math.atan(base) + math.radians(HEAD_PITCH_DEG))


# 4. The hump and the neck's S. (The user, 2026-10-30, after earlier passes made no visible change: "can you make the
# spine follow the correct curvature? It has a hump and from the shoulders the neck should droop a little and then go up
# a little again." and, on a first pass: "the neck doesn't droop down after the shoulders".) Steps 1-3 left the neck one
# straight ramp from the head down to the shoulders and on down the back (the model's raw centre line has only a plateau
# at joints 9-11 and a steep drop behind the shoulders). Seen from the side, front to back, it now reads: the head (step
# 3's straight line, its shape and place untouched) -> the neck rising up into it -> the neck drooping before that, its low
# point in the lower-middle neck -> up onto the hump in front of / over the shoulders, the droop starting right in front
# of its peak -> the back falling toward the hips. Added on top of steps 1-3 (so HEAD_FOLLOW's head slope, read off the neck
# before this step, does not tilt with the dip) and BEFORE the user's Skeleton Editor lifts (spineHeight, on top).
#
# A height offset per joint: HUMP_HEIGHT up at joint HUMP_JOINT, NECK_DIP down at joint NECK_DIP_JOINT (fractional joints
# interpolate), the head (joints up to HUMP_FRONT_JOINT) moved as one by -HEAD_DROP, 0 from HUMP_BACK_JOINT back (the hips,
# and the hip socket's pitch read off joints 17-18, unchanged); the joints from HUMP_KEEP_FROM to HUMP_BACK_JOINT keep
# their bend (the back there tilts as one piece). Between them the offset that bends the chain least, each joint's whole
# bend (steps 1-3 + this) weighted by (its section's depth / its segment) ^ HUMP_FOLD_WEIGHT - the deep chest's keel
# (27-34 cm under joints 12-15) and the neck's crest fold over on the inner side of a bend long before the thin neck does,
# so the turn goes where the body can take it. The joints it bends further get their bend limits raised to the new rest
# bend + BEND_LIMIT_MARGIN (below, as for the user's edits: else the running chain would straighten it). Scale 1 metres
# (x4 in the game). 0 / 0 / 0 = the profile of steps 1-3. (HUMP_BACK_JOINT 17 raised joints 15-16 so far that the fall to
# the fixed hips needed segments steeper than vertical - the layout folded and the standing tail collapsed; _check_steep warns.)
#
# OFF BY DEFAULT (HUMP_HEIGHT = NECK_DIP = 0: the asset is exactly steps 1-3) until the body's skin can take it. Measured
# 2026-10-30 (the harness, inverted body triangles; scale 1, the user's lifts on): the Wingwalker's body is BOUND STRAIGHT
# (FingerWing sets WingSpec.groundTallStance, so CreatureRestPose straightens the bind spine at the hips' height,
# WingedMeshBuilder.StraightenBind) and its standing curve is pure two-bone skinning - the inner side of a bend folds over
# at ~18-20 deg at the neck's crest (joints 8-9, 15 cm high, ~9 cm joint spacing) and ~14-17 deg at the chest's keel (joints
# 12-14, 27-34 cm deep; joint 14 already at -13 deg from the user's lifts there). The asked-for S - HUMP_HEIGHT 0.10 at
# HUMP_JOINT 13, NECK_DIP 0.055 at NECK_DIP_JOINT 8.5, HUMP_FOLD_WEIGHT 0, HUMP_KEEP_FROM 16 (the defaults below with the
# two heights set): standing, the head's end (joint 6) 1.232 m -> the neck's low point 1.138 m at joint 9 -> the hump's top
# 1.211 m at joints 12-13 (7.3 cm over the low point; was the ramp 1.134 / 1.108) -> the back; rest bends <= 28 deg, smooth
# - folds 47-55 body triangles at spawn (joints 9, 12-14, some fully over). Every hump of 4 cm or more folds joint 14 the
# same way. The fold-weighted solve (HUMP_FOLD_WEIGHT 2, HUMP_KEEP_FROM 14) is clean at spawn only up to 0.05 / 0.04 at
# joints 12 / 8.5 (4.7 cm drop in front of the hump) and puts a 30 deg corner at joint 11 (the editor's drag round trips
# then miss by 2-115 mm, and walking still folds the neck's crest). With the spine bound AT its stance (an experiment:
# CreatureSpecies.restAtSpacing forced on for a SectionSpine body) the asked-for S is clean at spawn; walking still folds
# 9-54 triangles at the shoulders (joints 13-14) - so: bind the SectionSpine at its stance (an opt-in like
# FlowBody.restAtStance) and keep the shoulder joints' limits tight, THEN switch this on.
HUMP_HEIGHT = T('HUMP_HEIGHT', 0.0)
HUMP_JOINT = T('HUMP_JOINT', 13.0)
NECK_DIP = T('NECK_DIP', 0.0)
NECK_DIP_JOINT = T('NECK_DIP_JOINT', 8.5)
HUMP_FRONT_JOINT = int(T('HUMP_FRONT_JOINT', HEAD_JOINTS - 1))
HUMP_BACK_JOINT = int(T('HUMP_BACK_JOINT', HIND_JOINT - 2))
HUMP_KEEP_FROM = int(T('HUMP_KEEP_FROM', HIND_JOINT - 2))
HEAD_DROP = T('HEAD_DROP', 0.0)
HUMP_FOLD_WEIGHT = T('HUMP_FOLD_WEIGHT', 0.0)


def _solve(a, b):
    """x with a x = b (dense, partial pivoting; a small system)."""
    n = len(b)
    m = [list(map(float, row)) + [float(v)] for row, v in zip(a, b)]
    for c in range(n):
        p = max(range(c, n), key=lambda r: abs(m[r][c]))
        m[c], m[p] = m[p], m[c]
        for r in range(n):
            if r != c and m[r][c]:
                f = m[r][c] / m[c][c]
                m[r] = [x - f * y for x, y in zip(m[r], m[c])]
    return [m[r][n] / m[r][r] for r in range(n)]


def _hump_offsets(seg, c, m):
    """Step 4 on the heights c of steps 1-3 (the measurement m: its sections): per joint, the height added (0 from
    HUMP_BACK_JOINT back; the head ahead of HUMP_FRONT_JOINT moves with it)."""
    n = len(seg) + 1
    out = [0.0] * n
    if not HUMP_HEIGHT and not NECK_DIP and not HEAD_DROP:
        return out
    free = list(range(HUMP_FRONT_JOINT, HUMP_BACK_JOINT))
    ix = {j: k for k, j in enumerate(free)}
    f = len(free)

    def off(j):             # joint j's offset, as a row over the free offsets (the head rides joint HUMP_FRONT_JOINT)
        r = [0.0] * f
        j = max(j, HUMP_FRONT_JOINT)
        if j in ix:
            r[ix[j]] = 1.0
        return r

    def bend(j):            # joint j's added slope change (its bend, radians for small angles)
        a, b, c = off(j + 1), off(j), off(j - 1)
        return [x / seg[j] - y * (1.0 / seg[j] + 1.0 / seg[j - 1]) + z / seg[j - 1] for x, y, z in zip(a, b, c)]

    def at_joint(jf):       # a fractional joint's offset
        k = int(math.floor(jf))
        return [(1.0 - (jf - k)) * x + (jf - k) * y for x, y in zip(off(k), off(k + 1))]
    def weight(j):         # the joint's section depth over its segments: how soon its inner side folds over
        row, cy = m['sectionRadii'][j], m['sectionCentreY'][j]
        return (max(cy + row[0], row[-1] - cy) / min(seg[j - 1], seg[j])) ** HUMP_FOLD_WEIGHT

    def bend0(j):           # the bend steps 1-3 left there
        return (c[j + 1] - c[j]) / seg[j] - (c[j] - c[j - 1]) / seg[j - 1]
    keep = range(max(HUMP_KEEP_FROM, HUMP_FRONT_JOINT + 1), HUMP_BACK_JOINT)
    js = [j for j in range(max(1, HUMP_FRONT_JOINT), min(n - 1, HUMP_BACK_JOINT + 1)) if j not in keep]
    rows = [[weight(j) * v for v in bend(j)] for j in js]
    rhs = [-weight(j) * bend0(j) for j in js]      # the whole bend (steps 1-3 + this) is what folds
    cons = [(off(HUMP_FRONT_JOINT), -HEAD_DROP), (at_joint(NECK_DIP_JOINT), -NECK_DIP)]
    if HUMP_JOINT < HUMP_BACK_JOINT:
        cons.append((at_joint(HUMP_JOINT), HUMP_HEIGHT))
    cons += [(bend(j), 0.0) for j in keep]
    # minimise |rows x - rhs|^2 subject to cons: the KKT system [2 R'R  C'; C  0] [x; l] = [2 R'rhs; d]
    kkt = [[2.0 * sum(r[i] * r[k] for r in rows) for k in range(f)] + [q[0][i] for q in cons] for i in range(f)]
    kkt += [q[0] + [0.0] * len(cons) for q in cons]
    x = _solve(kkt, [2.0 * sum(r[i] * y for r, y in zip(rows, rhs)) for i in range(f)] + [q[1] for q in cons])
    for j in range(n):
        out[j] = sum(a * b for a, b in zip(off(j), x)) if j < HUMP_BACK_JOINT else 0.0
    return out


def _check_steep(c, seg, what):
    """A segment rising more than 0.95 of its length lays out (nearly) vertical and folds the chain: say so."""
    for k in range(len(seg)):
        if abs(c[k] - c[k + 1]) > 0.95 * seg[k]:
            print('WARNING: %s: segment %d-%d rises %.3f m over %.3f m: nearly vertical, the chain folds there'
                  % (what, k, k + 1, abs(c[k] - c[k + 1]), seg[k]))


def _standing_heights(m, shaped=True):
    """Steps 1-4 on the measurement m: per joint, its standing height (before the user's spineHeight nudges); shaped=False:
    steps 1-3 only (without the hump and the neck's S)."""
    c = [a + d for a, d in zip(m['clearance'], _profile_offsets(m, PROFILE_SIGMA, PROFILE_JUMP, PROFILE_SETTLE))]
    for j in range(N):      # 2. the front crouch
        c[j] -= FRONT_CROUCH * min(1.0, max(0.0, (HIND_JOINT - j) / float(HIND_JOINT - ARM_JOINT))) + BODY_DROP
        c[j] -= HIP_DROP * _smooth((j - ARM_JOINT) / float(HIND_JOINT - ARM_JOINT))
    seg = m['segmentLengths']
    keep = HEAD_JOINTS + HEAD_BLEND_JOINTS      # 3. the head: the joints from keep back keep the model's heights
    head_slope = _head_line_slope(c, seg)
    for k in range(keep - 1, -1, -1):           # segment k: joint k -> k + 1
        hw = 1.0 if k < HEAD_JOINTS else _smooth(1.0 - (k - HEAD_JOINTS + 1) / float(HEAD_BLEND_JOINTS + 1))
        model_slope = (c[k] - c[k + 1]) / seg[k]
        c[k] = c[k + 1] + (hw * head_slope + (1.0 - hw) * model_slope) * seg[k]
    if shaped:      # 4. the hump and the neck's S
        c = [a + d for a, d in zip(c, _hump_offsets(seg, c, m))]
    return [r5(x) for x in c]


CLEARANCE = _standing_heights(M)
# (the user's skeleton-editor height overrides, when there are any, go on CLEARANCE from here on)
# The same body WITHOUT the user's spine edits (spine / spineHeight overrides): what the limbs' derived values read - the
# hip socket's pitch (HIND_SOCKET_PITCH) and the gait's reach pull-in (_reachable). A leg is carried in its attach joint's
# frame, so with these frozen a spine edit carries the legs along with their shape (socket offset in the joint's frame,
# lengths, pole, rest) instead of re-deriving them from the new heights (the user: "when i edit the spine the fin shape
# gets fucked, and same with the legs" - lifting the hips 6 cm pulled the hind foot's rest 10 cm in and, without a socket
# override, turned the socket 4 cm in the hip's frame)
CLEARANCE_BASE = _standing_heights(_M_MEASURED)

# (The user: "can you make the tail ribbon thicker and larger? and not longer") the tail's sections scaled about their
# centres: TAIL_THICKNESS side to side (x), TAIL_SIZE the ribbon's height (y), fading in (smoothstep) from the hind joint
# + 1 to TAIL_FADE_END and whole from there to the tip, so the hips do not bulge. Joint count, segment lengths (the tail's
# length) unchanged. The half outline (radii at fixed angles from up to down) is scaled as points and resampled at the
# same angles, so the section stays symmetric
TAIL_THICKNESS = T('TAIL_THICKNESS', 1.6)
TAIL_SIZE = T('TAIL_SIZE', 1.3)
TAIL_FADE_END = int(T('TAIL_FADE_END', HIND_JOINT + 5))


def _scaled_section(row, sx, sy):
    n = len(row)
    ang = [math.pi * i / (n - 1) for i in range(n)]
    pts = [(sx * r * math.sin(t), sy * r * math.cos(t)) for r, t in zip(row, ang)]
    pa = [math.atan2(x, y) for x, y in pts]     # 0 = up .. pi = down; monotone for sx, sy > 0
    pr = [math.hypot(x, y) for x, y in pts]
    out = []
    for t in ang:
        k = 0
        while k < n - 2 and pa[k + 1] < t:
            k += 1
        f = 0.0 if pa[k + 1] == pa[k] else min(1.0, max(0.0, (t - pa[k]) / (pa[k + 1] - pa[k])))
        out.append(pr[k] + (pr[k + 1] - pr[k]) * f)
    return out


RADII = []
for _j, _row in enumerate(M['sectionRadii']):
    _w = _smooth((_j - HIND_JOINT - 1) / float(max(1, TAIL_FADE_END - HIND_JOINT - 1)))
    if _w > 0:
        _row = _scaled_section(_row, 1 + (TAIL_THICKNESS - 1) * _w, 1 + (TAIL_SIZE - 1) * _w)
    RADII.extend(r5(r) for r in _row)

# ================================================================ section ridges (a post-process of the half outlines)
# (The user: "the cross sections should be more angular with an edge going along the entire back, and one edge on each
# side of the neck going from the face all the way to the shoulders and extending a little further. Then there is a clear
# edge going from under the head and all the way on the underside of it to the tail, and the keel should be more
# apparent.") The final per-joint half outlines above (measured, symmetrized, smoothed - Fourier terms <= 6 round them
# all - then the tail's scaling) reshaped, every step on the half outline, so the sections stay exactly symmetric:
#  1. resampled from the measure's 17 angles (11.25 deg) to SECTION_ANGLES (monotone cubic over the mirrored outline, no
#     overshoot): the loft passes through each sample with smooth normals, so a one-sample crease rounds over about one
#     sample either side - at 6 deg it reads as an edge, at 11.25 as a bulge;
#  2. faceted: blended by FACET toward the polygon through its corners (dorsal 0, NECK_EDGE_DEG, FACET_LOWER_DEG, ventral
#     180; only where the outline bulges past a chord - a pinched tail stays pinched), then scaled to keep the section's
#     area (the body keeps its bulk; the corners stand out a little), by at most FACET_MAX_GROW;
#  3. creased: triangular radius bumps RIDGE_WIDTH samples wide at the ridge angles (sharp at the sample, flat flanks),
#     each capped at RIDGE_MAX_FRAC of the section's mean radius (the snout, the thin tail never get spikes): the dorsal
#     edge on every joint, the neck edges from the face to past the shoulders, the ventral edge from under the head to
#     the tail tip, and the chest keel between the arms (a wide V the ventral edge runs along). Under the fin (joints
#     11-15) the dorsal edge runs into the fin web's root; under the throat skin (joints 6-11) the ventral edge into the
#     pouch web's root.
SECTION_ANGLES = int(T('SECTION_ANGLES', 31))   # half-outline samples, up to down: 31 = 6 deg (SectionSpine: 5..32)
FACET = T('FACET', 0.6)                          # "more angular": 0 = the measured oval, 1 = straight faces between corners
FACET_LOWER_DEG = T('FACET_LOWER_DEG', 126)      # the facets' lower side corner (the upper one is NECK_EDGE_DEG)
FACET_MAX_GROW = T('FACET_MAX_GROW', 1.04)       # the area-keeping scale's limit (the tail ribbon's flats cut deep: its
                                                 # height, TAIL_SIZE, stays the user's within ~4 % + its edges)
RIDGE_WIDTH = T('RIDGE_WIDTH', 1.5)              # every crease's half-width, in samples (1.5: the neighbours at 1/3)
RIDGE_MAX_FRAC = T('RIDGE_MAX_FRAC', 0.2)        # each bump at most this x the section's mean radius
EDGE_END_FADE = int(T('EDGE_END_FADE', 2))       # the edges fade over this many joints at the snout and the tail tip
# "an edge going along the entire back": 2 cm at scale 1 (the trunk's ~0.2 m sections: 10 %), head to tail tip
DORSAL_EDGE_HEIGHT = T('DORSAL_EDGE_HEIGHT', 0.02)
# "one edge on each side of the neck going from the face all the way to the shoulders and extending a little further":
# at the neck's widest angle (the measured neck sections are widest at 56-68 deg from up; 66 = a 6 deg sample), from
# joint NECK_EDGE_START (the face, behind the snout) to the arm joint, fading out over NECK_EDGE_PAST_ARM joints past it
NECK_EDGE_DEG = T('NECK_EDGE_DEG', 66)
NECK_EDGE_HEIGHT = T('NECK_EDGE_HEIGHT', 0.012)
NECK_EDGE_START = int(T('NECK_EDGE_START', 2))
NECK_EDGE_PAST_ARM = int(T('NECK_EDGE_PAST_ARM', 2))
# "a clear edge going from under the head and all the way on the underside of it to the tail"
VENTRAL_EDGE_HEIGHT = T('VENTRAL_EDGE_HEIGHT', 0.02)
VENTRAL_EDGE_START = int(T('VENTRAL_EDGE_START', 2))
# "the keel should be more apparent": the chest's ventral V deepened by KEEL_HEIGHT, KEEL_WIDTH_DEG wide, whole from the
# joint before the arms' to KEEL_PAST_ARM behind them, fading over KEEL_FADE joints either side (the ventral edge on it)
KEEL_HEIGHT = T('KEEL_HEIGHT', 0.035)
KEEL_WIDTH_DEG = T('KEEL_WIDTH_DEG', 40)
KEEL_PAST_ARM = int(T('KEEL_PAST_ARM', 2))
KEEL_FADE = int(T('KEEL_FADE', 2))
# the edges run into the fin's and the throat skin's roots: on a joint carrying their free points the dorsal (fin) or the
# ventral + keel (pouch) bumps are lowered to keep the section's top / bottom RIDGE_WEB_CLEAR inside those points (the
# webs grow out of the edge, never swallowed by it)
RIDGE_WEB_CLEAR = T('RIDGE_WEB_CLEAR', 0.01)


# (the user: "make the entire skin flap go 2 joints more forwards ... don't make it longer, the start and end joint
# connection 2 joints further forwards on the spine") applied AFTER the overrides: every point's spine joint (so the chain's
# two attach joints too) moves by this many joints, negative = toward the head, each point keeping its offset in its new
# joint's frame; the offsets along the axis are then scaled about the first point so the flap's length (the polyline of its
# points in the y / arc plane) stays what it was. 0 = off.
POUCH_JOINT_SHIFT = T('POUCH_JOINT_SHIFT', -2)


def _shifted_pouch(points, shift):
    if not shift:
        return [(j, tuple(o)) for j, o in points]
    n, arcs = M['joints'], WingwalkerOverrides.joint_arcs(M)
    if min(j for j, _ in points) + shift < 0 or max(j for j, _ in points) + shift > n - 1:
        raise ValueError('POUCH_JOINT_SHIFT %d pushes the pouch off the spine (joints %d..%d of 0..%d)' % (
            shift, min(j for j, _ in points), max(j for j, _ in points), n - 1))

    def length(pts):        # the polyline of (arc, y) of the points
        p = [(arcs[j] - o[2], o[1]) for j, o in pts]
        return sum(math.hypot(a[0] - b[0], a[1] - b[1]) for a, b in zip(p, p[1:]))
    want = length([(j, tuple(o)) for j, o in points])
    moved = [(j + shift, tuple(o)) for j, o in points]
    a0 = arcs[moved[0][0]] - moved[0][1][2]

    def scaled(k):          # arc positions scaled by k about the first point, back into offsets in each joint's frame
        return [(j, (o[0], o[1], r5(arcs[j] - (a0 + k * (arcs[j] - o[2] - a0))))) for j, o in moved]
    lo, hi = 0.5, 2.0
    for _ in range(60):
        mid = (lo + hi) / 2
        lo, hi = (mid, hi) if length(scaled(mid)) < want else (lo, mid)
    out = scaled((lo + hi) / 2)
    print('pouch shifted %d joints: joints %d..%d -> %d..%d, length %.4f -> %.4f (axial scale %.4f, was %.4f unscaled)' % (
        shift, points[0][0], points[-1][0], out[0][0], out[-1][0], want, length(out), (lo + hi) / 2, length(moved)))
    return out


# the two chains' FINAL rest points (the asset's restPoints): the measured points (with the user's older-style overrides,
# WingwalkerOverrides.apply), the pouch's shift and rescale, then the user's final-terms overrides laid on them
# (WingwalkerOverrides.place: each such point rides its own joint at its offset in that joint's frame, so a spine edit
# carries the drawn shape along). The ridges' web room below and the AttachedChain parts both use these.
_ARCS = WingwalkerOverrides.joint_arcs(M)
FIN_POINTS = WingwalkerOverrides.place('fin', [(j, tuple(o)) for j, o in M['fin']['points']], _OV, _ARCS)
POUCH_POINTS = WingwalkerOverrides.place('pouch', _shifted_pouch(M['pouch']['points'], POUCH_JOINT_SHIFT), _OV, _ARCS)


# (2026-10-30, the user: "the fin has some mesh structure that sticks out. why? The mesh should be wrapped over the fin and
# blend into the body, not have a structure like that." and "a few places the mesh becomes very uneven") *_WRAP 1: the body's
# own skin is pulled up over the chain (AttachedChain.webWrap, SectionSpine.WrapChains) - one surface from the back up over
# the fin and down the other side - instead of the web's own slab: a wedge (the measured root widths) with flat flanks, a
# fillet skirt and flat end caps, whose fillets poked out through the back wherever the user's drawn points sit inside it
# (fin points 2-6 are 0.4-2 cm under the back's top). With a chain wrapped, the ridges are no longer lowered under it (its
# web room, RIDGE_WEB_CLEAR): the crest grows out of the edge itself, and the edges no longer step off and on where the
# room began (the dorsal edge 2.6 -> 0.6 cm at joint 11, the ventral edge + keel 3.5 -> 0.5 -> 6.3 cm at joints 10-12 -
# the pouch's room was still taken at its joints before POUCH_JOINT_SHIFT). WRAP_WIDTH_DEG: the crest's half width round
# the section; WRAP_FALLOFF: its flanks (1 - d / width) ^ this into the body (2 = curving in, a membrane under the skin).
# 0 = the web's slab as before.
FIN_WRAP = int(T('FIN_WRAP', 1))
POUCH_WRAP = int(T('POUCH_WRAP', 1))
KEEL_WRAP = int(T('KEEL_WRAP', 1))
WRAP_WIDTH_DEG = T('WRAP_WIDTH_DEG', 12)
WRAP_FALLOFF = T('WRAP_FALLOFF', 2)
# *_WRAP_FOLLOW: how far each crest follows its chain's bones (AttachedChain.webWrapFollow; 0 = skinned exactly as the loft
# under it, the drawn shape held as drawn). The fin and the keel bone are stiff (20 Hz, < 1 cm lag): skinned onto their
# chains their crests met the loft's skin along the flanks and the keel's broad low crest turned inside out in tight bends
# and in flight (5400 triangles). The throat skin would swing with 1, but its chain does not hold its drawn rest standing
# (joints 5 and 11 hang 2-3 cm off it at once, FinAndPouch_HoldTheirDrawnShapeStanding), and a crest on those bones showed
# that as a 3 cm notch in its edge (an 87 deg turn between two rings): 0 until the chain holds its rest - then 1 for the swing.
FIN_WRAP_FOLLOW = T('FIN_WRAP_FOLLOW', 0)
POUCH_WRAP_FOLLOW = T('POUCH_WRAP_FOLLOW', 0)
KEEL_WRAP_FOLLOW = T('KEEL_WRAP_FOLLOW', 0)


def _web_room(key, sign):
    """Per joint: how far (from the section centre, up for sign 1, down for -1) the outline may reach under the chain
    `key`'s free points (its ends are roots on the body), less RIDGE_WEB_CLEAR; inf where it has none (or the chain is
    wrapped: *_WRAP)."""
    room = [float('inf')] * N
    if (FIN_WRAP if key == 'fin' else POUCH_WRAP):
        return room
    # the final points; the pouch's at their joints BEFORE its shift, as this room has always been taken (the ridges the
    # user has looked at: at the shifted joints the ventral keel would come back 3.9 cm deeper under joint 11)
    pts = FIN_POINTS if key == 'fin' else [(j - POUCH_JOINT_SHIFT, o) for j, o in POUCH_POINTS]
    for j, o in pts[1:-1]:
        room[j] = min(room[j], sign * (o[1] - M['sectionCentreY'][j]) - RIDGE_WEB_CLEAR)
    return room


_FIN_ROOM, _POUCH_ROOM = _web_room('fin', 1), _web_room('pouch', -1)


def _resample_half(row, n):
    """The half outline `row` (radii at pi i / (len - 1) from up) at n angles: monotone cubic (Fritsch-Butland slopes)
    through the knots mirrored past both ends (the full outline's symmetry), so no overshoot and zero slope at 0 / pi."""
    m = len(row)
    ext = [row[2], row[1]] + list(row) + [row[m - 2], row[m - 3]]     # knots -2 .. m + 1
    d = [ext[k + 1] - ext[k] for k in range(len(ext) - 1)]            # secants (unit spacing)
    sl = [0.0] * len(ext)
    for k in range(1, len(ext) - 1):
        a, b = d[k - 1], d[k]
        sl[k] = 0.0 if a * b <= 0 else 2 * a * b / (a + b)
    out = []
    for i in range(n):
        u = (m - 1) * i / float(n - 1)
        k = min(m - 2, int(u))
        f = u - k
        p0, p1, m0, m1 = ext[k + 2], ext[k + 3], sl[k + 2], sl[k + 3]
        h00, h10, h01, h11 = 2*f**3 - 3*f*f + 1, f**3 - 2*f*f + f, -2*f**3 + 3*f*f, f**3 - f*f
        out.append(h00 * p0 + h10 * m0 + h01 * p1 + h11 * m1)
    return out


def _chord_radius(t, ta, ra, tb, rb):
    """The radius at angle t (from up) of the straight line through the polar points (ta, ra), (tb, rb)."""
    pax, pay, pbx, pby = ra * math.sin(ta), ra * math.cos(ta), rb * math.sin(tb), rb * math.cos(tb)
    dx, dy = pbx - pax, pby - pay
    den = math.sin(t) * dy - math.cos(t) * dx
    return (pax * dy - pay * dx) / den if abs(den) > 1e-12 else float('inf')


def _ramp(j, start, fade):
    """0 before `start`, rising linearly over `fade` joints to 1 (1 at start + fade)."""
    return min(1.0, max(0.0, (j - start + 1) / float(fade + 1)))


def _ridged_section(row, j):
    n = len(row)
    step = math.pi / (n - 1)
    ang = [step * i for i in range(n)]
    snap = lambda deg: int(round(math.radians(deg) / step))
    ends = min(_ramp(j, 0, EDGE_END_FADE), _ramp(N - 1 - j, 0, EDGE_END_FADE))     # the snout's, the tail tip's fade
    # 2. facets: the polygon through the corners, where the outline bulges past it; the area kept
    corners = sorted({0, snap(NECK_EDGE_DEG), snap(FACET_LOWER_DEG), n - 1})
    out = list(row)
    for a, b in zip(corners, corners[1:]):
        for i in range(a + 1, b):
            c = _chord_radius(ang[i], ang[a], row[a], ang[b], row[b])
            out[i] = row[i] + FACET * ends * (min(row[i], c) - row[i])
    wt = [0.5 if i in (0, n - 1) else 1.0 for i in range(n)]
    area0 = sum(w * r * r for w, r in zip(wt, row))
    area1 = sum(w * r * r for w, r in zip(wt, out))
    out = [r * min(math.sqrt(area0 / area1), FACET_MAX_GROW) for r in out]
    # 3. creases
    mean = sum(w * r for w, r in zip(wt, row)) / sum(wt)
    cap = RIDGE_MAX_FRAC * mean

    def crease(i0, h, half_width):
        h = min(h, cap)
        for i in range(n):
            out[i] += h * max(0.0, 1.0 - abs(i - i0) / half_width)

    crease(0, max(0.0, min(DORSAL_EDGE_HEIGHT * ends, cap, _FIN_ROOM[j] - out[0])), RIDGE_WIDTH)
    neck = min(_ramp(j, NECK_EDGE_START, 1), _ramp(ARM_JOINT + NECK_EDGE_PAST_ARM - j, 0, NECK_EDGE_PAST_ARM))
    if neck > 0:
        crease(snap(NECK_EDGE_DEG), NECK_EDGE_HEIGHT * neck, RIDGE_WIDTH)
    hv = min(VENTRAL_EDGE_HEIGHT * min(ends, _ramp(j, VENTRAL_EDGE_START, 1)), cap)
    keel = min(_ramp(j, ARM_JOINT - 1 - KEEL_FADE, KEEL_FADE), _ramp(ARM_JOINT + KEEL_PAST_ARM + KEEL_FADE - j, 0, KEEL_FADE))
    hk = KEEL_HEIGHT * keel
    room = min(_POUCH_ROOM[j], _KEEL_ROOM[j]) - out[n - 1]
    if hv + hk > room:      # under the throat skin (or a keel bone drawn into the chest): both lowered alike
        f = max(0.0, room) / (hv + hk)
        hv, hk = hv * f, hk * f
    crease(n - 1, hv, RIDGE_WIDTH)
    if hk > 0:
        h = hk
        for i in range(n):
            out[i] += h * max(0.0, 1.0 - (n - 1 - i) * step / math.radians(KEEL_WIDTH_DEG))
    return out


# (2026-10-30, the user: "a few places the mesh becomes very uneven") the sections smoothed ALONG the body, after the user's
# skeleton edits (moved joints re-sample the measured sections) and the tail's scaling, before the resampling, the facets
# and the ridges: wherever a radius's second derivative along the arc, |r''| (1/m), exceeds SECTION_SMOOTH_MAX_CURV, the
# outline is filled out there until it no longer does (_smooth_along: radii only ever raised - a hollow filled toward the
# line through its neighbours, a corner rounded by raising the joints beside it - so nothing gets thinner and the deep chest
# keeps its depth) - a bounded smoothing that rounds a knee and leaves everything gentler untouched. The worst knee was the chest's front: the ventral
# radius rose 0.72 m per metre from joint 12 to 13 and then 0.02 (|r''| 6.5 /m; the loft's monotone cubic kept the corner,
# a box-like edge where the deep keeled chest begins under the neck). The two joints at each end are left as they are (the
# head cap's 0.6 x end rule, the tail tip). 0 = off (the sections as measured).
SECTION_SMOOTH_MAX_CURV = T('SECTION_SMOOTH_MAX_CURV', 3.0)


def _smooth_along(radii, a, lim, iters=600, rate=0.5):
    """The per-joint half outlines `radii` (flat, `a` per joint) with every |r''| along the arc (joint_arcs) eased to <= lim,
    keeping the bulk: the joint moves toward the line through its two neighbours by 2/3 of what is too much and each
    neighbour 1/3 of that the other way (the outline's sum along the body unchanged), so a corner is rounded partly by
    lowering it and partly by filling out beside it. The two joints at each end are never moved (next to them the joint
    takes it all)."""
    if not lim > 0:
        return list(radii)
    arcs = WingwalkerOverrides.joint_arcs(M)
    r = [list(radii[j * a:(j + 1) * a]) for j in range(N)]
    free = lambda jj: 2 <= jj <= N - 3
    for _ in range(iters):
        moved = 0.0
        dr = [[0.0] * a for _ in range(N)]
        for j in range(2, N - 2):
            h0, h1 = arcs[j] - arcs[j - 1], arcs[j + 1] - arcs[j]
            for i in range(a):
                lin = (h0 * r[j + 1][i] + h1 * r[j - 1][i]) / (h0 + h1)     # the line through the neighbours, at joint j
                gap = lin - r[j][i]
                slack = 0.5 * lim * h0 * h1                                 # |r''| = lim  <=>  |gap| = slack
                if abs(gap) <= slack:
                    continue
                e = rate * math.copysign(abs(gap) - slack, gap)
                if free(j - 1) and free(j + 1):     # the joint 2/3, each neighbour 1/3 back: the sum kept, the gap closed by e
                    dj = e / 1.5
                    dr[j][i] += dj
                    dr[j - 1][i] -= 0.5 * dj
                    dr[j + 1][i] -= 0.5 * dj
                else:
                    dr[j][i] += e
                moved = max(moved, abs(e))
        for j in range(N):
            for i in range(a):
                r[j][i] += dr[j][i]
        if moved < 1e-6:
            break
    return [x for row in r for x in row]


_A0 = A
A = SECTION_ANGLES
_RADII_SCALED = _smooth_along(RADII, _A0, SECTION_SMOOTH_MAX_CURV)
_KEEL_ROOM = [float('inf')] * N     # (the keel bone's points are laid on these sections, below)


def _ridged_all():
    # (SECTION_SMOOTH_MAX_CURV, again on the finished outlines: the ridges' linear fades on and off - the keel arriving at
    # its full depth at joint 12 on top of the chest's rise, |r''| 4.7 /m - eased the same way; a ridge running at a steady
    # height along the body has no curvature along it and is untouched)
    rows = [r for _j in range(N) for r in _ridged_section(_resample_half(_RADII_SCALED[_j * _A0:(_j + 1) * _A0], A), _j)]
    return [r5(r) for r in _smooth_along(rows, A, SECTION_SMOOTH_MAX_CURV)]


RADII = _ridged_all()

# ================================================================ the keel bone (a ventral AttachedChain + web, the fin's twin)
# (2026-10-30, the user: "the keel totally disappeared, and was made into pointy skin under his belly, please fix this, maybe
# we should have a keel bone?" - then, on the current build: "keel actually doesn't look bad now") a keel bone: a two-ended
# AttachedChain on the ventral midline under the chest, with a web skin like the back fin's, editable in the Skeleton Editor
# ("keel" in Wingwalker.overrides.json, the fin's / pouch's format: {"joint", "height", "along"}). Its default points lie on
# the section keel's V (the look the user liked, KEEL_* above, unchanged) and stand KEEL_BONE_DEPTH proud of it at their
# deepest (KEEL_BONE_PEAK of the way along: the prow ahead, like a sternum), 0 at both ends (they sit on the body). It runs from
# KEEL_BONE_FROM joints to KEEL_BONE_TO (arm joint relative), never starting nearer than KEEL_POUCH_GAP behind the throat
# skin's last point (the pouch hangs from the throat / neck, the keel runs behind it under the chest: they never meet).
# Stiff like the fin (KEEL_HZ / KEEL_DAMP), no gravity (the drawn shape is the rest). A point the user drags up into the chest
# lowers the section's ventral edge + V there to KEEL_WEB_CLEAR inside it (as the pouch does), so the bone always shows.
KEEL_BONE = int(T('KEEL_BONE', 1))
KEEL_BONE_FROM = T('KEEL_BONE_FROM', -2.0)     # joints from the arm joint (fractional: along the arc)
KEEL_BONE_TO = T('KEEL_BONE_TO', 3.0)
KEEL_POUCH_GAP = T('KEEL_POUCH_GAP', 0.04)
KEEL_BONE_POINTS = int(T('KEEL_BONE_POINTS', 9))
KEEL_BONE_DEPTH = T('KEEL_BONE_DEPTH', 0.015)
KEEL_BONE_PEAK = T('KEEL_BONE_PEAK', 0.35)
KEEL_WEB_CLEAR = T('KEEL_WEB_CLEAR', 0.0)
KEEL_WIDTH_MIN = T('KEEL_WIDTH_MIN', 0.04)          # the web's root width at the ends (m) ...
KEEL_WIDTH_PER_DEPTH = T('KEEL_WIDTH_PER_DEPTH', 2.5)   # ... + this x the point's depth (the measure's gable rule)
KEEL_HZ, KEEL_DAMP = T('KEEL_HZ', 20), T('KEEL_DAMP', 250)
KEEL_THICKNESS = T('KEEL_THICKNESS', 0.012)
KEEL_MIN_HANG = T('KEEL_MIN_HANG', 0.5)
KEEL_MAX_SWING = T('KEEL_MAX_SWING', 20)


def _arc_at_joint(jf):
    """The arc of fractional joint jf (linear between joints)."""
    j0 = max(0, min(N - 2, int(math.floor(jf))))
    return _ARCS[j0] + (jf - j0) * (_ARCS[j0 + 1] - _ARCS[j0])


def _keel_points(radii):
    """The keel bone's default rest points [(joint, (0, y, z))] on the ventral midline: KEEL_BONE_POINTS evenly along the arc,
    each on its nearest spine joint, KEEL_BONE_DEPTH x a prow-ahead bump below the sections' bottom (centre - radius at 180
    deg, linear between joints), and the root widths."""
    pouch_end = max(_ARCS[j] - o[2] for j, o in POUCH_POINTS)
    a0 = max(_arc_at_joint(ARM_JOINT + KEEL_BONE_FROM), pouch_end + KEEL_POUCH_GAP)
    a1 = _arc_at_joint(ARM_JOINT + KEEL_BONE_TO)
    if a1 <= a0 + 0.05:
        raise ValueError('KEEL_BONE: %.3f .. %.3f m of arc leaves no room behind the throat skin' % (a0, a1))
    bottom = [M['sectionCentreY'][j] - radii[j * A + A - 1] for j in range(N)]
    pts, widths = [], []
    for i in range(KEEL_BONE_POINTS):
        u = i / float(KEEL_BONE_POINTS - 1)
        a = a0 + u * (a1 - a0)
        k = max(0, min(N - 2, next((q for q in range(N - 1) if _ARCS[q + 1] >= a), N - 2)))
        f = (a - _ARCS[k]) / (_ARCS[k + 1] - _ARCS[k])
        # (KEEL_WRAP: on the loft's own curve between the joints - its monotone cubic along the arc - not the chord: with
        # the keel drawn by the body's skin a point the chord put 1-2 cm inside the rounded chest raised a tooth behind it)
        surf = WingwalkerOverrides.interp(_ARCS, bottom, a) if KEEL_WRAP else bottom[k] + f * (bottom[k + 1] - bottom[k])
        bump = math.sin(0.5 * math.pi * u / KEEL_BONE_PEAK) if u < KEEL_BONE_PEAK else             math.cos(0.5 * math.pi * (u - KEEL_BONE_PEAK) / (1.0 - KEEL_BONE_PEAK))
        depth = KEEL_BONE_DEPTH * max(0.0, bump) if 0 < i < KEEL_BONE_POINTS - 1 else 0.0
        j = k if f < 0.5 else k + 1
        pts.append((j, (0.0, r5(surf - depth), r5(_ARCS[j] - a))))
        widths.append(r5(KEEL_WIDTH_MIN + KEEL_WIDTH_PER_DEPTH * depth))
    return pts, widths


if KEEL_BONE:
    _KEEL_DEFAULT, KEEL_WIDTHS = _keel_points(RADII)
    KEEL_POINTS = WingwalkerOverrides.place('keel', _KEEL_DEFAULT, _OV, _ARCS)
    for _j, _o in ([] if KEEL_WRAP else KEEL_POINTS[1:-1]):
        _KEEL_ROOM[_j] = min(_KEEL_ROOM[_j], -(_o[1] - M['sectionCentreY'][_j]) - KEEL_WEB_CLEAR)
    if any(_KEEL_ROOM[_j] < RADII[_j * A + A - 1] - 1e-9 for _j in range(N)):
        RADII = _ridged_all()     # a drawn point inside the chest: the ventral edge + V lowered under it

sp = K.Species('Wingwalker', scale=SCALE)

# the Skeleton Editor's up / down nudges (spineHeight), added to the finished profile (after every profile step: the
# smoothing, the crouch, the head - none of them can erase what the user shaped)
_CLEARANCE_UNEDITED = CLEARANCE
CLEARANCE = WingwalkerOverrides.lift(CLEARANCE, _OV)
_check_steep(CLEARANCE, M['segmentLengths'], 'the spine (step 4 + the editor lifts)')
# ... and the bend limits made to hold it: a joint the edits bent past its limit gets the edited rest bend + BEND_LIMIT_MARGIN
# (else the running chain would straighten the user's hump); unedited joints keep theirs (WingwalkerOverrides.fit_bend_limits)
BEND_LIMIT_MARGIN = T('BEND_LIMIT_MARGIN', WingwalkerOverrides.BEND_MARGIN)
# (step 4, the hump and the neck's S, gets the same first: the joints it bends further than steps 1-3 hold its rest bend +
# margin; then the user's edits on top of that, raising only the joints they bend further than the shaped body - so an edit
# never lowers a limit: test_wingwalker_hump.py)
_PROFILE_LIMITS = WingwalkerOverrides.fit_bend_limits(M['segmentLengths'], _standing_heights(M, shaped=False), _CLEARANCE_UNEDITED,
                                                      M['bendLimitDeg'], BEND_LIMIT_MARGIN)
BEND_LIMITS = WingwalkerOverrides.fit_bend_limits(M['segmentLengths'], _CLEARANCE_UNEDITED, CLEARANCE, _PROFILE_LIMITS, BEND_LIMIT_MARGIN)
# (2026-10-30) SPINE_REST_AT_STANCE 1: the body is bound as it stands (SectionSpine.restAtStance) - the loft drawn in the
# side profile (the neck's rise, the user's lifts, the tail's droop) instead of built straight and bent into it by the
# skinning, whose ~9 cm joint spacing folded the inside of a 15-20 deg rest bend (the crest at joints 8-9, the chest's
# keel at 12-14). With the user's skeleton edits it also holds the standing tail (it stood 2 cm under its clearances) and
# the gait's strides. 0 = the straight bind (as before)
SPINE_REST_AT_STANCE = T('SPINE_REST_AT_STANCE', 1)
# (2026-10-30) SPINE_BEND_SAFE 1: the loft survives the hump's and the neck's strong rest bends (SectionSpine.bendSafeLoft):
# rings square to the centre line (a joint's on its bisector), the inside of a bend eased so consecutive rings never cross
# (keeping SPINE_BEND_KEEP of the half spacing to the mid-plane - room for the walk to bend further), each joint's bend
# skinned centred on it. 0 = the loft as before
SPINE_BEND_SAFE = T('SPINE_BEND_SAFE', 1)
SPINE_BEND_KEEP = T('SPINE_BEND_KEEP', 0.35)
SPINE_BEND_SPREAD = T('SPINE_BEND_SPREAD', 1.0)
# (2026-10-30) SPINE_SIDE_LIMITS 1: the walking chain's sideways bend limits (SectionSpine.sideLimitDeg, _side_limits) - the
# fits above raise a joint's limit to hold the hump's and the edits' rest PITCH (the air chain and the body wave bend in 3D),
# but the walking chain's cone acts sideways only, where a raised limit let the 30 cm wide chest bend 25-37 deg at joints
# 13-15 in a tight turn and fold its sides (the user's lifts: 18000 inverted body triangles in 12 s of walking). Each joint
# keeps what its half width takes, at least the measured limit. 0 = the sideways limit is the bend limit (as before)
SPINE_SIDE_LIMITS = T('SPINE_SIDE_LIMITS', 1)
SPINE_SIDE_SHARE = T('SPINE_SIDE_SHARE', 0.35)   # the sideways bend a joint keeps: this x its shorter segment / its half width (rad)
def _side_limits():
    """Per joint the walking chain's sideways limit: the bend limit (raised by the fits for the rest pitch), but no more
    than the sideways bend a two-bone skin over the joint's shorter segment takes at the section's half width without
    folding (SPINE_SIDE_SHARE x segment / half width, radians: the walk also pitches the joint), and never under the measured limit."""
    seg = M['segmentLengths']
    out = []
    for j in range(N):
        row = RADII[j * A:(j + 1) * A]
        hw = max(r * math.sin(math.pi * i / (A - 1)) for i, r in enumerate(row))
        s = min(seg[max(0, j - 1)], seg[min(j, len(seg) - 1)])
        fold = math.degrees(SPINE_SIDE_SHARE * s / max(1e-6, hw))
        # (from the joint before the hips back the bend limit: the haunch swings the thigh with the hips' sideways bend -
        # held 3 deg tighter at joint 17 the long thigh dug 10 cm into the body walking, Hips_ThighGrowsOutOfTheBody)
        out.append(r5(BEND_LIMITS[j] if j >= HIND_JOINT - 1 else min(BEND_LIMITS[j], max(M['bendLimitDeg'][j], fold))))
    return out


sp.add_part('SectionSpine', {
    'id': 'body', 'at': at(), 'mirror': 0,
    'jointCount': N, 'spacing': r5(sum(M['segmentLengths']) / len(M['segmentLengths'])),
    'segmentLengths': [r5(x) for x in M['segmentLengths']],
    'clearance': CLEARANCE,
    'bendLimitDeg': [r5(x) for x in BEND_LIMITS],
    'rigidHeadJoints': M['rigidHeadJoints'],
    'restAtStance': int(SPINE_REST_AT_STANCE),
    'bendSafeLoft': int(SPINE_BEND_SAFE), 'bendKeep': r5(SPINE_BEND_KEEP), 'bendSpread': r5(SPINE_BEND_SPREAD),
    'sideLimitDeg': _side_limits() if SPINE_SIDE_LIMITS else [],
    'headCapLength': M['headCapLength'], 'tailTipLength': M['tailTipLength'],
    'sectionAngles': A, 'sectionRadii': RADII,
    'sectionCentreY': [r5(x) for x in M['sectionCentreY']],
})


def _reach_share(sock, rest, reach, joint, lift, clearance=None):
    """How much of its reach the limb spans from the socket to the rest raised by `lift`, in the gait's flat reference
    (below), on `clearance` (default: the body as built, the user's spine edits included)."""
    dy = -(clearance or CLEARANCE)[joint] + lift - sock[1]
    return math.sqrt((rest[0] - sock[0]) ** 2 + dy * dy + (rest[2] - sock[2]) ** 2) / reach


def _reachable(sock, rest, reach, joint, lift, share):
    """A foot's gait rest pulled in toward its socket (along the ground) until the limb - from the socket to the rest
    raised by `lift` (the held-up wrist, the hock) - spans at most `share` of its reach. The gait's own flat reference
    (CreatureLegs.StrideLimitedSpeed): the socket offset unrotated, the rest at -clearance + lift in the attach frame.
    On CLEARANCE_BASE (the body before the user's spine edits: a spine edit never moves a foot). Only the TUNED rests are
    pulled in: a rest the user put with the Skeleton Editor is used as it is (pulling it moved the arm to another pose after
    every drag - the user: "the arms snap to new positions"); past the share the preview carries a warning instead."""
    dy = -CLEARANCE_BASE[joint] + lift - sock[1]
    for _ in range(80):
        dx, dz = rest[0] - sock[0], rest[2] - sock[2]
        if math.sqrt(dx * dx + dy * dy + dz * dz) <= share * reach:
            break
        rest = (sock[0] + dx * 0.97, 0.0, sock[2] + dz * 0.97)
    return tuple(r5(x) for x in rest)


# ================================================================ the wing arms (walked on) - Leg2Bone
# The arm: the socket on the shoulder girdle (moved forward, fix 1), the upper arm and the longer forearm (forearm 1.2 x
# the upper arm, both lengthened x ARM_SCALE, fix 3), the planted club's rest out and well ahead (fix 2). ARM_POLE keeps the elbow back and
# a little out, so the forearm's line - and the folded fingers on it - stays outside the body (task 3: an elbow at the
# midline crosses the fingers over the back). The rest
# is kept within ARM_GAIT_REACH of the reach (never past the gait's 91 % stretch trigger: the arms would re-step
# standing - tiptoeing).
# (Final fix, the user in the lab: "make the elbows go back a bit more") the pole (0.6, -0.15, 0.35) -> (0.2, -0.2, -0.6):
# the elbow behind the shoulder -> wrist line, below the shoulder and a little out (never flips sides), so the forearm runs
# from the wrist up and back through the elbow and the folded fingers carry straight on along it past the shoulder, like
# the model's blades. The old pole sprawled the elbow out to x ~0.57 and ahead of the line. Probe (scale 1, levelled
# arm-joint frame, standing): shoulder (0.154, 0.025, -0.029), elbow (0.328, -0.407, -0.288), wrist (0.359, -0.798, 0.217);
# folded finger tips |x| 0.23 .. 0.52 on each side through the walk, 0.25 .. 0.8 above the arm joint
# (The user, 2026-10-29: "the elbow is way too much in front, i was talking about slightly more forward, not that much!")
# a small step only: the pole (0.2, -0.2, -0.6) -> (0.2, -0.2, -0.3). The pole only turns the elbow about the shoulder ->
# wrist line, and from straight back it can only come forward by swinging out, so the step is kept small. Arm lengths,
# ARM_REST and CLUB_OUTWARD unchanged (no resize needed: shorter bones would bring the elbow in toward the line but cost
# the strides). Probe (scale 1, arm-joint frame, standing; with the shoulder socket out on the side, below): elbow
# (0.482, -0.353, -0.306) - was (0.406, -0.368, -0.335) with the old pole, (0.337, -0.364, -0.325) with the old pole and
# socket; wrist (0.362, -0.822, 0.112); folded finger tips still rise up and back along the forearm's line (FOLD_DIR
# unchanged): y 0.08 .. 0.75, z -0.60 .. -1.29, |x| 0.50 .. 0.59
ARM_POLE = T('ARM_POLE', (0.2, -0.2, -0.3))
# the Skeleton Editor's limb handles (Wingwalker.overrides.json "arm" / "hind", WingwalkerOverrides.limb) replace the
# tuned values below field by field (pole, socket, lengths, rest, club height); a missing field = the tuned value
_ARM_OV, _HIND_OV = WingwalkerOverrides.limb(_OV, 'arm'), WingwalkerOverrides.limb(_OV, 'hind')
ARM_POLE_TUNED = ARM_POLE
ARM_POLE = tuple(r5(x) for x in _ARM_OV.get('pole', ARM_POLE))
# out, up, forward from the arm joint: the measured out / up, forward +0.10 (fix 1: was the model's -0.238 off joint 14),
# then (final fix, the user: "put the shoulders a little back") +0.10 -> -0.02, still under the shoulders' bulk.
# (The user, 2026-10-29: "the shoulders are placed inside the mesh, so when the arm moves i can see it gliding through the
# mesh, we should have actual shoulders where the arms are attached") out 0.154 (the model's joint, 4.2 cm inside the
# section, so the upper-arm tube ran up to 12 cm deep through the flank walking) -> 0.25: the socket 5.5 cm outside the
# side's surface at its height (the section reaches x 0.195 there), the upper arm's tube clear of the flank outside the
# shoulder ball (at worst 1.6 cm into it walking; at 0.23: 3.4 cm) and the SHOULDER ball (below) round its root, sunk 2 cm
# into the body. Height and forward unchanged
# (2026-10-30, FRONT_CROUCH 0.05 -> 0: the shoulders stand 5 cm higher, the arms at 97 % of their reach, barely stepping)
# the socket ARM_SOCKET_DROP lower on the chest's side than the measured 0.0324 (0.0124: still 3 cm over the side's widest
# line, the shoulder ball on the flank) - with ARM_SCALE 1.30 -> 1.34 below the arm gets back its standing bend and stride
# room. Measured (scale 1, one seed, Strides_HaveRoom, arm 0 / 1, hind 2 / 3): crouch 0 alone 0.96 / 1.04 / 0.99 / 0.72;
# drop 0.02 + scale 1.34: 0.98 / 1.05 / 1.03 / 1.02 with Gait, Wander, Walk_CommitsToItsPlants passing. Neighbours (drop
# 0 / 0.03 / 0.05, scale 1.33 / 1.35 / 1.36 / 1.37 / 1.40): a hind stride at 0.73, or Gait sliding a hind foot 1-12 mm
# in the weave, or (1.40) Walk re-steps and the shoulder rim slides - the walk is chaotic around here, one seed each
ARM_SOCKET_DROP = T('ARM_SOCKET_DROP', 0.02)
ARM_SOCKET = T('ARM_SOCKET', (0.25, r5(_ARM['socket'][1] - ARM_SOCKET_DROP), -0.02))
# (step 4, the hump: the arm joint stands higher - 10 cm with the asked-for 10 cm hump there, 0 while it is off)
# ARM_SOCKET_UNDER_HUMP 1 = the socket keeps its height above the ground - it sits on the chest's side under the hump (where
# a hump sits: over the shoulder blades), so the arm keeps its reach, rest and strides; 0 = it rides up with the hump (the
# arm then stands at 90 % of its reach with a 10 cm hump and the gait pulls its rest in 0.1 m). Not applied to a
# socket put with the Skeleton Editor (below)
ARM_SOCKET_UNDER_HUMP = T('ARM_SOCKET_UNDER_HUMP', 1.0)
ARM_SOCKET = (ARM_SOCKET[0], r5(ARM_SOCKET[1] - ARM_SOCKET_UNDER_HUMP * (CLEARANCE_BASE[ARM_JOINT]
              - _standing_heights(_M_MEASURED, shaped=False)[ARM_JOINT])),
              ARM_SOCKET[2])
ARM_SOCKET = tuple(r5(x) for x in _ARM_OV.get('socket', ARM_SOCKET))     # (the editor's override)
# the shoulder (FingerWing.shoulderRadius: the user's "actual shoulders"): a round shoulder ball SHOULDER_RADIUS about the
# socket (the upper arm's pivot), its rim pressed onto the body SHOULDER_SINK inside the section and skinned like the body's
# loft there (it rides the body, never moves against it), and on the arm a flared collar SHOULDER_COLLAR at the pivot
# (inside the ball) tapering onto the upper-arm tube: the arm turns about the ball's centre, so the collar leaves the ball
# through the same circle in every pose - a ball and socket you can see, nothing sliding through the body. (A skin blended
# from the spine to the upper arm across the ball folded over: the arm turns ~100 deg from its bind walking.) Radius 0.075
# with the socket 5.5 cm out: the ball meets the body in a 5 cm-radius rim (at 0.065 a 3.4 cm neck); the rim stays within
# ~1 mm of its spot on the drawn body walking (CreatureWingwalkerTests.Shoulders_ArmRootStaysOnTheBody)
SHOULDER_RADIUS = T('SHOULDER_RADIUS', 0.075)
SHOULDER_SINK = T('SHOULDER_SINK', 0.005)
# (2026-10-30, the user: "let the shoulders also smooth into the mesh so that it looks organic") SHOULDER_BLEND 0 -> 0.07:
# the ball's cap stops above the body and a skirt runs down and 7 cm out along the body's surface, landing on it tangentially
# (FingerWing.shoulderBlend, BodySkirt) - a swelling of the chest around the socket instead of a ball on it; the collar
# SHOULDER_COLLAR 0.055 -> 0.07, so the upper arm flares out of the swelling
SHOULDER_COLLAR = T('SHOULDER_COLLAR', 0.07)
SHOULDER_BLEND = T('SHOULDER_BLEND', 0.07)
# (Fix 3, the user: "make the arms a bit longer also so that this is possible" - overrides the model's total arm length)
# both bones x ARM_SCALE (the forearm stays 1.2 x the upper arm): 0.410 / 0.492 -> 0.533 / 0.639 (reach 0.902 -> 1.173),
# enough to plant the club well ahead (fix 2) at the model's own shoulder height with stride room.
# (2026-10-30, no front crouch) 1.3 -> 1.34 (0.549 / 0.659, reach 1.208): 3 % longer, the forearm still 1.2 x the upper
# arm, the pole (elbow placement) unchanged; with ARM_SOCKET_DROP above
ARM_SCALE = T('ARM_SCALE', 1.34)
ARM_UPPER = T('ARM_UPPER', r5(_ARM['upper'] * ARM_SCALE))
ARM_FOREARM = T('ARM_FOREARM', r5(_ARM['fore'] * ARM_SCALE))
ARM_UPPER, ARM_FOREARM = r5(_ARM_OV.get('upper', ARM_UPPER)), r5(_ARM_OV.get('forearm', ARM_FOREARM))   # (the editor's)
# the planted club from the arm joint (out, -, forward; y unused). (Fix 2, the user: "the wingarms now go almost straight
# down, but they should meet the ground more forwards, so the arms extend forwards") 0.40 ahead of the joint, 0.30 ahead of
# the socket, so the arm reaches forward-down; out 0.476 -> 0.40 (the model's wide stance cost the walk its room).
# (Final fix) forward 0.40 -> 0.28 with the socket's move back: the club stays 0.30 ahead of the socket. At 0.40 (0.42 ahead
# of the socket) with the shorter club the rest sat at 0.82 of the reach and the arm strides fell to 0.46 / 0.38 m
ARM_REST = T('ARM_REST', (0.50, 0.0, 0.28))
if 'rest' in _ARM_OV:       # (the editor's override: the contact's out, forward)
    ARM_REST = (r5(_ARM_OV['rest'][0]), 0.0, r5(_ARM_OV['rest'][1]))
# (the user: push the club out to the side, the forearm staying put) the club's contact is this far further out than the wrist's
# rest (0.40 + 0.10 = the contact ARM_REST x 0.50); FingerWing.clubOutward moves the wrist back inward by it
CLUB_OUTWARD = T('CLUB_OUTWARD', 0.10)
ARM_GAIT_REACH = T('ARM_GAIT_REACH', 0.9)
# the wrist above the club's contact (FingerWing.clubHeight). (Final fix, the user: "make the bone under the forearm
# smaller") the measured 0.243 -> 0.16 (0.66 x); the arm's rest stays at 0.78 of the reach (cap ARM_GAIT_REACH 0.9)
CLUB_HEIGHT = T('CLUB_HEIGHT', 0.16)
CLUB_HEIGHT = r5(_ARM_OV.get('clubHeight', CLUB_HEIGHT))   # (the editor's override)
CLUB_LEAN = T('CLUB_LEAN', r5(_ARM['clubLeanDeg']))        # deg: the wrist back toward the shoulder (FingerWing.clubLeanDeg)
# (the editor's club handle: the contact dragged with the wrist held sets the club's angle - its lean back toward the
# shoulder and its contact's step out to the side)
CLUB_LEAN = r5(_ARM_OV.get('clubLean', CLUB_LEAN))
CLUB_OUTWARD = r5(_ARM_OV.get('clubOutward', CLUB_OUTWARD))
ARM_REST_REACHED = (tuple(ARM_REST) if 'rest' in _ARM_OV
                    else _reachable(ARM_SOCKET, ARM_REST, ARM_UPPER + ARM_FOREARM, ARM_JOINT, CLUB_HEIGHT, ARM_GAIT_REACH))
ARM_REACH_SHARE = r5(_reach_share(ARM_SOCKET, ARM_REST_REACHED, ARM_UPPER + ARM_FOREARM, ARM_JOINT, CLUB_HEIGHT))
if ARM_REACH_SHARE > ARM_GAIT_REACH:
    print('WARNING: the wing arm stands at %.0f %% of its reach (the gait keeps the tuned rest within %.0f %%): it may re-step '
          'standing' % (100 * ARM_REACH_SHARE, 100 * ARM_GAIT_REACH))

_ARM_PART = {
    'id': 'arm', 'at': at(ARM_JOINT, ARM_SOCKET), 'mirror': 0,
    'role': 0, 'gaitGroup': -1,
    'restOffset': K.V(*ARM_REST_REACHED),
    # the step (Vesper's arm; with Walk.clockStride the clock sets the timing and the stride)
    'stepThreshold': T('ARM_STEP_THRESHOLD', 0.32), 'stepDuration': T('ARM_STEP_DURATION', 0.45),
    'stepLift': T('ARM_STEP_LIFT', 0.1), 'overshoot': T('ARM_OVERSHOOT', 0.08),
    'footLength': 0, 'toeCount': 0,
    # (The long strides) the swing limit toward the tail 0 (the kit's 55) -> 70 and the elbow's range 0 (35) -> 45: over a 1 m
    # stride the planted club ends its stance with the upper arm 55 deg back (a forced lift out of turn at 55) and lands
    # with the elbow ~39 deg off its rest bend
    'forwardSwingLimitDeg': 0, 'backSwingLimitDeg': T('ARM_BACK_SWING', 70), 'kneeRangeDeg': T('ARM_KNEE_RANGE', 45),
    'kneeFlexDeg': 0,
    'upperLength': ARM_UPPER, 'lowerLength': ARM_FOREARM,
    'upperRadius': T('ARM_UPPER_RADIUS', 0.04), 'lowerRadius': T('ARM_LOWER_RADIUS', 0.03),
    'pole': K.V(*ARM_POLE),
    'strutReach': T('ARM_STRUT', 0.98),
    'kneeBlend': 0,
    'ankleHeight': 0, 'clawLength': 0, 'clawCurveDeg': 0, 'toeWeb': 0, 'digitigrade': 0, 'thighMass': 0, 'scutes': 0,
    'spurLength': 0,
}
for _sd, _tag in SIDES:
    sp.add_part('Leg2Bone', dict(_ARM_PART, id='arm.' + _tag, at=at(ARM_JOINT, ARM_SOCKET, _sd)))

# ================================================================ the hind legs (digitigrade) - DrakeLeg
# The measured leg: the hip socket, thigh, shin and the raised hock (the metatarsus), the foot's rest. The joint limits,
# lean, roll and pole are Vesper's (its dragon legs; the same animal) but for the back swing limit (below). The gait's limb
# ends on the hock (walkOnHock); the rest is pulled in to HIND_GAIT_REACH of the reach (the model's foot rests 0.39 behind
# the hip joint, at full stretch).
HIND_SOCKET = T('HIND_SOCKET', tuple(r5(x) for x in _HIND['socket']))
# (The user: "make the strides waaay longer ... its steps are currently way too short"; strides 0.58-0.60 m -> ~1 m at
# scale 1, CreatureWingwalkerTests.Strides_HaveRoom) the measured socket is an offset in the model's LEVEL frame, but the
# sim carries it in the hip joint's frame, which stands pitched HIND_SOCKET_PITCH nose-up (the trunk's slope at joint 18,
# standing: 27.5 deg). Unrotated, that put the hip socket 0.054 m higher than the model has it (0.651 vs 0.597 above the
# ground) and cost the hind stance its reach fore and aft. The offset is rotated back by that pitch, so the socket stands
# where the model's is: (0.12389, -0.12336, 0.08688) -> (0.12389, -0.14954, 0.0201) (0.054 m lower, 0.067 m further back in
# the hip's frame; the body, its height and the leg lengths unchanged). 0 = the measured offset as it is.
# (2026-10-30, the model's profile restored) the pitch is now read off the standing heights, not typed: the segment
# from joint HIND_JOINT - 1 to HIND_JOINT (27.5 deg with the old 0.15 front crouch; the model's own slope there is
# ~40 deg, and a typed 27.5 left the socket 0.025 m higher than the model's, 0.622 m)
# (2026-10-30, the skeleton editor) on the body before the user's spine edits (CLEARANCE_BASE): bending the spine at the
# hips must not turn the socket in the hip's frame
# (asin of a clamped ratio: a rise longer than the segment once crashed the regeneration with a math domain error)
HIND_SOCKET_PITCH = T('HIND_SOCKET_PITCH', round(math.degrees(math.asin(max(-1.0, min(1.0,
    (CLEARANCE_BASE[HIND_JOINT - 1] - CLEARANCE_BASE[HIND_JOINT]) / _M_MEASURED['segmentLengths'][HIND_JOINT - 1])))), 2))
if HIND_SOCKET_PITCH:
    _c, _s = math.cos(math.radians(HIND_SOCKET_PITCH)), math.sin(math.radians(HIND_SOCKET_PITCH))
    HIND_SOCKET = (HIND_SOCKET[0], r5(HIND_SOCKET[1] * _c - HIND_SOCKET[2] * _s), r5(HIND_SOCKET[1] * _s + HIND_SOCKET[2] * _c))
HIND_SOCKET = tuple(r5(x) for x in _HIND_OV.get('socket', HIND_SOCKET))  # (the editor's override: the final, pitched one)
# (Final fix, the user: "make the hind legs way more angular. the current shape is wrong") a digitigrade zig-zag: the knee
# forward, the hock back, the metatarsus forward-down to toes AHEAD of the hock (it ran back-down with the shin, a hock of
# 160 deg). The total kept at the model's 0.817 with length moved from the metatarsus to the thigh and shin (measured
# 0.253 / 0.310 / 0.254 -> 0.27 / 0.33 / 0.217: a shorter metatarsus bends the knee more at the same hip height), the
# foot planted under / ahead of the hip (rest z the measured -0.386, pulled in to -0.155 -> +0.12), the standing slant
# HIND_HOCK_LEAN 15 -> 40 and the push-off roll HIND_HOCK_ROLL 45 -> 40 (below). Standing (probe, scale 1): knee 112 deg,
# hock 99 deg; strides 0.605 / 0.588 m (were 0.460 / 0.457)
HIND_THIGH = T('HIND_THIGH', 0.27)
HIND_SHIN = T('HIND_SHIN', 0.33)
HIND_HOCK = T('HIND_HOCK', 0.217)
HIND_THIGH, HIND_SHIN, HIND_HOCK = (r5(_HIND_OV.get(k, v)) for k, v in (('thigh', HIND_THIGH), ('shin', HIND_SHIN), ('hock', HIND_HOCK)))
# out: the measured 0.179 as the old pull-in left it (0.152). (The long strides) out 0.152 -> 0.18 (the measured 0.179): with
# the longer strides the trunk and the tail swung over a hind foot standing at 0.152 after a walk, and the trunk keep-out
# re-stepped it in the stand (Walk_CommitsToItsPlants: 2 steps in the stand's last second)
HIND_REST = T('HIND_REST', (0.18, 0.0, 0.12))
if 'rest' in _HIND_OV:      # (the editor's override)
    HIND_REST = (r5(_HIND_OV['rest'][0]), 0.0, r5(_HIND_OV['rest'][1]))
HIND_GAIT_REACH = T('HIND_GAIT_REACH', 0.75)
HIND_REST_REACHED = (tuple(HIND_REST) if 'rest' in _HIND_OV
                     else _reachable(HIND_SOCKET, HIND_REST, HIND_THIGH + HIND_SHIN, HIND_JOINT, HIND_HOCK, HIND_GAIT_REACH))
HIND_REACH_SHARE = r5(_reach_share(HIND_SOCKET, HIND_REST_REACHED, HIND_THIGH + HIND_SHIN, HIND_JOINT, HIND_HOCK))
if HIND_REACH_SHARE > HIND_GAIT_REACH:
    print('WARNING: the hind leg stands at %.0f %% of its reach (the gait keeps the tuned rest within %.0f %%): it may re-step '
          'standing' % (100 * HIND_REACH_SHARE, 100 * HIND_GAIT_REACH))

# (The user: "the legs aren't really connected to the body properly, and the legs are really thin") the leg's girth FROM THE
# MODEL (WingwalkerMeasure's mesh, plane cuts across each bone of its right hind leg, the leg-weighted triangles, the
# area-equivalent radius at scale 1): thigh 0.070 at the hip, 0.062 mid, ~0.054 into the knee; shin 0.054 under the knee,
# 0.042 mid, 0.040 at the hock; metatarsus 0.032 at the hock to 0.038 at the ball. (Was a 0.034 thigh and a 0.02 shin: half
# the model's.) DrakeLeg draws the thigh from haunch x upperRadius at the pivot tapering to the knee, the shin 0.78 x
# lowerRadius mid with a calf high at the back; the knee, hock and metatarsus radii set on their own (DrakeLeg.kneeRadius /
# hockRadius / metatarsusRadius) so the shin's mid girth does not swell them
HIND_THIGH_RADIUS = T('HIND_THIGH_RADIUS', 0.062)   # mid-thigh
HIND_HAUNCH = T('HIND_HAUNCH', 1.3)                 # the thigh's flared root at the pivot (inside the hip), x HIND_THIGH_RADIUS
HIND_SHIN_RADIUS = T('HIND_SHIN_RADIUS', 0.054)     # x 0.78 = the model's 0.042 mid-shin
HIND_KNEE_RADIUS = T('HIND_KNEE_RADIUS', 0.052)
HIND_HOCK_RADIUS = T('HIND_HOCK_RADIUS', 0.042)
HIND_METATARSUS_RADIUS = T('HIND_METATARSUS_RADIUS', 0.032)
# (the same request: "the legs aren't really connected to the body properly") the hip (DrakeLeg.hipRadius, the shoulders'
# pattern): a haunch HIP_RADIUS about the hip socket (the thigh's pivot) and HIP_STRETCH x that along the body, its rim
# pressed onto the body HIP_SINK inside the section and skinned like the body's loft there (it rides the body), the thigh
# rigid to its bone from its flared root inside it - the thigh turns inside the haunch through the whole stride (the back
# swing HIND_BACK_SWING 115 included) and the flight's tuck, never a thin tube poking out of (or sliding through) the body.
# (Before: a buried root blended from the spine to the thigh, which the ~110 deg back swing folded)
# (2026-10-30, the user: "the hind legs are placed at what looks like giant ass cheeks, make them smaller and make them read
# as hips and smooth those into the mesh as well") HIP_RADIUS 0.12 -> 0.09 and HIP_STRETCH 1.5 -> 1.7 (24 x 36 cm -> 18 x 31 cm),
# flattened against the flank by HIP_FLAT 0.45 (it stands 5 cm off the socket's normal, not 12: a haunch along the body side,
# DrakeLeg.hipFlat) and grown out of the body by a HIP_BLEND 5 cm skirt (DrakeLeg.hipBlend, BodySkirt); the thigh's flared
# root (HIND_HAUNCH x the thigh radius, 8 cm) now shows out of it - the thigh flaring out of the hip
HIP_RADIUS = T('HIP_RADIUS', 0.09)
HIP_SINK = T('HIP_SINK', 0.005)
HIP_STRETCH = T('HIP_STRETCH', 1.7)
HIP_FLAT = T('HIP_FLAT', 0.45)
HIP_BLEND = T('HIP_BLEND', 0.05)

_HIND_PART = {
    'id': 'hind', 'at': at(HIND_JOINT, HIND_SOCKET), 'mirror': 0,
    'role': 0, 'gaitGroup': -1,
    'restOffset': K.V(*HIND_REST_REACHED),
    'stepThreshold': T('HIND_STEP_THRESHOLD', 0.4), 'stepDuration': T('HIND_STEP_DURATION', 0.45),
    'stepLift': T('HIND_STEP_LIFT', 0.05), 'overshoot': T('HIND_OVERSHOOT', 0.2),
    'footLength': T('HIND_FOOT', 0.12), 'toeCount': 0,
    # the swing limit toward the tail: was the kit's 55 (Vesper's 90 let a planted hind foot slide 0.23 mm in the kit's
    # weave, CreatureKitTests.Gait, with the old straight leg). (Final fix) 55 -> 90 with the angular leg planted ahead of
    # the hip: at 55 / 80 its strides were 0.29 / 0.34 m; at 90 they are 0.6 and the kit's Gait weave passes. (The long
    # strides) 90 -> 115: the thigh swings ~110 deg back from its rest direction at the end of a 1 m stride's stance (90 forced
    # each hind foot up early, the throttle stopping the body); 120+ inverts the haunch's skin in the kit's MaxBend circle
    # (spine joint 18 with hind bone 50), and 112 / 118 gave hind strides 0.93 / 0.91 m (one seed)
    'forwardSwingLimitDeg': 0, 'backSwingLimitDeg': T('HIND_BACK_SWING', 115), 'kneeRangeDeg': T('HIND_KNEE_RANGE', 60),
    'kneeFlexDeg': 0,
    'upperLength': HIND_THIGH, 'lowerLength': HIND_SHIN,
    'upperRadius': HIND_THIGH_RADIUS, 'lowerRadius': HIND_SHIN_RADIUS,
    'kneeRadius': HIND_KNEE_RADIUS, 'hockRadius': HIND_HOCK_RADIUS, 'metatarsusRadius': HIND_METATARSUS_RADIUS,
    'hipRadius': HIP_RADIUS, 'hipSink': HIP_SINK, 'hipStretch': HIP_STRETCH, 'hipFlat': HIP_FLAT, 'hipBlend': HIP_BLEND,
    'pole': K.V(*T('HIND_POLE', (0.15, 0.1, 1.0))),
    'ankleHeight': HIND_HOCK,
    'walkOnHock': 1,
    'hockRollDeg': T('HIND_HOCK_ROLL', 40), 'hockLeanDeg': T('HIND_HOCK_LEAN', 40),
    'toes': 3, 'hallux': 1, 'talonLength': 0, 'talonCurveDeg': 110, 'haunch': HIND_HAUNCH,
}
if 'pole' in _HIND_OV:       # (the editor's override)
    _HIND_PART['pole'] = K.V(*(r5(x) for x in _HIND_OV['pole']))
for _sd, _tag in SIDES:
    sp.add_part('DrakeLeg', dict(_HIND_PART, id='hind.' + _tag, at=at(HIND_JOINT, HIND_SOCKET, _sd)))

# ================================================================ the wings: FingerWing on each arm
# The club (one rigid bone, the wrist held CLUB_HEIGHT over the contact, CLUB_LEAN back), the thumb claw at it, four
# fingers fingerLength long (the model's club-to-folded-blade-tip: the user's rule) folded along foldDir in the arm-point
# frame (the model's right arm, measured in FingerWing.FoldArmFrame; mirrored by side in the part). The flight's spec:
# FingerWing.DefaultSpec with Vesper's flight pose (the glide wrist, the flight reach and pole) for the same arm.
FINGER_LENGTH = T('FINGER_LENGTH', r5(_ARM['fingerLength']))
# (Final fix, the user's spec: the folded fingers run back up the forearm and carry STRAIGHT on past the elbow - one
# straight line) the forearm's own line, +Z in FoldArmFrame, 2.9 deg outward (x 0.05, mirrored by side in the part) so the
# two bundles keep clear of the back (tips |x| >= 0.23 m at scale 1; at x 0 the inner fingers came to 0.13). The measured
# blade direction was (-0.287, 0.448, 0.847): 32 deg off the forearm line
FOLD_DIR = T('FOLD_DIR', (0.05, 0.0, 1.0))
FOLD_FAN = T('FOLD_FAN', 0)   # was 2: no fan, the folded fingers run parallel (the user: the folded wings like a blade)
# (the user: "make the fingers so that the outside finger is the longest, then the next outside finger the next longest and
# so on") per finger x FINGER_LENGTH, finger 0 = the outer one (the leading edge in flight, the outermost folded; the
# FingerWing fold fan runs outer -> inner with the index) down to the innermost
FINGER_LENGTH_SCALE = T('FINGER_LENGTH_SCALE', (1.0, 0.85, 0.72, 0.6))
# (the user: "make the height it goes up to be lower the shorter the finger is, so the tips of the fingers get
# repositioned down") folded, the shortest finger's line turns this far down, the longest none, linear between
FOLD_DROP = T('FOLD_DROP', 0)   # was 20: off, the shorter fingers just end lower along parallel lines (the user)
FOLD_CURL = T('FOLD_CURL', 12)   # deg: the folded fingers curl this far in total toward the body (the user's request)
THUMB_LENGTH = T('THUMB_LENGTH', r5(_ARM['thumbLength']))
THUMB_RELAX_CURL = T('THUMB_RELAX_CURL', 150)
# (U2, FingerWing.heelLength) the heel: the club's foot part running straight back along the ground from the contact; the
# fingers root at its end. From the model's right (source) hand: its Hand + HandIndex1 vertices within 4 cm of the floor
# reach 0.118 back from the contact (toward the wrist, horizontally; 0.117 along -z; the left hand 0.122) - ~0.49 x the
# club (0.243). Measured once from the stance export (WingwalkerMeasure.load + measure_arm), not stored in its JSON.
HEEL_LENGTH = T('HEEL_LENGTH', 0.118)
# (the user: "let the fingers start out evenly spaced on the horizontal club bone", the folded wing like a blade) the finger
# roots spread over this x the heel's length, finger 0 at the rear end
FINGER_ROOT_SPREAD = T('FINGER_ROOT_SPREAD', 1.0)
WING_WRIST = T('WING_WRIST', (0.5, 0.04, 0.04))   # the glide pose's wrist from the arm's socket (the wing's restTip)
_SPEC = {
    'leg': 0,
    'restTip': K.V(*(r5(ARM_SOCKET[i] + WING_WRIST[i]) for i in range(3))),
    'comfortUp': T('WING_COMFORT_UP', 0.5), 'comfortDown': T('WING_COMFORT_DOWN', 0.6),
    'strokePlaneDeg': T('WING_STROKE_PLANE', 10), 'pronationDeg': T('WING_PRONATION', 18), 'overshootUp': 0.08,
    'upstrokeDuration': T('WING_UPSTROKE_DURATION', 0.3), 'upstrokeFold': T('WING_UPSTROKE_FOLD', 0.5),
    'foldReach': T('WING_FOLD_REACH', 0.3), 'beatGroup': 0,
    'flightReach': T('WING_FLIGHT_REACH', r5(0.56 / 0.64 * (ARM_UPPER + ARM_FOREARM))),
    'flightPole': K.V(*T('WING_FLIGHT_POLE', (0.15, 0, -1))), 'flightPoleFold': T('WING_FLIGHT_POLE_FOLD', 1),
    'flightPoleLead': T('WING_FLIGHT_POLE_LEAD', 0.6), 'flightPoleStroke': 1,
    'handInReach': 1,
    'fingerLengths': [FINGER_LENGTH] * 4, 'fingerSpreadDeg': [20, 42, 64, 86], 'fingerFoldDeg': [160, 162.5, 165, 167.5],
    'fingerMinGapDeg': 2, 'fingerFoldGapDeg': 3.5,
    'groundLiftDeg': 68, 'groundTallStance': 1, 'flankPatches': 6, 'groundWristLift': 0, 'thumbPlant': 0,
    'fanRearRollsWithFan': 1, 'groundFlankRise': 0.6,
    'groundHandHeight': CLUB_HEIGHT, 'groundHandLeanDeg': CLUB_LEAN,
    'fingerRadius': 0.014, 'thumbLength': THUMB_LENGTH,
    'membraneRearJoint': ARM_JOINT + 2, 'membraneFrontJoint': ARM_JOINT - 2,
    'trailingRib': 0.5, 'membraneInset': 0.8,
    'area': T('WING_AREA', 3),
    'scallop': 0, 'scallopByChord': 0, 'membraneBillow': 0, 'membraneDetail': 0, 'fingerKnuckles': 0,
    'wristKnuckle': 0, 'armMuscle': 0, 'forearmTwin': 0, 'thumbRadius': 0,
    'landingFlare': 0,   # (only a DigitWing draws the landing flare)
}
for _sd, _tag in SIDES:
    sp.add_part('FingerWing', {
        'id': 'wing.' + _tag, 'at': at(ARM_JOINT, (0, 0, 0), _sd), 'mirror': 0, 'arm': 'arm.' + _tag, 'spec': dict(_SPEC),
        'fingerCount': 4, 'fingerSegments': 4, 'fingerLength': FINGER_LENGTH,
        'fingerLengthScale': list(FINGER_LENGTH_SCALE), 'foldDir': K.V(*FOLD_DIR),
        'foldFanDeg': FOLD_FAN, 'foldDropDeg': FOLD_DROP, 'foldCurlDeg': FOLD_CURL, 'clubHeight': CLUB_HEIGHT, 'clubLeanDeg': CLUB_LEAN, 'clubOutward': CLUB_OUTWARD,
        'thumbLength': THUMB_LENGTH, 'thumbSegments': 2, 'thumbRelaxCurlDeg': THUMB_RELAX_CURL, 'thumbRaise': 0,
        'heelLength': HEEL_LENGTH, 'fingerRootSpread': FINGER_ROOT_SPREAD,
        'shoulderRadius': SHOULDER_RADIUS, 'shoulderSink': SHOULDER_SINK, 'shoulderCollarRadius': SHOULDER_COLLAR,
        'shoulderBlend': SHOULDER_BLEND,
    })

# ================================================================ the eyes; the hind feet's toes
sp.add_part('Eyes', {'id': 'eyes', 'at': at(_EYE['joint'], tuple(r5(x) for x in _EYE['offset'])), 'mirror': 0,
                     'radius': _EYE['radius'], 'cluster': []})
TOE_LENGTH = T('TOE_LENGTH', r5(_HIND['toe']))     # (from the model: its toe bone)
TOE_RADIUS = T('TOE_RADIUS', 0.028)               # (Vesper's)
for _sd, _tag in SIDES:
    sp.add_part('DrakeToes', {'id': 'toes.' + _tag, 'at': at(HIND_JOINT, HIND_SOCKET, _sd), 'mirror': 0,
                              'segments': 2, 'toeRadius': TOE_RADIUS,
                              'toeLength': TOE_LENGTH, 'atLegEnd': 1, 'tipRatio': 0.45, 'knucklePad': 0.35,
                              # (the user: "parts of the legs and foots kind of lag behind while the leg goes forwards"; "the mesh
                              # isn't following the last parts of the skeleton") the metatarsus gets its own bone, hock -> leg's
                              # end: DrakeLeg's foot was rigid to the flat foot bone at the contact while the sim rolls the hock
                              # (HIND_HOCK_LEAN 40 + HIND_HOCK_ROLL 40), so the drawn metatarsus tore off the shin by up to 0.148 m
                              # (scale 1) at push-off
                              'metatarsusBone': 1,
                              # the toes root at the drawn leg's end (in the touchdown the gait's foot is not updated: they sat apart on the ground)
                              'rootAtFootBone': 1})

# ================================================================ the back fin and the throat's hanging skin (AttachedChain + web)
# Two midline protrusions as kit AttachedChains on the spine (they follow it: both ends on spine joints, the rest shape
# carried by those joints, a spring toward it, gravity, exact lengths, a bend cone), their joints placed FROM THE MODEL, not
# typed by hand: WingwalkerMeasure.py finds the fin's top edge (the dorsal outline rising above the smooth back, behind the
# shoulder blades) and the hanging skin's lower edge (the ventral outline below the smooth neck, from under the head back
# along the neck), lays evenly spaced chain joints along each on the midline, each as (nearest spine joint, offset in its
# frame) - its "fin" / "pouch" points - and measures the body's sections with those features clipped to the smooth body
# under them (so they are not doubled). The skin (AttachedChain.web): a thin web from each chain joint down/up to the body's
# section under it (WEB_ROOT_SINK inside), its free edge rounded over the thickness; skinned to the chain bones at the edge
# blended to the spine bones at the root; part body. The pouch is hanging skin with an edge (the user), not a round sack:
# the same web, hanging. Spring / damping / gravity / bend start from Vesper.py's hump (fin) and pouch.
_FIN, _POUCH = M['fin'], M['pouch']


def _measured_chain(cid, pts, widths, direction, hz, damp, air_stiff, air_damp, gravity, bend, thickness, collide=0,
                    min_hang=0, max_swing=0, fillet=0, wrap=0, follow=1):
    """A two-ended AttachedChain laid on measured rest points (its ends the first and the last; slack only satisfies the
    validation - the points rule the lengths and the shape), each joint's rest carried by its own spine joint
    (carryPerPoint: the web's root rides the same joints, so chain and root move together), with a web skin: a wedge from
    the measured root widths to `thickness` at the edge."""
    (j0, o0), (j1, o1) = pts[0], pts[-1]
    return {'id': cid, 'at': at(j0, tuple(o0)), 'mirror': 0,
            'endJoint': j1, 'endOffset': K.V(*o1), 'segments': len(pts) - 1, 'length': 0, 'slack': 0.1,
            'rootRadius': CHAIN_RADIUS, 'tipRadius': CHAIN_RADIUS, 'radii': [],
            'direction': K.V(*direction), 'curlDeg': 0, 'stiffnessHz': hz, 'damping': damp, 'gravity': gravity,
            'maxBendDeg': bend, 'collideRadius': collide, 'sweep': 0, 'carryOnChord': 0,
            'airStiffness': air_stiff, 'airDamping': air_damp,
            'restPoints': [{'joint': j, 'offset': K.V(*o)} for j, o in pts],
            'web': 1, 'webThickness': thickness, 'webRootSink': WEB_ROOT_SINK, 'carryPerPoint': 1,
            'webWidths': [r5(w) for w in widths], 'webMinHang': min_hang, 'webMaxSwingDeg': max_swing, 'webFillet': fillet,
            'webWrap': int(wrap), 'webWrapWidthDeg': WRAP_WIDTH_DEG, 'webWrapFalloff': WRAP_FALLOFF,
            'webWrapFollow': follow}


CHAIN_RADIUS = T('CHAIN_RADIUS', 0.02)       # the chain joints' radius (F3 circles, culling bounds)
WEB_ROOT_SINK = T('WEB_ROOT_SINK', 0.04)     # the web's root this far inside the body's section (a taller web takes more give)
# (the user: "the skin pouch and the fin doesn't have the same shape as the creature should have") the measure now takes
# the model's own shapes: the fin is the narrow gable-roofed ridge over the shoulders (4-9 cm above the smooth back, from
# the lower neck to its steep rear edge), the throat skin the narrow keel under the head and neck (to 13 cm), both wedges
# wide at the root (WingwalkerMeasure "widths"; x FIN_WIDTH_SCALE / POUCH_WIDTH_SCALE) thinning to the edge's thickness.
# The fin: a stiff bone, not carried on its chord (per point instead: its web's root rides the same joints): Vesper's hump
# values (8 Hz / 40, x 2.25 / x 4 in the air) lagged ~3 cm behind the body's sway and turned web triangles over (the kit's
# MaxBend); 20 Hz / 250, the same in the air, lags < 1 cm. The bend cones wide (80): a cone just over the measured edge's
# turns let the strict pass straighten it into the body.
FIN_HZ, FIN_DAMP = T('FIN_HZ', 20), T('FIN_DAMP', 250)
FIN_AIR_STIFF, FIN_AIR_DAMP = T('FIN_AIR_STIFF', 1), T('FIN_AIR_DAMP', 1)
FIN_GRAVITY, FIN_BEND = T('FIN_GRAVITY', 1), T('FIN_BEND', 80)
FIN_THICKNESS = T('FIN_THICKNESS', 0.012)
FIN_WIDTH_SCALE = T('FIN_WIDTH_SCALE', 1.0)
FIN_MIN_HANG = T('FIN_MIN_HANG', 0.5)
FIN_MAX_SWING = T('FIN_MAX_SWING', 20)
# (2026-10-30, the user: "let the fin and skin flap smooth into the mesh") each web's flanks turn down and out into the body's
# surface over a fillet this radius (AttachedChain.webFillet, BodySkirt): no seam or step where the web meets the loft
FIN_FILLET = T('FIN_FILLET', 0.04)
POUCH_FILLET = T('POUCH_FILLET', 0.03)
KEEL_FILLET = T('KEEL_FILLET', 0.03)
sp.add_part('AttachedChain', _measured_chain(
    'fin', FIN_POINTS, [w * FIN_WIDTH_SCALE for w in _FIN['widths']], (0, 1, 0), FIN_HZ,
    FIN_DAMP, FIN_AIR_STIFF, FIN_AIR_DAMP, FIN_GRAVITY, FIN_BEND, FIN_THICKNESS, min_hang=FIN_MIN_HANG,
    max_swing=FIN_MAX_SWING, fillet=FIN_FILLET, wrap=FIN_WRAP, follow=FIN_WRAP_FOLLOW))
# the hanging skin under the head and neck: it swings walking, held in flight. (The body wave, 6d43576: the neck now moves a
# beat behind the shoulders and the head bobs ~7 cm) Vesper's limp 0.8 Hz / 2 swung it far enough to fold its web through
# the neck (the kit's MaxBend): 2.5 Hz / 10 on the ground (x 3 / x 3 in the air), no free joint nearer its root than
# POUCH_MIN_HANG of its rest height (AttachedChain.webMinHang) and none swung more than POUCH_MAX_SWING deg off its rest
# direction about its root (webMaxSwingDeg: a sharp turn of the neck behind the head flung the first joints sideways past
# their neighbours and twisted the web over).
POUCH_HZ, POUCH_DAMP = T('POUCH_HZ', 2.5), T('POUCH_DAMP', 10)
POUCH_AIR_STIFF, POUCH_AIR_DAMP = T('POUCH_AIR_STIFF', 3), T('POUCH_AIR_DAMP', 3)
# POUCH_GRAVITY 1 -> 0 (the user, 2026-10-30: "the skin flap kind of loses its shape once the creature is built"): the
# rest points ARE the skin as it hangs (the measured / drawn shape). Against the 2.5 Hz spring (1.77 Hz Froude-scaled at
# scale 4) gravity sagged the free joints g / omega^2 = 4.7 cm at scale 1 (19 cm in game) under them, the deep middle most,
# the pinned ends not at all - another curve than the one drawn. A constant pull on a linear spring only offsets the
# rest, so without it the walking swing is the same motion about the drawn shape (std 11.6 -> 13.9 mm), held to < 2 mm
# standing. The fin (20 Hz) sags 0.7 mm: left as it was.
POUCH_GRAVITY, POUCH_BEND = T('POUCH_GRAVITY', 0), T('POUCH_BEND', 80)
POUCH_COLLIDE = T('POUCH_COLLIDE', 0.005)
POUCH_THICKNESS = T('POUCH_THICKNESS', 0.008)
POUCH_WIDTH_SCALE = T('POUCH_WIDTH_SCALE', 1.0)
POUCH_MIN_HANG = T('POUCH_MIN_HANG', 0.8)
POUCH_MAX_SWING = T('POUCH_MAX_SWING', 20)
sp.add_part('AttachedChain', _measured_chain(
    'pouch', POUCH_POINTS, [w * POUCH_WIDTH_SCALE for w in _POUCH['widths']], (0, -1, 0),
    POUCH_HZ, POUCH_DAMP, POUCH_AIR_STIFF, POUCH_AIR_DAMP, POUCH_GRAVITY, POUCH_BEND, POUCH_THICKNESS,
    collide=POUCH_COLLIDE, min_hang=POUCH_MIN_HANG, max_swing=POUCH_MAX_SWING, fillet=POUCH_FILLET, wrap=POUCH_WRAP, follow=POUCH_WRAP_FOLLOW))
# the keel bone (its points and keys: KEEL_BONE above, next to the sections it lies on)
if KEEL_BONE:
    sp.add_part('AttachedChain', _measured_chain(
        'keel', KEEL_POINTS, KEEL_WIDTHS, (0, -1, 0), KEEL_HZ, KEEL_DAMP, 1, 1, 0, FIN_BEND, KEEL_THICKNESS,
        min_hang=KEEL_MIN_HANG, max_swing=KEEL_MAX_SWING, fillet=KEEL_FILLET, wrap=KEEL_WRAP, follow=KEEL_WRAP_FOLLOW))

# ================================================================ modules (Vesper's walk, flight and launch)
# (The user: "can you make the strides waaay longer? The creature should take way longer steps"; then "it doesn't stretch much
# forwards ... the new spot for the step should be further ahead") the clocked gait's stride WALK_STRIDE 0.6 -> 1.05 m: the
# clock lands each foot half the stance (0.39 m) ahead of its rest instead of 0.225, and the body travels 1.05 m per gait
# cycle - fewer, longer steps; WALK_SPEED 0.55 -> 0.6 (walking straight the body averages 0.51 m/s, was 0.50: the stance is
# longer, the throttle brakes more); WALK_PUSH_SHIFT -0.04 -> -0.08: the hind (drive) stance a further 0.04 ahead, landing
# 0.41 ahead of the rest (the hinds' room is ahead of the hip, their back swing runs out behind it). With HIND_SOCKET_PITCH,
# HIND_REST, HIND_BACK_SWING, ARM_BACK_SWING, ARM_KNEE_RANGE above. Measured (scale 1, one seed, Strides_HaveRoom): arms
# 0.58 / 0.60 -> 1.00 / 0.97 m, hinds 0.60 / 0.59 -> 0.96 / 0.98 m. Clock strides 1.0 / 1.1 gave 0.89-0.96 / a throttled
# walk with a hind foot dragged in the kit's Gait weave
sp.add_module('Walk', {
    'speed': T('WALK_SPEED', 0.6),
    'turnRateDeg': T('WALK_TURN_RATE', 60), 'accel': T('WALK_ACCEL', 1.5), 'turnSlowdown': 0.5,
    # the clocked lateral-sequence four-beat walk (Vesper's motion pass): pattern Wave over 4 groups, tail to head
    'gaitSwayDeg': T('WALK_SWAY', 12), 'gaitRollDeg': T('WALK_ROLL', 3), 'subSteps': 2, 'pattern': 5, 'waveGroups': 4,
    'waveTailToHead': 1,
    'clockStride': T('WALK_STRIDE', 1.05), 'clockDuty': T('WALK_DUTY', 0.75),
    'pushSurge': T('WALK_PUSH_SURGE', 0.15), 'pushRise': T('WALK_PUSH_RISE', 0.02), 'pushShift': T('WALK_PUSH_SHIFT', -0.08),
    'pushShare': T('WALK_PUSH_SHARE', 0.35),
    # (the user: "it puts its legs and wingarms on the ground and lifts it back up, so it dont commit its movements") a
    # planted foot stays down for WALK_PLANT_COMMIT x the clock's stance (~0.4 s x sqrt s): its clock slot, an idle tidy-up
    # or a joint limit no longer lift it again (a stretch still does), and a stop the gait's throttle makes stays on the
    # clock. Without it, wandering: 13 of 105 plants lasted 0.17-0.29 s (< 40 % of a stance; arms and hind legs alike) -
    # a planted limb at its joint range in a turn stopped the body, the stop's tidy-up steps and the clock's next slots
    # then lifted feet that had just landed. With it 0-1 of ~95 (three seeds, 30 s). Not a value fault: the support
    # shift, the arm rest, the hind back swing (55 / 90 / 120) and every earlier version of this file show the same.
    'plantCommit': T('WALK_PLANT_COMMIT', 0.5),
    # the weight shift (the user, 2026-10-29): the body leans onto whichever wing arm is planted - it rolls toward that
    # shoulder and sinks onto it while the other arm is in the air, easing across when that one plants; the hips take a
    # smaller shift toward their planted hind foot. Follows the feet's actual contact (Walk.support*). Start clearly visible;
    # the user dials them down in the lab.
    'supportRollDeg': T('WALK_SUPPORT_ROLL', 30), 'supportSink': T('WALK_SUPPORT_SINK', 0.045),
    'supportHipShare': T('WALK_SUPPORT_HIP_SHARE', 0.6), 'supportTau': T('WALK_SUPPORT_TAU', 0.15),
    # (2026-10-30, the shuffle when it stops: Walk_CommitsToItsPlants counted 2 re-steps in the stand's last second) standing,
    # each idle tidy-up step's lift rolled the trunk the full WALK_SUPPORT_ROLL over the planted limbs, which moved their
    # rest points and put the trunk over a planted foot, so the next tidy-up followed - a shuffle that never settled (with the
    # roll off: three tidy-ups, then still). Walk.supportWalkOnly fades the roll and sink with the walking speed. 0 = off.
    'supportWalkOnly': int(T('WALK_SUPPORT_WALK_ONLY', 1)),
    # the reach sink (the user, 2026-10-30: "new rule, in order to get better reach, we can let the shoulder part of the
    # spine sink down a bit when an arm is lifted to make more room, that makes sense for an animal like this"; and his
    # standing rule: "it actually has quite good reach ... the new spot for the step should be further ahead" - the limbs
    # keep their lengths). While a wing arm swings it lands up to WALK_REACH_LEAD further ahead, and the shoulder girdle
    # lowers by what that landing needs to be within the arm's reach - eased in over the swing, at most WALK_REACH_SINK,
    # faded over WALK_REACH_SPREAD spine joints each way (short of the hips), its pitch bend within half of each joint's
    # bend limit (that caps it at a few cm today) - and rises again as the body travels over the new plant. (One seed:
    # spread 3 / 4 / 5 gave arm strides 0.98+0.94 / 0.97+0.74 / 0.71+0.96 m and a Gait hind slide of 0.4 / 10 / 3 mm.) The planted arm bends to carry it, but only while its upper arm and elbow stay 4 deg inside their limits: why
    # WALK_SUPPORT_SINK above 0.045 "broke the arm strides" - the extra sink (and the strut vault's drop for a far landing)
    # folded the planted arm's elbow back until its upper arm passed ARM_BACK_SWING mid-stance, the joint trigger lifted
    # it out of turn (0.6 m strides, a throttled walk). The same limit now holds the vault, and the landing is pulled in to
    # what the arm can carry (Walk.reachSink / reachLead / reachSinkSpread). WALK_REACH_SINK 0 = off.
    'reachSink': T('WALK_REACH_SINK', 0.08), 'reachLead': T('WALK_REACH_LEAD', 0.15),
    'reachSinkSpread': int(T('WALK_REACH_SPREAD', 3)),
    # (The user, 2026-10-30: "when the shoulders drop, it's only the shoulder spine joint, it doesn't make the rest of the
    # stuff drop for some reason, so it looks like its back is severely broken.") Every girdle drop - the strut vault, the
    # reach sink, the support sink - was faded over +-3 joints: a 13 cm shoulder drop dented the back 6 cm against the chord
    # through its neighbours two joints out (joint 13; the head and the hips stayed up). WALK_DROP_SPREAD fades them over
    # +-that many joints, right across the other girdle (the hips' own support sink stays local: the body wave carries it),
    # the neck and head following the shoulders' drop by at least 0.8
    # (Walk.dropSpread; the reach sink's spread and the hips' push-off rise then are this one). One seed, 10 s walk, worst
    # dent: 3 joints 8.7 cm, 10: 2.0, 12: 1.8, 14: 1.5, 16: 1.6 (the steep back between the girdles, joints 14-15, keeps the
    # most; test Walk_GirdleDrops_MoveTheTrunkWhole, bound 1.5 cm). 0 = the old +-3.
    'dropSpread': int(T('WALK_DROP_SPREAD', 14)),
    # (the hind halt drag) a planted hind foot at its stretch was dragged by the trunk's pose layers - the support roll, the
    # vault, the body wave - while the gait held the body for an arm in the air (CreatureKitTests.Gait weave, 0.4-3 mm a
    # tick). Walk.plantHold draws the hips (and the tail with them) back to the foot instead, up to 3 cm; 4 seeds: 130 slides of up to 3.9 mm -> 0. 0 = off.
    'plantHold': int(T('WALK_PLANT_HOLD', 1)),
    # the body wave (the user, 2026-10-29: "make every movement it does go through the body ... let the weight shift way
    # more ... make the head bob ... feel alive"; then "the spine could also be pushed to the side so that it feels like
    # the leg is kicking off ... give some momentum to everything"): springs at the girdles, the neck and the tail following
    # them a beat behind with an overshoot (Walk.follow*, BodyWave). WALK_SUPPORT_SHIFT slides the chest over the planted
    # club, WALK_HEAVE dips it as a limb takes the weight and lifts it at the push-off, WALK_KICK_PUSH shoves the trunk away
    # from each limb as it lifts (an impulse: it swings over, overshoots, settles). Strong by default; dial down in the lab.
    # How far they go (one seed, CreatureWingwalkerTests): WALK_SUPPORT_SHIFT 0.12 gives short arm plants
    # (Walk_CommitsToItsPlants), WALK_SUPPORT_ROLL 40 re-steps standing, WALK_HEAVE 0.08 cancels the one-arm sink (its lift
    # at the other arm's push-off; Walk_LeansOntoThePlantedArm); WALK_FOLLOW_DAMPING 0.4 swings the head 3.4x the shoulders
    # (floppy), 0.6+ barely past them. WALK_SUPPORT_SINK stays 0.045 (more broke the arm strides).
    'followHz': T('WALK_FOLLOW_HZ', 2.2), 'followDamping': T('WALK_FOLLOW_DAMPING', 0.5),
    'followHeadAim': T('WALK_HEAD_AIM', 0.7),
    'supportShift': T('WALK_SUPPORT_SHIFT', 0.10), 'supportHeave': T('WALK_HEAVE', 0.05),
    'kickPush': T('WALK_KICK_PUSH', 0.06),
    # the tail swing (the user, 2026-10-29: "let the creature wave the tail around while walking, now the tail is mostly
    # standing still and following the movement of the creature"): walking, the tail waves side to side once per gait cycle
    # on the gait clock, its base swinging against the hips' sway (a counterbalance), the wave reaching the tip
    # WALK_TAIL_LAG cycles later and growing toward it (WALK_TAIL_SWING m at the tip), the tip lifting WALK_TAIL_LIFT at each
    # swing's end; WALK_TAIL_JITTER wobbles amplitude and timing so it is not metronomic; faded in with the walking speed.
    # Standing, a slow sway (WALK_TAIL_IDLE m at WALK_TAIL_IDLE_HZ). A pose layer on the tail (Walk.tailSwing*, BodyWave):
    # exact segment lengths, within the bend limits, the path untouched. Strong by default; dial down in the lab.
    'tailSwing': T('WALK_TAIL_SWING', 0.35), 'tailSwingLag': T('WALK_TAIL_LAG', 0.3),
    'tailSwingLift': T('WALK_TAIL_LIFT', 0.06), 'tailSwingJitter': T('WALK_TAIL_JITTER', 0.25),
    'tailIdleSwing': T('WALK_TAIL_IDLE', 0.08), 'tailIdleHz': T('WALK_TAIL_IDLE_HZ', 0.25),
    'bob': {'amplitude': 0, 'hz': 0, 'damping': 0},
    'burst': {'factor': 0, 'every': 0, 'seconds': 0},
    'travel': 0, 'forwardFactor': 0,
})
sp.add_module('Fly', {
    'spec': {
        'cruiseSpeed': T('FLY_CRUISE_SPEED', 3), 'minSpeed': T('FLY_MIN_SPEED', 2), 'maxSpeed': T('FLY_MAX_SPEED', 6),
        'kGrip': 1, 'vGripMin': 2.2, 'kLift': T('FLY_K_LIFT', 0.1), 'kDrag': 0.01,
        'upstrokeArea': 0.15, 'featherDeg': 8.6,
        'climbGain': 0.6, 'climbDamping': 0.5, 'climbIntegral': 0.8, 'climbIntegralLimit': 0.3,
        'thrustGain': 0.5, 'demandFloor': 0.12, 'descendCutoff': -0.3, 'glideDemand': 0.14,
        'amplitudeMin': T('FLY_AMPLITUDE_MIN', 0.3),
        'strokeRateMin': T('FLY_STROKE_RATE_MIN', 1.5), 'strokeRateMax': 10,
        'glideRelax': 6,
        'maxBankDeg': T('FLY_MAX_BANK', 35), 'bankGain': 3, 'bankDamping': 0.5, 'maxAsymmetry': 0.4, 'rollGain': 0.7,
        'rollDamping': 4,
        'glideAlphaDeg': T('FLY_GLIDE_ALPHA', 6), 'flareAlphaDeg': T('FLY_FLARE_ALPHA', 45),
        'launchSpeed': T('FLY_LAUNCH_SPEED', 2.5), 'flareDistance': T('FLY_FLARE_DISTANCE', 1.6),
        'minAltitude': T('FLY_MIN_ALTITUDE', 1.2), 'cruiseAltitudeFrac': T('FLY_CRUISE_ALTITUDE', 0.6),
        'airUndulationDeg': 0, 'airUndulationHz': 0, 'tailSag': 0,
        'headStabilise': T('FLY_HEAD_STABILISE', 1.2), 'headStabiliseBounded': 1, 'trunkTurnBounded': 1,
        'airNeckStance': T('FLY_AIR_NECK_STANCE', 0.3),
        # (2026-10-30) the trunk behind the girdle flies in its standing profile (FlightSpec.airTrunkStance): the hump's
        # back (joints 14-16) trailing straight behind the shoulders bent 30-50 deg from the bind and folded its skin
        'airTrunkStance': T('FLY_AIR_TRUNK_STANCE', 1.0), 'airStanceNarrow': int(T('FLY_AIR_STANCE_NARROW', 1)),
        'launchNeckBySegment': int(T('FLY_LAUNCH_NECK_BY_SEGMENT', 1)),
        'launchHeadOnNeck': 1, 'touchdownAtStance': 1, 'launchTailBySegment': 1, 'touchdownFromHover': 1,
        'perchTubeOnApproach': 1, 'drapeOwnHeading': 1, 'perchFrontLevel': 1, 'drapeCapKeepsLength': 1,
        'floorLiftEased': 1, 'containTurns': 0,
        'avoidLookahead': 2.4, 'avoidMargin': 0.35, 'perchGrip': 0, 'perchMinRadius': 0.06, 'pursuitGain': 0,
        'legTuckOut': 0, 'legTuckDown': 0, 'legTuckReach': 0,
        'legTrail': 1, 'legTrailReach': 0.97, 'legTrailOut': 0.12, 'legTrailDown': 0.08, 'legTrailPointDeg': 40,
        'legLandAngleDeg': 35, 'legLandSpread': 0.35, 'legLandReach': 0.9, 'legReachTime': 0.5,
        'legSwingHz': 0.8, 'legSwingDamping': 0.3, 'legSwingMax': 0.35, 'legSwingGain': 1,
        # (the user: "when flying, the hind legs get completely wrong angles, you must keep its angles from when it is
        # walking more") the hind legs keep their standing zig-zag in the air - knee forward, hock back, the joint angles
        # the stance's - swung back about the hip by FLY_LEG_TUCK deg and flexed FLY_LEG_FOLD deg at the knee and the hock
        # (pulled up a little); the trail's nearly straight leg re-solved the knee to ~165 deg and turned the metatarsus
        # back along the shin. The flare's landing reach swings the tuck back to the stance; the legs' weight still swings.
        # (The user: "legs should tuck back when flying") tuck 15 -> 60, fold 10 -> 15: the feet trail under and behind the
        # body like a bat's or a bird's (3 s into a flight, scale 1, the foot from the hip: 0.53 below / 0.30 behind ->
        # ~0.15 below / 0.56 behind; at 70 the feet came level with the hip, beside the tail); knee 108 -> 93 deg, hock
        # 104 -> 89 deg, both still bent their standing way (CreatureWingwalkerTests.Flying_HindLegsKeepTheirStandingAngles)
        'legAirStance': 1, 'legAirTuckDeg': T('FLY_LEG_TUCK', 60), 'legAirFoldDeg': T('FLY_LEG_FOLD', 15),
        # (2026-10-30, the user: "the hind legs look stupid while flying. Curl up the knee and stuff, and tuck the legs back
        # to the tail so that it's as aerodynamic as possible.") FLY_LEG_FOLD_ON 1 (FlightSpec.legAirFold) replaces the
        # tuck above (FLY_LEG_TUCK / FLY_LEG_FOLD unused while it is on) and the turn out that kept the swung-back thigh out
        # of the body (it splayed the legs up to 50 deg): a tight fold beside the tail's base - the thigh FLY_LEG_FOLD_THIGH
        # deg below the tail line and FLY_LEG_FOLD_OUT deg out from it, the knee closed to FLY_LEG_FOLD_KNEE deg (the shin up
        # against the thigh), the hock to FLY_LEG_FOLD_HOCK deg (the metatarsus trailing back along the tail), the toes
        # pointing back, curled FLY_LEG_FOLD_TOE deg. The back line follows the tail's base (FLY_LEG_FOLD_TAIL: its lift, and
        # sideways only when the tail swings toward that leg - at 0 the swinging tail went 13 cm through a foot). A thigh
        # laid flatter than ~40 deg puts its flared root into the hip (25 deg: 6 cm, the kit's Hips_ThighGrowsOutOfTheBody),
        # and with the hip socket as it now is the root needs ~25 deg out at any pitch; FLY_LEG_FOLD_ROLL rolls the fold's
        # plane about the thigh so the shin and the foot come back in beside the tail (the foot 0.07-0.15 out from the
        # socket instead of 0.25). If the body's bend still brings the thigh in, the fold swings down about the hip before
        # it turns further out (CreatureFlight.FoldClear).
        # Launching, the legs leave the plant and fold over FLY_LEG_FOLD_SECONDS (x sqrt 4: 0.5 s) from the hind feet's
        # release; landing, the flare's reach (legReachTime) unfolds them to the walking shape before the touchdown
        # (CreatureWingwalkerTests.Flying_HindLegsFoldStreamlined)
        'legAirFold': int(T('FLY_LEG_FOLD_ON', 1)), 'legFoldThighDeg': T('FLY_LEG_FOLD_THIGH', 50),
        'legFoldOutDeg': T('FLY_LEG_FOLD_OUT', 25), 'legFoldRollDeg': T('FLY_LEG_FOLD_ROLL', 30), 'legFoldKneeDeg': T('FLY_LEG_FOLD_KNEE', 35),
        'legFoldHockDeg': T('FLY_LEG_FOLD_HOCK', 65), 'legFoldToeDeg': T('FLY_LEG_FOLD_TOE', 10),
        'legFoldTail': T('FLY_LEG_FOLD_TAIL', 1), 'legFoldSeconds': T('FLY_LEG_FOLD_SECONDS', 0.25),
        # (2026-10-30) the launch heads where the trunk faces, not where the head glances (LivelySpike's look-around turned
        # the head up to 30 deg off the trunk: the staged launch went that way, the trunk slid sideways over its planted hind
        # feet - one foot under the tail, 15-22 cm into it, a thigh 6-11 cm up through the flank). FlightSpec.launchTrunkHeading
        'launchTrunkHeading': int(T('FLY_LAUNCH_TRUNK_HEADING', 1)),
        # (2026-10-30) the hind legs launch from their own plant, not from the walking gait still running underneath (it
        # re-solved the hocks in the hips' frame the launch pitches up 50-70 deg: the planted feet's metatarsi swung in under
        # the tail, and the released legs blended from there). FlightSpec.launchLegHold
        'launchLegHold': int(T('FLY_LAUNCH_LEG_HOLD', 1)),
        # (2026-10-30) ... and the walking body under the launch stays where it stands instead of steering for the flight's
        # goal (it turned and buckled under the vault: the tail swung 20-50 cm sideways through a planted hind leg).
        # FlightSpec.launchGroundHalt
        'launchGroundHalt': int(T('FLY_LAUNCH_GROUND_HALT', 1)),
        # (2026-10-30) the kick straightens the tail onto the launch's line: a tail curved to one side by the walk's path (a
        # launch from a turning walk) lay over the hind foot planted on that side, the leg kicking back through it (toes
        # 15-22 cm inside). FlightSpec.launchTailStraight (the share, eased in with the kick), 0 = off.
        'launchTailStraight': T('FLY_LAUNCH_TAIL_STRAIGHT', 1),
        'touchdownTogether': 1,
        'airLevel': T('FLY_AIR_LEVEL', 0.8),
        'glideEnergy': 0, 'approachBleedsSpeed': 0,
        'laneTurnInSteady': 1, 'holdAtFlownTurn': 1,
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
sp.add_module('QuadLaunch', {'crouchSeconds': T('LAUNCH_CROUCH_SECONDS', 0.4), 'crouchDepth': T('LAUNCH_CROUCH_DEPTH', 0.12),
                             'vaultSpeed': T('LAUNCH_VAULT_SPEED', 4), 'staged': 1,
                             'pushUp': T('LAUNCH_PUSH_UP', 1.8), 'pushForward': T('LAUNCH_PUSH_FORWARD', 0.8),
                             'kickUp': T('LAUNCH_KICK_UP', 1.2), 'kickForward': T('LAUNCH_KICK_FORWARD', 1.4),
                             'hindDelay': T('LAUNCH_HIND_DELAY', 0.4),
                             'beatBoost': T('LAUNCH_BEAT_BOOST', 2), 'beatBoostSeconds': T('LAUNCH_BEAT_BOOST_SECONDS', 1.5),
                             'runStrides': int(round(T('LAUNCH_RUN_STRIDES', 3))), 'runSpeed': T('LAUNCH_RUN_SPEED', 2.5)})
WANDER_PAUSE = T('WANDER_PAUSE', (0, 0))
sp.add_module('Wander', {'arriveRadius': 0, 'pauseMin': WANDER_PAUSE[0], 'pauseMax': WANDER_PAUSE[1]})
sp.add_module('FlightExcursion', None)
# the look: Vesper.py's Skin colours as a start (the same animal), its dark keratin claws (part 2: the thumb claws). No size
# jitter (Vesper's 0.08): one size, so the walk and flight tuned skeleton-only stay exactly as they were
sp.add_module('Skin', {
    'dorsal': K.C(0.29, 0.118, 0.2, 1), 'flank': K.C(0.36, 0.16, 0.24, 1), 'belly': K.C(0.851, 0.804, 0.722, 1),
    'pattern': K.C(0.12, 0.33, 0.32, 1), 'patternType': 2, 'patternScale': 4, 'patternContrast': 0.3,
    'patternSoftness': 0.7, 'spotScale': 0.6,
    'smoothness': 0.4, 'rimStrength': 0.35, 'subsurface': 0.3,
    'sizeJitter': 0, 'hueJitter': 0.015, 'valueJitter': 0.05,
})
sp.add_module('Layers', {'rows': [{'partId': 2, 'kind': '', 'model': 4, 'noPattern': 1, 'limbPattern': 0, 'noGrain': 1,
                                   'fineGrain': 0, 'noSheen': 0, 'noShimmer': 0, 'tintSource': 0,
                                   'tint': K.C(0.05, 0.035, 0.04, 1), 'tintAmount': 1, 'smoothnessScale': 0}]})

# ---------------------------------------------------------------- SPIKE: lively (2026-10-29, throwaway)
# (the user: "the movement looks robotic. how do we fix that?") six opt-in layers against the metronomic look
# (Scripts/Creatures/LivelySpike.cs; lab: L toggles all, Shift+1..6 each - LivelySpikePanel). Guessed values, not tuned.
# LIVELY_ON 0 drops the module (the walk exactly as without the spike).
if T('LIVELY_ON', 1):
    sp.add_module('LivelySpike', {
        # 1 timing: each swing +-10 % in duration, each stride +-8 %, the right side 4 % quicker
        'stepJitter': T('LIVELY_STEP_JITTER', 0.1), 'strideJitter': T('LIVELY_STRIDE_JITTER', 0.08),
        'sideBias': T('LIVELY_SIDE_BIAS', 0.04),
        # 2 swing: a 4 cm pull back before the lift, the quintic ease 70 %, a 4 cm reach past the landing that settles
        'anticipation': T('LIVELY_ANTICIPATION', 0.04), 'slowIn': T('LIVELY_SLOW_IN', 0.7),
        'overshoot': T('LIVELY_OVERSHOOT', 0.04),
        # 3 pace: the speed +-15 % over ~5 s, a hesitation every ~6 s (60 % slower for ~0.6 s), +15 % into a full turn
        'speedWobble': T('LIVELY_SPEED_WOBBLE', 0.15), 'speedWobbleHz': T('LIVELY_SPEED_WOBBLE_HZ', 0.2),
        'hesitateEvery': T('LIVELY_HESITATE_EVERY', 6), 'hesitateDepth': T('LIVELY_HESITATE_DEPTH', 0.6),
        'turnSurge': T('LIVELY_TURN_SURGE', 0.15),
        # 4 head: up to 25 deg into a turn ahead of the body; glances +-30 deg yaw / +-10 deg pitch every ~1.6 s
        'headLeadDeg': T('LIVELY_HEAD_LEAD', 25), 'headLeadGain': T('LIVELY_HEAD_LEAD_GAIN', 0.6),
        'lookDeg': T('LIVELY_LOOK', 30), 'lookPitchDeg': T('LIVELY_LOOK_PITCH', 10), 'lookEvery': T('LIVELY_LOOK_EVERY', 1.6),
        # 5 breath: 6 mm chest heave at 0.3 Hz; after a flight 2.5x as fast, 1.9x as deep, easing back over ~8 s
        'breathe': T('LIVELY_BREATHE', 0.006), 'breatheHz': T('LIVELY_BREATHE_HZ', 0.3),
        'breatheAfterFlight': T('LIVELY_BREATHE_AFTER_FLIGHT', 1.5),
        # 6 weight: a 1.5 cm girdle dip at a usual landing (faster: up to 2x), each +-40 %
        'landDip': T('LIVELY_LAND_DIP', 0.015), 'landDipJitter': T('LIVELY_LAND_DIP_JITTER', 0.4),
    })

_tuning_done()


def summary():
    def span(sock, rest, joint, lift):
        dy = -CLEARANCE[joint] + lift - sock[1]
        return math.sqrt((rest[0] - sock[0]) ** 2 + dy * dy + (rest[2] - sock[2]) ** 2), -dy
    a, ah = span(ARM_SOCKET, ARM_REST_REACHED, ARM_JOINT, CLUB_HEIGHT)
    h, hh = span(HIND_SOCKET, HIND_REST_REACHED, HIND_JOINT, HIND_HOCK)
    return ('Wingwalker: %d joints x %d angles, scale %g; front crouch %.3f (arm joint %.3f high, hind joint %.3f)\n'
            '  arm: reach %.3f, socket %.3f above the held-up wrist, rest %s at %.2f of the reach; pole %s\n'
            '  hind: reach %.3f (to the hock), socket %.3f above the hock, rest %s at %.2f of the reach' % (
                N, A, SCALE, FRONT_CROUCH, CLEARANCE[ARM_JOINT], CLEARANCE[HIND_JOINT],
                ARM_UPPER + ARM_FOREARM, ah, ARM_REST_REACHED, a / (ARM_UPPER + ARM_FOREARM), tuple(ARM_POLE),
                HIND_THIGH + HIND_SHIN, hh, HIND_REST_REACHED, h / (HIND_THIGH + HIND_SHIN)))


if __name__ == '__main__':
    if '--list-tunables' in sys.argv[1:]:
        print(json.dumps({k: list(v) if isinstance(v, (tuple, list)) else v for k, v in TUNABLES.items()}, indent=1))
        sys.exit(0)
    _pos = [a for i, a in enumerate(sys.argv[1:]) if not a.startswith('--') and (i == 0 or sys.argv[i] != '--tuning')]
    tg = _pos[0] if _pos else os.environ.get('CREATURE_TG')
    if not tg:
        sys.exit(USAGE)
    if _TUNING:
        print('tuning: %s (%d values)' % (_TUNING_FILE, len(_TUNING)))
    print(summary())
    print('wrote', sp.save(os.path.join(tg, 'Config', 'Creatures', sp.name + '.asset')))
    # the Skeleton Editor's preview: the final rest data exactly as the asset has it (WingwalkerPreview.py)
    import WingwalkerPreview  # noqa: E402
    print('wrote', WingwalkerPreview.write(sys.modules[__name__], os.path.join(tg, 'Tools~', 'SpeciesGen', 'Wingwalker.preview.json')))
