using System.Collections.Generic;
using UnityEngine;

// The garden's south side: a beach behind the start view that runs down into a sea (0 to about 13 m deep), a small fresh
// pond west of it, the stands of water plants and the rocks some of them sit on, and the places along the waterline.
// Pure, like the rest of the plan: Shore() turns the garden's rolling height into the ground with beach, sea floor and pond,
// and everything (meshes, plants, walking, swimming) reads the ground from it. Metres; the sea's flat level is SeaLevel.
public static partial class GpuFloraLayout
{
    public const float SeaLevel = -2f;                       // under every hollow of the garden (its hills are within +-1.75 m)
    public const float CoastX = 112f, CoastZMin = -144f, CoastZMax = -48f;   // the ground beyond the garden's 128 m square
    public const float SwimX = 98f, SwimZMin = -130f, SideZ = -56f;          // how far one can walk and swim; north of SideZ the garden's square
    public const float WaterlineAt = 12f;                    // metres from the top of the beach to the waterline

    public static readonly Vector2 PondCentre = new(-35f, -45f), PondRadii = new(8f, 5.6f);
    public const float PondLevel = -0.55f, PondDepth = 1.7f;

    public enum WaterKind { Eelgrass, SeaLettuce, RedAlga, Kelp, BladderWrack, Pondweed, Anemone, TubeSponge, SeaFan, StagCoral, SoftCoral, LilyPad, LilyFlower, BullKelp, ForestKelp, BarrelSponge, TableCoral, BlackCoral, GiantPad }
    public const int WaterKindCount = 19;

    // A stand: plants of its kinds inside a soft ellipse, where the water is depthMin .. depthMax deep, in patches.
    public struct WaterStand
    {
        public string name; public WaterKind[] kinds; public Vector2 centre; public float halfX, halfZ, depthMin, depthMax; public bool pond, onRocks;
        public int group;
    }
    // A boulder: half extents, sunk so that about a third is under the ground.
    public struct SeaRock { public Vector2 pos; public Vector3 half; public float yawDeg; public int seed, stand; }
    // A labelled place at the waterline. reeds: planted now. Else kept free for the plant it names.
    public struct ShorePlace { public string name; public Vector2 centre; public float halfX, halfZ; public bool reeds, pond; }

    public static int FirstShoreGroup => WildGroup + 1;

    // ---- the ground ----

    static float Lat(int x, int z, int salt) => (Hash(unchecked((uint)x * 73856093u ^ (uint)z * 19349663u ^ (uint)salt * 83492791u)) & 0xFFFFFFu) / 16777216f;
    // Smooth value noise, 0..1 (no UnityEngine.Mathf.PerlinNoise: the offline checks run this file outside Unity).
    public static float Noise(float x, float z, int salt)
    {
        float fx = Mathf.Floor(x), fz = Mathf.Floor(z);
        int ix = (int)fx, iz = (int)fz;
        float u = x - fx, v = z - fz;
        u = u * u * u * (u * (u * 6f - 15f) + 10f); v = v * v * v * (v * (v * 6f - 15f) + 10f);
        return Mathf.Lerp(Mathf.Lerp(Lat(ix, iz, salt), Lat(ix + 1, iz, salt), u), Mathf.Lerp(Lat(ix, iz + 1, salt), Lat(ix + 1, iz + 1, salt), u), v);
    }
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

    // z where the lawn ends and the beach begins: a wide bay, its two ends reaching out south as headlands.
    public static float BeachTop(float x) =>
        -56f + 1.3f * Mathf.Sin(0.083f * x + 0.6f) + 0.6f * Mathf.Sin(0.21f * x + 2f) - 32f * Smooth(60f, 94f, Mathf.Abs(x));
    // Metres down the beach (south of BeachTop; negative on the lawn).
    public static float DownShore(float x, float z) => BeachTop(x) - z;
    // Metres outside the land's outline (below 0: inside): the garden's square and the two headlands. The sea goes all round
    // it (GemsWater's sea is everywhere at one level), so the land ends in a beach on every side and not in a cut edge.
    public static float Rim(float x, float z)
    {
        float a = Box(Mathf.Abs(x) - FieldHalf, z - FieldNorth), b = Box(Mathf.Abs(x) - 90f, z + 56f), h = Mathf.Max(14f - Mathf.Abs(a - b), 0f);
        return Mathf.Min(a, b) - h * h / 56f;      // round where the two meet
    }
    static float Box(float a, float b) { float p = Mathf.Max(a, 0f), q = Mathf.Max(b, 0f); return Mathf.Min(Mathf.Max(a, b), 0f) + Mathf.Sqrt(p * p + q * q); }
    // Metres down whichever beach is there, with no crease where two of them meet.
    public static float OffShore(float x, float z)
    {
        float a = DownShore(x, z), b = Rim(x, z), h = Mathf.Max(4f - Mathf.Abs(a - b), 0f) * 0.25f;
        return Mathf.Max(a, b) + h * h;
    }

