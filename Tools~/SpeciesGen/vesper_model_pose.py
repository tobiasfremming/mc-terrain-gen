"""Blender side of VesperModelCompare.py (run headless; never saves the .blend):

    blender -b <wing_walker.blend> -P vesper_model_pose.py -- <targets.json> <out.json>

Poses the WingWalker's rig onto our skeleton: each bone named in targets.json is turned (root first, about its own
head) so that it points along its target direction (model frame: z up, facing -y); `head` targets also move the bone
(the hips). The other bones follow their parents. Writes the deformed body mesh (world vertices, triangles) and the eyes
(centre, radius) as posed.
"""
import json
import sys

import bpy
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index('--') + 1:]
with open(args[0]) as f:
    targets = json.load(f)
arm = next(o for o in bpy.data.objects if o.type == 'ARMATURE')
if arm.animation_data:
    arm.animation_data.action = None
for pb in arm.pose.bones:
    pb.matrix_basis = Matrix.Identity(4)
bpy.context.view_layer.update()


def depth(b):
    d = 0
    while b.parent:
        b, d = b.parent, d + 1
    return d


for pb in sorted(arm.pose.bones, key=depth):
    t = targets.get(pb.name)
    if not t:
        continue
    bpy.context.view_layer.update()
    M = pb.matrix.copy()
    head = M.translation.copy()
    cur = (M.to_3x3() @ Vector((0, 1, 0))).normalized()
    if 'rot' in t:
        # the whole turn from the rest (the roll too): the bone's rest frame turned by rot, at its posed head
        N = Matrix.Translation(head) @ (Matrix(t['rot']) @ pb.bone.matrix_local.to_3x3()).to_4x4()
    else:
        R = cur.rotation_difference(Vector(t['dir']).normalized()).to_matrix().to_4x4()
        N = Matrix.Translation(head) @ R @ Matrix.Translation(-head) @ M
    if 'head' in t:
        N.translation = Vector(t['head'])
    pb.matrix = N
bpy.context.view_layer.update()

dg = bpy.context.evaluated_depsgraph_get()
body = next(o for o in bpy.data.objects if o.type == 'MESH' and o.vertex_groups and len(o.data.vertices) > 500)
ev = body.evaluated_get(dg)
me = ev.to_mesh()
mw = ev.matrix_world
verts = [[round(c, 5) for c in (mw @ v.co)] for v in me.vertices]
tris = []
for poly in me.polygons:
    idx = list(poly.vertices)
    for k in range(1, len(idx) - 1):
        tris.append([idx[0], idx[k], idx[k + 1]])
eyes = []
for o in bpy.data.objects:
    if o.type == 'MESH' and 'Eye' in o.name:
        oe = o.evaluated_get(dg)
        ps = [oe.matrix_world @ v.co for v in oe.data.vertices]
        c = sum(ps, Vector()) / len(ps)
        eyes.append({'centre': list(c), 'radius': max((p - c).length for p in ps)})
with open(args[1], 'w') as f:
    json.dump({'verts': verts, 'tris': tris, 'eyes': eyes}, f)
print('vesper_model_pose: %d verts posed -> %s' % (len(verts), args[1]))
