using System;
using UnityEngine;

// Wraps an existing DensityField so it renders as a sphere instead of a flat
// plane, WITHOUT modifying that field at all. The wrapped field keeps
// treating its input as an ordinary flat "local" position (height along Y,
// horizontal spread along X/Z) -- this class's only job is producing that
// local position for any given world point on/near the sphere.
//
// How: a triplanar blend, the SAME technique SandTerrain.shader already uses
// for texturing. For a world point, build THREE candidate flat local
// positions -- one per world axis, each treating that axis as if it were
// local up -- sample the wrapped field at all three with perfectly ordinary
// (x,z)-style coordinates, then blend by how closely the point's direction
// from the planet center aligns with each axis.
//
// This is the important bit: those blend weights vary CONTINUOUSLY, so
// Sample(p) stays a smooth function of p everywhere. A naive cube-face
// projection (pick ONE dominant axis, discretely) does not have that
// property -- two adjacent faces compute different local coordinates for the
// same physical point, so the wrapped field's noise evaluates to different
// values on either side of a face boundary: an actual crack in the mesh, not
// a cosmetic seam. A continuous blend never does that, which is what keeps
// Transvoxel's LOD seams watertight (see DensityField.Gradient's comment on
// why Sample must behave identically for every caller).
//
// Cost: up to 3x the wrapped field's Sample() per query, though near-zero
// weight axes are skipped -- most points (away from the roughly-cube-edge-
// shaped blend zones) only pay for one or two.
[CreateAssetMenu(fileName = "PlanetField", menuName = "Marching Cubes/Planet Field")]
public class PlanetField : DensityField, ICaveGround
{
    [Tooltip("The existing field to wrap -- a BiomeWorld, a single Biome's terrain, anything. Left completely unmodified; it just receives a different position than the raw world position.")]
    public DensityField surface;

    [Tooltip("Sphere radius (m), measured from center to the wrapped field's local height = 0.")]
    public float radius = 1000f;
    public Vector3 center = Vector3.zero;

    [Tooltip("Extra clearance (m) above the highest possible terrain when computing a safe spawn/drop altitude (SafeSpawnRadius).")]
    public float spawnMargin = 40f;

    [Tooltip("Cave network carved into the planet after the triplanar blend (Config/CaveSettings.asset). Empty or disabled = no caves; densities are then bit-identical to a planet without this field.")]
    public CaveSettings caves;

    const float kWeightEpsilon = 0.0005f;

    // NOTE: Sample/SurfaceHardness take ABSOLUTE world
    // positions, the same convention every other DensityField uses. There
    // used to be a "floating origin" rebase here (a CenterRebased property
    // fed by MCChunkManager's job.densityOrigin) intended to fight float32
    // precision loss at large radius. It was removed: it bought nothing (the
    // sample position got smaller but `center` got correspondingly larger,
    // so `rel` came out at the same magnitude and the same precision), and it
    // silently broke every caller that legitimately passes an absolute
    // position -- TerrainModificationCache (terrain edits/footprints) and
    // CharacterGravity's surface probes both did, which is what made
    // footprints stop working once the planet was big enough to trip the
    // recenter threshold. If precision ever genuinely does become the
    // limiting factor here (it is not below ~10^7 radius: float32's ULP at
    // 10^5 is 8 mm), the fix is to split the coordinate into an exact
    // integer part plus a small fractional part BEFORE the noise functions'
    // floor/frac split -- not to shuffle the origin around.

    // A radius comfortably above ANY possible terrain -- for spawning
    // something and letting it fall onto the surface, rather than trying to
    // land exactly on the ground (which risks spawning inside an overhang or
    // a mountain's flank, since the wrapped field isn't necessarily a pure
    // heightfield -- canyon/alien fields carve caves and overhangs). Falls
    // back to a generous multiple of radius if the wrapped field can't
    // report its own height bounds.
    public float SafeSpawnRadius()
    {
        if (surface != null && surface.TryGetHeightBounds(out _, out float maxH))
            return radius + maxH + spawnMargin;
        return radius * 1.5f + spawnMargin;
    }