    // Depth under the sea's flat level at u metres past the waterline; negative (dry) before it. One slope through the
    // waterline, no step: a flat foreshore, a slope of up to 1 in 4, then the even floor of the bay.
    public static float SeaDepthAt(float u) => u <= 0f
        ? 0.075f * u - 0.0055f * u * u
        : 0.045f * u + 0.03f * u / (1f + 0.1f * u * u) + 10.5f * (1f - Mathf.Exp(-Mathf.Pow(u / 36f, 1.6f)));

    // The least water (m) over a root on a boulder where the sea is 'deep' m deep: under it the trough of a big wave would leave it dry.
    public static float LeastCover(float deep) => 0.06f + 0.3f * Mathf.Clamp(deep, 0f, 3f);

    public static float PondE(float x, float z)
    {
        float dx = (x - PondCentre.x) / PondRadii.x, dz = (z - PondCentre.y) / PondRadii.y;
        float e = Mathf.Sqrt(dx * dx + dz * dz), a = Mathf.Atan2(dz, dx);
        return e * (1f + 0.07f * Mathf.Sin(2f * a + 1f) + 0.05f * Mathf.Sin(3f * a + 4f));
    }

    // The ground at (x, z) where the garden's own rolling height is h.
    public static float Shore(float x, float z, float h)
    {
        float s = OffShore(x, z);
        // dunes on the headlands, down to nothing at the garden's edge and at the outer rim
        float ax = Mathf.Abs(x), dune = Smooth(66f, 84f, ax) * Smooth(-50f, -64f, z) * (1f - Smooth(-4f, 10f, s));
        if (dune > 0f) h += dune * (2.2f + 1.6f * Noise(x * 0.09f, z * 0.09f, 3));
        if (s > 0f)
        {
            float u = s - WaterlineAt;
            float y = SeaLevel - SeaDepthAt(u);
            // gentle bumps on the floor, none at the waterline; ridges of sand across the slope
            float b = Smooth(2f, 16f, u);
            y += b * (0.75f * (Noise(x * 0.075f, z * 0.075f, 1) - 0.5f) + 0.3f * (Noise(x * 0.21f, z * 0.21f, 2) - 0.5f));
            h = Mathf.Lerp(h, y, Smooth(0f, 9f, s));
        }
        float e = PondE(x, z);
        if (e < 2f)
        {
            // the bowl, a low bank round it, then over to the ground as it lies
            float y = e < 1f ? PondLevel - PondDepth * Smooth(0f, 0.8f, 1f - e) : PondLevel + 0.42f * Smooth(1f, 1.32f, e) + 0.12f * (e - 1f);
            h = Mathf.Lerp(y, h, Smooth(1.25f, 2f, e));
        }
        return h;
    }

    // 0 lawn .. 1 beach and sea floor, with an uneven edge.
    public static float Sand(float x, float z) => Smooth(-0.5f, 4.5f, Mathf.Max(DownShore(x, z), Rim(x, z) - 4.5f) + 4f * (Noise(x * 0.35f, z * 0.35f, 4) - 0.5f));
    // 0 lawn .. 1 the pond's muddy bank and floor.
    public static float Mud(float x, float z) => 1f - Smooth(1.08f, 1.42f, PondE(x, z) + 0.3f * (Noise(x * 0.6f, z * 0.6f, 5) - 0.5f));
    // Whether the lawn's tall grass and thatch grow here (they thin out in tongues over the edge of the sand).
    public static bool Lawn(float x, float z) => Mathf.Max(Sand(x, z), Mud(x, z)) < 0.2f + 0.45f * Noise(x * 0.8f, z * 0.8f, 6);

