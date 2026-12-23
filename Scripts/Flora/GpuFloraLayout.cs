using System.Collections.Generic;
using UnityEngine;

// The GPU flora garden's plan (GpuFloraLab, Assets/Scenes/GpuFloraLab.unity): one labelled bed per meadow kind, grouped like
// a botanical trial field along a gently meandering main path with three cross paths, a mixed-meadow plot and a shrub row at
// the north end. Pure and deterministic (a fixed integer hash, no UnityEngine.Random): the tests and the Python plan
// (GpuFloraLab.md, "Layout plan") read the same numbers. x east, z north, metres; the lab ground is centred on the origin.
public static class GpuFloraLayout
{
    // The GrassLab layer each bed's kind comes from (GrassSettings.strawLayer, strawHeadLayer, standLayer, standAwnLayer,
    // flowerLayer, weedLayer of the main GrassSettings).
    public enum Layer { Straw, StrawHead, Stand, StandAwn, Flower, Weed }
    public const int LayerCount = 6;

    // Kinds per layer as the assets ship them (Config/Grass*Settings.asset `types`); GpuFloraLayoutTests checks the assets.
    public static readonly int[] KindCounts = { 5, 3, 2, 3, 8, 5 };

    // Fallback labels (the lab prefers each asset's GrassType.name).
    public static readonly string[][] KindNames =
    {
        new[] { "wheat ear", "dry reed", "foxtail", "broken straw", "timothy" },
        new[] { "nodding oat", "reed plume", "foxtail barley" },
        new[] { "wheat", "rye" },
        new[] { "barley", "bearded wheat", "wild oat" },
        new[] { "daisy", "buttercup", "violet cluster", "clover", "dandelion", "poppy", "cornflower", "yarrow" },
        new[] { "plantain", "dandelion rosette", "fern", "sorrel", "white clover" },
    };

    // The tree grove (GPU trees plan 2026-12-23, Tasks 9-11): species i = Config/Shrub/OakTree.asset, then
    // Pine{FormalUpright,InformalUpright,Slanting,Windswept,Literati}.asset; TreeCounts[i] trees of it, tree k using the
    // species' variantSeeds[k % n]. Windswept pines (windBias > 0) take instance yaw = world wind azimuth - windDirDeg (no
    // random yaw), so a stand faces one real wind; the others random yaw.
    public const int TreeSpeciesCount = 6;
    public static readonly int[] TreeCounts = { 4, 2, 2, 1, 1, 2 };
    public static readonly string[] TreeNames =
        { "Oak", "Pine formal upright", "Pine informal upright", "Pine slanting", "Pine windswept", "Pine literati" };

    public struct Bed
    {
        public int index, group;
        public Layer layer;
        public int kind;
        public Vector2 centre;      // x, z
        public float angleDeg;      // rotation of the local frame (counter-clockwise seen from above, x toward z)
        public float halfX, halfZ;  // superellipse half extents in the local frame
        public float phase1, phase2;   // ragged outline phases
        public string name;
    }

    public struct Group
    {
        public string name;
        public Vector2 centre;      // label anchor (x, z)
        public Vector2 viewFrom;    // where the jump key puts the camera (x, z); it looks at centre
        public float viewHeight;    // metres above the ground there
    }

    public struct Shrub { public bool bramble; public int variant; public Vector2 pos; }

    public sealed class Plan
    {
        public readonly List<Bed> beds = new();
        public readonly List<Group> groups = new();   // 0..4 bed groups, 5 mixed meadow, 6 shrubs
        public readonly List<Shrub> shrubs = new();
        public Bed plot;                              // the mixed-meadow plot (layer / kind unused)
        public Vector2 overviewFrom;                  // the start view (key 0)
        public float overviewHeight;
    }

    public const uint Seed = 0x6A11E5u;
    public const float SuperN = 3f;                    // superellipse exponent: a rounded rectangle
    public const float Rag2 = 0.06f, Rag3 = 0.04f;     // ragged outline: 2- and 3-lobed waves

    // Paths (thatch only, no tall grass): the main path north-south, then three east-west cross paths.
    public const float MainZMin = -40f, MainZMax = 25f, MainHalf = 1.15f, CrossHalf = 0.85f;
    public static readonly Vector3[] Cross = { new(-11.5f, -17f, 17f), new(9.5f, -17f, 17f), new(25f, -28f, 28f) };   // z, xMin, xMax