    // Caves are a world-level post-step: carved here, after the triplanar
    // blend, in the planet's own radial frame, so a cave never depends on the
    // blend weights (no seams at cube edges). The crown gate of entrance ramps
    // needs the uncarved density elsewhere; that goes through _uncarved, which
    // reads the filter width from a thread-static (no closure per sample).
    [ThreadStatic] static float t_carveFw;
    Func<Vector3, float> _uncarved;

    public override float Sample(Vector3 p, float fw)
    {
        var cs = caves;
        float d = SampleCore(p, fw, true, out float roofScale);
        CaveLight.SetBase(d, roofScale);   // Task 7A: the mesher's sky visibility
        if (cs == null || !cs.enabled) return d;
        t_carveFw = fw;
        _uncarved ??= q => SampleUncarved(q, t_carveFw);
        return cs.Network(CaveFrame.Planet(center, radius), this).Carve(p, d, fw, _uncarved, roofScale);
    }

    // The planet surface without caves (the pre-cave Sample, unchanged).
    public float SampleUncarved(Vector3 p, float fw) => SampleCore(p, fw, false, out _);

    // ICaveGround (lake basin rims, Task 4c): the surface's height bounds are
    // altitudes above the radius.
    // The cave network this planet carves with (null without enabled caves).
    public CaveNetwork CaveNetworkOrNull()
        => caves != null && caves.enabled ? caves.Network(CaveFrame.Planet(center, radius), this) : null;

    public bool TryGetSurfaceAltitudes(out float lo, out float hi)
    {
        lo = hi = 0f;
        return surface != null && surface.TryGetHeightBounds(out lo, out hi);
    }

    // roofScale: the blended Biome.densityPerMetre (1 for a non-biome surface),
    // only computed when asked, from the same weights the blend uses.
    float SampleCore(Vector3 p, float fw, bool wantRoofScale, out float roofScale)
    {
        roofScale = 1f;
        if (surface == null) return radius - Vector3.Distance(p, center);

        Vector3 rel = p - center;
        float dist = rel.magnitude;
        if (dist < 1e-5f) return radius; // exact center: degenerate, arbitrary but harmless

        float localHeight = dist - radius;
        Vector3 w = BlendWeights(rel);

        if (surface is BiomeDensityField bdf)
        {
            int n = bdf.BiomeCount;
            Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> br = stackalloc float[BiomeDensityField.MaxBiomes]; // relief factors, see BiomeDensityField.ComputeWeights
            // rel.normalized * radius, NOT rel -- biome selection must be a
            // function of WHERE ON THE SPHERE you are, not how high above it.
            // Feeding `rel` directly (briefly tried, as a misguided precision
            // tweak) makes selection drift by localHeight/regionScale ~= 0.2
            // cells over the terrain's height range. That sounds negligible,
            // but blendSharpness is ~200: the softmax is effectively an
            // argmax, so a 0.2-cell drift flips the winning biome anywhere two
            // biomes score within ~0.1 of each other -- a ~200m-wide band
            // around EVERY biome boundary. The visible result is one biome
            // stacked on top of another in the same column (frost caps
            // floating over canyon), which reads as a "monolith".
            bdf.ComputeWeights3D(rel.normalized * radius, bw, br, n);
            if (wantRoofScale) roofScale = bdf.DensityPerMetre(bw, n);

            float d = 0f;
            // The triplanar permutation is a rigid relabelling of axes, so
            // the sample spacing survives it unchanged -- fw passes straight
            // through to each face.
            if (w.x > kWeightEpsilon) d += w.x * bdf.SampleWithWeights(new Vector3(rel.z, localHeight, rel.y), bw, br, n, fw);
            if (w.y > kWeightEpsilon) d += w.y * bdf.SampleWithWeights(new Vector3(rel.x, localHeight, rel.z), bw, br, n, fw);
            if (w.z > kWeightEpsilon) d += w.z * bdf.SampleWithWeights(new Vector3(rel.x, localHeight, rel.y), bw, br, n, fw);
            return d;
        }

        float d2 = 0f;
        if (w.x > kWeightEpsilon) d2 += w.x * surface.Sample(new Vector3(rel.z, localHeight, rel.y), fw);
        if (w.y > kWeightEpsilon) d2 += w.y * surface.Sample(new Vector3(rel.x, localHeight, rel.z), fw);
        if (w.z > kWeightEpsilon) d2 += w.z * surface.Sample(new Vector3(rel.x, localHeight, rel.y), fw);
        return d2;
    }

