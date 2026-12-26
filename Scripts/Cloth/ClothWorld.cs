using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// What a cloth is dyed like. Colours linear, as light sees them; kind: 0 plain, 1 bands at both ends, 2 broad stripes, 3 thin ones in groups
[Serializable] public struct ClothLook { public Color dye, stripe; public int kind, fibre; public float period, wide, faded, own; }      // fibre: 0 linen, 1 wool, 2 silk (kClothFibres in ClothThreads.hlsl)

// All cloths of a scene: works out the nearest few on a thread of its own, finely near you and coarsely further off, and draws them. Beyond that they hang still and only flutter a little in the shader; at last they are gone.
// Add a cloth, then each frame Step and Draw. How it is hung is up to who adds it: WorldAwnings.cs is the first
public sealed class ClothWorld : IDisposable
{
    public const float Fine = 22f, Coarse = 75f; public float reach = 700f; public int mostFine = 3, mostCoarse = 8;      // m; cloths
    static readonly VertexAttributeDescriptor[] kCorner = { new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 1) };
    const MeshUpdateFlags kQuiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

    public sealed class Cloth
    {
        public Vector3 at; public ClothLook look; public float ground;      // where its own origin is in the scene; ground: height under it, scene
        internal DrapedCloth drape; internal volatile bool ready; internal Mesh mesh; internal float away, still = 1f, wait; internal bool gone, changed; internal ClothLevel want = ClothLevel.Still, asked = ClothLevel.Still; internal ClothAir air; internal MaterialPropertyBlock block; internal Bounds box; public bool Ready => ready; public ClothLevel Level => asked;
    }
    readonly List<Cloth> _all = new List<Cloth>(), _order = new List<Cloth>(); readonly Material _mat; readonly object _lock = new object(); readonly LinkedList<Func<bool>> _later = new LinkedList<Func<bool>>(); List<(Cloth c, ClothLevel want, float time, ClothAir air)> _batch = new List<(Cloth, ClothLevel, float, ClothAir)>(); bool _busy, _over; Thread _work; volatile string _wrong; float _ms;
    public string Wrong => _wrong; public int Simulated { get; private set; } public float Milliseconds => _ms;      // of the thread, for all cloths of the last frame
    static class Id { public static readonly int Dye = Shader.PropertyToID("_Dye"), Stripe = Shader.PropertyToID("_Stripe"), Bands = Shader.PropertyToID("_Bands"), Still = Shader.PropertyToID("_ClothStill"); }

    public ClothWorld(Shader cloth) { _mat = new Material(cloth) { name = "Cloth", hideFlags = HideFlags.HideAndDontSave }; }

    // make: hangs it up; on the thread, as it takes some ms. at: where the origin of its spec is in the scene
    public Cloth Add(Func<ClothSpec> make, Vector3 at, ClothLook look, float ground) { var c = new Cloth { at = at, look = look, ground = ground, away = 1e9f }; _all.Add(c); Later(() => { if (c.gone) return true; c.drape ??= new DrapedCloth(make()); if (!c.drape.Settle()) return false; c.ready = true; return true; }); return c; }
    public void Remove(Cloth c) { if (c == null || c.gone) return; c.gone = true; _all.Remove(c); if (c.mesh != null) UnityEngine.Object.Destroy(c.mesh); }
    // Work for the thread between the frames, in bits of some ms: true when it is done
    public void Later(Func<bool> bit) { lock (_lock) { _later.AddLast(bit); if (_work == null) { _work = new Thread(Work) { IsBackground = true, Name = "Cloth", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); } Monitor.PulseAll(_lock); } }

    // The scene's own wind (WindField, WindSystem, explosions) at the four corners of a box
    static ClothAir Air(Vector3 low, Vector3 high, float ground)
    {
        var mid = 0.5f * (low + high); var scene = FireWind.Scene(mid); var blast = FireWind.Blast(mid); Vector3 W(float x, float z) => FireWind.At(scene, Vector3.zero, Vector3.zero, 0f, new Vector3(x, mid.y, z), ground, Time.time) + blast; return new ClothAir { w00 = W(low.x, low.z), w10 = W(high.x, low.z), w01 = W(low.x, high.z), w11 = W(high.x, high.z), box = new Vector4(low.x, low.z, 1f / Mathf.Max(0.1f, high.x - low.x), 1f / Mathf.Max(0.1f, high.z - low.z)) };
    }

    // Which cloth is worked out how, the nearest first. Kept a little longer than it takes to begin, so that nothing goes to and fro
    public static void Levels(List<(float away, ClothLevel now)> sorted, int mostFine, int mostCoarse, List<ClothLevel> to)
    {
        to.Clear(); int fine = 0, coarse = 0; foreach (var (d, now) in sorted) { var l = d < Fine * (now == ClothLevel.Fine ? 1.2f : 1f) && fine < mostFine ? ClothLevel.Fine : d < Coarse * (now != ClothLevel.Still ? 1.15f : 1f) && coarse < mostCoarse ? ClothLevel.Coarse : ClothLevel.Still; if (l == ClothLevel.Fine) fine++; else if (l == ClothLevel.Coarse) coarse++; to.Add(l); }
    }
    readonly List<(float, ClothLevel)> _far = new List<(float, ClothLevel)>(); readonly List<ClothLevel> _to = new List<ClothLevel>();
    public void Step(Vector3 you, float time)
    {
        if (_wrong != null) return; _order.Clear(); foreach (var c in _all) if (c.ready) { c.away = Mathf.Max(0f, (c.at + 0.5f * (c.drape.rest[0] + c.drape.rest[c.drape.rest.Length - 1]) - you).magnitude - 1.5f); _order.Add(c); } _order.Sort((a, b) => a.away.CompareTo(b.away)); _far.Clear(); foreach (var c in _order) _far.Add((c.away, c.want)); Levels(_far, mostFine, mostCoarse, _to);
        for (int i = 0; i < _order.Count; i++) { var c = _order[i]; c.want = _to[i]; c.wait = Mathf.Min(c.wait + time, ClothBody.Longest); c.still = Mathf.MoveTowards(c.still, c.want == ClothLevel.Still ? 1f : 0f, time / 1.8f); }
        lock (_lock)
        {
            if (_busy) return;      // still at the last one: next frame, with the time of both
            foreach (var b in _batch) if (!b.c.gone) b.c.changed = true; _batch.Clear();
            // meshes first: the thread writes the next shape into the same arrays
            foreach (var c in _order) if (c.changed || c.mesh == null && c.away < reach) Lay(c);
            Simulated = 0; foreach (var c in _order) { if (c.want == ClothLevel.Still && !c.drape.Moving) { c.wait = 0f; c.asked = c.want; continue; } c.asked = c.want; if (c.want != ClothLevel.Still) { Simulated++; c.air = Air(c.at + c.drape.low, c.at + c.drape.high, c.ground); c.air.box.x -= c.at.x; c.air.box.y -= c.at.z; } _batch.Add((c, c.want, c.wait, c.air)); c.wait = 0f; }
            if (_batch.Count > 0) { _busy = true; Monitor.PulseAll(_lock); }
        }
    }
    void Lay(Cloth c)
    {
        var d = c.drape; int n = d.shown.Length; if (c.mesh == null)
        {
            var m = c.mesh = new Mesh { name = "Cloth", hideFlags = HideFlags.HideAndDontSave }; m.MarkDynamic(); m.SetVertexBufferParams(n, kCorner); var own = new Vector4[n]; var s = d.fine.sheet; for (int i = 0; i < n; i++) own[i] = new Vector4(s.points[i].x, s.points[i].y, s.hem[i], d.free[i]); m.SetVertexBufferData(own, 0, 0, n, 1, kQuiet);
            var t = new int[3 * s.tris.Length]; for (int i = 0; i < s.tris.Length; i++) { t[3 * i] = s.tris[i].a; t[3 * i + 1] = s.tris[i].b; t[3 * i + 2] = s.tris[i].c; } m.SetIndexBufferParams(t.Length, IndexFormat.UInt32); m.SetIndexBufferData(t, 0, 0, t.Length, kQuiet); m.subMeshCount = 1; m.SetSubMesh(0, new SubMeshDescriptor(0, t.Length), kQuiet);
            var l = c.look; c.block = new MaterialPropertyBlock(); c.block.SetVector(Id.Dye, new Vector4(l.dye.r, l.dye.g, l.dye.b, l.faded)); c.block.SetVector(Id.Stripe, new Vector4(l.stripe.r, l.stripe.g, l.stripe.b, l.own)); c.block.SetVector(Id.Bands, new Vector4(l.kind, l.period, l.wide, l.fibre));
        }
        c.changed = false; c.mesh.SetVertexBufferData(d.shown, 0, 0, n, 0, kQuiet); c.box = new Bounds(0.5f * (d.low + d.high), d.high - d.low + Vector3.one * 0.4f); c.mesh.bounds = c.box;
    }
    public void Draw()
    {
        foreach (var c in _all) { if (c.mesh == null || c.away > reach) continue; c.block.SetFloat(Id.Still, c.still); Graphics.RenderMesh(new RenderParams(_mat) { matProps = c.block, worldBounds = new Bounds(c.at + c.box.center, c.box.size), receiveShadows = true, shadowCastingMode = c.away < 160f ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes }, c.mesh, 0, Matrix4x4.Translate(c.at)); }
    }

    void Work()
    {
        try
        {
            var clock = new System.Diagnostics.Stopwatch(); while (true)
            {
                bool frame; Func<bool> bit = null; lock (_lock) { while (!_over && !_busy && _later.Count == 0) Monitor.Wait(_lock, 500); if (_over) return; frame = _busy; if (!frame) { bit = _later.First.Value; _later.RemoveFirst(); } }
                if (frame) { clock.Restart(); foreach (var (c, want, time, air) in _batch) if (!c.gone) c.drape.Step(want, time, air); _ms = (float)clock.Elapsed.TotalMilliseconds; lock (_lock) _busy = false; } else if (!bit()) lock (_lock) _later.AddFirst(bit);
            }
        }
        catch (Exception e) { _wrong = "cloth: " + e.Message; Debug.LogException(e); }
    }
    public void Clear() { lock (_lock) _later.Clear(); for (int i = _all.Count - 1; i >= 0; i--) Remove(_all[i]); }
    public void Dispose() { Clear(); lock (_lock) { _over = true; Monitor.PulseAll(_lock); } UnityEngine.Object.Destroy(_mat); }
}
