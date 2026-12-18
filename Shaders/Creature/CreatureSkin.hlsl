// GPU skinning for CreatureRenderer's single instanced draw per species.
//
//   _Bones          skin matrices (boneWorld x bindPose), _BonesPerCreature per instance,
//                   instance i at [i * _BonesPerCreature, (i + 1) * _BonesPerCreature)
//   _BindPoses      the species' bind poses (rest bone world inverses), one set for all instances;
//                   used to measure a vertex's distance from its bone axis (pattern space)
//   _Instances      per-individual shading data, indexed by SV_InstanceID
//
// Vertex layout (CreatureMeshBuilder): uv0 = (arc length m, angle / 2pi),
// uv1 = (part id 0 body / 1 leg / 2 foot / 3 eye, dorsal -1..1), uv2 = (bone0, bone1, w0, w1).
// With CREATURE_FOUR_BONES defined (the octopus shader): uv3 = (bone2, bone3, e2, e3), the skin is
// (1 - e2 - e3)(w0 M0 + w1 M1) + e2 M2 + e3 M3, and normals go through the cofactor of the blended 3x3
// (affine soft bones, non-uniform arm scale); arm tubes flagged in uv3 take the curve skin (CreatureArmCurve).
// With the _CREATURE_FOUR_BONES keyword (Creature.shader's variant for a spine species whose mesh blends four bones - an
// ImplicitSkin, Kit/Skin/SkinWeights.cs; CreatureRenderer enables it on its own material copy): the same uv3 blend and
// cofactor normals, without the octopus arm curve. Without either (every other spine creature) nothing here changed.
#ifndef CREATURE_SKIN_INCLUDED
#define CREATURE_SKIN_INCLUDED

#if defined(CREATURE_FOUR_BONES) || defined(_CREATURE_FOUR_BONES)
#define CREATURE_UV3_BONES 1
#endif

// Must match C# CreatureInstance field-for-field (32 bytes).
struct CreatureInstance
{
    float seed;
    float hueShift;    // turns
    float valueShift;  // albedo *= 1 + valueShift
    float sizeScale;
    float cloak;       // 0 visible .. 1 gone (Forward pass only)
    float chroma;      // chromatophore expansion 0..1
    float flash;       // deimatic flash 0..1 (octopus); spine + _CREATURE_FOUR_BONES: > 0.5 hides the membrane (SpineBody)
    float cloudPhase;  // passing-cloud bands phase, metres
};

StructuredBuffer<float4x4> _Bones;
StructuredBuffer<float4x4> _BindPoses;
StructuredBuffer<CreatureInstance> _Instances;
uint _BonesPerCreature;
// (opt-in, ImplicitSkin.dualQuaternion; CreatureRenderer sets it) > 0.5: the _CREATURE_FOUR_BONES body skin blends its bones as
// dual quaternions (CreatureDqs; Kit/Skin/DualQuatSkin.cs mirrors it); the membrane (layer 8) stays on the linear blend
float _CreatureDqs;

struct CreatureVertexIn
{
    float4 positionOS : POSITION;   // rest space
    float3 normalOS : NORMAL;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float4 uv2 : TEXCOORD2;
#if defined(CREATURE_UV3_BONES)
    float4 uv3 : TEXCOORD3;
#endif
};

struct CreatureSkinned
{
    float3 posWS;
    float3 normalWS;
    float radius;              // rest distance from the (blended) bone axis, metres: pattern space
    CreatureInstance inst;
};

// ---------------------------------------------------------------------------------------------
// CreatureDisplace: THE HOOK for surface detail (scales, scutes, skin folds). Runs after skinning,
// in world space, in every pass (Forward, ShadowCaster, DepthOnly, DepthNormals), so displaced
// geometry shadows and occludes consistently. v1: no-op.
//   posWS  skinned world position (displace this)
//   nrmWS  skinned world normal (unit)
//   uv0    (arc length m, angle / 2pi)   uv1 (part id, dorsal -1..1)
// ---------------------------------------------------------------------------------------------
void CreatureDisplace(inout float3 posWS, float3 nrmWS, float2 uv0, float2 uv1, CreatureInstance inst)
{
}

