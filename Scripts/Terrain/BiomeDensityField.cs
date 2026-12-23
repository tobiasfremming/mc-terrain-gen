using System;
using UnityEngine;

// Blends multiple biome DENSITY FIELDS into one continuous 3D terrain
// function. Members can be heightfields (dunes) or pure SDF-style volume
// fields (canyon, alien rock) — the blend is over densities:
//
//     D(p) = sum_b  w_b(x, z) * D_b(p)
//
// Architecture notes (why this can't crack or band):
//  - The result is a single continuous function of position, sampled
//    identically by every LOD, so all the existing watertightness guarantees
//    (Transvoxel seams, chunk borders) apply automatically. Gaps between
//    biomes are structurally impossible.
//  - Weights come from a SOFTMAX over per-biome low-frequency noise fields:
//    they always sum to 1 (full coverage), vary smoothly (no hard borders),
//    and adding a biome is just adding an entry to the list. `sharpness`
//    controls transition band width.
//  - Biome identity is never stored per vertex: the terrain shader and the
//    grass scatter evaluate the same selection from world position
//    (Shaders/Compute/BiomeSelect.hlsl mirrors ComputeWeights/ComputeWeights3D;
//    see BIOME_SHADING.md), so shading, grass and geometry agree on every
//    boundary. Vertex colour .a carries baked AO only.
//  - Performance: grid sampling goes through AddDensityColumn, so each member
//    caches its per-(x,z) work once per column, whatever kind of field it is.
[CreateAssetMenu(fileName = "BiomeWorld", menuName = "Marching Cubes/Biome World")]
public class BiomeDensityField : DensityField, ICaveGround
{
    [Tooltip("Up to MaxBiomes (8) entries; slot i is biome i everywhere (selection, shading globals, grass). Each entry is a Biome asset bundling terrain shape + surface material. Order only changes the region map, never which style renders a biome.")]
    public Biome[] biomes = new Biome[0];

    public int seed = 99;
    [Tooltip("Scale (m) of the biome regions.")]
    public float regionScale = 1400f;
    [Tooltip("Higher = narrower biome transition bands.")]
    public float sharpness = 12f;

    [Header("Biome edges")]
    [Tooltip("Metres. The height every biome's relief fades toward at its borders, so neighbours meet without a step. Keep it where the flat biomes sit (dune plain, sand basins, alpine meadow).")]
    public float edgeHeight = 0f;
    [Tooltip("Width of the relief fade in selection-noise units; 0 disables it. A biome has full relief where its selection score leads the runner-up by this much; at the border the lead is 0 and both sides are flat at edgeHeight. Independent of sharpness, so shading can stay crisp while heights ramp. About 60-80 m per side at 0.2 with regionScale 1000.")]
    [Range(0f, 1f)] public float edgeBand = 0.2f;

    [Header("Rendering")]
    [Tooltip("Material every chunk in this world renders with (e.g. SandTerrain.mat). All biomes here are shaded by ONE material/shader, cross-faded by vertex-baked weights -- swap this to point the whole world at a different terrain shader. Leave unset to fall back to whatever material is on the chunk prefab.")]
    public Material terrainMaterial;
    // Written only by Marching Cubes/Terrain/Build Style Variant Carriers. Hidden because an Inspector
    // object field draws a material's thumbnail, and each carrier's thumbnail compiles its own SandTerrain
    // variant (31-137 s of fxc). The Debug Inspector still shows the array.
    [HideInInspector]
    [Tooltip("Build-only: one SandTerrain material per shipped style mask, so player builds include those variants (TerrainStyleVariantCarriers). Never rendered.")]
    public Material[] styleVariantCarriers;

    // A lab-only layout (RockLab): biomes laid out as a grid of square tiles
    // instead of region noise. Tile k sits at column k % columns, row
    // k / columns, covering [col, col+1) x [row, row+1) * tileSize in world
    // (x, z) from the origin; tileBiome[k] is the biome SLOT it shows. Each
    // tile's indicator is a product of smoothsteps `border` metres wide
    // centred on its inner edges (outer edges extend to infinity), so the
    // indicators of neighbouring tiles sum to 1 across every shared edge.
    // FLAT worlds only: ComputeWeights3D (planets) ignores it.
    [Serializable]
    public struct LabTiles
    {
        public bool enabled;
        [Tooltip("Metres per tile side.")]
        public float tileSize;
        [Tooltip("Metres. Width of the blend band centred on each inner tile edge.")]
        public float border;
        [Tooltip("Tiles per row; tile k is at column k % columns, row k / columns.")]
        public int columns;
        [Tooltip("Biome slot shown by each tile, at most MaxLabTiles (8) entries; extra entries are ignored.")]
        public int[] tileBiome;
    }