    // The flat water level over (x, z): the pond inside its bank, the sea from the beach's top outward, else none (-1000).
    public static bool InPond(float x, float z) => PondE(x, z) < 1.25f;
    public static float FlatWater(float x, float z) => InPond(x, z) ? PondLevel : OffShore(x, z) > 0f ? SeaLevel : -1000f;
    // The map of still water (GemsWater): the pond inside its bank, from there steeply down through the ground to the sea's
    // level, which stands under all the land.
    public static float StillLevel(float x, float z) => Mathf.Max(SeaLevel, PondLevel - 20f * Mathf.Max(0f, PondE(x, z) - 1.25f));
    // The square GemsWater reads its maps from: all of the land and the beaches round it, out to water too deep to see into.
    public const float WaterSouth = -160f, WaterNorth = FieldNorth + 32f, WaterSize = WaterNorth - WaterSouth;
    public static readonly Vector2 WaterMiddle = new(0f, 0.5f * (WaterSouth + WaterNorth));

    // Keeps a walker on the ground there is: the garden's square, and the wider coast south of SideZ.
    public static Vector2 KeepIn(float x, float z)
    {
        z = Mathf.Clamp(z, SwimZMin, FieldNorth);
        x = Mathf.Clamp(x, -SwimX, SwimX);
        if (z > SideZ && Mathf.Abs(x) > FieldHalf)
        {
            if (Mathf.Abs(x) - FieldHalf < z - SideZ) x = Mathf.Sign(x) * FieldHalf; else z = SideZ;
        }
        return new Vector2(x, z);
    }

    // The top of the rocks over (x, z), -1000 where there is none (an ellipsoid a little inside the stone).
    public static float RockTop(Plan p, float x, float z, System.Func<float, float, float> ground)
    {
        float top = -1000f;
        foreach (var r in p.rocks)
        {
            float dx = x - r.pos.x, dz = z - r.pos.y;
            float far = Mathf.Max(r.half.x, r.half.z);
            if (dx * dx + dz * dz > far * far) continue;
            float a = r.yawDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            float lx = (dx * ca - dz * sa) / r.half.x, lz = (dx * sa + dz * ca) / r.half.z;
            float q = 1f - lx * lx - lz * lz;
            if (q > 0f) top = Mathf.Max(top, RockCentreY(r, ground) + 0.92f * r.half.y * Mathf.Sqrt(q));
        }
        return top;
    }
    public static float RockCentreY(in SeaRock r, System.Func<float, float, float> ground) => ground(r.pos.x, r.pos.y) + 0.3f * r.half.y;

    // ---- the plan ----

    static WaterStand W(string name, float x, float z, float hx, float hz, float d0, float d1, bool onRocks, params WaterKind[] kinds) =>
        new() { name = name, centre = new Vector2(x, z), halfX = hx, halfZ = hz, depthMin = d0, depthMax = d1, onRocks = onRocks, kinds = kinds };