#if defined(CREATURE_FOUR_BONES)
// OCTOPUS ARM CURVE (OctopusArmSkin.cs mirrors this line by line): an arm tube vertex between consecutive bones
// e (earlier) and l (later), t = its weight on l, sits on a circular arc from the middle of e's segment to the
// middle of l's (constant turning rate); its ring offset is laid out in a frame turning with the curve. Linear
// blending drew a joint as two chords with the ring squeezed between them and turned the inner side of a tight
// wrap inside out. Flag: uv3 = (rest spacing, 0, 0, 0) on an arm vertex (uv1.x == 4), bones one apart.
float4x4 CreatureRigidInverse(float4x4 b)
{
    float3x3 r = transpose((float3x3)b);
    float3 tr = -mul(r, float3(b[0][3], b[1][3], b[2][3]));
    return float4x4(r[0][0], r[0][1], r[0][2], tr.x,
                    r[1][0], r[1][1], r[1][2], tr.y,
                    r[2][0], r[2][1], r[2][2], tr.z,
                    0.0, 0.0, 0.0, 1.0);
}

void CreatureArmCurve(float4x4 skinE, float4x4 skinL, float4x4 bindE, float4x4 bindL, float3 restPos, float3 restN,
                      float t, float spacing, out float3 pos, out float3 nrm)
{
    float4x4 we = mul(skinE, CreatureRigidInverse(bindE)), wl = mul(skinL, CreatureRigidInverse(bindL));
    float3 local = mul(bindL, float4(restPos, 1.0)).xyz, nl = mul((float3x3)bindL, restN);
    float h = 0.5 * spacing, u = 1.0 - t;
    float3 p = float3(wl[0][3], wl[1][3], wl[2][3]);
    float3 m1 = mul(wl, float4(0.0, 0.0, h, 1.0)).xyz, m0 = mul(we, float4(0.0, 0.0, h, 1.0)).xyz;
    float3 l0 = p - m0, l1 = m1 - p;
    float a0 = length(l0), a1 = length(l1);
    float3 d0 = a0 > 1e-12 ? l0 / a0 : l1 / max(1e-12, a1);
    float3 d1 = a1 > 1e-12 ? l1 / a1 : d0;
    float cth = clamp(dot(d0, d1), -1.0, 1.0), th = acos(cth);
    float3 c, tng;
    if (th < 1e-3) { c = m0 + (m1 - m0) * t; tng = d0; }
    else
    {
        float3 nb = d1 - d0 * cth;
        nb /= max(1e-12, length(nb));
        float r = (a0 + a1) * 0.5 / tan(0.5 * th);
        float st = sin(th * t), ct = cos(th * t);
        float3 arc1 = m0 + (d0 * sin(th) + nb * (1.0 - cth)) * r;
        c = m0 + (d0 * st + nb * (1.0 - ct)) * r + (m1 - arc1) * t;
        tng = d0 * ct + nb * st;
    }
    float3 xe = float3(we[0][0], we[1][0], we[2][0]), xl = float3(wl[0][0], wl[1][0], wl[2][0]);
    float3 ye = float3(we[0][1], we[1][1], we[2][1]), yl = float3(wl[0][1], wl[1][1], wl[2][1]);
    float3 ze = float3(we[0][2], we[1][2], we[2][2]), zl = float3(wl[0][2], wl[1][2], wl[2][2]);
    float lxe = length(xe), lxl = length(xl);
    float sx = lxe * u + lxl * t, sy = length(ye) * u + length(yl) * t, sz = length(ze) * u + length(zl) * t;
    float tl = length(tng);
    float3 tn = tl > 1e-12 ? tng / tl : zl / max(1e-12, length(zl));
    float3 xs = xe * (u / max(1e-12, lxe)) + xl * (t / max(1e-12, lxl));
    xs -= tn * dot(xs, tn);
    float xsl = length(xs);
    float3 xd = xsl > 1e-9 ? xs / xsl : xl / max(1e-12, lxl);
    float3 yd = cross(tn, xd);
    float3 n = xd * (nl.x / sx) + yd * (nl.y / sy) + tn * (nl.z / sz);
    float nlen = length(n);
    nrm = nlen > 1e-12 ? n / nlen : yd;
    pos = c + xd * (sx * local.x) + yd * (sy * local.y);
}
#endif