    [Header("Lab")]
    [Tooltip("Lab-only tiled biome layout (RockLab). Off in every real world; flat worlds only (a PlanetField ignores it).")]
    public LabTiles labTiles;

    [Header("Caves")]
    [Tooltip("Cave network carved into this world when it is used directly as a flat world (Config/CaveSettings.asset). Ignored when a PlanetField wraps this world: the planet carves in its own frame. Empty or disabled = no caves, bit-identical densities.")]
    public CaveSettings caves;

    [Header("Material stack")]
    [Tooltip("Lapse rate, latitude range and snow softness for the terrain material climate (TerrainClimate).")]
    public TerrainClimateSettings climate = new TerrainClimateSettings();
    [Tooltip("The terrain texture layers (Config/TerrainLayers/TerrainLayerTable.asset); assigned by Marching Cubes/Build/Terrain Layers when empty.")]
    public TerrainLayerTable layerTable;

    const int kMaxBiomes = 8;
    public const int MaxBiomes = kMaxBiomes;
    public int BiomeCount => Mathf.Min(biomes.Length, kMaxBiomes);

    // The field in slot i, or null. Exposed for the one case where
    // TryBuildGpuLeaves' fixed LeafGpuParams is not the whole story:
    // LSystemGroveField also needs a per-dispatch capsule atlas uploaded, so
    // TerrainGpuSampler has to find the instance, not just its params.
    public DensityField FieldAt(int i) => (uint)i < (uint)BiomeCount ? Field(i) : null;

    bool _nullSlotWarned;

    protected override void OnValidate()
    {
        base.OnValidate();
        // Loud, not silent: the density blend, the shader's selection loop and
        // the published biome table all stop at MaxBiomes. Anything past it is
        // ignored everywhere, so say so here instead of shading it as biome 0.
        if (biomes != null && biomes.Length > kMaxBiomes)
            Debug.LogWarning($"[BiomeDensityField] '{name}': {biomes.Length} biomes assigned but only the first {kMaxBiomes} are used (MaxBiomes).", this);
        _nullSlotWarned = false; // biomes[] may have just been fixed -- allow a fresh warning if not
        if (labTiles.tileBiome != null && labTiles.tileBiome.Length > MaxLabTiles)
            Debug.LogWarning($"[BiomeDensityField] '{name}': labTiles.tileBiome has {labTiles.tileBiome.Length} tiles but only the first {MaxLabTiles} are used (MaxLabTiles).", this);
    }

    // An unassigned slot here doesn't just skip that biome -- it silently
    // takes TryGetHeightBounds/TryGetEmptySkip/TryBuildGpuLeaves down with it
    // for the WHOLE world (see their own comments), degrading spawn-altitude
    // accuracy, chunk-skip perf, and GPU acceleration all at once with no
    // other diagnostic anywhere. Warn once so a resized-but-not-yet-filled
    // biomes[] array doesn't look like three unrelated mystery slowdowns.
    DensityField Field(int i)
    {
        if (biomes[i] == null)
        {
            if (!_nullSlotWarned)
            {
                _nullSlotWarned = true;
                Debug.LogWarning($"[BiomeDensityField] '{name}': biomes[{i}] is unassigned -- " +
                    "falling back to slow CPU-only generation (no GPU acceleration, no chunk-skip, " +
                    "conservative spawn altitude) until every slot has a Biome assigned.", this);
            }
            return null;
        }
        return biomes[i].terrain;
    }

    // Thread-safe: pure math on stack memory, no shared scratch. Public for
    // PlantScatter, which accepts a candidate plant with probability equal
    // to its biome's weight at that spot.
    public void ComputeWeights(float wx, float wz, Span<float> w, int n)
    {
        Span<float> relief = stackalloc float[kMaxBiomes];
        ComputeWeights(wx, wz, w, relief, n);
    }

    // Same, plus each biome's RELIEF factor: 1 where the biome leads the
    // runner-up by edgeBand or more in raw selection score, 0 at and beyond
    // the border. Only the leading biome ever has a positive lead, so at most
    // one entry is non-zero; the blend uses it to fade that biome's terrain
    // toward the flat edgeHeight plane. Mirrored by MC_BiomeWeightsFlatRelief
    // in Shaders/Compute/BiomeSelect.hlsl.
    public void ComputeWeights(float wx, float wz, Span<float> w, Span<float> relief, int n)
    {
        if (labTiles.enabled && GetLabTileLayout(out LabTileLayout lt))
        {
            LabTileWeights(wx, wz, lt, w, relief, n);
            return;
        }
        uint s = unchecked((uint)seed);
        for (int i = 0; i < n; i++)
            w[i] = TerrainNoise.Fbm(wx / regionScale + i * 13.7f, wz / regionScale - i * 7.3f,
                                    2, s + (uint)(i * 191)) + (biomes[i] != null ? biomes[i].bias : -10f);
        FinishWeights(w, relief, n);
    }

