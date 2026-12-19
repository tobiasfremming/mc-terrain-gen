using System.Runtime.InteropServices;
using UnityEngine;

// GPU-side counterparts of the density field hierarchy -- see the "GPU
// Compute-Shader Acceleration for Terrain Density Fields" plan. Struct
// layouts here MUST match Shaders/Compute/Density{Dune,Alien,Canyon,Frost}.hlsl's
// structs field-for-field (same order, same count) -- StructuredBuffer
// layout is positional, not name-matched. If you add/remove/reorder a field
// on one side, mirror it on the other immediately.

// Matches SandTerrain.shader's Biome.SurfaceStyle-driven dispatch pattern,
// applied to density instead of shading. Values must match the
// MC_FIELDTYPE_* defines in DensityBiomeBlend.hlsl.
public enum GpuFieldType
{
    None = -1, // not GPU-capable; BiomeDensityField/PlanetField fall back to CPU-only for the whole world if any biome slot resolves to this
    Dune = 0,
    Alien = 1,
    Canyon = 2,
    Frost = 3,
    Grove = 4,
    Dolomite = 5,
    Eroded = 6,
    PebbleCanyon = 7,   // PebbleCanyonField (Shane's Desert Canyon), DensityPebbleCanyon.hlsl
    Sulfur = 8,         // SulfurField (ground + XT95 rock formations), SulfurCommon.hlsl
}

[StructLayout(LayoutKind.Sequential)]
public struct DuneGpuParams
{
    public float seed;
    public float windDegrees;
    public float baseHeight;
    public float megaWavelength;
    public float megaHeight;
    public float megaSinuosity;
    public float megaSegmentation;
    public float secondaryWavelength;
    public float secondaryHeight;
    public float secondaryWindOffset;
    public float secondarySinuosity;
    public float secondarySegmentation;
    public float secondaryPatchScale;
    public float rippleWavelength;
    public float rippleHeight;
    public float supplyScale;
    public float sizeVariationScale;
    public float plainScale;
    public float plainAmplitude;
}

[StructLayout(LayoutKind.Sequential)]
public struct AlienGpuParams
{
    public float seed;
    public float latticeFreq;
    public float lattice1Amp;
    public float lattice2Amp;
    public float hillAmp;
    public float wallDetailFreq;
    public float enableTunnel;
    public float pathAmpA;
    public float pathFreqA;
    public float pathAmpB;
    public float pathFreqB;
    public float pathDriftAmp;
    public float pathDriftFreq;
    public float tunnelRadiusX;
    public float tunnelRadiusY;
    public float tunnelBlend;
    public float pebbleScale;
    public float pebbleAmp;
    public float tnlPebbleOffset;
    public float tunnelReinforce;
}

[StructLayout(LayoutKind.Sequential)]
public struct CanyonGpuParams
{
    public float seed;
    public float floorHeight;
    public float thScale;
    public float thLo;
    public float thHi;
    public float peakScale;
    public float peakBase;
    public float peakRange;
    public float detailScale;
    public float detailAmp;
    public float rrScale;
    public float rrAmp;
    public float disScale;
    public float disSquash;
    public float disAmp;
    public float enableSpires;
    public float spireCellSize;
    public float spireChance;
    public float spireRadius;
    public float spireHeight;
    public float spireIrregularity;
    public float spireMaxBaseHeight;
    public float spireBaseFadeBand;
    public float enableBridges;
    public float bridgeCellSize;
    public float bridgeChance;
    public float bridgeMaxCenterHeight;
    public float bridgeHalfSpanMin;
    public float bridgeHalfSpanMax;
    public float bridgeTubeRadiusMin;
    public float bridgeTubeRadiusMax;
    public float bridgeWalkwayHalfWidth;
    public float bridgeLegEmbedMargin;
    public float bridgeSmoothing;
}

