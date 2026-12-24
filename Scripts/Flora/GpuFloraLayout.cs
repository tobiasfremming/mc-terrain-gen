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

    // The tree grove (GPU trees plan 2026-12-23, Tasks 9-11 + look round 1): species i = Config/Shrub/OakTree.asset,
    // OakTreeCalm.asset (the first OakSpeciesCount: the oaks stand), then
    // Pine{FormalUpright,InformalUpright,Slanting,Windswept,Literati,Ancient,HighCrown}.asset (species OakSpeciesCount .. PineSpeciesEnd - 1:
    // the pines stand), then OliveTree.asset (Task 13: the olive stand, young to ancient); TreeCounts[i] trees of it, tree k using the
    // species' variantSeeds[k % n]. Windswept pines (windBias > 0) take instance yaw = world wind azimuth - windDirDeg (no
    // random yaw), so a stand faces one real wind; the others random yaw.
    public const int TreeSpeciesCount = 10;
    public const int OakSpeciesCount = 2;          // species 0 .. OakSpeciesCount - 1 stand with the oaks
    public const int PineSpeciesEnd = 9;           // species OakSpeciesCount .. PineSpeciesEnd - 1 with the pines, the rest (olive) with the olives
    public static readonly int[] TreeCounts = { 3, 2, 2, 2, 1, 1, 2, 2, 2, 4 };
    public static readonly string[] TreeNames =
        { "Oak", "Oak calm", "Pine formal upright", "Pine informal upright", "Pine slanting", "Pine windswept", "Pine literati", "Pine ancient", "Pine high crown", "Olive" };

    // Crown radius (half the built width W, metres, at instance scale 1) of each species' variantSeeds[k] as shipped, from
    // the offline harness (`run_shrub.py --species <asset> --only build`, column W, 2026-12-23 look round 1): oak 13/25/12/28,
    // calm oak 6/1, formal 9/14, informal 13/15, slanting 4/12, windswept 15/8, literati 13/7, ancient 2/4, high crown 7/8 (Task 7h). W is the largest horizontal extent, so a leaning
    // tree's crown reads a little wider than this on its lee side. A changed seed or grammar needs these refreshed.
    public static readonly float[][] TreeCrownRadii =
    {
        new[] { 9.5f, 9.0f, 10.5f, 15.6f },
        new[] { 10.8f, 7.3f },
        new[] { 6.7f, 7.0f },
        new[] { 5.0f, 5.7f },
        new[] { 8.0f, 7.0f },
        new[] { 5.0f, 5.9f },
        new[] { 6.0f, 4.4f },
        new[] { 6.0f, 6.3f },
        new[] { 6.5f, 6.0f },
        new[] { 1.8f, 2.5f, 3.2f, 4.0f },          // olive young .. ancient (Task 13 round 4: half the crown width W, seeds 1 6 8 4)
    };
    public static float TreeCrownRadius(int species, int variant) { var r = TreeCrownRadii[species]; return r[variant % r.Length]; }

    // The ground the grove needs: GpuFloraLab.tilesPerSide 8 x 16 m tiles = +-64 m (the garden itself stays within +-48 m).
    public const float FieldHalf = 64f;
    public const float TreeScaleMin = 0.75f, TreeScaleMax = 1.3f;
    public const float TreeSpacing = 0.6f;       // trunks >= TreeSpacing x (crown radius a + crown radius b) apart (x scale)
    public const float TreeClearance = 6f;       // metres from every bed, path and cross path

    // A windswept tree's yaw (Task 3d constraint): its downwind side is baked at windDirDeg (object space, degrees from +X
    // toward +Z); turning it by this puts that side on the world wind azimuth windAzDeg (same convention). Unity's +yaw
    // turns +X toward -Z, so the turn is windDirDeg - windAzDeg.
    public static Quaternion WindsweptRotation(float windAzDeg, float windDirDeg) => Quaternion.AngleAxis(windDirDeg - windAzDeg, Vector3.up);

    // Degrees from +X toward +Z of a world xz vector (the wind's "toward" direction).
    public static float Azimuth(Vector2 v) => Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;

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

    // A grove tree: species index (TreeNames), variant k (the lab uses variantSeeds[k % n]), trunk position, instance
    // scale (TreeScaleMin..Max) and yaw (degrees, Unity +Y; random; the lab replaces it for windswept species).
    public struct Tree { public int species; public int variant; public Vector2 pos; public float scale, yawDeg; }

    public sealed class Plan
    {
        public readonly List<Bed> beds = new();
        public readonly List<Group> groups = new();   // 0..4 bed groups, 5 mixed meadow, 6 shrubs, 7 oaks, 8 pines, 9 olives
        public readonly List<Shrub> shrubs = new();
        public readonly List<Tree> trees = new();     // the oaks (group 7), the pines (group 8), the olives (group 9) in TreeNames order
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

        // the grove: oaks west, pines east of the garden (GPU trees plan, Task 11)
        var oaks = new List<(int, int)>();
        for (int sp = 0; sp < OakSpeciesCount; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) oaks.Add((sp, k));
        var pines = new List<(int, int)>();
        for (int sp = OakSpeciesCount; sp < PineSpeciesEnd; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) pines.Add((sp, k));
        var olives = new List<(int, int)>();
        for (int sp = PineSpeciesEnd; sp < TreeSpeciesCount; sp++)
            for (int k = 0; k < TreeCounts[sp]; k++) olives.Add((sp, k));
        AddStand(p, "Oaks", oaks, -1f, 300, -6f, 40f, 7f);
        AddStand(p, "Pines", pines, 1f, 320, -6f, 38f, 9f);
        AddStand(p, "Olives", olives, 1f, 340, 46f, 16f, 6f);   // Task 13: north-east, past the shrub row, young to ancient

        p.overviewFrom = new Vector2(PathX(-47f), -47f);
        p.overviewHeight = 15f;
        return p;
    }

    // One stand, south to north, in a strip `xNear` .. `xNear + xStep` (+-1.5 m) m from the middle on `side`: scales spread
    // by the golden ratio over TreeScaleMin..Max (so every stand varies a lot), the crown kept on the ground (|x| <=
    // FieldHalf - 0.8 r), and each trunk pushed north until it is >= TreeSpacing x (ra + rb) x 1.08 from every earlier
    // one (alternate trees step out by xStep, so the stand is two loose rows, not an avenue). Then centred on zMid.
    static void AddStand(Plan p, string name, List<(int species, int variant)> list, float side, int salt, float zMid, float xNear, float xStep)
    {
        int first = p.trees.Count;
        float s0 = H01(salt, 9);
        for (int k = 0; k < list.Count; k++)
        {
            int hi = salt + k;
            var (sp, v) = list[k];
            float f = s0 + k * 0.618034f;
            float scale = TreeScaleMin + (TreeScaleMax - TreeScaleMin) * (f - Mathf.Floor(f));
            float r = TreeCrownRadius(sp, v) * scale;
            float ax = xNear + ((k & 1) == 1 ? xStep : 0f) + (H01(hi, 1) - 0.5f) * 3f;
            ax = Mathf.Min(ax, FieldHalf - 0.8f * r);
            float x = side * ax, z = 0f;
            for (int j = first; j < p.trees.Count; j++)
            {
                var t = p.trees[j];
                float need = TreeSpacing * (TreeCrownRadius(t.species, t.variant) * t.scale + r) * 1.08f;
                float dx = x - t.pos.x;
                if (need > Mathf.Abs(dx)) z = Mathf.Max(z, t.pos.y + Mathf.Sqrt(need * need - dx * dx));
            }
            if (p.trees.Count > first) z += H01(hi, 2) * 1.5f;
            p.trees.Add(new Tree { species = sp, variant = v, pos = new Vector2(x, z), scale = scale, yawDeg = H01(hi, 3) * 360f });
        }
        float zLo = float.MaxValue, zHi = float.MinValue;
        for (int j = first; j < p.trees.Count; j++) { zLo = Mathf.Min(zLo, p.trees[j].pos.y); zHi = Mathf.Max(zHi, p.trees[j].pos.y); }
        float shift = zMid - 0.5f * (zLo + zHi);
        Vector2 sum = Vector2.zero;
        for (int j = first; j < p.trees.Count; j++)
        {
            var t = p.trees[j];
            t.pos.y += shift;
            p.trees[j] = t;
            sum += t.pos;
        }
        Vector2 c = sum / (p.trees.Count - first);
        // the view: from inside the garden, ~37 m from the stand's middle, high enough to see the crowns
        p.groups.Add(new Group { name = name, centre = c, viewFrom = new Vector2(c.x - side * 30f, c.y - 22f), viewHeight = 7f });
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