    public static float PathX(float z) => 1.1f * Mathf.Sin(0.085f * z + 0.7f);
    public static float CrossZ(int c, float x) => Cross[c].x + 0.5f * Mathf.Sin(0.21f * x + Cross[c].x);

    public static bool OnPath(float x, float z, float grow = 0f)
    {
        if (z >= MainZMin - grow && z <= MainZMax + grow && Mathf.Abs(x - PathX(z)) < MainHalf + grow) return true;
        for (int c = 0; c < Cross.Length; c++)
            if (x >= Cross[c].y - grow && x <= Cross[c].z + grow && Mathf.Abs(z - CrossZ(c, x)) < CrossHalf + grow) return true;
        return false;
    }

    static uint Hash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du;
        x ^= x >> 15; x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    public static float H01(int i, int salt) => (Hash(unchecked((uint)i * 747796405u + (uint)salt * 2891336453u + Seed)) & 0xFFFFFFu) / 16777216f;

    struct GroupSpec
    {
        public string name; public int side; public (Layer layer, int kind)[] kinds; public float half, off0, off1, z0, pitch; public int n0;
    }

    static (Layer, int)[] All(Layer l)
    {
        var a = new (Layer, int)[KindCounts[(int)l]];
        for (int k = 0; k < a.Length; k++) a[k] = (l, k);
        return a;
    }

    static GroupSpec[] Specs() => new[]
    {
        new GroupSpec { name = "Flowers", side = -1, kinds = All(Layer.Flower), half = 1.7f, off0 = 4.3f, off1 = 9.2f, z0 = -33.5f, pitch = 4.7f, n0 = 4 },
        new GroupSpec { name = "Weeds", side = 1, kinds = All(Layer.Weed), half = 1.6f, off0 = 4.2f, off1 = 8.8f, z0 = -31.5f, pitch = 5.2f, n0 = 3 },
        new GroupSpec { name = "Straws", side = -1, kinds = All(Layer.Straw), half = 1.7f, off0 = 4.3f, off1 = 9.2f, z0 = -6.5f, pitch = 4.8f, n0 = 3 },
        new GroupSpec { name = "Hanging-head straws", side = -1, kinds = All(Layer.StrawHead), half = 1.9f, off0 = 4.5f, off1 = 9.8f, z0 = 13.5f, pitch = 5f, n0 = 2 },
        new GroupSpec { name = "Cereal stands", side = 1, kinds = new[] { (Layer.Stand, 0), (Layer.Stand, 1), (Layer.StandAwn, 0), (Layer.StandAwn, 1), (Layer.StandAwn, 2) },
                        half = 2.3f, off0 = 5f, off1 = 11.2f, z0 = -7f, pitch = 5.8f, n0 = 3 },
    };

