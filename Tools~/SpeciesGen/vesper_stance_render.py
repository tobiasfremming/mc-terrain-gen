"""Blender side of VesperStanceCompare (headless):

    blender -b -P vesper_stance_render.py -- <dir> <views json> <obj> [<obj> ...]

Each <dir>/<obj>.obj ("v x y z layer" in our frame: x right, y up, z forward; "f a b c") is rendered alone, SHADED
(workbench, studio light, one colour, smooth normals) from every view in the JSON (name -> {dir: [x, y, z] the camera's
direction toward the subject in our frame, centre: [x, y, z], scale: ortho width, size: [w, h]}) into
<dir>/<obj>_<view>.png with a transparent background. Our frame maps into Blender's by (x, y, z) -> (x, -z, y).
"""
import json
import math
import sys

import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index('--') + 1:]
d, views = args[0], json.load(open(args[1]))
names = args[2:]


def B(v):
    return Vector((v[0], -v[2], v[1]))


bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.render.engine = 'BLENDER_WORKBENCH'
sc.display.shading.light = 'STUDIO'
sc.display.shading.color_type = 'OBJECT'
sc.render.film_transparent = True
sc.view_settings.view_transform = 'Standard'
cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam'))
sc.collection.objects.link(cam)
sc.camera = cam
cam.data.type = 'ORTHO'
cam.data.clip_end = 100.0
objs = {}
for n in names:
    V, F, L = [], [], []
    for line in open('%s/%s.obj' % (d, n)):
        if line.startswith('v '):
            a = line.split()
            V.append(B([float(a[1]), float(a[2]), float(a[3])]))
            L.append(int(a[4]) if len(a) > 4 else 0)
        elif line.startswith('f '):
            a = line.split()
            F.append((int(a[1]) - 1, int(a[2]) - 1, int(a[3]) - 1))
    me = bpy.data.meshes.new(n)
    me.from_pydata(V, [], F)
    me.update()
    for p in me.polygons:
        p.use_smooth = True
    o = bpy.data.objects.new(n, me)
    o.color = (0.32, 0.47, 0.5, 1.0) if n.startswith('model') else (0.62, 0.42, 0.38, 1.0)
    sc.collection.objects.link(o)
    objs[n] = o
for n, o in objs.items():
    for o2 in objs.values():
        o2.hide_render = o2 is not o
    for vn, v in views.items():
        c = B(v['centre'])
        dv = B(v['dir']).normalized()
        cam.location = c - dv * 20.0
        if abs(dv.z) < 0.95:
            cam.rotation_euler = dv.to_track_quat('-Z', 'Y').to_euler()     # level: the image's up is world up
        else:
            cam.rotation_euler = (0.0, 0.0, math.pi)                        # from above: the head (our +z = -y) up
        cam.data.ortho_scale = v['scale']
        sc.render.resolution_x, sc.render.resolution_y = v['size']
        sc.render.filepath = '%s/%s_%s.png' % (d, n, vn)
        bpy.ops.render.render(write_still=True)
print('vesper_stance_render: done')
