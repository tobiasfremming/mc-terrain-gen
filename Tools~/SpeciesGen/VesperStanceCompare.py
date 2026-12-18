#!/usr/bin/env python3
"""VesperStanceCompare: Vesper in its bind (the WingWalker's own stance) against the untouched model, same cameras.

    python VesperStanceCompare.py <Assets/TerrainGen> <out dir> [--no-dump] [--prefix ww2]

1. The harness dump (stance_cs/VesperStanceDump.cs, built into its own folder): our bind mesh, the posed meshes (stand,
   walk A/B/C, glide, mid downstroke) and the bones.
2. The model as it is in its file, moved into our frame by VesperStance's rigid move only (nothing re-posed).
3. Blender headless (vesper_stance_render.py) renders both SHADED (smooth, one colour) from the same cameras - side,
   front, top, three-quarter - plus close-ups; the outline overlay is drawn here (ours orange, the model blue).
Needs numpy, Pillow, Blender 5.2.
"""
import json
import os
import subprocess
import sys

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import VesperStance as VS  # noqa: E402

BLENDER = VS.BLENDER


def dump(tg, out):
    build = os.path.join(out, '_build')
    h = os.path.join(tg, 'Tools~', 'CreatureHarness')
    cmd = ['dotnet', 'build', '-c', 'Release', '-nologo', '-v', 'q', '-p:HarnessExtra=' + os.path.join(HERE, 'stance_cs'),
           '-p:OutputPath=' + os.path.join(build, 'bin') + os.sep, '-p:BaseIntermediateOutputPath=' + os.path.join(build, 'obj') + os.sep]
    p = subprocess.run(cmd, cwd=h, capture_output=True, text=True)
    if p.returncode != 0:
        print('\n'.join(sorted(set(l.strip() for l in (p.stdout + p.stderr).splitlines() if ': error ' in l))[:30]))
        sys.exit('VesperStanceCompare: the harness build failed')
    env = dict(os.environ, CREATURE_HARNESS_TG=tg, VSD_OUT=out)
    p = subprocess.run(['dotnet', os.path.join(build, 'bin', 'CreatureHarness.dll'), 'test', 'VesperStanceDump.Dump', '-v'],
                       env=env, capture_output=True, text=True)
    print('\n'.join(l for l in p.stdout.splitlines() if 'vsd:' in l or 'FAIL' in l or 'Exception' in l))
    if p.returncode != 0:
        print(p.stdout[-3000:])
        sys.exit('VesperStanceCompare: the dump failed')


def model_obj(out):
    """The model in our frame (the stance's rigid move), as an OBJ (and its rig as JSON)."""
    m = VS.load(VS.FBX, os.path.join(__import__('tempfile').gettempdir(), 'vesper_stance_export.json'))
    a = VS.build_a(m, verbose=False)
    with open(os.path.join(out, 'model.obj'), 'w') as f:
        for p in m['V']:
            f.write('v %.5f %.5f %.5f 0\n' % tuple(p))
        for t in m['F']:
            f.write('f %d %d %d\n' % (t[0] + 1, t[1] + 1, t[2] + 1))
    rig = {k: [list(map(float, b['head'])), list(map(float, b['tail']))] for k, b in m['B'].items()}
    json.dump(rig, open(os.path.join(out, 'model_rig.json'), 'w'))
    return m, a


VIEWS = {   # the camera's direction toward the subject (our frame), the ortho width
    'side': {'dir': [-1, 0, 0], 'scale': 3.6},       # from the creature's right
    'front': {'dir': [0, 0, -1], 'scale': 3.6},
    'top': {'dir': [0, -1, 0], 'scale': 3.6},
    'threequarter': {'dir': [-0.6, -0.45, -0.66], 'scale': 3.6},
}


def views_for(centre, size=(1000, 800), only=None):
    out = {}
    for k, v in VIEWS.items():
        if only and k not in only:
            continue
        out[k] = dict(v, centre=list(map(float, centre)), size=list(size))
    return out


