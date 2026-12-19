using System.Collections.Generic;
using UnityEngine;

// One explicitly placed open-sky lake basin (Task 4c). Its rim follows the
// uncarved ground at the centre: the bowl is carved down from the ground
// altitude found on the centre's up axis.
[System.Serializable]
public struct LakeBasinDesc
{
    [Tooltip("World position of the centre. Flat world: only x and z matter. Planet: the radial line through this point.")]
    public Vector3 position;
    [Tooltip("Semi-axes (m) of the rim ellipse, along the yawed local x and z.")]
    public Vector2 radii;
    [Tooltip("Depth (m) of the bed below the rim. The bowl also clears the ground up to this height above the rim, fading to nothing at the rim.")]
    public float depth;
    [Tooltip("Rotation (degrees) of the ellipse about up.")]
    public float yaw;
    [Tooltip("Fraction of the radius that is flat bed; the shore falls from the rim to the bed over the rest (smootherstep). 0 = a round bowl.")]
    [Range(0f, 0.9f)] public float flatFloor;
    [Tooltip("Amplitude (m) of the band-limited bed and shore noise. 0 = a smooth bowl.")]
    public float floorNoise;
}

// Tuning for the cave network. The asset (Config/CaveSettings.asset) is
// authoritative; the initialisers below are only the Design defaults used when
// the asset is first created by Editor/CaveAssetBuilder.
[CreateAssetMenu(menuName = "Marching Cubes/Cave Settings", fileName = "CaveSettings")]
public class CaveSettings : ScriptableObject
{
    // Off: every field is bit-identical to a world without caves, on the CPU
    // and on the GPU (CaveGpuAtlas uploads enabled = 0). Tests build their
    // own instance.
    public bool enabled = true;
    public int seed = 4242;

    [Header("Lattice")]
    [Tooltip("Edge length of a lattice cell in metres.")]
    public float cellSize = 160f;
    [Tooltip("Altitude of the single radial layer of shell cells.")]
    public float shellAlt = -90f;
    [Tooltip("Altitudes a node can sit at; each node picks one by hash.")]
    public float[] levels = { -50f, -95f, -140f };

    [Header("Network")]
    [Tooltip("Chance of an extra passage between neighbouring nodes (loops). Low: a dendritic system (Task 5d).")]
    [Range(0f, 1f)] public float pExtraEdge = 0.04f;
    [Range(0f, 1f)] public float pRiver = 0.2f;
    [Tooltip("Task 8D: chance a drainage passage (a node's link to its lowest neighbour) carries a cave stream: a channel cut into its floor (rivers between levels always do). Rendered by the water track from CaveNetwork.StreamPaths.")]
    [Range(0f, 1f)] public float pStream = 0f;
    [Range(0f, 1f)] public float pCavern = 0.35f;
    [Tooltip("Chance a cavern is a crystal cave: 30 x 15 m, 9 m high, no lake or formations, lined with quartz (CaveCrystals). 0 = none.")]
    [Range(0f, 1f)] public float pCrystal = 0f;
    [Range(0f, 1f)] public float pLake = 0.4f;
    [Tooltip("Chance per node to look for a cliff-foot mouth (Task 5): where the uncarved ground within reach of the node drops down a steep face (>= 55 degrees over >= 8 m) onto gentle ground, a short organic tunnel runs from that foot into the cliff and down to the node. Nodes with no cliff in reach get no mouth.")]
    [Range(0f, 1f)] public float pEntrance = 0.15f;
    [Range(0f, 1f)] public float pSkylight = 0.12f;

    [Header("Speleothems")]
    [Range(0f, 1f)] public float pStalagmite = 0.6f;
    public float speleoCell = 6f;   // feedback C3: 6 m cells hold blocks to ~8 m
    [Tooltip("Task 6: chance a speleothem cell holds a formation (x 0.6-1.8 along ceiling cracks; x 1.8 in grotto show caverns). 0 = none.")]
    [Range(0f, 1f)] public float speleoDensity = 0.5f;   // Task 7D: more of the big ones (the small ones: CaveDripstones)
    [Tooltip("Task 6: chance a speleothem cell holds a breakdown boulder on the floor.")]
    [Range(0f, 0.3f)] public float pBoulder = 0.04f;