    // ---- lab tiles -------------------------------------------------------
    //
    // With labTiles on, the weights ARE the smooth tile indicators: T_j sums
    // the indicators of the tiles showing slot j (floored at kLabTileFloor,
    // the "far" value of slots with no tile here) and w_j = T_j / sum(T). The
    // region-noise softmax is bypassed on purpose: at a real world's sharpness
    // (150) it would turn the border band into a sub-metre step. Relief
    // follows the same rule as FinishWeights, the leader's lead over the
    // runner-up, but measured in indicator units: smoothstep(0, 1, T1 - T2),
    // so a tile is flat at edgeHeight on its edge and reaches full relief at
    // the inner end of the border band (border / 2 in from the edge).
    // edgeBand = 0 still disables the fade. Mirrored by MC_LabTileWeights in
    // Shaders/Compute/BiomeSelect.hlsl; both read the sanitised layout below.

    public const int MaxLabTiles = 8;
    const float kLabTileFloor = 1e-4f;

    // The sanitised layout every consumer (CPU, compute, shading globals) uses.
    public struct LabTileLayout
    {
        public int count;      // tiles in use, 1..MaxLabTiles
        public float tileSize;
        public float border;   // clamped to [1e-3, tileSize]
        public int columns;
        public int slot0, slot1, slot2, slot3, slot4, slot5, slot6, slot7; // -1 = no tile
        public int Slot(int k)
        {
            switch (k)
            {
                case 0: return slot0; case 1: return slot1; case 2: return slot2; case 3: return slot3;
                case 4: return slot4; case 5: return slot5; case 6: return slot6; case 7: return slot7;
                default: return -1;
            }
        }
    }

    // False when the tiles are off or unusable (no tiles, tileSize or columns
    // <= 0); the region noise is used then.
    public bool GetLabTileLayout(out LabTileLayout layout)
    {
        layout = default;
        layout.slot0 = layout.slot1 = layout.slot2 = layout.slot3 = -1;
        layout.slot4 = layout.slot5 = layout.slot6 = layout.slot7 = -1;
        var t = labTiles;
        if (!t.enabled || t.tileBiome == null || t.tileBiome.Length == 0 ||
            !(t.tileSize > 0f) || t.columns <= 0)
            return false;
        layout.count = Mathf.Min(t.tileBiome.Length, MaxLabTiles);
        layout.tileSize = t.tileSize;
        layout.border = Mathf.Clamp(t.border, 1e-3f, t.tileSize);
        layout.columns = t.columns;
        int[] b = t.tileBiome;
        int c = layout.count;
        layout.slot0 = c > 0 ? b[0] : -1; layout.slot1 = c > 1 ? b[1] : -1;
        layout.slot2 = c > 2 ? b[2] : -1; layout.slot3 = c > 3 ? b[3] : -1;
        layout.slot4 = c > 4 ? b[4] : -1; layout.slot5 = c > 5 ? b[5] : -1;
        layout.slot6 = c > 6 ? b[6] : -1; layout.slot7 = c > 7 ? b[7] : -1;
        return true;
    }

    // Centre of tile k in world (x, z): where RockLab's teleports land.
    public Vector2 LabTileCentre(int k)
    {
        int cols = Mathf.Max(1, labTiles.columns);
        return new Vector2((k % cols + 0.5f) * labTiles.tileSize, (k / cols + 0.5f) * labTiles.tileSize);
    }

    static float LabTileIndicator(int k, float wx, float wz, in LabTileLayout lt)
    {
        int cols = lt.columns;
        int col = k % cols, row = k / cols;
        float ts = lt.tileSize, h = 0.5f * lt.border;
        float x0 = col * ts, x1 = x0 + ts, z0 = row * ts, z1 = z0 + ts;
        // An edge with no neighbouring tile extends to infinity.
        float ix = col == 0 ? 1f : TerrainNoise.Smoothstep(x0 - h, x0 + h, wx);
        if (col < cols - 1 && k + 1 < lt.count) ix *= 1f - TerrainNoise.Smoothstep(x1 - h, x1 + h, wx);
        float iz = row == 0 ? 1f : TerrainNoise.Smoothstep(z0 - h, z0 + h, wz);
        if (k + cols < lt.count) iz *= 1f - TerrainNoise.Smoothstep(z1 - h, z1 + h, wz);
        return ix * iz;
    }