def render(out, names, views):
    vj = os.path.join(out, 'views.json')
    json.dump(views, open(vj, 'w'))
    cmd = [BLENDER, '-b', '-P', os.path.join(HERE, 'vesper_stance_render.py'), '--', out, vj] + names
    p = subprocess.run(cmd, capture_output=True, text=True)
    if 'vesper_stance_render: done' not in p.stdout:
        print(p.stdout[-2000:], p.stderr[-2000:])
        sys.exit('VesperStanceCompare: the render failed')


def alpha(im):
    return np.array(im.split()[-1]) > 20


def outline(mask):
    m = Image.fromarray((mask * 255).astype(np.uint8))
    return np.array(m.filter(ImageFilter.MaxFilter(3))) > 0 & ~mask if False else (np.array(m.filter(ImageFilter.MaxFilter(3))) > 0) & ~mask


def on_bg(im, bg=(232, 236, 240)):
    b = Image.new('RGBA', im.size, bg + (255,))
    b.alpha_composite(im)
    return b.convert('RGB')


def panel(out, ours, model, view, label):
    """ours | the model | the overlay (both faded, our outline orange, the model's blue); IoU of the silhouettes."""
    A = Image.open(os.path.join(out, '%s_%s.png' % (ours, view))).convert('RGBA')
    M = Image.open(os.path.join(out, '%s_%s.png' % (model, view))).convert('RGBA')
    ma, mm = alpha(A), alpha(M)
    iou = float((ma & mm).sum()) / max(1, float((ma | mm).sum()))
    ov = Image.blend(on_bg(A), on_bg(M), 0.5)
    o = np.array(ov)
    o[outline(ma)] = (255, 120, 0)
    o[outline(mm)] = (30, 90, 255)
    W, H = A.size
    sheet = Image.new('RGB', (3 * W, H + 24), (255, 255, 255))
    sheet.paste(on_bg(A), (0, 24)); sheet.paste(on_bg(M), (W, 24)); sheet.paste(Image.fromarray(o), (2 * W, 24))
    dr = ImageDraw.Draw(sheet)
    dr.text((6, 6), '%s - ours (%s)' % (view, label), fill=(0, 0, 0))
    dr.text((W + 6, 6), 'the WingWalker as it is in its file', fill=(0, 0, 0))
    dr.text((2 * W + 6, 6), 'overlay: orange ours, blue the model; silhouette IoU %.2f' % iou, fill=(0, 0, 0))
    return sheet, iou


MEMBRANE = 8   # PartMeshEmitter.PartMembrane


def body_only(out, src, dst):
    """src.obj without the wing membrane (built in its own design pose: not part of the bind's shape) -> dst.obj."""
    V, F, L = [], [], []
    for line in open(os.path.join(out, src + '.obj')):
        if line.startswith('v '):
            V.append(line)
            L.append(int(line.split()[4]))
        elif line.startswith('f '):
            F.append(line)
    with open(os.path.join(out, dst + '.obj'), 'w') as f:
        f.writelines(V)
        for line in F:
            a = [int(x) - 1 for x in line.split()[1:4]]
            if not any(L[k] == MEMBRANE for k in a):
                f.write(line)


# ================================================================ the skeleton over the model
def project(views, view):
    """(p -> pixel) of a rendered view (vesper_stance_render.py's ortho camera, in our frame)."""
    v = views[view]
    d = np.array(v['dir'], float)
    d /= np.linalg.norm(d)
    c = np.array(v['centre'], float)
    W, H = v['size']
    if abs(d[1]) < 0.95:
        up = np.array([0.0, 1.0, 0.0]) - d * d[1]
        up /= np.linalg.norm(up)
        right = np.cross(up, -d)
    else:
        up, right = np.array([0.0, 0.0, 1.0]), np.array([-1.0, 0.0, 0.0])
    k = W / v['scale']

    def f(p):
        q = np.asarray(p, float) - c
        return (W / 2 + (q @ right) * k, H / 2 - (q @ up) * k)
    return f