    [Header("Gate and carve")]
    public float roofMin = 6f;
    public float roofBand = 4f;
    public float gateLift = 60f;
    public float carveBlend = 2f;

    [Header("Shape")]
    public float warpAmp = 9f;
    public float warpFreq = 0.012f;
    public float wallDetailAmp = 2f;
    [Tooltip("Share of wallDetailAmp given to rock blocks (2026-12-18): world-anchored Voronoi cells with planar, tilted faces and cracks between them, so walls read as big rock faces and floors as large rocks. The rest keeps the lumps, scallops and bedding. 0 = off (the old detail).")]
    [Range(0f, 0.6f)] public float rockBlocks = 0f;
    [Tooltip("Rock block size (m): the Voronoi cell spacing (rounded so a whole number of cells fits the lattice cell).")]
    public float rockCell = 7f;
    [Tooltip("Width (m) of the bevel from a crack to a block's face. Keep >= ~3.5 x rockBlocks x wallDetailAmp: steeper bevels can cut a block loose from the wall (floaters).")]
    public float rockBevel = 3.5f;

    // Task 4c. Kept after the original fields so existing assets load with
    // these initialisers, which add nothing: no basins, tunnels on.
    [Header("Network kinds")]
    [Tooltip("Tunnels between nodes (every edge, rivers included). Off with pCavern and pEntrance at 0: nothing underground at all (a basins-only lab).")]
    public bool tunnels = true;

    // Task 7C. Great caverns: one chance per region of greatCavernRegion x
    // greatCavernRegion cells (flat worlds), on the second level, with a big
    // underground lake. Nodes inside give up their own caverns (their tunnels
    // open into it: galleries and balconies).
    [Header("Great caverns")]
    [Range(0f, 1f)] public float pGreatCavern = 0f;
    [Range(3, 8)] public int greatCavernRegion = 4;
    [Tooltip("Width (m) across the long axis: min, max.")]
    public Vector2 greatCavernWidth = new Vector2(120f, 300f);
    [Tooltip("Floor to ceiling (m): min, max.")]
    public Vector2 greatCavernHeight = new Vector2(30f, 70f);
    [Tooltip("The lake's plan radius as a fraction of the cavern's: min, max.")]
    public Vector2 greatLakeFraction = new Vector2(0.35f, 0.6f);
    [Tooltip("Lake depth (m): min, max.")]
    public Vector2 greatLakeDepth = new Vector2(4f, 10f);

    // Cavernic halls: Leon Denise's "Cavernic" (shadertoy, 2023-01-17), a
    // noise-designed cavern with a water floor, one under each fault rift:
    // the rift's abyss drops into it (CaveNetwork.CavernicPrim).
    [Header("Cavernic halls (under fault rifts)")]
    [Tooltip("Chance that a fault rift's abyss opens into a Cavernic hall (a huge noise cavern with a lake floor) below it. 0: none.")]
    [Range(0f, 1f)] public float pCavernic = 1f;
    [Tooltip("Metres per Cavernic shader unit (his camera flies 1 unit above the water). 30: ~45 m from the water to the main ceiling, pillars ~9 m thick.")]
    [Range(10f, 60f)] public float cavernicScale = 30f;
    [Tooltip("Height of the hall above its water, in shader units (it is also capped below the rift's ledge).")]
    [Range(1.5f, 4f)] public float cavernicTop = 3f;
    [Tooltip("Width (m) of the hall's edge, over which the Cavernic field closes in to rock.")]
    [Range(15f, 80f)] public float cavernicEdge = 40f;

