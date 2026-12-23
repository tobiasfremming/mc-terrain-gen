using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The Gems water in a cave: of all the lakes it is told of, the one nearest the camera has water, up to its level, lit by lamps only.
// Its bed is read out of the rock (GemsBasin) on a thread of its own, then GemsWater is built with it. Not yet: streams and falls into it, the other lakes, digging, swimming.
public sealed class GemsCaveLake : MonoBehaviour
{
    public struct Lake { public Vector3 seed; public float level, deep, size; }   // a place over it; m: its level, how deep it may go, the side of the square it lies in
    public Shader surface, normals, foamMaps, causticMap, under, splash;   // null: found by name

    public GemsWater Water { get; private set; }
    public string State { get; private set; } = "no lake near";

    readonly List<Lake> _lakes = new List<Lake>(); Func<Vector3, float> _density; int _at = -1; Thread _hand; volatile GemsBasin _read; volatile Exception _wrong; int _reading = -1;

    public void Begin(Func<Vector3, float> density, IEnumerable<Lake> lakes) { _density = density; _lakes.Clear(); _lakes.AddRange(lakes); }

    void Update()
    {
        var c = Camera.main; if (c == null || _density == null) return; Vector3 eye = c.transform.position;
        if (_hand != null)
        {
            if (_hand.IsAlive) return; _hand = null;
            if (_wrong != null) { Debug.LogException(_wrong, this); State = "lake could not be read"; _wrong = null; }
            else Fill(_lakes[_reading], _read);
            _at = _reading; _read = null; return;
        }
        int best = -1; float near = 1f; for (int k = 0; k < _lakes.Count; k++) { float d = Away(_lakes[k], eye) * (k == _at ? 0.8f : 1f); if (d < near) { near = d; best = k; } }   // (the one that has water keeps it a little longer)
        if (best >= 0 && best != _at) Read(best);
        if (Water != null) Water.Disturb(this, eye + Vector3.down * 1.6f, 0.3f, 1.7f);
    }

    // 1 = as far as a lake is still looked for: its own size and 60 m, and 80 m up or down.
    static float Away(in Lake l, Vector3 eye) => Mathf.Max(new Vector2(eye.x - l.seed.x, eye.z - l.seed.z).magnitude / (0.5f * l.size + 60f), Mathf.Abs(eye.y - l.level) / 80f);

    void Read(int k)
    {
        var l = _lakes[k]; var density = _density; _reading = k; State = "reading the lake...";
        _hand = new Thread(() => { try { _read = new GemsBasin(density, l.seed, l.level, l.deep, l.size, GemsWater.Rows); } catch (Exception e) { _wrong = e; } }) { IsBackground = true, Name = "Gems cave lake" }; _hand.Start();
    }

    void Fill(Lake l, GemsBasin b)
    {
        if (Water != null) { Destroy(Water.gameObject); Water = null; }
        if (b.Wet == 0) { State = "no hollow under this lake"; Debug.LogWarning($"[GemsCaveLake] No hollow at {l.seed}, level {l.level}.", this); return; }
        if (b.Leaks) Debug.LogWarning($"[GemsCaveLake] The lake at {l.seed} reaches the edge of its {l.size:F0} m square and is cut off there.", this);
        var go = new GameObject("Gems cave water"); go.transform.SetParent(transform, false); var w = go.AddComponent<GemsWater>(); float size = (b.n - 1) * b.step;
        w.surface = Or(surface, "MarchingCubes/GemsWater"); w.normals = Or(normals, "Hidden/MarchingCubes/GemsWaterNormals"); w.foamMaps = Or(foamMaps, "Hidden/MarchingCubes/GemsFoam"); w.causticMap = Or(causticMap, "Hidden/MarchingCubes/GemsCaustics"); w.under = Or(under, "MarchingCubes/GemsUnder"); w.splash = Or(splash, "MarchingCubes/GemsSplash");
        w.seaLevel = GemsWater.NoSea; w.middle = new Vector2(l.seed.x, l.seed.z); w.dark = 1f; w.caustics = w.bounce = w.shafts = w.windPatches = 0f; w.erosion = 0f; w.surroundingsRadius = 0.5f * size; w.foamArea = new Vector3(l.seed.x, l.seed.z, size);
        w.Build(b.Height, null, b.Still, size, 0.4f, 16f, 100f, new Vector3(l.seed.x, l.level + 2f, l.seed.z)); Water = w; State = $"Gems lake, level {l.level:F1} m, {b.Wet * b.step * b.step:F0} m2";
    }
    static Shader Or(Shader s, string name) => s != null ? s : Shader.Find(name);

    void OnDisable() { _hand?.Join(); _hand = null; if (Water != null) Destroy(Water.gameObject); Water = null; _at = -1; }
}