    static void AddShore(Plan p)
    {
        // the waterline
        p.places.Add(new ShorePlace { name = "Reeds (pond)", centre = new Vector2(-27.6f, -46f), halfX = 2.2f, halfZ = 4.4f, reeds = true, pond = true });
        p.places.Add(new ShorePlace { name = "Bald cypress: place kept", centre = new Vector2(-44f, -46f), halfX = 3.4f, halfZ = 4.4f, pond = true });
        p.places.Add(new ShorePlace { name = "Reeds (shore)", centre = new Vector2(-46f, -69f), halfX = 8f, halfZ = 3.2f, reeds = true });
        p.places.Add(new ShorePlace { name = "Mangrove: place kept", centre = new Vector2(47f, -69.5f), halfX = 9f, halfZ = 4.5f });

        // the pond, then the sea from the shallows out
        p.water.Add(new WaterStand { name = "Pondweed", kinds = new[] { WaterKind.Pondweed }, centre = new Vector2(-37.6f, -45.4f), halfX = 2.7f, halfZ = 2.7f, depthMin = 0.5f, depthMax = 3f, pond = true });
        p.water.Add(new WaterStand { name = "Water lilies", kinds = new[] { WaterKind.LilyPad, WaterKind.LilyFlower }, centre = new Vector2(-32.6f, -44.6f), halfX = 2.1f, halfZ = 2.9f, depthMin = 0.45f, depthMax = 3f, pond = true });
        p.water.Add(W("Bladder wrack", 25f, -74f, 8.5f, 4.5f, 0.15f, 2.6f, true, WaterKind.BladderWrack));
        p.water.Add(W("Sea lettuce", -22f, -76.5f, 8f, 4f, 0.45f, 3.4f, false, WaterKind.SeaLettuce));
        p.water.Add(W("Eelgrass", 2f, -87f, 18f, 6.5f, 1.6f, 6f, false, WaterKind.Eelgrass));
        p.water.Add(W("Red algae", -30f, -92f, 8.5f, 7f, 3f, 9f, false, WaterKind.RedAlga));
        p.water.Add(W("Sea anemones", 32f, -90f, 7f, 5f, 3f, 9f, true, WaterKind.Anemone, WaterKind.SoftCoral));
        p.water.Add(W("Kelp forest", 0f, -112f, 19f, 11f, 6.5f, 15f, false, WaterKind.Kelp));
        p.water.Add(W("Sponges and sea fans", 34f, -107f, 9f, 7f, 5f, 15f, true, WaterKind.TubeSponge, WaterKind.SeaFan));
        p.water.Add(W("Corals", -34f, -110f, 9f, 6.5f, 5f, 15f, true, WaterKind.StagCoral, WaterKind.SoftCoral));
        // the large ones, in the free water round these
        p.water.Add(W("Table corals", 55f, -93f, 9f, 6f, 3f, 8.5f, true, WaterKind.TableCoral));
        p.water.Add(W("Forest kelp", -56f, -96f, 10f, 6.5f, 3f, 9.5f, false, WaterKind.ForestKelp));
        p.water.Add(W("Bull kelp", 57f, -115f, 10f, 8f, 6f, 13f, false, WaterKind.BullKelp));
        p.water.Add(W("Giant barrel sponges", 29f, -123f, 9f, 5f, 8f, 15f, true, WaterKind.BarrelSponge));
        p.water.Add(W("Black coral trees", -29f, -124f, 9f, 5.5f, 8f, 15f, true, WaterKind.BlackCoral));
        // the pads lie wherever the pond is free (GiantPads); most of them here
        p.water.Add(new WaterStand { name = "Giant water lilies", kinds = new[] { WaterKind.GiantPad, WaterKind.LilyFlower }, centre = new Vector2(-34.9f, -49f), halfX = 3.4f, halfZ = 0.9f, depthMin = 0.35f, depthMax = 3f, pond = true });

        AddRocks(p);

        // views (key X): the beach, the waterline, then every stand
        p.groups.Add(new Group { name = "Beach", centre = new Vector2(0f, -80f), viewFrom = new Vector2(PathX(-52f), -52f), viewHeight = 2.4f });
        p.groups.Add(new Group { name = "Waterline: reeds and half-flooded trees", centre = new Vector2(-46f, -69f), viewFrom = new Vector2(-33f, -61f), viewHeight = 2.2f });
        p.groups.Add(new Group { name = "Pond", centre = PondCentre, viewFrom = new Vector2(-33f, -53.5f), viewHeight = 2.6f });
        for (int i = 0; i < p.water.Count; i++)
        {
            var w = p.water[i];
            w.group = p.groups.Count;
            p.water[i] = w;
            bool kelp = w.kinds[0] == WaterKind.Kelp, large = w.kinds[0] >= WaterKind.BullKelp && !w.pond;
            // from the shallow side, under the water where it is deep enough
            Vector2 from = w.pond ? w.centre + new Vector2(0.4f, -2.2f) : w.centre + new Vector2(0f, w.halfZ + (kelp ? 1f : large ? 2f : 0f));
            p.groups.Add(new Group { name = w.name, centre = w.centre, viewFrom = from, viewHeight = w.pond ? (w.name == "Pondweed" ? 0.8f : 2.4f) : w.name == "Bladder wrack" ? 2.4f : large ? 3.2f : 1.5f });
        }
    }