    void LabTileWeights(float wx, float wz, in LabTileLayout lt, Span<float> w, Span<float> relief, int n)
    {
        Span<float> ind = stackalloc float[MaxLabTiles];
        for (int k = 0; k < lt.count; k++) ind[k] = LabTileIndicator(k, wx, wz, lt);
        float maxT = float.MinValue, secondT = float.MinValue;
        for (int j = 0; j < n; j++)
        {
            float T = 0f;
            for (int k = 0; k < lt.count; k++)
                if (lt.Slot(k) == j) T += ind[k];
            w[j] = T;
            if (T > maxT) { secondT = maxT; maxT = T; }
            else if (T > secondT) secondT = T;
        }
        float sum = 0f;
        for (int j = 0; j < n; j++)
        {
            float T = w[j];
            float lead = T >= maxT ? T - secondT : T - maxT;
            relief[j] = edgeBand > 0f ? TerrainNoise.Smoothstep(0f, 1f, lead) : 1f;
            w[j] = Mathf.Max(T, kLabTileFloor);
            sum += w[j];
        }
        for (int j = 0; j < n; j++) w[j] /= sum;
    }

    // Shader-global form of the layout (see BiomeSelectGlobals.hlsl):
    // layout = (count, tileSize, border, columns), slots0/1 = tile slots 0..3 / 4..7.
    // count 0 = off.
    public void GetLabTileVectors(out Vector4 layout, out Vector4 slots0, out Vector4 slots1)
    {
        if (!GetLabTileLayout(out LabTileLayout lt))
        {
            layout = Vector4.zero;
            slots0 = slots1 = new Vector4(-1f, -1f, -1f, -1f);
            return;
        }
        layout = new Vector4(lt.count, lt.tileSize, lt.border, lt.columns);
        slots0 = new Vector4(lt.slot0, lt.slot1, lt.slot2, lt.slot3);
        slots1 = new Vector4(lt.slot4, lt.slot5, lt.slot6, lt.slot7);
    }

