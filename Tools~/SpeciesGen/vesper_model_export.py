"""Blender side of VesperModel.py (run headless by it; never edits the .blend):

    blender -b <wing_walker.blend> -P vesper_model_export.py -- <out.json>

Writes the WingWalker's bind (rest) pose as plain data: the body mesh (world vertices, triangles, each vertex's bone
weights), the eye meshes' centres and radii, and every bone (head, tail, its rest frame's axes, parent). Blender's
frame: z up, the model faces -y. Nothing is posed: the rest pose IS the concept-art pose the mesh was modelled in.
"""
import json
import sys

import bpy

out = sys.argv[sys.argv.index('--') + 1]
arm = next(o for o in bpy.data.objects if o.type == 'ARMATURE')
body = next(o for o in bpy.data.objects if o.type == 'MESH' and o.vertex_groups and len(o.data.vertices) > 500)
mw = body.matrix_world
names = [g.name for g in body.vertex_groups]
verts, weights = [], []
for v in body.data.vertices:
    p = mw @ v.co
    verts.append([round(p.x, 5), round(p.y, 5), round(p.z, 5)])
    ws = sorted(((g.weight, names[g.group]) for g in v.groups if g.weight > 1e-4), reverse=True)[:4]
    weights.append([[n, round(w, 4)] for w, n in ws])
tris = []
for poly in body.data.polygons:
    idx = list(poly.vertices)
    for k in range(1, len(idx) - 1):
        tris.append([idx[0], idx[k], idx[k + 1]])
bones = {}
for b in arm.data.bones:
    m = arm.matrix_world @ b.matrix_local
    h, t = arm.matrix_world @ b.head_local, arm.matrix_world @ b.tail_local
    bones[b.name] = {'head': [round(x, 5) for x in h], 'tail': [round(x, 5) for x in t],
                     'x': [round(m[i][0], 5) for i in range(3)], 'y': [round(m[i][1], 5) for i in range(3)],
                     'z': [round(m[i][2], 5) for i in range(3)], 'parent': b.parent.name if b.parent else None}
eyes = []
for o in bpy.data.objects:
    if o.type == 'MESH' and 'Eye' in o.name:
        ps = [o.matrix_world @ v.co for v in o.data.vertices]
        c = sum(ps, ps[0] * 0) / len(ps)
        eyes.append({'name': o.name, 'centre': [round(x, 5) for x in c],
                     'radius': round(max((p - c).length for p in ps), 5)})
with open(out, 'w') as f:
    json.dump({'source': bpy.data.filepath, 'verts': verts, 'tris': tris, 'weights': weights, 'bones': bones,
               'eyes': eyes}, f)
print('vesper_model_export: %d verts, %d tris, %d bones -> %s' % (len(verts), len(tris), len(bones), out))
