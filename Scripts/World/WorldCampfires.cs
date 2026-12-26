using System;
using System.Collections.Generic;
using UnityEngine;

// The fires of the settlements: the campfire of FlameLab (Scripts/Fire) on the square of each, with wood that never burns down. Neither rain nor wind puts them out.
// Only the nearest few exist; a FireSite itself decides how much of it is worked out from afar
public sealed class WorldCampfires : IDisposable
{
    public const float Reach = 400f; const int kMost = 3; const float kRing = 0.62f;
    sealed class Fire { public Villages.Village v; public FireSite site; public readonly List<(Item item, MeshRenderer look, int id)> wood = new List<(Item, MeshRenderer, int)>(); }
    readonly List<Villages.Village> _all; readonly List<Fire> _fires = new List<Fire>(); readonly MaterialPropertyBlock _block = new MaterialPropertyBlock(); WorldGround _ground; int _id = 700000; float _next, _look;
    public int Burning { get { int n = 0; foreach (var f in _fires) if (f.site.Burns) n++; return n; } }

    public WorldCampfires(Villages all) { _all = all.all; }
    public void Stand(WorldGround g) { Leave(); _ground = g; _next = 0f; }
    public void Leave() { foreach (var f in _fires) Out(f); _fires.Clear(); _ground = null; }
    static void Out(Fire f) { foreach (var w in f.wood) ItemWorld.Discard(w.item); if (f.site != null) UnityEngine.Object.Destroy(f.site.gameObject); }

    float Away(Villages.Village v, Vector3 you) { float x = (float)(v.x - _ground.x) + v.plan.hearth.x - you.x, z = (float)(v.z - _ground.z) + v.plan.hearth.y - you.z; return Mathf.Sqrt(x * x + z * z); }
    public void Step(Vector3 you)
    {
        if (_ground == null) return; if (Time.time >= _next)
        {
            _next = Time.time + 0.5f; var near = new List<(float d, Villages.Village v)>(); foreach (var v in _all) if (!v.lone && Away(v, you) is float d && d < Reach) near.Add((d, v)); near.Sort((a, b) => a.d.CompareTo(b.d)); if (near.Count > kMost) near.RemoveRange(kMost, near.Count - kMost);
            for (int i = _fires.Count - 1; i >= 0; i--) if (!near.Exists(q => q.v == _fires[i].v) && (_fires.Count > kMost || Away(_fires[i].v, you) > Reach + 40f)) { Out(_fires[i]); _fires.RemoveAt(i); }
            foreach (var (_, v) in near) if (_fires.Count < kMost && !_fires.Exists(q => q.v == v)) { _fires.Add(Light(v)); break; }
        }
        bool look = Time.time >= _look; if (look) _look = Time.time + 0.2f; foreach (var f in _fires) if (Away(f.v, you) < 60f) foreach (var w in f.wood) Show(f, w, look);
    }
    Fire Light(Villages.Village v)
    {
        float x = (float)(v.x - _ground.x) + v.plan.hearth.x, z = (float)(v.z - _ground.z) + v.plan.hearth.y; var at = new Vector3(x, _ground.Height(x, z, 0.5f), z); var go = new GameObject("Campfire"); go.SetActive(false); go.transform.position = at; var s = go.AddComponent<FireSite>(); s.relights = true; s.holds = 40f; s.lampShadows = true; s.Wood.endless = true; var f = new Fire { v = v, site = s };
        void Log(Vector3 a, Vector3 b, float r)
        {
            a += at; b += at; int id = ++_id; float length = Vector3.Distance(a, b) + 0.6f * r; var it = Item.Wood(length, r, r, 0.14f, (uint)id * 37u); ItemMeshes.Dress(it); var o = new GameObject("Log"); o.transform.SetParent(go.transform, false); o.transform.SetPositionAndRotation(0.5f * (a + b), Quaternion.FromToRotation(Vector3.up, b - a));
            o.AddComponent<MeshFilter>().sharedMesh = it.mesh; var look = o.AddComponent<MeshRenderer>(); look.sharedMaterial = ItemWorld.Ensure().MaterialOf(it); var l = FireLog.Of(id, a, b, r); it.woodAtFirst = l.wood; s.Put(l); f.wood.Add((it, look, id));
        }
        // the heap of FlameLab: two logs on the ground, three that lean together over them
        Log(new Vector3(-.34f, .07f, -.10f), new Vector3(.30f, .06f, .12f), .055f); Log(new Vector3(-.10f, .07f, .33f), new Vector3(.12f, .06f, -.32f), .055f); Log(new Vector3(.27f, .06f, .26f), new Vector3(-.06f, .33f, -.03f), .045f); Log(new Vector3(-.29f, .06f, .22f), new Vector3(.04f, .36f, 0f), .045f); Log(new Vector3(.02f, .06f, -.36f), new Vector3(0f, .34f, .03f), .045f);
        // the ring of stones round it shelters the wood; the stones you see are laid with the lanes (WorldVillages.Lanes)
        for (int i = 0; i < 13; i++) { float a = 2f * Mathf.PI * i / 13f; s.PutStone(new FireStone { id = 1000 + i, centre = at + new Vector3(kRing * Mathf.Cos(a), 0.08f, kRing * Mathf.Sin(a)), half = new Vector3(0.13f, 0.13f, 0.12f), turn = Quaternion.Euler(0f, -a * Mathf.Rad2Deg, 0f) }); }
        go.SetActive(true); s.Kindle(true); foreach (var w in f.wood) Show(f, w, true); return f;
    }
    void Show(Fire f, (Item item, MeshRenderer look, int id) w, bool look)
    {
        if (!f.site.Get(w.id, 0, out var l)) return; ref var now = ref w.item.state; now.wood = l.wood; now.water = l.water; now.heat = l.heat; now.charred = l.charred;
        if (look && l.heats != Vector4.zero) { var back = Quaternion.Inverse(w.look.transform.rotation); w.item.Burnt(l.heats, l.chars, l.state == FireState.Flaming, back * l.hotSide, back * Vector3.up); if (w.item.skin != null) w.look.localBounds = ItemBody.Box(w.item); }
        ItemBody.Fill(_block, w.item, 0f, 0f, now.heat > 300f ? f.site.Air(w.look.transform.position).wind : Vector3.zero); w.look.SetPropertyBlock(_block);
    }
    public void Dispose() => Leave();
}