    // Grid fill with a column cache (R2 of the 2026-12-16 terrain research
    // report; GPU twin: Shaders/Compute/DensityColumnCache.hlsl). Each
    // triplanar face samples the surface at a local (x, z) that depends on
    // only two of the grid's three indices -- face x at (rel.z, rel.y), face y
    // at (rel.x, rel.z), face z at (rel.x, rel.y) -- so a heightfield biome's
    // height is shared by a whole grid line. It is computed the first time a
    // voxel on that line needs it and reused for the rest. Everything else
    // (selection weights, volume leaves, caves) runs per point exactly as in
    // Sample, so the result is bit-identical to the per-point default.
    [ThreadStatic] static float[] t_lineHeights;

    public override void SampleGrid(Vector3 origin, int countX, int countY, int countZ, float step, float[] dest)
    {
        if (!(surface is BiomeDensityField bdf) || bdf.BiomeCount == 0)
        {
            base.SampleGrid(origin, countX, countY, countZ, step, dest);
            return;
        }
        int n = bdf.BiomeCount;
        int f0 = countZ * countY, f1 = countX * countZ, f2 = countX * countY;
        int need = (f0 + f1 + f2) * n;
        // Taken out of the thread-static slot while in use: a nested grid fill
        // on this thread (cave code querying the ground) gets its own array
        // instead of overwriting these lines.
        var heights = t_lineHeights;
        t_lineHeights = null;
        if (heights == null || heights.Length < need) heights = new float[need];
        heights.AsSpan(0, need).Fill(float.NaN);

        var cs = caves;
        bool carve = cs != null && cs.enabled;
        CaveNetwork net = null;
        if (carve)
        {
            t_carveFw = step;
            _uncarved ??= q => SampleUncarved(q, t_carveFw);
            net = cs.Network(CaveFrame.Planet(center, radius), this);
        }

        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        Span<float> br = stackalloc float[BiomeDensityField.MaxBiomes];
        int i = 0;
        for (int z = 0; z < countZ; z++)
            for (int y = 0; y < countY; y++)
                for (int x = 0; x < countX; x++, i++)
                {
                    // the same expression DensityField.SampleGrid passes to Sample
                    Vector3 p = origin + new Vector3(x, y, z) * step;
                    Vector3 rel = p - center;
                    float dist = rel.magnitude;
                    float d, roofScale = 1f;
                    if (dist < 1e-5f) d = radius; // exact center, as SampleCore
                    else
                    {
                        float localHeight = dist - radius;
                        Vector3 w = BlendWeights(rel);
                        bdf.ComputeWeights3D(rel.normalized * radius, bw, br, n);
                        if (carve) roofScale = bdf.DensityPerMetre(bw, n);
                        d = 0f;
                        if (w.x > kWeightEpsilon) d += w.x * bdf.SampleWithWeightsCached(new Vector3(rel.z, localHeight, rel.y), bw, br, n, step,
                                                                                         heights.AsSpan((y * countZ + z) * n, n));
                        if (w.y > kWeightEpsilon) d += w.y * bdf.SampleWithWeightsCached(new Vector3(rel.x, localHeight, rel.z), bw, br, n, step,
                                                                                         heights.AsSpan((f0 + z * countX + x) * n, n));
                        if (w.z > kWeightEpsilon) d += w.z * bdf.SampleWithWeightsCached(new Vector3(rel.x, localHeight, rel.y), bw, br, n, step,
                                                                                         heights.AsSpan((f0 + f1 + y * countX + x) * n, n));
                    }
                    if (carve)
                    {
                        t_carveFw = step; // a nested sample may have changed it
                        d = net.Carve(p, d, step, _uncarved, roofScale);
                    }
                    dest[i] = d;
                }
        t_lineHeights = heights;
    }