[StructLayout(LayoutKind.Sequential)]
public struct FrostGpuParams
{
    public float seed;
    public float baseHeight;
    public float windDegrees;
    public float plainScale;
    public float plainAmplitude;
    public float peakScale;
    public float peakOctaves;
    public float peakAmp;
    public float sastrugiEnabled;
    public float sastrugiWavelengthAcross;
    public float sastrugiWavelengthAlong;
    public float sastrugiOctaves;
    public float sastrugiAmp;
    public float sastrugiAsymmetry;
    public float permafrostEnabled;
    public float polygonScale;
    public float polygonTroughDepth;
    public float polygonEdgeWidth;
    public float crevassesEnabled;
    public float crevasseScale;
    public float crevasseDepth;
    public float crevasseEdgeWidth;
    public float crevassePatchScale;
    public float hummocksEnabled;
    public float hummockScale;
    public float hummockAmp;
}

// Mirrors DolomiteParams in Shaders/Compute/DensityDolomite.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct DolomiteGpuParams
{
    public float seed;
    public float baseHeight;
    public float valleyScale;
    public float valleyAmp;
    public float meadowScale;
    public float meadowAmp;
    public float massifScale;
    public float massifOffset;
    public float warpScale;
    public float warpAmp;
    public float towerScale;
    public float towerAmp;
    public float screeLo;
    public float wallLo;
    public float wallHi;
    public float screeHeight;
    public float screeExp;
    public float wallHeight;
    public float ledgeCount;
    public float ledgeSharp;
    public float ledgeJitter;
    public float ledgeJitterScale;
    public float ridgeScale;
    public float ridgeOctaves;
    public float ridgeAmp;
    public float spireScale;
    public float spireOctaves;
    public float spireAmp;
}

// Mirrors ErodedParams in Shaders/Compute/DensityEroded.hlsl: the
// ErodedHeightField's own fields followed by its ErosionParams flattened to
// scalars (Vector4/Vector2 would pack the same, but scalars make the HLSL
// twin's positional layout impossible to misread).
[StructLayout(LayoutKind.Sequential)]
public struct ErodedGpuParams
{
    public float seed;
    public float baseHeight;
    public float baseScale;
    public float baseOctaves;
    public float baseAmp;
    public float fadeRange;
    public float heightOffsetX;
    public float heightOffsetY;
    public float eScale;
    public float eStrength;
    public float eGullyWeight;
    public float eDetail;
    public float eRoundingX;
    public float eRoundingY;
    public float eRoundingZ;
    public float eRoundingW;
    public float eOnsetX;
    public float eOnsetY;
    public float eOnsetZ;
    public float eOnsetW;
    public float eAssumedSlopeX;
    public float eAssumedSlopeY;
    public float eCellScale;
    public float eOctaves;
    public float eGain;
    public float eLacunarity;
    public float eNormalization;
    public float sandEnabled;
    public float sandLevel;
    public float sandScale;
    public float sandOctaves;
    public float sandAmp;
    public float sandBlend;
    // massif base (ErodedHeightField.BaseMode.Massif), appended
    public float baseMode;
    public float valleyScale;
    public float valleyAmp;
    public float meadowScale;
    public float meadowAmp;
    public float massifScale;
    public float massifOffset;
    public float warpScale;
    public float warpAmp;
    public float towerScale;
    public float towerAmp;
    public float screeLo;
    public float wallLo;
    public float wallHi;
    public float screeHeight;
    public float screeExp;
    public float wallHeight;
    public float ridgeScale;
    public float ridgeAmp;
    public float spireScale;
    public float spireAmp;
    public float erosionOnsetRelief;
    public float ledgeAmp;
    public float ledgeSpacing;
}