#if defined(_CREATURE_FOUR_BONES) && !defined(CREATURE_FOUR_BONES)
// DUAL-QUATERNION SKIN (DualQuatSkin.cs mirrors this line by line): each skin matrix (rotation x uniform scale + translation)
// as a unit dual quaternion and a scale, blended in the heaviest bone's hemisphere, normalised, applied to the scaled point.
float4 CreatureDqQuat(float4x4 m, out float s)
{
    float3 c0 = float3(m[0][0], m[1][0], m[2][0]), c1 = float3(m[0][1], m[1][1], m[2][1]), c2 = float3(m[0][2], m[1][2], m[2][2]);
    s = length(c0);
    float inv = s > 1e-12 ? 1.0 / s : 0.0;
    float m00 = c0.x * inv, m10 = c0.y * inv, m20 = c0.z * inv;
    float m01 = c1.x * inv, m11 = c1.y * inv, m21 = c1.z * inv;
    float m02 = c2.x * inv, m12 = c2.y * inv, m22 = c2.z * inv;
    float tr = m00 + m11 + m22;
    float4 q;
    if (tr > 0.0) { float r = sqrt(tr + 1.0) * 2.0; q = float4((m21 - m12) / r, (m02 - m20) / r, (m10 - m01) / r, 0.25 * r); }
    else if (m00 > m11 && m00 > m22) { float r = sqrt(1.0 + m00 - m11 - m22) * 2.0; q = float4(0.25 * r, (m01 + m10) / r, (m02 + m20) / r, (m21 - m12) / r); }
    else if (m11 > m22) { float r = sqrt(1.0 + m11 - m00 - m22) * 2.0; q = float4((m01 + m10) / r, 0.25 * r, (m12 + m21) / r, (m02 - m20) / r); }
    else { float r = sqrt(1.0 + m22 - m00 - m11) * 2.0; q = float4((m02 + m20) / r, (m12 + m21) / r, 0.25 * r, (m10 - m01) / r); }
    return q / max(1e-12, length(q));
}

