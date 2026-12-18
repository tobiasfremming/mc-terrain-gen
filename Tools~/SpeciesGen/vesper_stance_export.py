"""Blender side of VesperStance.py (headless; never saves anything):

    blender -b -P vesper_stance_export.py -- <wing_walker.fbx> <out.json>

Imports the WingWalker FBX into an empty scene and writes its mesh in the file's own default stance: the armature at
its REST position, every action unlinked - the mesh exactly as modelled, nothing moved, bent or re-posed. Writes world
vertices, triangles, each vertex's bone weights (top 4), every bone (head, tail, parent) and the eye meshes. Blender's
frame after the FBX import: z up; the model faces -y.
"""
import json
import sys

import bpy

fbx, out = sys.argv[sys.argv.index('--') + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=fbx, automatic_bone_orientation=False)
arm = next(o for o in bpy.data.objects if o.type == 'ARMATURE')
for o in bpy.data.objects:
    if o.animation_data:
        o.animation_data.action = None
arm.data.pose_position = 'REST'
for pb in arm.pose.bones:
    pb.location = (0, 0, 0); pb.rotation_quaternion = (1, 0, 0, 0); pb.rotation_euler = (0, 0, 0); pb.scale = (1, 1, 1)
bpy.context.view_layer.update()
dg = bpy.context.evaluated_depsgraph_get()
meshes = [o for o in bpy.data.objects if o.type == 'MESH']
body = max(meshes, key=lambda o: len(o.data.vertices))
ev = body.evaluated_get(dg)
me = ev.to_mesh()
mw = body.matrix_world
names = [g.name for g in body.vertex_groups]
verts, weights = [], []
for v, v0 in zip(me.vertices, body.data.vertices):
    p = mw @ v.co
    verts.append([round(p.x, 5), round(p.y, 5), round(p.z, 5)])
    ws = sorted(((g.weight, names[g.group]) for g in v0.groups if g.weight > 1e-4), reverse=True)[:4]
    weights.append([[n, round(w, 4)] for w, n in ws])
tris = []
for poly in me.polygons:
    idx = list(poly.vertices)
    for k in range(1, len(idx) - 1):
        tris.append([idx[0], idx[k], idx[k + 1]])
bones = {}
for b in arm.data.bones:
    h, t = arm.matrix_world @ b.head_local, arm.matrix_world @ b.tail_local
    bones[b.name] = {'head': [round(x, 5) for x in h], 'tail': [round(x, 5) for x in t],
                     'parent': b.parent.name if b.parent else None}
others = []
for o in meshes:
    if o is body:
        continue
    eo = o.evaluated_get(dg).to_mesh()
    ps = [o.matrix_world @ v.co for v in eo.vertices]
    c = sum(ps, ps[0] * 0) / len(ps)
    others.append({'name': o.name, 'centre': [round(x, 5) for x in c], 'n': len(ps),
                   'radius': round(max((p - c).length for p in ps), 5)})
with open(out, 'w') as f:
    json.dump({'source': fbx, 'body': body.name, 'verts': verts, 'tris': tris, 'weights': weights, 'bones': bones,
               'others': others}, f)
print('vesper_stance_export: %s %d verts, %d tris, %d bones, others %s -> %s'
      % (body.name, len(verts), len(tris), len(bones), [o['name'] for o in others], out))