    // The ridge signal through the same triplanar face blend as Sample.
    public override float SurfaceRidge(Vector3 p, float fw)
    {
        if (surface == null) return 0f;
        Vector3 rel = p - center;
        float dist = rel.magnitude;
        if (dist < 1e-5f) return 0f;
        float localHeight = dist - radius;
        Vector3 w = BlendWeights(rel);
        float r = 0f;
        if (surface is BiomeDensityField bdf)
        {
            int n = bdf.BiomeCount;
            Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> br = stackalloc float[BiomeDensityField.MaxBiomes];
            bdf.ComputeWeights3D(rel.normalized * radius, bw, br, n);
            if (w.x > kWeightEpsilon) r += w.x * bdf.SurfaceRidgeWithWeights(new Vector3(rel.z, localHeight, rel.y), bw, br, n, fw);
            if (w.y > kWeightEpsilon) r += w.y * bdf.SurfaceRidgeWithWeights(new Vector3(rel.x, localHeight, rel.z), bw, br, n, fw);
            if (w.z > kWeightEpsilon) r += w.z * bdf.SurfaceRidgeWithWeights(new Vector3(rel.x, localHeight, rel.y), bw, br, n, fw);
            return r;
        }
        if (w.x > kWeightEpsilon) r += w.x * surface.SurfaceRidge(new Vector3(rel.z, localHeight, rel.y), fw);
        if (w.y > kWeightEpsilon) r += w.y * surface.SurfaceRidge(new Vector3(rel.x, localHeight, rel.z), fw);
        if (w.z > kWeightEpsilon) r += w.z * surface.SurfaceRidge(new Vector3(rel.x, localHeight, rel.y), fw);
        return r;
    }

    public override float SurfaceHardness(Vector3 p)
    {
        if (surface == null) return base.SurfaceHardness(p);
        Vector3 rel = p - center;

        if (surface is BiomeDensityField bdf)
        {
            int n = bdf.BiomeCount;
            Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
            bdf.ComputeWeights3D(rel.normalized * radius, bw, n); // see Sample() on why normalized*radius, not rel
            return bdf.SurfaceHardnessWithWeights(bw, n);
        }

        float localHeight = rel.magnitude - radius;
        Vector3 w = BlendWeights(rel);
        float h = 0f;
        if (w.x > kWeightEpsilon) h += w.x * surface.SurfaceHardness(new Vector3(rel.z, localHeight, rel.y));
        if (w.y > kWeightEpsilon) h += w.y * surface.SurfaceHardness(new Vector3(rel.x, localHeight, rel.z));
        if (w.z > kWeightEpsilon) h += w.z * surface.SurfaceHardness(new Vector3(rel.x, localHeight, rel.y));
        return h;
    }

    public override float GroundPrint(Vector3 p, Vector3 normal)
    {
        if (!(surface is BiomeDensityField bdf)) return base.GroundPrint(p, normal);
        Vector3 rel = p - center, up = rel.normalized;
        int n = bdf.BiomeCount;
        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        bdf.ComputeWeights3D(up * radius, bw, n);
        return bdf.GroundPrintWithWeights(bw, n, Vector3.Dot(normal, up), rel.magnitude - radius);
    }

    public override GroundType GroundAt(Vector3 p, Vector3 normal)
    {
        if (!(surface is BiomeDensityField bdf)) return null;
        Vector3 rel = p - center, up = rel.normalized;
        int n = bdf.BiomeCount;
        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        bdf.ComputeWeights3D(up * radius, bw, n);
        return bdf.GroundWithWeights(bw, n, Vector3.Dot(normal, up), rel.magnitude - radius);
    }

    // Same convention as the shader's triplanar blend (SandTerrain.shader):
    // weight each axis by how aligned the point's radial direction is with it.
    static Vector3 BlendWeights(Vector3 rel)
    {
        Vector3 w = new Vector3(Mathf.Abs(rel.x), Mathf.Abs(rel.y), Mathf.Abs(rel.z));
        float sum = w.x + w.y + w.z;
        return sum > 1e-6f ? w / sum : new Vector3(1f, 0f, 0f);
    }

    // The flat-world "min/max world Y" convention doesn't map onto a sphere
    // (there's no single fixed "up"); TryGetEmptySkip below is the real
    // skip test for planets. Left unimplemented so nothing accidentally
    // relies on it as a flat Y range.
    public override bool TryGetHeightBounds(out float minH, out float maxH)
    {
        minH = maxH = 0f;
        return false;
    }