    // Softmax over the raw scores in w (in place) and the relief factors.
    void FinishWeights(Span<float> w, Span<float> relief, int n)
    {
        float maxA = float.MinValue, secondA = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            float a = w[i];
            if (a > maxA) { secondA = maxA; maxA = a; }
            else if (a > secondA) secondA = a;
        }
        float sum = 0f;
        for (int i = 0; i < n; i++)
        {
            float a = w[i];
            // lead over the best OTHER biome: positive only for the leader
            float lead = a >= maxA ? a - secondA : a - maxA;
            relief[i] = edgeBand > 0f ? TerrainNoise.Smoothstep(0f, edgeBand, lead) : 1f;
            w[i] = Mathf.Exp(sharpness * (a - maxA));
            sum += w[i];
        }
        for (int i = 0; i < n; i++) w[i] /= sum;
    }

    // Sphere-coherent counterpart of ComputeWeights, for PlanetField: biome
    // SELECTION as a function of a single 3D position (e.g. a point on the
    // planet's surface, dir.normalized * radius), instead of a 2D (x,z)
    // position. PlanetField's triplanar wrap evaluates each biome's own
    // terrain SHAPE via 3 different per-face flat projections (needed for
    // watertightness -- see PlanetField.cs), but if biome selection also
    // went through those same 3 independent per-face (x,z) projections, the
    // result would be 3 UNRELATED biome patterns stitched together, visibly
    // mismatched near the triplanar transition bands. Using one 3D noise
    // field for selection instead means every face agrees on which biome is
    // where -- only each biome's shape still varies per face, as intended.
    // `pos` divides by regionScale exactly like the 2D case's wx/wz, so
    // regionScale keeps the same "meters per biome region" meaning in both
    // flat and globe modes.
    public void ComputeWeights3D(Vector3 pos, Span<float> w, int n)
    {
        Span<float> relief = stackalloc float[kMaxBiomes];
        ComputeWeights3D(pos, w, relief, n);
    }

    // Lab tiles (labTiles) are a flat-world feature and deliberately not
    // applied here: a PlanetField keeps its sphere selection.
    public void ComputeWeights3D(Vector3 pos, Span<float> w, Span<float> relief, int n)
    {
        uint s = unchecked((uint)seed);
        Vector3 q = pos / regionScale;
        for (int i = 0; i < n; i++)
            w[i] = TerrainNoise.Fbm3(q.x + i * 13.7f, q.y - i * 7.3f, q.z + i * 5.1f,
                                     2, s + (uint)(i * 191)) + (biomes[i] != null ? biomes[i].bias : -10f);
        FinishWeights(w, relief, n);
    }

    // Density blend using externally supplied weights (e.g. from
    // ComputeWeights3D) instead of computing them from p.x/p.z -- same
    // skip-and-renormalize logic as Sample().
    public float SampleWithWeights(Vector3 p, ReadOnlySpan<float> w, int n, float fw)
    {
        float d = 0f, used = 0f;
        for (int i = 0; i < n; i++)
        {
            if (w[i] < 0.004f || Field(i) == null) continue;
            d += w[i] * Field(i).Sample(p, fw);
            used += w[i];
        }
        return used > 0f ? d / used : -p.y;
    }

    // The blend proper: each biome's density is first faded toward the flat
    // edgeHeight plane by its relief factor (see ComputeWeights), THEN
    // weighted. At a border both sides have zero relief, so the heights meet
    // exactly; inside a region relief is 1 and this is the plain blend.
    // Mirrored by EvaluateBiomeBlendWithRelief in DensityBiomeBlend.hlsl.
    public float SampleWithWeights(Vector3 p, ReadOnlySpan<float> w, ReadOnlySpan<float> relief, int n, float fw)
    {
        float d = 0f, used = 0f;
        float plane = edgeHeight - p.y;
        for (int i = 0; i < n; i++)
        {
            if (w[i] < 0.004f || Field(i) == null) continue;
            float r = relief[i];
            float di = r > 0f ? Field(i).Sample(p, fw) : 0f;
            d += w[i] * (r * di + (1f - r) * plane);
            used += w[i];
        }
        return used > 0f ? d / used : -p.y;
    }

    // SampleWithWeights with a per-line height cache (PlanetField.SampleGrid):
    // heights[i] holds biome i's heightfield height at (p.x, p.z) once
    // computed, NaN until then. A HeightDensityField's Sample is
    // HeightAt(x, z) - y (+ Extra3DAt), so taking the height from the cache
    // gives the same float as calling Sample; every other field is sampled
    // as usual. Same loop, same order as SampleWithWeights above.
    public float SampleWithWeightsCached(Vector3 p, ReadOnlySpan<float> w, ReadOnlySpan<float> relief, int n, float fw,
                                         Span<float> heights)
    {
        float d = 0f, used = 0f;
        float plane = edgeHeight - p.y;
        for (int i = 0; i < n; i++)
        {
            if (w[i] < 0.004f || Field(i) == null) continue;
            float r = relief[i];
            float di = 0f;
            if (r > 0f)
            {
                if (Field(i) is HeightDensityField hf)
                {
                    float h = heights[i];
                    if (float.IsNaN(h)) heights[i] = h = hf.HeightAt(p.x, p.z, fw);
                    di = h - p.y;
                    if (hf.Has3D) di += hf.Extra3DAt(p.x, p.y, p.z, fw);
                }
                else di = Field(i).Sample(p, fw);
            }
            d += w[i] * (r * di + (1f - r) * plane);
            used += w[i];
        }
        return used > 0f ? d / used : -p.y;
    }

    // Ridge signal blended exactly as SampleWithWeights blends density: each
    // biome's ridge times its weight and relief, over the used weight.
    public float SurfaceRidgeWithWeights(Vector3 p, ReadOnlySpan<float> w, ReadOnlySpan<float> relief, int n, float fw)
    {
        float r = 0f, used = 0f;
        for (int i = 0; i < n; i++)
        {
            if (w[i] < 0.004f || Field(i) == null) continue;
            if (relief[i] > 0f) r += w[i] * relief[i] * Field(i).SurfaceRidge(p, fw);
            used += w[i];
        }
        return used > 0f ? r / used : 0f;
    }

    public override float SurfaceRidge(Vector3 p, float fw)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) return 0f;
        Span<float> w = stackalloc float[kMaxBiomes];
        Span<float> relief = stackalloc float[kMaxBiomes];
        ComputeWeights(p.x, p.z, w, relief, n);
        return SurfaceRidgeWithWeights(p, w, relief, n, fw);
    }

    // SurfaceHardness using externally supplied weights -- a pure function of
    // the weight vector (no position-dependent per-biome term), so unlike
    // SampleWithWeights it doesn't need a `p`.
    public float SurfaceHardnessWithWeights(ReadOnlySpan<float> w, int n)
    {
        float h = 0f;
        for (int i = 0; i < n; i++)
            if (biomes[i] != null) h += w[i] * biomes[i].hardness;
        return h;
    }

    static readonly Func<GroundType, float> kPrint = g => g.Print;

    // How deep a foot sinks, with weights from outside. upness: the normal along up; height: m over the sea
    public float GroundPrintWithWeights(ReadOnlySpan<float> w, int n, float upness, float height)
    {
        float print = 1f - SurfaceHardnessWithWeights(w, n);
        for (int i = 0; i < n; i++)
        {
            var b = biomes[i];
            if (b != null && b.land != null && b.land.Blend(upness, height, kPrint, out float own)) print += w[i] * (own - (1f - b.hardness));
        }
        return Mathf.Clamp01(print);
    }

    // The ground of the biome that weighs most
    public GroundType GroundWithWeights(ReadOnlySpan<float> w, int n, float upness, float height)
    {
        int best = -1;
        for (int i = 0; i < n; i++) if (biomes[i] != null && (best < 0 || w[i] > w[best])) best = i;
        var land = best >= 0 ? biomes[best].land : null;
        return land != null && land.Whole ? land.Main(upness, height) : null;
    }

    public override float GroundPrint(Vector3 p, Vector3 normal)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) return base.GroundPrint(p, normal);
        Span<float> w = stackalloc float[kMaxBiomes];
        ComputeWeights(p.x, p.z, w, n);
        return GroundPrintWithWeights(w, n, normal.y, p.y);
    }

    public override GroundType GroundAt(Vector3 p, Vector3 normal)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) return null;
        Span<float> w = stackalloc float[kMaxBiomes];
        ComputeWeights(p.x, p.z, w, n);
        return GroundWithWeights(w, n, normal.y, p.y);
    }

    // ---- caves (flat frame). SampleWithWeights stays cave-free: PlanetField
    // calls it per triplanar face and carves once, in its own frame. ----
    [ThreadStatic] static float t_carveFw;
    Func<Vector3, float> _uncarved;

    CaveNetwork ActiveCaves()
    {
        var cs = caves;
        return cs != null && cs.enabled ? cs.Network(CaveFrame.Flat, this) : null;
    }

    // The cave network this world carves with (null without enabled caves).
    public CaveNetwork CaveNetworkOrNull() => ActiveCaves();

    Func<Vector3, float> UncarvedAt(float fw)
    {
        t_carveFw = fw;
        return _uncarved ??= q => SampleUncarved(q, t_carveFw);
    }

    public override float Sample(Vector3 p, float fw)
    {
        var net = ActiveCaves();
        float d = SampleCore(p, fw, true, out float roofScale);
        CaveLight.SetBase(d, roofScale);   // Task 7A: the mesher's sky visibility
        if (net == null) return d;
        return net.Carve(p, d, fw, UncarvedAt(fw), roofScale);
    }

    // The blend without caves (the pre-cave Sample, unchanged).
    public float SampleUncarved(Vector3 p, float fw) => SampleCore(p, fw, false, out _);

    // ICaveGround (lake basin rims, Task 4c): flat frame, altitude = y.
    public bool TryGetSurfaceAltitudes(out float lo, out float hi) => TryGetHeightBounds(out lo, out hi);

    // Blended Biome.densityPerMetre over the given selection weights: caves
    // scale their roof thresholds by it (CaveNetwork.Carve's roofScale).
    public float DensityPerMetre(ReadOnlySpan<float> w, int n)
    {
        float s = 0f, sw = 0f;
        for (int i = 0; i < n; i++)
        {
            if (biomes[i] == null) continue;
            s += w[i] * biomes[i].densityPerMetre;
            sw += w[i];
        }
        return sw > 0f ? s / sw : 1f;
    }

    float SampleCore(Vector3 p, float fw, bool wantRoofScale, out float roofScale)
    {
        roofScale = 1f;
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) return -p.y;

        Span<float> w = stackalloc float[kMaxBiomes];
        Span<float> relief = stackalloc float[kMaxBiomes];
        ComputeWeights(p.x, p.z, w, relief, n);
        if (wantRoofScale) roofScale = DensityPerMetre(w, n);

        // Skip negligible biomes and renormalize — still a pure function of
        // position, so all LODs agree exactly.
        return SampleWithWeights(p, w, relief, n, fw);
    }

    // Grid sampling: weights once per column, then each member fills the
    // column through its own cached fast path.
    public override void SampleGrid(Vector3 origin, int countX, int countY, int countZ, float step, float[] dest)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        Span<float> w = stackalloc float[kMaxBiomes];
        Span<float> relief = stackalloc float[kMaxBiomes];

        for (int z = 0; z < countZ; z++)
        {
            float wz = origin.z + z * step;
            for (int x = 0; x < countX; x++)
            {
                float wx = origin.x + x * step;
                int colIdx = z * countY * countX + x;

                float used = 0f, flat = 0f;
                if (n > 0)
                {
                    ComputeWeights(wx, wz, w, relief, n);
                    for (int i = 0; i < n; i++)
                        if (w[i] >= 0.004f && Field(i) != null)
                        {
                            used += w[i];
                            flat += w[i] * (1f - relief[i]);
                        }
                }

                // start from the faded-out share of the flat edge plane (or
                // bare -y when nothing contributes); same formula as
                // SampleWithWeights per sample
                float c0 = used > 0f ? flat / used : 0f;
                int idx = colIdx;
                for (int y = 0; y < countY; y++)
                {
                    float wy = origin.y + y * step;
                    dest[idx] = used > 0f ? c0 * (edgeHeight - wy) : -wy;
                    idx += countX;
                }

                if (used > 0f)
                    for (int i = 0; i < n; i++)
                        if (w[i] >= 0.004f && relief[i] > 0f && Field(i) != null)
                            Field(i).AddDensityColumn(wx, wz, origin.y, step, countY,
                                                      w[i] * relief[i] / used, dest, colIdx, countX, step);
            }
        }

        // Caves: the same per-point carve Sample applies, on the finished
        // uncarved values. Skipped outright when the grid's y range lies
        // outside every altitude a cave can reach.
        var net = ActiveCaves();
        if (net == null) return;
        float yTop = origin.y + (countY - 1) * step;
        if (yTop < net.BandLow || origin.y > net.SkyTop) return;
        var baseAt = UncarvedAt(step);
        for (int z = 0; z < countZ; z++)
            for (int x = 0; x < countX; x++)
            {
                float wx = origin.x + x * step, wz = origin.z + z * step;
                float roofScale = 1f;
                if (n > 0)
                {
                    ComputeWeights(wx, wz, w, relief, n);
                    roofScale = DensityPerMetre(w, n);
                }
                int idx = z * countY * countX + x;
                for (int y = 0; y < countY; y++, idx += countX)
                    dest[idx] = net.Carve(new Vector3(wx, origin.y + y * step, wz), dest[idx], step, baseAt, roofScale);
            }
    }

    // Fast 2D gradient when every active biome is a plain heightfield
    // (d/dy is exactly -1 there); full 3D central differences otherwise.
    // Both formulas agree exactly where the choice flips, so no seams.
    public override Vector3 Gradient(Vector3 p, float eps, float fw)
    {
        // Caves: central differences of the carved Sample, but only where a
        // stencil point is actually carved. Everywhere else the carved and
        // uncarved samples are equal and the pre-cave path below runs, so
        // normals away from caves stay bit-identical to caves off.
        var net = ActiveCaves();
        if (net != null && p.y + eps >= net.BandLow && p.y - eps <= net.SkyTop
            && TryCarvedGradient(net, p, eps, fw, out Vector3 carved))
            return carved;
        return GradientUncarved(p, eps, fw);
    }

    // The six base.Gradient stencil samples, carved. True (with the
    // central-difference gradient of the carved field) if any of them differs
    // from its uncarved value; false if none is carved.
    bool TryCarvedGradient(CaveNetwork net, Vector3 p, float eps, float fw, out Vector3 g)
    {
        Span<float> c = stackalloc float[6];
        var baseAt = UncarvedAt(fw);
        bool any = false;
        for (int i = 0; i < 6; i++)
        {
            float o = (i & 1) == 0 ? eps : -eps;
            Vector3 q = p + (i < 2 ? new Vector3(o, 0, 0) : i < 4 ? new Vector3(0, o, 0) : new Vector3(0, 0, o));
            float d = SampleCore(q, fw, true, out float roofScale);
            c[i] = net.Carve(q, d, fw, baseAt, roofScale);
            if (c[i] != d) any = true;
        }
        g = any ? new Vector3(c[0] - c[1], c[2] - c[3], c[4] - c[5]) / (2f * eps) : default;
        return any;
    }

    // The pre-cave Gradient, on the uncarved field.
    Vector3 GradientUncarved(Vector3 p, float eps, float fw)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n > 0)
        {
            Span<float> w = stackalloc float[kMaxBiomes];
            ComputeWeights(p.x, p.z, w, n);
            bool pure2D = true;
            for (int i = 0; i < n && pure2D; i++)
            {
                if (w[i] < 0.004f || Field(i) == null) continue;
                if (!(Field(i) is HeightDensityField hf) || hf.Has3D) pure2D = false;
            }
            if (pure2D)
            {
                float dx = SampleUncarved(new Vector3(p.x + eps, p.y, p.z), fw) - SampleUncarved(new Vector3(p.x - eps, p.y, p.z), fw);
                float dz = SampleUncarved(new Vector3(p.x, p.y, p.z + eps), fw) - SampleUncarved(new Vector3(p.x, p.y, p.z - eps), fw);
                return new Vector3(dx / (2f * eps), -1f, dz / (2f * eps));
            }
        }
        // 6-sample central differences (base.Gradient's formula)
        float gx = SampleUncarved(p + new Vector3(eps, 0, 0), fw) - SampleUncarved(p - new Vector3(eps, 0, 0), fw);
        float gy = SampleUncarved(p + new Vector3(0, eps, 0), fw) - SampleUncarved(p - new Vector3(0, eps, 0), fw);
        float gz = SampleUncarved(p + new Vector3(0, 0, eps), fw) - SampleUncarved(p - new Vector3(0, 0, eps), fw);
        return new Vector3(gx, gy, gz) / (2f * eps);
    }

    // Weighted surface hardness: 0 soft sand .. 1 hard rock, blending smoothly
    // across biome transitions (footprints gradually fade out approaching rock).
    public override float SurfaceHardness(Vector3 p)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) return 0f;
        Span<float> w = stackalloc float[kMaxBiomes];
        ComputeWeights(p.x, p.z, w, n);
        float h = 0f;
        for (int i = 0; i < n; i++)
            if (biomes[i] != null) h += w[i] * biomes[i].hardness;
        return h;
    }

    public override bool TryGetHeightBounds(out float minH, out float maxH)
    {
        minH = float.MaxValue; maxH = float.MinValue;
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        if (n == 0) { minH = maxH = 0f; return false; }
        for (int i = 0; i < n; i++)
        {
            if (Field(i) == null || !Field(i).TryGetHeightBounds(out float lo, out float hi))
                return false;
            // An inverted pair (lo > hi, the old negative-amplitude bug) would
            // contribute nothing to the min/max below and let the empty-chunk
            // skip cut that biome's surface off. Treat it as the band it spans.
            if (lo > hi) { float t = lo; lo = hi; hi = t; }
            minH = Mathf.Min(minH, lo);
            maxH = Mathf.Max(maxH, hi);
        }
        // the blend is a convex combination of the member densities and, near
        // borders, the flat edge plane
        if (edgeBand > 0f)
        {
            minH = Mathf.Min(minH, edgeHeight - 1f);
            maxH = Mathf.Max(maxH, edgeHeight + 1f);
        }
        return true;
    }

    // Caves carve air into rock the height bounds call solid: a box a cave
    // can reach is never skipped.
    public override bool TryGetEmptySkip(Vector3 boxMin, Vector3 boxMax)
    {
        if (!base.TryGetEmptySkip(boxMin, boxMax)) return false;
        var net = ActiveCaves();
        return net == null || !net.MayCarve(boxMin, boxMax);
    }

    // GPU acceleration: resolves every active biome's terrain field to a
    // known leaf GPU type and packs everything needed to reproduce
    // ComputeWeights + the per-biome blend on the GPU (see
    // Shaders/Compute/DensityBiomeBlend.hlsl's EvaluateBiomeBlend). Returns
    // false (and leaves the out params unusable) if ANY active biome's field
    // isn't GPU-capable -- per the plan, this world must fall back to
    // pure-CPU sampling entirely rather than mixing GPU/CPU per biome, which
    // risks ULP-level cracks at chunk boundaries between differently-shaded
    // biome regions.
    public bool TryBuildGpuLeaves(out BiomeBlendGpuParams blend, out LeafGpuParams[] leaves,
                                   out GpuFieldType[] fieldTypes, out float[] biases)
    {
        int n = Mathf.Min(biomes.Length, kMaxBiomes);
        blend = new BiomeBlendGpuParams { seed = seed, regionScale = regionScale, sharpness = sharpness, biomeCount = n,
                                          edgeHeight = edgeHeight, edgeBand = edgeBand };
        GetLabTileVectors(out Vector4 lab, out Vector4 lab0, out Vector4 lab1);
        blend.labTileCount = lab.x; blend.labTileSize = lab.y; blend.labTileBorder = lab.z; blend.labTileColumns = lab.w;
        blend.labTile0 = lab0.x; blend.labTile1 = lab0.y; blend.labTile2 = lab0.z; blend.labTile3 = lab0.w;
        blend.labTile4 = lab1.x; blend.labTile5 = lab1.y; blend.labTile6 = lab1.z; blend.labTile7 = lab1.w;
        leaves = new LeafGpuParams[kMaxBiomes];
        fieldTypes = new GpuFieldType[kMaxBiomes];
        biases = new float[kMaxBiomes];
        for (int i = 0; i < kMaxBiomes; i++) fieldTypes[i] = GpuFieldType.None;

        for (int i = 0; i < n; i++)
        {
            var field = Field(i);
            if (field == null || field.GpuType == GpuFieldType.None) return false;
            leaves[i] = field.ToGpuLeafParams();
            fieldTypes[i] = field.GpuType;
            biases[i] = biomes[i] != null ? biomes[i].bias : -10f;
        }
        return true;
    }
}