RIG_LIMBS = ['LeftShoulder01', 'LeftShoulder02', 'LeftArm', 'LeftForeArm', 'LeftHand', 'LeftHandIndex1', 'LeftWingBlade',
             'RightShoulder01', 'RightShoulder02', 'RightArm', 'RightForeArm', 'RightHand', 'RightHandIndex1', 'RightWingBlade',
             'LeftPelvis', 'LeftUpLeg', 'LeftLeg', 'LeftFoot', 'LeftToeBase', 'RightPelvis', 'RightUpLeg', 'RightLeg',
             'RightFoot', 'RightToeBase']
RIG_AXIAL = ['Hips', 'Spine', 'Spine1', 'Spine2', 'Spine3', 'Spine4', 'Neck01', 'Neck02', 'Neck03', 'Head',
             'Tail01', 'Tail02', 'Tail03', 'Tail04', 'Tail05', 'Tail06', 'Tail07']


def limb_bones(out, dest, prefix, views):
    """The model (shaded, faded), its rig (blue: limbs and blades; light blue: the spine) and our bind skeleton (red: the
    spine joints and the limbs on their stance points; orange: every other bone origin - fingers, hand, toes, blades)."""
    st = json.load(open(os.path.join(HERE, 'VesperStance.json')))
    rig = json.load(open(os.path.join(out, 'model_rig.json')))
    bones = json.load(open(os.path.join(out, 'bones.json')))
    bind = np.array(bones['bind'], float).reshape(-1, 3, 4)
    J = np.array(st['stanceJoints'])
    # the other bones drawn: the toes and the blades (the wings' fingers are laid by the membrane's design pose in the
    # bind - the flight's - and folded by the wing at runtime: not drawn here)
    import re
    ranges = []
    for r in bones['ranges']:
        mm = re.match(r'(\S+) \((\w+)\) (\d+)\.\.(\d+)', r)
        if mm and (mm.group(1).startswith('toes') or mm.group(1).startswith('blade')):
            ranges.append((int(mm.group(3)), int(mm.group(4))))
    panels = []
    for view in ('side', 'front', 'threequarter'):
        P = project(views, view)
        im = Image.open(os.path.join(out, 'model_%s.png' % view)).convert('RGBA')
        bg = on_bg(im)
        bg = Image.blend(bg, Image.new('RGB', bg.size, (255, 255, 255)), 0.45)
        dr = ImageDraw.Draw(bg)
        for name, (h, t) in rig.items():
            if name in RIG_LIMBS or name in RIG_AXIAL:
                col = (30, 90, 255) if name in RIG_LIMBS else (120, 170, 255)
                dr.line([P(h), P(t)], fill=col, width=3)
                x, y = P(h)
                dr.ellipse([x - 4, y - 4, x + 4, y + 4], outline=col, width=2)
        for lo, hi in ranges:
            for b in bind[lo:hi + 1]:
                x, y = P(b[:, 3])
                dr.ellipse([x - 3, y - 3, x + 3, y + 3], fill=(255, 150, 40))
        dr.line([P(p) for p in J], fill=(220, 20, 20), width=3)
        for p in J:
            x, y = P(p)
            dr.ellipse([x - 3, y - 3, x + 3, y + 3], fill=(220, 20, 20))
        for q in st['stanceLimbs']:
            pts = [P(p) for p in q['points']]
            dr.line(pts, fill=(220, 20, 20), width=3)
            for x, y in pts:
                dr.rectangle([x - 4, y - 4, x + 4, y + 4], outline=(160, 0, 0), width=2)
        dr.text((8, 8), '%s: the model (shaded), its rig (blue: limbs, blades; light blue: spine), ours (red: spine joints, limbs, hand; orange: toes, blades)' % view, fill=(0, 0, 0))
        panels.append(bg)
    W, H = panels[0].size
    sheet = Image.new('RGB', (W * len(panels), H), (255, 255, 255))
    for i, p in enumerate(panels):
        sheet.paste(p, (i * W, 0))
    sheet.save(os.path.join(dest, '%s-limb-bones.png' % prefix))


