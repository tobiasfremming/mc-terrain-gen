using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The shades of the settlements near you: cloths over poles cut from trees. AwningPlan.cs says where, Awning.cs how they are built, Scripts/Cloth moves the cloth. Made on the thread of ClothWorld
public sealed class WorldAwnings : IDisposable
{
    public const float Reach = 700f; const float kNear = 40f, kGone = 60f;      // m: every stub and cord; how much further off they are thrown away again
    sealed class Shade { public Awning a; public Awning.Site site; public Branches.Shape near, far; public Mesh nearMesh, farMesh; public Vector3 at; public ClothWorld.Cloth cloth; }
    sealed class Hamlet { public Villages.Village v; public Vector3 at; public volatile List<Awning.Site> sites; public readonly List<Shade> shades = new List<Shade>(); public readonly Queue<Shade> made = new Queue<Shade>(); public volatile bool gone; public int todo; }
    readonly List<Villages.Village> _all; readonly List<Hamlet> _near = new List<Hamlet>(); readonly Material _bark; readonly ClothWorld _cloths; WorldGround _ground; float _next;
    public string Wrong => _cloths.Wrong; public int Count { get { int n = 0; foreach (var h in _near) n += h.shades.Count; return n; } } public int Simulated => _cloths.Simulated; public float Milliseconds => _cloths.Milliseconds;
    // What else stands in a hamlet, m to it, places from its middle: houses of wood or straw, say. Set before Stand; asked on a thread
    public Func<Villages.Village, Vector2, float> taken;

    public WorldAwnings(Villages all, Shader cloth, Shader branch) { _all = all.all; _cloths = new ClothWorld(cloth) { reach = Reach }; _bark = new Material(branch) { name = "Cut branches", hideFlags = HideFlags.HideAndDontSave }; }
    public void Stand(WorldGround g) { Leave(); _ground = g; _next = 0f; }
    public void Leave() { foreach (var h in _near) Drop(h); _near.Clear(); _cloths.Clear(); _ground = null; }
    void Drop(Hamlet h) { h.gone = true; foreach (var s in h.shades) { _cloths.Remove(s.cloth); if (s.nearMesh != null) UnityEngine.Object.Destroy(s.nearMesh); if (s.farMesh != null) UnityEngine.Object.Destroy(s.farMesh); } h.shades.Clear(); }
    float Away(Villages.Village v, Vector3 you) { float x = (float)(v.x - _ground.x) - you.x, z = (float)(v.z - _ground.z) - you.z; return Mathf.Sqrt(x * x + z * z) - v.plan.yard; }

    public void Step(Vector3 you)
    {
        if (_ground == null || Wrong != null) return; if (Time.time >= _next)
        {
            _next = Time.time + 0.5f; for (int i = _near.Count - 1; i >= 0; i--) if (Away(_near[i].v, you) > Reach + kGone) { Drop(_near[i]); _near.RemoveAt(i); }
            foreach (var v in _all) if (Away(v, you) < Reach && !_near.Exists(q => q.v == v)) { _near.Add(Begin(v, _ground)); break; }      // one at a time
        }
        foreach (var h in _near) { Shade s = null; lock (h.made) if (h.made.Count > 0) s = h.made.Dequeue(); if (s == null) continue; h.shades.Add(s); s.nearMesh = Lay(s.near); s.farMesh = Lay(s.far); s.near = s.far = null; var cut = s.a.cloth; s.cloth = _cloths.Add(() => cut, s.at, s.a.look, s.at.y); s.a = null; }
        _cloths.Step(you, Time.deltaTime); foreach (var h in _near) foreach (var s in h.shades) { float d = (s.at - you).magnitude; if (d > Reach) continue; var m = d < kNear ? s.nearMesh : s.farMesh; var b = m.bounds; Graphics.RenderMesh(new RenderParams(_bark) { worldBounds = new Bounds(s.at + b.center, b.size), receiveShadows = true, shadowCastingMode = d < 160f ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }, m, 0, Matrix4x4.Translate(s.at)); }
        _cloths.Draw();
    }
    // On the thread: first where they stand, then one after another
    Hamlet Begin(Villages.Village v, WorldGround g)
    {
        var h = new Hamlet { v = v }; float x = (float)(v.x - g.x), z = (float)(v.z - g.z); var others = taken; _cloths.Later(() =>
        {
            if (h.gone || g.over) return true; if (h.sites == null) { h.at = new Vector3(x, g.Height(x, z), z); h.sites = AwningPlan.Of(v.plan, v.seed, v.lone, (px, pz) => g.Height(x + px, z + pz) - h.at.y, others == null ? null : p => others(v, p)); return h.sites.Count == 0; }
            var s = Make(v.plan, h.sites[h.todo], h.at, (px, pz) => g.Height(x + px, z + pz)); lock (h.made) h.made.Enqueue(s); return ++h.todo >= h.sites.Count;
        }); return h;
    }
    static Shade Make(StoneVillage plan, Awning.Site site, Vector3 village, Func<float, float, float> ground)
    {
        var s = new Shade { site = site }; float y = ground(site.at.x, site.at.y), floor = 0f; StoneVillage.House house = default; if (site.house >= 0) { house = plan.houses[site.house]; float a = house.turn * Mathf.Deg2Rad, r = house.hut.room + house.hut.wall; floor = Mathf.Max(ground(house.at.x, house.at.y), ground(house.at.x + r * Mathf.Sin(a), house.at.y + r * Mathf.Cos(a))) - y; }      // as WorldVillages.Standing
        s.at = new Vector3(village.x + site.at.x, y, village.z + site.at.y); s.a = Awning.Build(site, (px, pz) => ground(px, pz) - y, house, floor); s.near = s.a.wood.Done(); s.far = s.a.wood.Done(true); return s;
    }
    static Mesh Lay(Branches.Shape s) { var m = new Mesh { name = "Branches", hideFlags = HideFlags.HideAndDontSave, indexFormat = s.p.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 }; m.SetVertices(s.p); m.SetNormals(s.n); m.SetUVs(0, s.skin); m.SetTriangles(s.tris, 0, false); m.bounds = new Bounds(0.5f * (s.low + s.high), s.high - s.low); m.UploadMeshData(true); return m; }
    public void Dispose() { Leave(); _cloths.Dispose(); UnityEngine.Object.Destroy(_bark); }
}