// Union of all leaf types (mirrors LeafParams in DensityBiomeBlend.hlsl) --
// nested, not flattened, so field names never collide across types. Every
// biome slot's buffer entry carries all four sub-structs; only the one
// matching that slot's GpuFieldType is ever read on the GPU side.
[StructLayout(LayoutKind.Sequential)]
public struct LeafGpuParams
{
    public DuneGpuParams dune;
    public AlienGpuParams alien;
    public CanyonGpuParams canyon;
    public FrostGpuParams frost;
    public GroveGpuParams grove;       // order is positional: LeafParams in HLSL must match
    public DolomiteGpuParams dolomite;
    public ErodedGpuParams eroded;
    public PebbleCanyonGpuParams pebbleCanyon;
    public SulfurGpuParams sulfur;               // appended LAST
}

// Mirrors SulfurParams in Shaders/Compute/SulfurCommon.hlsl. Built by
// SulfurField.Params (scales already inverted, so CPU and GPU multiply by
// the same floats).
[StructLayout(LayoutKind.Sequential)]
public struct SulfurGpuParams
{
    public uint seed;
    public float baseHeight;
    public float hillAmp, invHillScale, bumpAmp, invBumpScale;
    public float plateauHeight, invPlateauScale, plateauThreshold, plateauEdge;
    public float invRegionScale, invRegionDetailScale, regionThreshold, regionBand;
    public float rockLift, noiseFreq, dispAmp, minFwU;
    public float clusterCell, invClusterCell, clusterChance, clusterRMin, clusterRMax, clusterLift;
    public float smallFreq, smallAmp, minFwS;
    public float octaveGain;   // XT95 mgn falloff per octave (the remix: 0.35)
    // springs on the plain (SulfurMath.SpringSite): pools and geyser craters
    public float springCell, invSpringCell, springChance, geyserChance;
    public float poolRMin, poolRMax, poolDepth, poolRim;
    public float craterHeight, craterRMin, craterRMax;
    public float terraceChance, terraceRMin, terraceRMax, terraceHeight, organic;
    public float fumaroleCell, invFumaroleCell, fumaroleChance;
}

// Mirrors PebbleCanyonParams in Shaders/Compute/DensityPebbleCanyon.hlsl. The
// pebble texture's mip chain is a separate buffer (_PebbleCanyonTex, bound by
// TerrainGpuSampler from PebbleCanyonField.MipData).
[StructLayout(LayoutKind.Sequential)]
public struct PebbleCanyonGpuParams
{
    public uint seed;
    public float scale, canyonSpacing;
    public float pebbleLodBias, pebbleAmp, pebbleTunnel;
    public float hillAmp, wallDetail;
    public float tunnelRadius, squashX, squashY, tunnelBlend, tunnelReinforce;
    public float pathAmpA, pathFreqA, pathAmpB, pathFreqB, pathDrift, pathDriftFreq;
}

// Mirrors GroveParams in Shaders/Compute/DensityGrove.hlsl.
//
// Unlike every other leaf, this one is NOT the whole field. It carries only
// the ground and the blend radius; the spires themselves arrive as a capsule
// atlas in separate buffers (see LSystemGroveField.BuildGpuAtlas), because an
// L-system cannot be derived in HLSL -- grammar rewriting is variable-length,
// branch-heavy pointer chasing. The CPU builds the geometry once per plot and
// caches it; the GPU only evaluates the SDF, which is the part that runs per
// voxel and is therefore the part that actually costs.
//
// Everything that shapes a spire -- radiusScale, minRadius, tipCapScale,
// scaleRange, leanDegrees, the grammar -- is already baked into those capsules
// and so deliberately absent here.
[StructLayout(LayoutKind.Sequential)]
public struct GroveGpuParams
{
    public float seed;
    public float groundHeight;
    public float groundAmp;
    public float groundScale;
    public float groundOctaves;
    public float blend;
    public float plotSize;
}

// One tapered capsule (round cone). Mirrors GroveCapsule in DensityGrove.hlsl
// and LSystemGroveField.Capsule.
[StructLayout(LayoutKind.Sequential)]
public struct GroveCapsuleGpu
{
    public Vector3 a;
    public float ra;
    public Vector3 b;
    public float rb;
}