    // Radial equivalent of the flat-world empty-chunk skip: solid material
    // can only exist within [radius+minH, radius+maxH] of center (minH/maxH
    // being the wrapped field's own height bounds, reused as "how far the
    // surface can sit above/below the nominal sphere"). A chunk whose AABB
    // distance-from-center range doesn't overlap that shell is provably all
    // air (too far) or all solid (too deep) -- skip it without sampling.
    // Without this, EVERY chunk in the clipmap box gets fully marched,
    // including chunks buried deep in the planet's interior or stranded far
    // out in empty space -- the single biggest cost of planet mode.
    // The radial band [rLo, rHi] that can contain surface. Everything nearer
    // the center is solid rock, everything beyond it is open sky. Public
    // because callers outside the mesher need it to answer "is this point
    // anywhere near the ground?" -- notably MCChunkManager's editor-time
    // generate, which otherwise happily centres the whole clipmap 1000 m deep
    // inside the planet and produces nothing.
    public bool TryGetSurfaceBand(out float rLo, out float rHi)
    {
        rLo = rHi = radius;
        if (surface == null || !surface.TryGetHeightBounds(out float minH, out float maxH)) return false;
        rLo = Mathf.Max(0f, radius + minH);
        rHi = radius + maxH;
        return true;
    }

    public override bool TryGetEmptySkip(Vector3 boxMin, Vector3 boxMax)
    {
        if (!TryGetSurfaceBand(out float rLo, out float rHi)) return false;

        float closestSq = ClosestDistanceSq(center, boxMin, boxMax);
        float farthestSq = FarthestDistanceSq(center, boxMin, boxMax);

        bool skip = farthestSq < rLo * rLo   // entire box closer to center than the shell -> all solid
                 || closestSq > rHi * rHi;   // entire box farther from center than the shell -> all air
        // Caves carve air into "all solid" rock: keep any chunk a cave can reach.
        if (skip && caves != null && caves.enabled
            && caves.Network(CaveFrame.Planet(center, radius), this).MayCarve(boxMin, boxMax)) return false;
        return skip;
    }

    static float ClosestDistanceSq(Vector3 p, Vector3 boxMin, Vector3 boxMax)
    {
        float dx = Mathf.Max(Mathf.Max(boxMin.x - p.x, 0f), p.x - boxMax.x);
        float dy = Mathf.Max(Mathf.Max(boxMin.y - p.y, 0f), p.y - boxMax.y);
        float dz = Mathf.Max(Mathf.Max(boxMin.z - p.z, 0f), p.z - boxMax.z);
        return dx * dx + dy * dy + dz * dz;
    }

    static float FarthestDistanceSq(Vector3 p, Vector3 boxMin, Vector3 boxMax)
    {
        float dx = Mathf.Max(Mathf.Abs(p.x - boxMin.x), Mathf.Abs(p.x - boxMax.x));
        float dy = Mathf.Max(Mathf.Abs(p.y - boxMin.y), Mathf.Abs(p.y - boxMax.y));
        float dz = Mathf.Max(Mathf.Abs(p.z - boxMin.z), Mathf.Abs(p.z - boxMax.z));
        return dx * dx + dy * dy + dz * dz;
    }

    // GPU acceleration: only supports wrapping a BiomeDensityField directly
    // (the shape SandTerrain's whole GPU dispatch hardcodes -- see the plan's
    // "hardcode the 3-level shape" decision). Any other `surface` type falls
    // back to pure CPU sampling for the whole world.
    public bool TryBuildGpuParams(out PlanetGpuParams planetParams, out BiomeBlendGpuParams blend,
                                   out LeafGpuParams[] leaves, out GpuFieldType[] fieldTypes, out float[] biases)
    {
        planetParams = new PlanetGpuParams { isPlanet = 1f, center = center, radius = radius };
        if (surface is BiomeDensityField biomeWorld && biomeWorld.TryBuildGpuLeaves(out blend, out leaves, out fieldTypes, out biases))
            return true;

        blend = default;
        leaves = null;
        fieldTypes = null;
        biases = null;
        return false;
    }
}