    public static Plan Build()
    {
        var p = new Plan();
        var specs = Specs();
        int i = 0;
        for (int g = 0; g < specs.Length; g++)
        {
            var s = specs[g];
            Vector2 sum = Vector2.zero;
            float zMin = float.MaxValue;
            for (int j = 0; j < s.kinds.Length; j++, i++)
            {
                int row = j < s.n0 ? 0 : 1;
                int col = row == 0 ? j : j - s.n0;
                float z = s.z0 + col * s.pitch + row * s.pitch * 0.5f;
                float x = PathX(z) + s.side * (row == 0 ? s.off0 : s.off1);
                x += (H01(i, 1) - 0.5f) * 0.9f;
                z += (H01(i, 2) - 0.5f) * 0.9f;
                var (layer, kind) = s.kinds[j];
                var b = new Bed
                {
                    index = i, group = g, layer = layer, kind = kind,
                    centre = new Vector2(x, z),
                    angleDeg = (H01(i, 3) - 0.5f) * 24f,
                    halfX = s.half * (0.92f + 0.16f * H01(i, 4)),
                    halfZ = s.half * (0.92f + 0.16f * H01(i, 5)),
                    phase1 = H01(i, 6) * 6.2831853f, phase2 = H01(i, 7) * 6.2831853f,
                    name = KindNames[(int)layer][kind],
                };
                p.beds.Add(b);
                sum += b.centre;
                zMin = Mathf.Min(zMin, z);
            }
            Vector2 c = sum / s.kinds.Length;
            // the view: on the main path south of the group, a little above head height, looking at its centre
            float vz = zMin - 5.5f;
            p.groups.Add(new Group { name = s.name, centre = c, viewFrom = new Vector2(PathX(vz) - s.side * 0.4f, vz), viewHeight = 4.5f });
        }

        p.plot = new Bed
        {
            index = 99, group = specs.Length, centre = new Vector2(PathX(17f) + 9.8f, 17f), angleDeg = 8f, halfX = 4.8f, halfZ = 4.6f,
            phase1 = 1.3f, phase2 = 4.1f, name = "mixed meadow",
        };
        p.groups.Add(new Group { name = "Mixed meadow", centre = p.plot.centre, viewFrom = new Vector2(PathX(9.5f) + 1f, 9.5f), viewHeight = 4f });

        // the shrub row: six hazels (variantSeeds 0..5) then four brambles (0..3) along a gentle wave past the last cross path
        Vector2 ssum = Vector2.zero;
        for (int k = 0; k < 10; k++)
        {
            bool bramble = k >= 6;
            int v = bramble ? k - 6 : k;
            int hi = (bramble ? 210 : 200) + v;
            float x = bramble ? 4f + 4.8f * v : -23f + 4.2f * v;
            x += (H01(hi, 1) - 0.5f) * 0.8f;
            float z = 30f + Mathf.Sin(0.13f * x + 0.4f) + (H01(hi, 2) - 0.5f);
            p.shrubs.Add(new Shrub { bramble = bramble, variant = v, pos = new Vector2(x, z) });
            ssum += new Vector2(x, z);
        }
        Vector2 sc = ssum / 10f;
        p.groups.Add(new Group { name = "Shrubs", centre = sc, viewFrom = new Vector2(PathX(15f), 15f), viewHeight = 6f });   // on the main path, over the beds

        p.overviewFrom = new Vector2(PathX(-47f), -47f);
        p.overviewHeight = 15f;
        return p;
    }

    // The bed's edge distance from its centre along local angle th (superellipse x ragged waves).
    public static float EdgeRadius(in Bed b, float th)
    {
        float c = Mathf.Abs(Mathf.Cos(th) / b.halfX), s = Mathf.Abs(Mathf.Sin(th) / b.halfZ);
        float r = 1f / Mathf.Pow(Mathf.Pow(c, SuperN) + Mathf.Pow(s, SuperN), 1f / SuperN);
        return r * (1f + Rag2 * Mathf.Sin(2f * th + b.phase1) + Rag3 * Mathf.Sin(3f * th + b.phase2));
    }

    public static Vector2 ToLocal(in Bed b, float x, float z)
    {
        float a = b.angleDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
        float dx = x - b.centre.x, dz = z - b.centre.y;
        return new Vector2(dx * ca + dz * sa, -dx * sa + dz * ca);
    }

    public static Vector2 ToWorld(in Bed b, Vector2 local)
    {
        float a = b.angleDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
        return new Vector2(b.centre.x + local.x * ca - local.y * sa, b.centre.y + local.x * sa + local.y * ca);
    }

    public static bool InBed(in Bed b, float x, float z, float grow = 0f)
    {
        Vector2 l = ToLocal(b, x, z);
        float d = l.magnitude;
        if (d < 1e-5f) return true;
        return d <= EdgeRadius(b, Mathf.Atan2(l.y, l.x)) + grow;
    }

    // Largest edge radius (for bounds and quick rejects).
    public static float BoundRadius(in Bed b) => Mathf.Max(b.halfX, b.halfZ) * 1.26f * (1f + Rag2 + Rag3);

    public static bool InAnyBed(Plan p, float x, float z, float grow = 0f)
    {
        foreach (var b in p.beds)
        {
            float r = BoundRadius(b) + grow;
            if ((new Vector2(x, z) - b.centre).sqrMagnitude > r * r) continue;
            if (InBed(b, x, z, grow)) return true;
        }
        return false;
    }
}
