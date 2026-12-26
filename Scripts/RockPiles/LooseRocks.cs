using UnityEngine;

// Rocks that lie by themselves on the land: scree, moraine, river stones, boulders. Not cells of a pile (RockTiles) but blocks of the bedrock between its joints, broken further. About 1 m long,
// the middle at 0, lying on their broadest side. The same id is the same rock at every detail. Any thread
public static class LooseRocks
{
    sealed class Block { public Vector2 broad, high; public float tilt; public int big, small; public float bigTo, smallTo, across; public float full; public float rough, sharp; public RockLook look; }
    // broad, high: share of its length. tilt: how far its sides are from square. across: how much its breaks keep to its joints. full: the least of its box it fills: a pyramid fills a third
    static readonly Block[] s_all =
    {
        new Block { broad = new Vector2(0.6f, 0.92f), high = new Vector2(0.42f, 0.7f), tilt = 0.34f, big = 4, small = 6, bigTo = 0.24f, smallTo = 0.10f, across = 0.15f, full = 0.52f, rough = 0.055f, sharp = 0.45f, look = new RockLook { edge = 0.085f, nick = 0.09f, dish = 0.06f } },
        new Block { broad = new Vector2(0.5f, 0.9f), high = new Vector2(0.10f, 0.24f), tilt = 0.30f, big = 3, small = 3, bigTo = 0.24f, smallTo = 0.08f, across = 0f, full = 0.56f, rough = 0.035f, sharp = 0.8f, look = new RockLook { edge = 0.035f, nick = 0.13f, dish = 0.02f, layer = 0.06f } },
        new Block { broad = new Vector2(0.45f, 0.85f), high = new Vector2(0.32f, 0.62f), tilt = 0.52f, big = 4, small = 7, bigTo = 0.30f, smallTo = 0.12f, across = 0.35f, full = 0.46f, rough = 0.05f, sharp = 0.9f, look = new RockLook { edge = 0.022f, nick = 0.12f, dish = 0.09f } },
        new Block { broad = new Vector2(0.66f, 0.92f), high = new Vector2(0.40f, 0.68f), tilt = 0.12f, big = 1, small = 0, bigTo = 0.14f, smallTo = 0f, across = 0f, full = 0.6f, rough = 0.05f, sharp = 0.3f, look = new RockLook { powerFrom = 2.1f, powerTo = 3.0f } },
        new Block { broad = new Vector2(0.68f, 0.96f), high = new Vector2(0.55f, 0.85f), tilt = 0.32f, big = 4, small = 2, bigTo = 0.20f, smallTo = 0.10f, across = 0.6f, full = 0.56f, rough = 0.13f, sharp = 0.5f, look = new RockLook { powerFrom = 4.5f, powerTo = 9f, flake = 0.03f } },
    };
    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    static Vector3 Ball(uint a, uint b) { float y = 2f * U(a, b, 1) - 1f, t = 6.2832f * U(a, b, 2), r = Mathf.Sqrt(1f - y * y); return new Vector3(r * Mathf.Cos(t), y, r * Mathf.Sin(t)); }

    public static RockTiles.Rock Make(StoneForm kind, uint seed, int detail)
    {
        var k = s_all[(int)kind]; uint id = TerrainNoise.Hash(seed, (uint)kind, 811u); var best = new RockShape(); var b = new RockShape(); float most = -1f; for (uint t = 0; t < 6 && most < k.full; t++) { Break(b, k, TerrainNoise.Hash(id, t, 812u)); float f = Full(b); if (f > most) { most = f; best.From(b); } }
        Settle(best); var o = new RockTiles.Rock { id = id, kind = kind }; RockTiles.Finish(best, k.look, o, new RockTiles.Seed { x = Vector3.right, y = Vector3.up, z = Vector3.forward }, detail, k.sharp, k.rough, null); return o;
    }

    static void Break(RockShape b, Block k, uint id)
    {
        var h = 0.5f * new Vector3(1f, Mathf.Lerp(k.high.x, k.high.y, U(id, 1, 3)), Mathf.Lerp(k.broad.x, k.broad.y, U(id, 2, 3))); b.Box(h * 1.6f); b.snap = 0.018f * h.y / 0.3f;
        for (uint s = 0; s < 6; s++)       // its sides, opposite ones much alike: they are the same joint
        {
            var n = s / 2 == 0 ? Vector3.right : s / 2 == 1 ? Vector3.up : Vector3.forward; float far = s / 2 == 0 ? h.x : s / 2 == 1 ? h.y : h.z, lean = k.tilt * (s / 2 == 1 ? 0.45f : 1f); if ((s & 1) == 1) n = -n; n = (n + ((s & 1) == 0 ? 1f : -1f) * lean * Ball(id, 10u + s / 2) + 0.6f * lean * Ball(id, 20u + s)).normalized; b.Cut(n, far * (0.9f + 0.1f * U(id, 30u + s, 3)), 0.6f);
        }
        for (uint c = 0; c < k.big + k.small; c++)     // big pieces off its corners and edges, then small ones: in nature too most breaks are small
        {
            bool big = c < k.big; if (b.faces.Count == 0) return; var f = b.faces[(int)(U(id, 40u + c, 4) * b.faces.Count) % b.faces.Count]; int e = (int)(U(id, 40u + c, 5) * f.Length) % f.Length; Vector3 p = b.v[f[e]], q = b.v[f[(e + 1) % f.Length]], at = Vector3.Lerp(p, q, U(id, 40u + c, 6) < 0.5f ? 0f : 0.5f);
            var n = new Vector3(at.x / h.x, at.y / h.y, at.z / h.z).normalized; if (U(id, 40u + c, 7) < k.across) { int a = (int)(U(id, 40u + c, 8) * 2.99f); n[a] *= 0.12f; } n = (n + 0.4f * Ball(id, 60u + c)).normalized; float back = b.Far(-n), front = b.Far(n), deep = (front + back) * (big ? Mathf.Lerp(0.07f, k.bigTo, U(id, 40u + c, 9)) : Mathf.Lerp(0.02f, k.smallTo, U(id, 40u + c, 9))); b.Cut(n, front - deep, big ? 1f : 0.5f);
        }
    }

    static float Volume(RockShape b, out Vector3 middle) { float all = 0f; middle = Vector3.zero; foreach (var f in b.faces) for (int i = 2; i < f.Length; i++) { Vector3 p = b.v[f[0]], q = b.v[f[i - 1]], r = b.v[f[i]]; float w = Mathf.Abs(Vector3.Dot(p, Vector3.Cross(q, r))) / 6f; all += w; middle += w * 0.25f * (p + q + r); } middle /= Mathf.Max(all, 1e-6f); return all; }
    static float Full(RockShape b) => Volume(b, out _) / Mathf.Max(1e-6f, (b.Far(Vector3.right) + b.Far(Vector3.left)) * (b.Far(Vector3.up) + b.Far(Vector3.down)) * (b.Far(Vector3.forward) + b.Far(Vector3.back)));
    // Its weight over 0
    static void Settle(RockShape b) { Volume(b, out var m); for (int i = 0; i < b.v.Count; i++) b.v[i] -= m; b.Turned(); }
}
