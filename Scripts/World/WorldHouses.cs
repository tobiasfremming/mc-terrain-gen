using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Draws the houses of wood, straw and clay of the settlements near you, and says where their walls are for your feet. WorldVillages draws the stone huts beside them. Each house is put together on a thread when you come near: fine close by, then plainer plaster, at last fewer and bigger pieces
public sealed class WorldHouses : IDisposable
{
    public const float Reach = WorldVillages.Reach; const float kFine = 16f, kBig = 170f, kSolid = 60f; static readonly float[] kCell = { 0.065f, 0.12f, 0.30f };       // metres: a cell of the plaster's mesh at each level
    static readonly VertexAttributeDescriptor[] kCorner = { new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4) };
    internal sealed class Made { public int level; public WorldBuilt.Pile pile; public WorldMasonry.Pile stones; public ClaySkin skin; }
    // One house on its ground; positions from the scene's origin
    public sealed class Standing
    {
        public readonly Villages.Village village; public readonly BuiltHouse house; public readonly Vector3 at; public readonly float turn; readonly WorldGround _g; readonly float _cos, _sin; internal int level = -1, asked = -1; internal WorldBuilt.Pile pile; internal WorldMasonry.Pile stones; internal Mesh skin; internal Made done;
        public Standing(Villages.Village v, int i, WorldGround g)
        {
            village = v; house = v.built[i]; _g = g; var h = v.plan.houses[i]; turn = h.turn; float a = turn * Mathf.Deg2Rad; _cos = Mathf.Cos(a); _sin = Mathf.Sin(a); at = new Vector3((float)(v.x - g.x) + h.at.x, 0f, (float)(v.z - g.z) + h.at.y); at.y = Floor(house, High);
        }
        // Over the highest ground under it, on its stones
        public static float Floor(BuiltHouse h, Func<float, float, float> high) { float o = -1e9f; for (int k = 0; k < 9; k++) o = Mathf.Max(o, high((k % 3 - 1) * h.half.x, (k / 3 - 1) * h.half.y)); return o + h.foot; }
        float High(float x, float z) => _g.Height(at.x + x * _cos + z * _sin, at.z - x * _sin + z * _cos);
        public float Ground(float x, float z) => High(x, z) - at.y;
        public Vector3 Into(Vector3 p) { p -= at; return new Vector3(p.x * _cos - p.z * _sin, p.y, p.x * _sin + p.z * _cos); }
        // Above 0 in a wall, the floor or the roof; about metres
        public float Solid(Vector3 p) { float x = p.x - at.x, z = p.z - at.z, r = house.Reach + 1.2f; return x * x + z * z > r * r ? -1f : house.Inside(Into(p)); }
    }

    readonly Material _mat; readonly WorldBuilt _built; readonly WorldMasonry _masonry; readonly List<Villages.Village> _all; readonly List<Standing> _near = new List<Standing>(); volatile Standing[] _solid = new Standing[0]; WorldGround _ground; readonly object _lock = new object(); readonly List<(Standing s, int level)> _todo = new List<(Standing, int)>(); readonly MaterialPropertyBlock _props = new MaterialPropertyBlock(); Thread _work; volatile bool _over; volatile string _wrong; Vector3 _you; static readonly int kClay = Shader.PropertyToID("_Clay");
    public string Wrong => _wrong ?? _built.Wrong; public int Pieces => _built.Pieces; public int Triangles => _built.Triangles; public int Houses => _near.Count; public int Waiting { get { lock (_lock) return _todo.Count; } }

    // masonry: draws the stones under the houses
    public WorldHouses(Villages all, Shader built, WorldMasonry masonry) { _all = all.all; _masonry = masonry; _built = new WorldBuilt(built); _mat = new Material(built) { name = "Clay houses", hideFlags = HideFlags.HideAndDontSave }; _mat.EnableKeyword("_CLAY"); }
    public void Stand(WorldGround g) { Leave(); _ground = g; }
    public void Leave() { lock (_lock) _todo.Clear(); foreach (var s in _near) Drop(s); _near.Clear(); _solid = new Standing[0]; _ground = null; }
    static void Drop(Standing s) { if (s.skin != null) UnityEngine.Object.Destroy(s.skin); s.skin = null; }

    // Ground and walls together
    public Func<Vector3, float> With(Func<Vector3, float> rock) => p => { float d = rock(p); foreach (var s in _solid) d = Mathf.Max(d, s.Solid(p)); return d; };

    // Before WorldMasonry.Draw of the frame
    public void Draw(Camera cam)
    {
        if (_ground == null || _wrong != null) return; Vector3 you = cam.transform.position; _you = you; if (Time.frameCount % 15 == 0 || _near.Count == 0 && Time.frameCount % 5 == 0)
        {
            for (int i = _near.Count - 1; i >= 0; i--) if (Flat(_near[i].at - you) > Reach + 300f) { var s = _near[i]; lock (_lock) _todo.RemoveAll(t => t.s == s); Drop(s); _near.RemoveAt(i); }
            foreach (var v in _all) { if (v.built == null) continue; float dx = (float)(v.x - _ground.x) - you.x, dz = (float)(v.z - _ground.z) - you.z; if (dx * dx + dz * dz > Reach * Reach || _near.Exists(q => q.village == v)) continue; for (int i = 0; i < v.built.Length; i++) if (v.built[i] != null) _near.Add(new Standing(v, i, _ground)); }
            _solid = _near.FindAll(s => Flat(s.at - you) < kSolid).ToArray();
        }
        foreach (var s in _near)
        {
            Made m; lock (_lock) { m = s.done; s.done = null; } if (m != null) { s.level = m.level; s.pile = m.pile; s.stones = m.stones; if (m.skin != null) Lay(ref s.skin, m.skin); }
            float away = Mathf.Max(0f, (s.at + Vector3.up * 0.4f * s.house.high - you).magnitude - s.house.Reach - 0.5f); if (away > Reach) continue; bool clay = s.house.kind == BuiltKind.Clay; int want = away > kBig * (s.level == 2 ? 0.9f : 1f) ? 2 : clay && away < kFine * (s.level == 0 ? 1.4f : 1f) ? 0 : 1;
            if (want != s.asked) { lock (_lock) { _todo.RemoveAll(t => t.s == s); _todo.Add((s, want)); s.asked = want; if (_work == null) { _work = new Thread(Work) { IsBackground = true, Name = "World houses", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); } Monitor.PulseAll(_lock); } }
            if (s.pile == null) continue; bool shadow = away < 200f; _built.Add(cam, s.pile, away, shadow); if (s.stones != null) _masonry?.Add(cam, s.stones, away, shadow); if (s.skin == null) continue;
            _props.SetVector(kClay, new Vector4(s.house.clay.r, s.house.clay.g, s.house.clay.b, 1f)); Graphics.RenderMesh(new RenderParams(_mat) { matProps = _props, worldBounds = new Bounds(s.at + Vector3.up * 0.4f * s.house.high, Vector3.one * 2f * (s.house.Reach + s.house.high)), receiveShadows = true, shadowCastingMode = shadow ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }, s.skin, 0, Matrix4x4.TRS(s.at, Quaternion.Euler(0f, s.turn, 0f), Vector3.one));
        }
        _built.Draw(cam);
    }
    static float Flat(Vector3 d) => Mathf.Sqrt(d.x * d.x + d.z * d.z);
    static void Lay(ref Mesh mesh, ClaySkin d)
    {
        if (mesh == null) mesh = new Mesh { name = "Clay", hideFlags = HideFlags.HideAndDontSave }; else mesh.Clear(); mesh.SetVertexBufferParams(d.corners.Length, kCorner); mesh.SetVertexBufferData(d.corners, 0, 0, d.corners.Length); mesh.SetIndexBufferParams(d.tris.Length, IndexFormat.UInt32); mesh.SetIndexBufferData(d.tris, 0, 0, d.tris.Length); mesh.subMeshCount = 1; mesh.SetSubMesh(0, new SubMeshDescriptor(0, d.tris.Length), MeshUpdateFlags.DontRecalculateBounds); mesh.bounds = d.box; mesh.UploadMeshData(false);
    }

    // ---- the thread: the nearest first
    void Work()
    {
        try
        {
            while (!_over)
            {
                (Standing s, int level) job; lock (_lock) { while (!_over && _todo.Count == 0) Monitor.Wait(_lock, 500); if (_over) return; int best = 0; float least = 1e30f; for (int i = 0; i < _todo.Count; i++) { float a = (_todo[i].s.at - _you).sqrMagnitude; if (a < least) { least = a; best = i; } } job = _todo[best]; _todo.RemoveAt(best); }
                var h = job.s.house; var w = new BuiltWork(h, job.s.Ground, job.s.at, job.s.turn, job.level == 2); var m = new Made { level = job.level, pile = new WorldBuilt.Pile(w) }; if (w.stones.Count > 0) { m.stones = new WorldMasonry.Pile(); m.stones.Add(StoneSet.Of.Field, w.stones); } if (h.kind == BuiltKind.Clay) m.skin = ClaySkin.Make(h, job.s.Ground, kCell[job.level]);
                lock (_lock) if (job.s.asked == job.level) job.s.done = m;
            }
        }
        catch (Exception e) { _wrong = "houses: " + e.Message; Debug.LogException(e); }
    }
    public void Dispose() { Leave(); _over = true; lock (_lock) Monitor.PulseAll(_lock); _built.Dispose(); UnityEngine.Object.Destroy(_mat); }
}