    // Boulders for the stands that sit on rock, plus a few on their own; none touches another or a stand of other plants.
    static void AddRocks(Plan p)
    {
        int id = 0;
        for (int s = 0; s < p.water.Count; s++)
        {
            var w = p.water[s];
            if (!w.onRocks) continue;
            bool shallow = w.depthMin < 1f;
            int want = shallow ? 11 : 8;
            for (int t = 0, placed = 0; t < 200 && placed < want; t++)
            {
                int k = 700 + 400 * s + t;
                float a = H01(k, 1) * 6.2831853f, d = Mathf.Sqrt(H01(k, 2)) * 0.86f;
                float size = Mathf.Lerp(shallow ? 0.55f : 0.8f, shallow ? 1.25f : 1.9f, H01(k, 3) * H01(k, 4) + (placed < 2 ? 0.5f : 0f));
                var pos = new Vector2(w.centre.x + w.halfX * d * Mathf.Cos(a), w.centre.y + w.halfZ * d * Mathf.Sin(a));
                if (AddRock(p, pos, size, k, id, s)) { placed++; id++; }
            }
        }
        for (int t = 0, placed = 0; t < 200 && placed < 12; t++)
        {
            int k = 9000 + t;
            var pos = new Vector2(Mathf.Lerp(-58f, 60f, H01(k, 1)), Mathf.Lerp(-126f, -70f, H01(k, 2)));
            bool free = true;
            foreach (var w in p.water) if (!w.pond && InEllipse(w.centre, w.halfX, w.halfZ, pos.x, pos.y, 3f)) { free = false; break; }
            foreach (var q in p.places) if (InEllipse(q.centre, q.halfX, q.halfZ, pos.x, pos.y, 3f)) { free = false; break; }
            if (Mathf.Abs(pos.x) < 9f && pos.y > -84f) free = false;   // the way in from the path stays open
            if (free && AddRock(p, pos, Mathf.Lerp(0.5f, 1.8f, H01(k, 3) * H01(k, 4)), k, id, -1)) { placed++; id++; }
        }
    }

    static bool AddRock(Plan p, Vector2 pos, float size, int k, int id, int stand)
    {
        foreach (var r in p.rocks) if ((r.pos - pos).magnitude < Mathf.Max(r.half.x, r.half.z) + size * 1.25f + 0.35f) return false;
        p.rocks.Add(new SeaRock
        {
            pos = pos, seed = id, stand = stand, yawDeg = H01(k, 5) * 360f,
            half = new Vector3(size * (1f + 0.25f * H01(k, 6)), size * (0.55f + 0.3f * H01(k, 7)), size * (0.75f + 0.25f * H01(k, 8))),
        });
        return true;
    }

    // ---- the large plants that are set one by one ----

    public struct LargePlant { public Vector3 pos, up; public float size, yaw01, depth; public int id; }

    // One to three on each boulder of the stand, on its upper side: clear of each other, of the stones round it and of the surface.
    public static List<LargePlant> LargeOnRocks(Plan p, int stand, WaterKind kind, Vector2 sizes, float perM2, float lean, System.Func<float, float, float> ground)
    {
        var put = new List<LargePlant>();
        bool table = kind == WaterKind.TableCoral;
        float wide = table ? 1f : kind == WaterKind.BarrelSponge ? 0.5f : 0.62f, tall = table ? 0.55f : 1.05f, least = table ? 0.86f : 0.74f;
        foreach (var r in p.rocks)
        {
            if (r.stand != stand) continue;
            var c = new Vector3(r.pos.x, RockCentreY(r, ground), r.pos.y);
            int want = Mathf.Clamp(Mathf.RoundToInt(4f * (r.half.x * r.half.z + 0.5f * r.half.y * (r.half.x + r.half.z)) * perM2), 1, 3);
            for (int t = 0, here = 0; t < 40 && here < want; t++)
            {
                int k = 40000 + 1000 * (int)kind + 97 * r.seed + t;
                // later tries take smaller plants
                float up = Mathf.Lerp(least, 1f, H01(k, 1)), a = H01(k, 2) * 6.2831853f, flat = Mathf.Sqrt(1f - up * up), size = Mathf.Lerp(sizes.x, sizes.y, H01(k, 3) * (1f - t / 60f));
                if (here > 0) size = Mathf.Lerp(sizes.x, size, 0.5f);
                var d = new Vector3(Mathf.Cos(a) * flat, up, Mathf.Sin(a) * flat);
                Vector3 at = c + SeaRockShape.Point(r, d);
                if (SeaLevel - at.y < size * tall + 0.5f) continue;
                bool free = true;
                foreach (var q in put) if ((new Vector2(q.pos.x, q.pos.z) - new Vector2(at.x, at.z)).magnitude < 0.92f * wide * (q.size + size)) { free = false; break; }
                // a plate hangs over no other stone
                for (int s = 0; s < 16 && free && table; s++)
                {
                    float b = s * 0.7853982f, far = size * (s < 8 ? 1f : 0.6f), x = at.x + far * Mathf.Cos(b), z = at.z + far * Mathf.Sin(b);
                    if (Mathf.Max(RockTop(p, x, z, ground), ground(x, z)) > at.y + 0.25f * size) free = false;
                }
                if (!free) continue;
                Vector3 n = SeaRockShape.Normal(r, d);
                put.Add(new LargePlant { pos = at - n * (0.02f * size), up = Vector3.Lerp(Vector3.up, n, lean).normalized, size = size, yaw01 = H01(k, 4), depth = SeaLevel - at.y, id = k });
                here++;
            }
        }
        return put;
    }