    [Header("Lake basins (open to the sky, gate g = 1)")]
    [Tooltip("Explicit basins. Each rim follows the uncarved ground at its centre.")]
    public List<LakeBasinDesc> lakeBasins = new List<LakeBasinDesc>();
    [Tooltip("Hashed basins: chance per lattice cell. Placed only where the uncarved ground around the rim stays within half the depth of the centre's height. 0 = none (default).")]
    [Range(0f, 1f)] public float pLakeBasin = 0f;
    [Tooltip("Hashed basins: semi-axis range (m).")]
    public Vector2 basinRadius = new Vector2(20f, 60f);
    [Tooltip("Hashed basins: depth range (m).")]
    public Vector2 basinDepth = new Vector2(2f, 6f);
    [Tooltip("Hashed basins: flat-bed fraction of the radius.")]
    [Range(0f, 0.9f)] public float basinFlatFloor = 0.3f;
    [Tooltip("Hashed basins: bed noise amplitude (m).")]
    public float basinFloorNoise = 0.4f;
    [Tooltip("Share of the cave domain warp a basin outline gets (0 = a clean ellipse, 1 = as wobbly as the tunnels). Low keeps shores walkable.")]
    [Range(0f, 1f)] public float basinWarp = 0.35f;

    // Task 5. Kept after the Task 4c fields.
    [Header("Cliff mouths")]
    [Tooltip("Share of the cave domain warp the mouth end of a cliff mouth gets (0 = a clean tube at the cliff foot, 1 = as wobbly as the tunnels). Rises to the full warp at the node. Low keeps the opening on the cliff foot.")]
    [Range(0f, 1f)] public float mouthWarp = 0.25f;

    // Task 5b. Organic tunnels: every edge is a meandering chain of
    // round-cone segments with its own radius class, section type, pinches,
    // swells and side pockets.
    [Header("Tunnel shape (organic)")]
    [Tooltip("Sideways meander of a tunnel, as a fraction of its edge length (first bend); 0 = straight.")]
    [Range(0f, 0.45f)] public float meander = 0.25f;
    [Tooltip("Up/down meander, as a fraction of the bend's length (capped at 12 m).")]
    [Range(0f, 0.2f)] public float meanderVertical = 0.08f;
    [Tooltip("Median tunnel radius (m). Each tunnel draws its own radius log-normally: crawlways to galleries.")]
    public float tunnelRadius = 4.5f;   // Task 7B: mostly galleries
    [Tooltip("Log-normal spread (sigma) of the per-tunnel radius.")]
    [Range(0f, 1f)] public float tunnelRadiusSpread = 0.35f;
    [Tooltip("Per-tunnel radius clamp (m).")]
    public Vector2 tunnelRadiusRange = new Vector2(1.2f, 10f);
    [Tooltip("Radius change along a tunnel (pinches and bulges), as a fraction of its radius.")]
    [Range(0f, 0.6f)] public float radiusVariation = 0.5f;
    [Tooltip("Chance a tunnel has chambers: places where it swells by `swell` times its radius.")]
    [Range(0f, 1f)] public float swellChance = 0.35f;
    public Vector2 swell = new Vector2(0.6f, 1.2f);
    [Tooltip("Weights of the cross-section types: phreatic tube (wide), vadose canyon (tall, narrow), keyhole (tube over a slot).")]
    public Vector3 sectionWeights = new Vector3(0.65f, 0.15f, 0.2f);
    [Tooltip("Sediment fill of a phreatic tube's section (fraction of its height): the flat floor.")]
    public Vector2 floorFill = new Vector2(0.25f, 0.35f);
    [Tooltip("Chance (twice per tunnel) of a side feature: a dead-end pocket or a short loop.")]
    [Range(0f, 1f)] public float pocketChance = 0.35f;
    [Tooltip("Octave gain of the cave domain warp: low = long smooth bends, little short wobble (0.5 = the old warp).")]
    [Range(0.2f, 0.7f)] public float warpPersistence = 0.35f;

    // Task 5c. Grottos: some cliff mouths become a wide, low opening into a
    // large cavern behind the face.
    [Header("Grottos")]
    [Tooltip("Share of cliff mouths at cliffs >= 15 m that become grottos (wide, low opening straight into a large cavern).")]
    [Range(0f, 1f)] public float pGrotto = 0.3f;
    [Tooltip("Grotto opening width range (m).")]
    public Vector2 grottoWidth = new Vector2(14f, 30f);
    [Tooltip("Grotto opening height range (m): large but not too tall.")]
    public Vector2 grottoHeight = new Vector2(5f, 9f);
    [Tooltip("Grotto cavern diameter range (m).")]
    public Vector2 grottoCavern = new Vector2(40f, 90f);
    [Tooltip("Grotto cavern height range (m).")]
    public Vector2 grottoCavernHeight = new Vector2(15f, 25f);