def sections_view(out, dest, prefix, views):
    """The skeleton with its cross-sections as F3 draws them (ImplicitSkin.Outlines on the bind), side and three-quarter,
    beside the model."""
    st = json.load(open(os.path.join(HERE, 'VesperStance.json')))
    bones = json.load(open(os.path.join(out, 'bones.json')))
    J = np.array(st['stanceJoints'])
    panels = []
    for view in ('side', 'threequarter'):
        P = project(views, view)
        W, H = views[view]['size']
        im = Image.new('RGB', (W, H), (24, 26, 30))
        dr = ImageDraw.Draw(im)
        for poly in bones['outlines']:
            pts = [P(p) for p in poly] + [P(poly[0])]
            dr.line(pts, fill=(90, 230, 200), width=1)
        dr.line([P(p) for p in J], fill=(255, 220, 90), width=2)
        for q in st['stanceLimbs']:
            dr.line([P(p) for p in q['points']], fill=(120, 170, 255), width=2)
        dr.text((8, 8), '%s: our skeleton (yellow spine, blue limbs) and its cross-sections (green), the bind' % view, fill=(230, 230, 230))
        panels.append(im)
        panels.append(on_bg(Image.open(os.path.join(out, 'model_%s.png' % view)).convert('RGBA')))
    W, H = panels[0].size
    sheet = Image.new('RGB', (2 * W, 2 * H), (255, 255, 255))
    for i, p in enumerate(panels):
        sheet.paste(p, ((i % 2) * W, (i // 2) * H))
    sheet.save(os.path.join(dest, '%s-sections.png' % prefix))


POSES = ['stand', 'walkA', 'walkB', 'walkC', 'glide', 'down']


def poses_view(out, dest, prefix):
    """The drawn mesh (the membrane included) in each pose, side and three-quarter, shaded: smearing and inversions
    show as torn or dark folds."""
    names = [p for p in POSES if os.path.isfile(os.path.join(out, p + '.obj'))]
    views = {
        'pside': {'dir': [-1, 0, 0], 'scale': 4.5, 'centre': [0, 0.9, 0.2], 'size': [700, 560]},
        'ptq': {'dir': [-0.6, -0.45, -0.66], 'scale': 4.5, 'centre': [0, 0.9, 0.2], 'size': [700, 560]},
    }
    render(out, names, views)
    W, H = 700, 560
    sheet = Image.new('RGB', (W * len(names), 2 * H + 20), (255, 255, 255))
    for i, n in enumerate(names):
        for r, v in enumerate(('pside', 'ptq')):
            sheet.paste(on_bg(Image.open(os.path.join(out, '%s_%s.png' % (n, v))).convert('RGBA')), (i * W, 20 + r * H))
        ImageDraw.Draw(sheet).text((i * W + 6, 4), n, fill=(0, 0, 0))
    sheet.save(os.path.join(dest, '%s-poses.png' % prefix))


def main():
    args = sys.argv[1:]
    tg, out = os.path.abspath(args[0]), os.path.abspath(args[1])
    os.makedirs(out, exist_ok=True)
    if '--no-dump' not in args:
        dump(tg, out)
    m, a = model_obj(out)
    prefix = args[args.index('--prefix') + 1] if '--prefix' in args else 'ww2'
    dest = args[args.index('--dest') + 1] if '--dest' in args else out
    centre = 0.5 * (m['V'].min(0) + m['V'].max(0))
    body_only(out, 'bind', 'bindbody')
    render(out, ['bindbody', 'model'], views_for(centre))
    sheets, ious = [], {}
    for v in VIEWS:
        sh, iou = panel(out, 'bindbody', 'model', v, 'the bind: the stance, no membrane')
        sh.save(os.path.join(dest, '%s-%s.png' % (prefix, v)))
        sheets.append(sh)
        ious[v] = round(iou, 3)
    W = max(x.size[0] for x in sheets)
    big = Image.new('RGB', (W, sum(x.size[1] for x in sheets)), (255, 255, 255))
    y = 0
    for x in sheets:
        big.paste(x, (0, y)); y += x.size[1]
    big.save(os.path.join(dest, '%s-sheet.png' % prefix))
    limb_bones(out, dest, prefix, views_for(centre))
    sections_view(out, dest, prefix, views_for(centre))
    poses_view(out, dest, prefix)
    print('IoU', ious)
    json.dump(ious, open(os.path.join(out, 'iou.json'), 'w'))


if __name__ == '__main__':
    main()