    // The great pads: side by side where the pond is deep enough for one and free of its other plants. Largest first.
    public static List<LargePlant> GiantPads(Plan p, Vector2 radii, int most, System.Func<float, float, float> ground)
    {
        var put = new List<LargePlant>();
        const int tries = 1600;
        for (int t = 0; t < tries && put.Count < most; t++)
        {
            float x = PondCentre.x + PondRadii.x * (2f * H01(t, 51) - 1f), z = PondCentre.y + PondRadii.y * (2f * H01(t, 52) - 1f), r = Mathf.Lerp(radii.y, radii.x, Mathf.Clamp01(1.25f * t / tries + 0.2f * (H01(t, 53) - 0.5f)));
            float deep = PondLevel - ground(x, z);
            bool free = deep > 0.35f;
            for (int s = 0; s < 12 && free; s++) free = PondLevel - ground(x + 1.05f * r * Mathf.Cos(s * 0.5236f), z + 1.05f * r * Mathf.Sin(s * 0.5236f)) > 0.12f;
            foreach (var w in p.water) if (free && w.pond && w.kinds[0] != WaterKind.GiantPad && InEllipse(w.centre, w.halfX, w.halfZ, x, z, r + 0.28f)) free = false;      // 0.28: how far their own leaves reach out
            foreach (var q in p.places) if (free && q.pond && InEllipse(q.centre, q.halfX, q.halfZ, x, z, r + 0.1f)) free = false;
            foreach (var q in put) if (free && (new Vector2(q.pos.x, q.pos.z) - new Vector2(x, z)).magnitude < 1.03f * (q.size + r)) free = false;
            if (!free) continue;
            put.Add(new LargePlant { pos = new Vector3(x, PondLevel + 0.03f, z), up = new Vector3(0.02f * (H01(t, 54) - 0.5f), 1f, 0.02f * (H01(t, 55) - 0.5f)).normalized, size = r, yaw01 = H01(t, 56), depth = deep, id = t });
        }
        return put;
    }

    // Their flowers (size: half their width is 0.85 of it), each beside a pad and clear of the others.
    public static List<LargePlant> GiantFlowers(Plan p, List<LargePlant> pads, int most, System.Func<float, float, float> ground)
    {
        var put = new List<LargePlant>();
        for (int i = 0; i < pads.Count && put.Count < most; i++)
            for (int t = 0; t < 24; t++)
            {
                int k = 100 * i + t;
                float r = Mathf.Lerp(0.195f, 0.23f, H01(k, 61)), a = H01(k, 62) * 6.2831853f, x = pads[i].pos.x + (pads[i].size + r + 0.03f) * Mathf.Cos(a), z = pads[i].pos.z + (pads[i].size + r + 0.03f) * Mathf.Sin(a);
                float deep = PondLevel - ground(x, z);
                bool free = deep > 0.3f;
                foreach (var q in pads) if ((new Vector2(q.pos.x, q.pos.z) - new Vector2(x, z)).magnitude < q.size + r) free = false;
                foreach (var q in put) if ((new Vector2(q.pos.x, q.pos.z) - new Vector2(x, z)).magnitude < 1f) free = false;
                foreach (var w in p.water) if (w.pond && w.kinds[0] != WaterKind.GiantPad && InEllipse(w.centre, w.halfX, w.halfZ, x, z, r + 0.28f)) free = false;
                if (!free) continue;
                put.Add(new LargePlant { pos = new Vector3(x, PondLevel + 0.06f, z), up = Vector3.up, size = r, yaw01 = H01(k, 63), depth = deep, id = 7000 + k });
                break;
            }
        return put;
    }

    public static bool InEllipse(Vector2 c, float hx, float hz, float x, float z, float grow = 0f)
    {
        float dx = (x - c.x) / (hx + grow), dz = (z - c.y) / (hz + grow);
        return dx * dx + dz * dz <= 1f;
    }
}