float4 CreatureQMul(float4 a, float4 b)
{
    return float4(a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
                  a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
                  a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
                  a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
}

float3 CreatureQRotate(float4 q, float3 v)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

void CreatureDqAdd(float4x4 m, float w, inout float4 b0, inout float4 be, inout float4 q0, inout float sc, bool first)
{
    float s;
    float4 q = CreatureDqQuat(m, s);
    float4 d = 0.5 * CreatureQMul(float4(m[0][3], m[1][3], m[2][3], 0.0), q);
    if (first) q0 = q;
    float wi = dot(q, q0) < 0.0 ? -w : w;
    b0 += wi * q; be += wi * d; sc += w * s;
}

void CreatureDqs(float4x4 m0, float w0, float4x4 m1, float w1, float4x4 m2, float w2, float4x4 m3, float w3,
                 float3 p, float3 n, out float3 op, out float3 on)
{
    float4 b0 = 0.0, be = 0.0, q0 = 0.0;
    float sc = 0.0;
    CreatureDqAdd(m0, w0, b0, be, q0, sc, true);
    if (w1 > 0.0) CreatureDqAdd(m1, w1, b0, be, q0, sc, false);
    if (w2 > 0.0) CreatureDqAdd(m2, w2, b0, be, q0, sc, false);
    if (w3 > 0.0) CreatureDqAdd(m3, w3, b0, be, q0, sc, false);
    float len = max(1e-12, length(b0));
    b0 /= len; be /= len;
    float4 tq = 2.0 * CreatureQMul(be, float4(-b0.xyz, b0.w));
    op = CreatureQRotate(b0, p * sc) + tq.xyz;
    on = normalize(CreatureQRotate(b0, n));
}
#endif

CreatureSkinned CreatureSkin(CreatureVertexIn v, uint instanceID)
{
    uint b0 = (uint)(v.uv2.x + 0.5);
    uint b1 = (uint)(v.uv2.y + 0.5);
    uint baseIndex = instanceID * _BonesPerCreature;
    float4x4 m = _Bones[baseIndex + b0] * v.uv2.z + _Bones[baseIndex + b1] * v.uv2.w;
#if defined(CREATURE_UV3_BONES)
    float extra = v.uv3.z + v.uv3.w;
    if (extra > 0.0)
    {
        uint b2 = (uint)(v.uv3.x + 0.5), b3 = (uint)(v.uv3.y + 0.5);
        m = m * (1.0 - extra) + _Bones[baseIndex + b2] * v.uv3.z + _Bones[baseIndex + b3] * v.uv3.w;
    }
#endif

    CreatureSkinned o;
    o.posWS = mul(m, float4(v.positionOS.xyz, 1.0)).xyz;
#if defined(CREATURE_FOUR_BONES)
    bool armCurve = abs(v.uv1.x - 4.0) < 0.5 && v.uv3.x > 0.0 && extra == 0.0 && (b0 == b1 + 1 || b1 == b0 + 1);
    if (armCurve)
    {
        uint be = min(b0, b1), bl = max(b0, b1);
        float t = bl == b0 ? v.uv2.z : v.uv2.w;
        float3 cp, cn;
        CreatureArmCurve(_Bones[baseIndex + be], _Bones[baseIndex + bl], _BindPoses[be], _BindPoses[bl],
                         v.positionOS.xyz, v.normalOS, t, v.uv3.x, cp, cn);
        o.posWS = cp;
        o.normalWS = cn;
    }
    else
    {
    // cofactor of the blended 3x3 (columns c0, c1, c2): (c1 x c2, c2 x c0, c0 x c1) - the normal map of an
    // affine / non-uniformly scaled bone; equal to the plain map (up to length) for rotation x uniform scale
    float3 c0 = float3(m[0][0], m[1][0], m[2][0]), c1 = float3(m[0][1], m[1][1], m[2][1]), c2 = float3(m[0][2], m[1][2], m[2][2]);
    float3 nCof = v.normalOS.x * cross(c1, c2) + v.normalOS.y * cross(c2, c0) + v.normalOS.z * cross(c0, c1);
    o.normalWS = normalize(nCof);
    }
#elif defined(CREATURE_UV3_BONES)
    // four rigid bones blended: the cofactor of the blended 3x3 (as the octopus' non-curve vertices) - a blend of
    // rotations is not a rotation, and its plain 3x3 would bend the normal toward its stretched axis
    float3 c0 = float3(m[0][0], m[1][0], m[2][0]), c1 = float3(m[0][1], m[1][1], m[2][1]), c2 = float3(m[0][2], m[1][2], m[2][2]);
    float3 nCof = v.normalOS.x * cross(c1, c2) + v.normalOS.y * cross(c2, c0) + v.normalOS.z * cross(c0, c1);
    o.normalWS = normalize(nCof);
    if (_CreatureDqs > 0.5 && abs(v.uv1.x - 8.0) > 0.5)
    {
        // (opt-in) dual quaternions: the shader's weights (1 - e2 - e3)(w0, w1), e2, e3, as the linear blend above
        float k = 1.0 - extra;
        uint d2 = (uint)(v.uv3.x + 0.5), d3 = (uint)(v.uv3.y + 0.5);
        CreatureDqs(_Bones[baseIndex + b0], v.uv2.z * k, _Bones[baseIndex + b1], v.uv2.w * k,
                    _Bones[baseIndex + d2], v.uv3.z, _Bones[baseIndex + d3], v.uv3.w,
                    v.positionOS.xyz, v.normalOS, o.posWS, o.normalWS);
    }
#else
    // Bone matrices are rotation x uniform scale, so the blended 3x3 maps normals correctly up to length.
    o.normalWS = normalize(mul((float3x3)m, v.normalOS));
#endif
    // blended like the skin, so the radius is continuous where the heavier bone switches
    float4x4 bind = _BindPoses[b0] * v.uv2.z + _BindPoses[b1] * v.uv2.w;
    float3 local = mul(bind, float4(v.positionOS.xyz, 1.0)).xyz;
    o.radius = length(local.xy);
    o.inst = _Instances[instanceID];
    CreatureDisplace(o.posWS, o.normalWS, v.uv0, v.uv1, o.inst);
#if defined(_CREATURE_FOUR_BONES) && !defined(CREATURE_FOUR_BONES)
    // (opt-in, ImplicitSkin.modelMesh: SpineBody.MembraneHidden) the folded membrane hidden: every layer-8 vertex of this
    // individual on one shared point, so its triangles have no area and draw nothing in any pass
    if (o.inst.flash > 0.5 && abs(v.uv1.x - 8.0) < 0.5)
    {
        float4x4 b = _Bones[baseIndex];
        o.posWS = float3(b[0][3], b[1][3], b[2][3]);
    }
#endif
    return o;
}

#endif