    // Task 5d. Real caves, not a labyrinth.
    [Header("Network shape (5d)")]
    [Tooltip("Share of lattice cells with no node: uneven spacing, fewer passages.")]
    [Range(0f, 0.6f)] public float nodeDropout = 0.2f;
    [Tooltip("Height of the drainage surface the passages follow (m of noise): each node's main passage runs to its lowest neighbour, so the network is dendritic (trunks and tributaries).")]
    public float drainageRelief = 60f;

    // Water Task 13. River channels from a baked drainage map (HydrologyAsset): open-sky channel primitives whose
    // bed follows the terrain downhill. Flat worlds only for now (the planet ignores them).
    [Header("Rivers (water Task 13)")]
    [Tooltip("Baked drainage (Marching Cubes/Build/Hydrology). Its rivers are carved as channels. None = no rivers.")]
    public HydrologyAsset hydrology;
    [Tooltip("Carve the hydrology's river channels (off: the map is still used by the water, nothing is carved).")]
    public bool carveRivers = true;

    // Carve at generation (Task 4): where the carved rivers come from.
    public enum HydrologyMode { Off, Baked, Runtime }
    [Tooltip("Off: no river or lake is carved. Baked: the hydrology asset's rivers (with carveRivers), as before. Runtime: hydrology regions solved as the world is discovered are merged in (CaveNetwork.MergeRegion); flat worlds with ground height bounds only.")]
    public HydrologyMode hydrologyMode = HydrologyMode.Baked;
    [Tooltip("Carve the solver's lakes as shallow basins inscribed in the lake (at most 1.5 m deeper, never above the water). Always on in Runtime mode.")]
    public bool carveSolverLakes = false;

    // True if lake basins can exist: they need the ground (ICaveGround) to
    // find their rims, so only then does the network depend on it.
    public bool HasBasins => pLakeBasin > 0f || (lakeBasins != null && lakeBasins.Count > 0);

    // True if the network depends on the ground: lake basin rims and cliff
    // mouths (pEntrance) are placed on the uncarved ground, and the runtime
    // hydrology (its band, bed guard and solver-lake basins) and baked solver
    // lakes sample it.
    public bool NeedsGround => HasBasins || pEntrance > 0f || hydrologyMode == HydrologyMode.Runtime
                               || (hydrologyMode == HydrologyMode.Baked && carveSolverLakes);

    // A few cached networks (frame kind, frame, ground). Rebuilt whenever the
    // settings, the frame or (with basins) the ground no longer match, so
    // edits in the inspector (or in tests) take effect on the next sample.
    // Thread-safe: a race only builds an equal instance twice.
    [System.NonSerialized] CaveNetwork[] _nets;
    [System.NonSerialized] int _netNext;

    // ground: the uncarved field the basins' rims and the cliff mouths
    // follow (the field that carves with these settings). Ignored when there
    // are neither, so every caller then shares one network, as before Task 4c.
    public CaveNetwork Network(CaveFrame f, ICaveGround ground = null)
    {
        var nets = _nets ??= new CaveNetwork[4];
        if (!NeedsGround) ground = null;
        for (int i = 0; i < nets.Length; i++)
        {
            var c = nets[i];
            if (c != null && c.Matches(this, f, ground)) return c;
        }
        var n = new CaveNetwork(this, f, ground);
        int slot = _netNext;
        _netNext = (slot + 1) % nets.Length;
        nets[slot] = n;
        return n;
    }

    void OnValidate()
    {
        cellSize = Mathf.Max(20f, cellSize);
        if (levels == null || levels.Length == 0) levels = new[] { shellAlt };
        basinRadius = new Vector2(Mathf.Max(1f, basinRadius.x), Mathf.Max(Mathf.Max(1f, basinRadius.x), basinRadius.y));
        basinDepth = new Vector2(Mathf.Max(0.1f, basinDepth.x), Mathf.Max(Mathf.Max(0.1f, basinDepth.x), basinDepth.y));
        basinFloorNoise = Mathf.Max(0f, basinFloorNoise);
        TerrainTuning.NotifyChanged();
    }
}