// One plot's CSR bucket grid, as offsets into the shared atlas arrays.
// Mirrors GrovePlot in DensityGrove.hlsl and LSystemGroveField.Plot.
[StructLayout(LayoutKind.Sequential)]
public struct GrovePlotGpu
{
    public float minX;
    public float minZ;
    public float maxX;
    public float maxZ;
    public float invCell;
    public int res;           // 0 for an empty plot -- shader skips it
    public int cellStartBase; // into _GroveCellStart, length res*res + 1
    public int itemBase;      // into _GroveCellItems
    public int capsuleBase;   // into _GroveCapsules; items are plot-relative
    public int cellYBase;     // into _GroveCellY, one float2 per cell
}

// Where the resident plot rectangle sits, so the shader can turn a plot
// coordinate into an index with no search. Mirrors GroveAtlas in
// DensityGrove.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct GroveAtlasGpuParams
{
    public int pxMin;
    public int pzMin;
    public int plotsX;
    public int plotsZ;
}

// Mirrors BiomeBlendParams in DensityBiomeBlend.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct BiomeBlendGpuParams
{
    public float seed;
    public float regionScale;
    public float sharpness;
    public float biomeCount;
    public float edgeHeight; // BiomeDensityField.edgeHeight / edgeBand -- border relief fade
    public float edgeBand;
    // BiomeDensityField.labTiles, sanitised (GetLabTileVectors). Count 0 = off.
    // Flat path only; the planet path never reads them. Scalars, not arrays,
    // so the struct stays blittable and the HLSL layout is unambiguous.
    public float labTileCount;
    public float labTileSize;
    public float labTileBorder;
    public float labTileColumns;
    public float labTile0, labTile1, labTile2, labTile3; // biome slot per tile, -1 = none
    public float labTile4, labTile5, labTile6, labTile7;
}

// Mirrors PlanetParams in DensityPlanet.hlsl. HLSL float3 is 12 bytes with
// no implicit padding to 16 here since it's followed by another float
// (radius) -- Unity's ComputeBuffer/StructuredBuffer packing matches HLSL's
// natural packing for this layout, so no manual padding field is needed.
[StructLayout(LayoutKind.Sequential)]
public struct PlanetGpuParams
{
    public float isPlanet;
    public Vector3 center;
    public float radius;
}

// One grid-fill request -- mirrors GridRequest in TerrainDensity.compute.
[StructLayout(LayoutKind.Sequential)]
public struct GpuGridRequest
{
    public Vector3 origin;
    public float step;
    public uint countX, countY, countZ;
    public uint outputOffset;
    public uint voxelOffset;
    // Column cache (DensityColumnCache.hlsl): this request's first cell and
    // cell count -- (x, z) columns on a flat world, the three triplanar face
    // planes on a planet. See CellCount.
    public uint cellOffset;
    public uint cellCount;

    public uint VoxelCount => countX * countY * countZ;

    // Mirrors MC_ColumnCellCount.
    public static uint CellCount(bool planet, uint countX, uint countY, uint countZ)
        => planet ? countZ * countY + countX * countZ + countX * countY : countX * countZ;
}

