using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

// All metal of a scene: hears of blows (ItemHits) and blasts (Explosion), has them worked out on one thread and takes the results in, about `slice` ms a frame at most. Nothing awake: nothing done.
[DefaultExecutionOrder(40)]
public sealed class MetalWorld : MonoBehaviour
{
    public static MetalWorld Instance { get; private set; }
    [Tooltip("ms a frame for taking in what has changed.")] public float slice = 0.5f; [Tooltip("Times the energy of every blow.")] public float force = 1f; [Tooltip("Metal warms and cools so many times as fast as it really does.")] [Range(1f, 20f)] public float hurry = 5f; public Shader shader; int _next; float _turn;
    public readonly List<MetalThing> things = new List<MetalThing>(); [NonSerialized] public float slowest, worked;      // ms: the most in a frame; the last sum on the thread
    readonly List<MetalThing> _awake = new List<MetalThing>(); readonly Queue<MetalThing> _work = new Queue<MetalThing>(); Thread _thread; bool _quit; volatile string _error; readonly Stopwatch _clock = new Stopwatch(); readonly Dictionary<MetalStuff, Material> _looks = new Dictionary<MetalStuff, Material>();

    public static MetalWorld Ensure() { if (Instance == null) { Instance = FindFirstObjectByType<MetalWorld>(); if (Instance == null) Instance = new GameObject("Metal").AddComponent<MetalWorld>(); } return Instance; }
    void OnEnable() { Instance = this; ItemHits.Happened += Struck; Explosion.Happened += Blown; _quit = false; _thread = new Thread(Loop) { IsBackground = true, Name = "Metal", Priority = System.Threading.ThreadPriority.BelowNormal }; _thread.Start(); }
    void OnDisable()
    {
        ItemHits.Happened -= Struck; Explosion.Happened -= Blown; lock (_work) { _quit = true; _work.Clear(); Monitor.Pulse(_work); } _thread.Join(); foreach (var t in _awake) if (t != null) t.stage = 0; _awake.Clear(); foreach (var m in _looks.Values) Destroy(m); _looks.Clear(); if (Instance == this) Instance = null;
    }
    public Material LookOf(MetalStuff s)
    {
        if (_looks.TryGetValue(s, out var m)) return m; if (shader == null) shader = Shader.Find("MarchingCubes/Metal"); m = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Lit")) { name = "Metal" }; m.SetVector("_Tint", s.tint); m.SetVector("_Paint", s.paint); m.SetFloat("_Rust", s.rust); return _looks[s] = m;
    }

    // ---- what happens ------------------------------------------------------------------------------------------------------------

    void Struck(ItemHit h)
    {
        var t = MetalThing.Of(h.collider); if (t == null || t.ofHouse && t.told == Time.frameCount) return; t.told = Time.frameCount; float r = 0.03f, sharp = 1f; if (h.item != null) { var c = h.item.chain; r = c != null && c.Length > 0 ? c[c.Length - 1].Radius : h.item.radius; if (Tool.Of(h.item) is Tool tool) sharp = Mathf.Max(tool.stone, 1f); } t.Hit(h.point, h.way, h.energy * force, r / Mathf.Sqrt(sharp), h.mass);
    }
    void Blown(ExplosionHit e)
    {
        for (int i = 0; i < things.Count; i++) { var t = things[i]; if (t == null || t.body == null || t.ofHouse) continue; Vector3 at = t.body.worldCenterOfMass; float d = Vector3.Distance(at, e.point); if (d > e.radius) continue; float push = Explosion.Push(e.energy, Mathf.Max(d, 0.1f)) * (1f + 0.6f * e.heave); push *= Blast.Open(e.point, at, push, t.transform); if (push > 5f) t.Blast(e.point, push); }
    }

    // ---- the thread --------------------------------------------------------------------------------------------------------------------

    // stage: 0 asleep, 1 wants the thread, 2 on it, 3 worked out, 4 its colliders on the thread, 5 cooked
    public void Wake(MetalThing t) { if (!_awake.Contains(t)) _awake.Add(t); if (t.stage == 0) t.stage = 1; }
    void Post(MetalThing t) { lock (_work) { _work.Enqueue(t); Monitor.Pulse(_work); } }
    void Loop()
    {
        var clock = new Stopwatch(); while (true)
        {
            MetalThing t; lock (_work) { while (_work.Count == 0 && !_quit) Monitor.Wait(_work); if (_quit) return; t = _work.Dequeue(); }
            int now = Volatile.Read(ref t.stage); try { clock.Restart(); if (now == 2) { t.Solve(); worked = (float)clock.Elapsed.TotalMilliseconds; } else t.Bake(); } catch (Exception e) { _error = e.ToString(); } Volatile.Write(ref t.stage, now + 1);
        }
    }
    // Every thing four times a second, a few in each frame.
    void Heats() { if (things.Count == 0) { _turn = 0f; return; } _turn = Mathf.Min(_turn + 4f * Time.deltaTime * things.Count, 12f); while (_turn >= 1f) { _turn -= 1f; _next = (_next + 1) % things.Count; var t = things[_next]; if (t != null && t.body != null && !(t.hottest < 40f && FireSite.All.Count == 0 && FireHeat.Others.Count == 0)) t.Heat(hurry); } }
    void Update()
    {
        Heats(); MetalLink.Follow();
        if (_error != null) { UnityEngine.Debug.LogError("Metal: " + _error, this); _error = null; } if (_awake.Count == 0) return; _clock.Restart(); for (int i = 0; i < _awake.Count; i++)
        {
            var t = _awake[i]; if (t == null) { _awake.RemoveAt(i--); continue; }
            switch (Volatile.Read(ref t.stage))
            {
                case 0: case 1: if (t.Look()) { t.stage = 2; Post(t); } else { t.stage = 0; _awake.RemoveAt(i--); } break;
                case 3: if (t.Apply()) { t.stage = 4; Post(t); } else { t.Done(); t.stage = 1; } break;
                case 5: t.Solid(); t.Done(); t.stage = 1; break;
            }
            if (_clock.Elapsed.TotalMilliseconds > slice) break;
        }
        slowest = Mathf.Max(slowest, (float)_clock.Elapsed.TotalMilliseconds);
    }
}
