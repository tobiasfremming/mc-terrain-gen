using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

// Stones of a kind as items, and the way from a skin made on a worker to a Mesh. Main thread, but for Grid.
public static class StoneMeshes
{
    static readonly Dictionary<string, RockStyle> s_styles = new Dictionary<string, RockStyle>();
    static RockStyle Style(string name) { if (s_styles.TryGetValue(name, out var s) && s != null) return s; s = RockStylePresets.Create(name); if (s == null) s = RockStylePresets.Create("WindRounded"); s.hideFlags = HideFlags.HideAndDontSave; return s_styles[name] = s; }

    // Makes an unmade stone (Item.Stone) one of this kind: shape, colour, weight, name.
    public static Item Give(Item it, string kind)
    {
        var k = RockKind.Of(kind); it.origin = new StonePiece { kind = k, style = k.style, seed = it.seed, half = it.half }; it.name = k.displayName.ToLowerInvariant();
        var p = StonePiece.Of(it); it.mesh = Raw(p); it.stoneMass = p.mass; it.ownsMesh = true; return it;
    }
    public static Item New(string kind, float half, uint seed) { var k = RockKind.Of(kind); return Give(Item.Stone(new Vector3(half * k.narrow, half * k.flat, half), seed), kind); }

    // fits the rock to its half size about its middle; the same on any thread
    static void Shape(StonePiece p, int fine, RockStyle style, out List<Vector3> v, out List<Vector3> n, out List<Color> c, out List<int> t)
    {
        v = new List<Vector3>(); n = new List<Vector3>(); c = new List<Color>(); t = new List<int>(); RockMeshBuilder.Build(style, p.seed, fine, v, n, c, t); Vector3 lo = v[0], hi = lo; foreach (var q in v) { lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
        Vector3 e = 0.5f * (hi - lo), m = 0.5f * (hi + lo), k = new Vector3(p.half.x / e.x, p.half.y / e.y, p.half.z / e.z); for (int i = 0; i < v.Count; i++) { v[i] = Vector3.Scale(v[i] - m, k); n[i] = new Vector3(n[i].x / k.x, n[i].y / k.y, n[i].z / k.z).normalized; }
    }
    static Mesh Raw(StonePiece p)
    {
        Shape(p, 3, Style(p.style), out var v, out var n, out var c, out var t); var u = new List<Vector4>(v.Count); for (int i = 0; i < v.Count; i++) { u.Add(v[i]); c[i] = new Color(0f, 0.6f + 0.4f * c[i].r, 0f, 1f); }
        p.mass = Knap.Volume(v, t) * p.kind.density; var m = new Mesh { name = "Stone " + p.kind.displayName }; m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetUVs(1, u); m.SetTriangles(t, 0); m.RecalculateBounds(); return m;
    }
    // For a worker: the style is asked for beforehand.
    public static Func<StoneField> Grid(StonePiece p) { var style = Style(p.style); return () => { Shape(p, 4, style, out var v, out _, out _, out var t); return Knap.Grid(v.ToArray(), v.Count, t.ToArray(), t.Count); }; }

    // One copy of memory each; a worker has put it together (Knap.Skin).
    const MeshUpdateFlags kQuick = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontResetBoneBounds | MeshUpdateFlags.DontNotifyMeshUsers;
    static readonly VertexAttributeDescriptor[] s_layout = { new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4) };
    public static Mesh Upload(StoneSkin k, Mesh to = null)
    {
        if (to == null) to = new Mesh { name = "Worked stone" }; int n = k.all.Length, m = k.t.Length; var box = new Bounds(0.5f * (k.lo + k.hi), k.hi - k.lo); to.SetVertexBufferParams(n, s_layout); to.SetVertexBufferData(k.all, 0, 0, n, 0, kQuick); to.SetIndexBufferParams(m, IndexFormat.UInt32); to.SetIndexBufferData(k.t, 0, 0, m, kQuick);
        to.subMeshCount = 1; to.SetSubMesh(0, new SubMeshDescriptor(0, m) { bounds = box, vertexCount = n }, kQuick); to.bounds = box; return to;
    }

    // The meshes of a skin; its collider is cooked on a worker. Not to be used or thrown away before Ready.
    public sealed class Made { public Mesh mesh, hull; Task _cook; public bool Ready => _cook == null || _cook.IsCompleted; internal void Cook() { if (hull == null) return; int id = hull.GetInstanceID(); _cook = Task.Run(() => Physics.BakeMesh(id, true)); } public void Drop() { try { _cook?.Wait(); } catch (Exception) { } UnityEngine.Object.Destroy(mesh); if (hull != null) UnityEngine.Object.Destroy(hull); } }
    public static Made Make(StoneSkin k)
    {
        var r = new Made { mesh = Upload(k) }; if (k.hull.Count > 3) { var h = r.hull = new Mesh { name = "Stone hull" }; h.SetVertices(k.hull); h.SetTriangles(k.hullTris, 0); h.RecalculateBounds(); r.Cook(); } return r;
    }
    // The item from now on: shape, name, weight, its own mesh and collider body. A body that lies in the world has to be made anew (ItemWorld.Lift, Spawn).
    public static void Dress(Item it, StonePiece p, StoneSkin k, Made m)
    {
        if (it.ownsMesh && it.mesh != null) UnityEngine.Object.Destroy(it.mesh); if (it.hull != null) UnityEngine.Object.Destroy(it.hull); Knap.Fit(it, p, k); it.mesh = m.mesh; it.hull = m.hull; it.ownsMesh = true;
    }

    // One whole blow on a stone nobody sees, so that the first real one finds everything loaded and compiled: a step a frame.
    static int s_warm; static StoneJob s_warmJob; static Made s_warmMade;
    public static void Warm()
    {
        switch (s_warm)
        {
            case 0: s_warm = 1; var k = RockKind.Of("Flint"); var p = new StonePiece { kind = k, style = k.style, seed = 5, half = new Vector3(0.024f, 0.012f, 0.03f) }; s_warmJob = new StoneJob { piece = p, grid = Grid(p), plans = true, fit = true, from = new Vector3(0f, 0.03f, 0f), way = Vector3.down, force = 4f, seed = 1 }.Start(); break;
            case 1: if (!s_warmJob.Done) return; s_warm = 2; if (s_warmJob.fault != null || s_warmJob.skin == null) { s_warm = 4; s_warmJob = null; } break;
            case 2: s_warm = 3; s_warmMade = Make(s_warmJob.skin); break;
            case 3: if (!s_warmMade.Ready) return; s_warm = 4; var it = new Item { kind = ItemKind.Stone, seed = 1 }; Dress(it, s_warmJob.piece, s_warmJob.skin, s_warmMade); var b = ItemBody.Make(it, new Vector3(0f, -500f, 0f), Quaternion.identity, s_warmJob.piece.kind.Material, null); b.gameObject.SetActive(false); UnityEngine.Object.Destroy(b.gameObject); ItemWorld.Discard(it); s_warmJob = null; s_warmMade = null; break;
        }
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Cold() { s_warm = 0; s_warmJob = null; s_warmMade = null; }
}