// ---- caves (Task 4) -------------------------------------------------------
// Mirrors CaveParams in Shaders/Compute/DensityCaves.hlsl, field for field.
// enabled = 0 makes the carve a no-op (the density is then bit-identical to
// a world without caves). Built by CaveNetwork.FillGpuParams; the per-biome
// densityPerMetre table (the gate's roofScale) is filled by CaveGpuAtlas.
[StructLayout(LayoutKind.Sequential)]
public struct CaveGpuParams
{
    public int enabled;
    public int planet;          // CaveFrame.planet
    public Vector3 center;      // CaveFrame.center
    public float radius;        // CaveFrame.radius
    public float invCell;       // 1 / cellSize, as CaveNetwork.NeighbourhoodKey computes it
    public float shellAlt;
    public float bandLo, bandHi, skyHi;
    public int hasSky;
    public float airCap, lbAll, lbMain, warpBound;
    public float roofMin, roofBand, gateLift, carveBlend;
    public float warpAmp, warpFreq, wallDetailAmp;
    public uint warpSeed, detailSeed, radiusSeed;
    public uint slotMask;       // hash table size - 1 (CaveGpuAtlas)
    public float dpm0, dpm1, dpm2, dpm3, dpm4, dpm5, dpm6, dpm7; // Biome.densityPerMetre per slot, 0 = empty slot
    // Task 4c
    public float cellSize;      // key origin = (key + 0.5) * cellSize (CaveNetwork.KeyOrigin)
    public float basinWarp;     // share of the warp a lake basin outline gets
    public int basinNoise;      // 1: some basin has bed noise (the detail fBm is needed even without wall detail)
    // Task 5b
    public float warpGain;      // octave gain of the cave warp (CaveSettings.warpPersistence)
    // Task 6: speleothems
    public float speleoCell, speleoDensity, pStalagmite, pBoulder;
    // 2026-12-18: rock blocks in the wall detail (CaveNetwork.RockBlocks)
    public float rockBlocks, rockCell, rockInv, rockBevel;
    public int rockN;           // rock cells per lattice cell (rockCell = cellSize / rockN)
    public uint rockSeed;
}

// One noise channel of a neighbourhood key's frame (CaveNetwork.KeyFrame):
// the world part of the noise input split into an integer lattice base and
// a fraction (double, on the CPU), plus the frequency k. The input at a
// key-relative point x is (ix, iy, iz) + ((fx, fy, fz) + x k). Channel 9 is
// the planet frame: f = key origin - planet centre, k = |that|^2 - R^2.
// CaveNetwork.kNoiseChans per key, at (pool start / 16) * kNoiseChans
// (CaveGpuAtlas). Mirrors CaveNoise in DensityCaves.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct CaveNoiseGpu
{
    public int ix, iy, iz;
    public float fx, fy, fz;
    public float k;
    public float pad;
}

// One air primitive (CaveNetwork.Prim), world space. Mirrors CavePrim in
// DensityCaves.hlsl. kind: 0 tunnel, 1 cavern, 2 group header (groove = member count), 3 skylight, 4 lake basin, 5 cliff mouth.
// Positions (a, b) are relative to the key's origin (CaveNetwork.KeyOrigin).
[StructLayout(LayoutKind.Sequential)]
public struct CavePrimGpu : System.IEquatable<CavePrimGpu>
{
    public Vector3 a, b, up, e1, e2, radii, lake;
    public float floorY, s0, len, n1, n2, r, y1;
    public int kind, groove;

    public bool Equals(CavePrimGpu o)
        => kind == o.kind && groove == o.groove && a.Equals(o.a) && b.Equals(o.b) && up.Equals(o.up)
           && e1.Equals(o.e1) && e2.Equals(o.e2) && radii.Equals(o.radii) && lake.Equals(o.lake) && floorY == o.floorY && s0 == o.s0 && len == o.len
           && n1 == o.n1 && n2 == o.n2 && r == o.r && y1 == o.y1;

    public override bool Equals(object obj) => obj is CavePrimGpu o && Equals(o);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = kind * 31 + groove;
            h = h * 397 ^ a.GetHashCode();
            h = h * 397 ^ b.GetHashCode();
            h = h * 397 ^ radii.GetHashCode();
            h = h * 397 ^ s0.GetHashCode();
            h = h * 397 ^ r.GetHashCode();
            return h;
        }
    }
}

// One open-addressing hash slot: neighbourhood key -> range in the item list.
// Mirrors CaveSlot in DensityCaves.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct CaveSlotGpu
{
    public int kx, ky, kz;
    public uint start, count, used;
}
