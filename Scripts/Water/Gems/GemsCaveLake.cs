using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The Gems water in a cave: the lakes and the streams it is told of. Of all the places with water the one nearest the camera has it: a square round a lake, or round a
// stretch of a stream, with everything that lies in it. Its bed is read out of the rock (GemsCaveMap) on a thread of its own, then GemsWater is built with it.
// Where the rock is dug (Dug) the bed is read again, and the water runs into the hole. Not yet: more than one square at once.
public sealed class GemsCaveLake : MonoBehaviour
{
    public Shader surface, normals, foamMaps, causticMap, under, splash;   // null: found by name

    // Cave water has nothing living or stirred up in it: as clear as can be, turquoise where it is deep, and hardly anything moves it
    // but you. May be changed while it runs.
    [Tooltip("How far you see in the water (m): down to the bed from above, and round you when you dive.")]
    [Range(2f, 60f)] public float clear = 50f;
    [Tooltip("The water's own colour, where it is deep.")]
    public Color colour = new Color(0.02f, 0.70f, 0.85f);
    [Tooltip("The small waves that are always there. 0 = a mirror.")]
    [Range(0f, 1f)] public float restless = 0.08f;

    public GemsWater Water { get; private set; }
    public string State { get; private set; } = "no lake near";

    struct Place { public Vector3 at; public float size, reach; }   // the middle of a square and its side; how far from it the camera may be (m)
    const float kStretch = 90f, kApart = 40f;   // m: the square round a stretch of a stream, and how far apart they lie along it
    readonly List<GemsCaveMap.Lake> _lakes = new List<GemsCaveMap.Lake>(); readonly List<Place> _places = new List<Place>(); readonly List<GemsCourse.Run> _runs = new List<GemsCourse.Run>(); readonly List<GemsCourse.Pool> _pools = new List<GemsCourse.Pool>();
    Func<Vector3, float> _density; Action<List<GemsCourse.Run>, List<GemsCourse.Pool>> _ask; int _at = -1; Thread _hand; volatile GemsCaveMap _read; volatile Exception _wrong; int _reading = -1; float _size;   // m: the side of the square that has water
    public IReadOnlyList<GemsCourse.Run> Streams => _hand != null && _reading < 0 ? Array.Empty<GemsCourse.Run>() : _runs;

    // streams: fills in the streams and the pools under their falls; called once, on another thread. null: only lakes.
    public void Begin(Func<Vector3, float> density, IEnumerable<GemsCaveMap.Lake> lakes, Action<List<GemsCourse.Run>, List<GemsCourse.Pool>> streams = null)
    {
        _density = density; _ask = streams; _lakes.Clear(); _lakes.AddRange(lakes); _places.Clear();
        foreach (var l in _lakes) _places.Add(new Place { at = new Vector3(l.seed.x, l.level, l.seed.z), size = l.size, reach = 0.5f * l.size + 60f });
    }
    void Stretches()
    {
        foreach (var r in _runs)
        {
            float since = kApart; for (int k = 0; k < r.at.Length; k++)
            {
                if (k > 0) since += (r.at[k] - r.at[k - 1]).magnitude; if (since < kApart) continue; since = 0f; _places.Add(new Place { at = new Vector3(r.at[k].x, r.surface[k], r.at[k].z), size = kStretch, reach = 45f });
            }
        }
    }

    // The height of the water over someone's feet, float.NegativeInfinity = none: not in a cave under the lake either.
    public float Over(Vector3 feet) => Water != null && Mathf.Max(Mathf.Abs(feet.x - Water.middle.x), Mathf.Abs(feet.z - Water.middle.y)) < 0.5f * _size && Water.WaterAt(feet, out float height, out _, out _) && feet.y > Water.GroundAt(new Vector2(feet.x, feet.z)) - 1.5f ? height : float.NegativeInfinity;

    void Update()
    {
        var c = Camera.main; if (c == null || _density == null) return; Vector3 eye = c.transform.position;
        StepDigging();
        if (_hand != null)
        {
            if (_hand.IsAlive) return; _hand = null; var wrong = _wrong; _wrong = null; if (wrong != null) { Debug.LogException(wrong, this); State = "the water could not be read"; }
            if (_reading < 0) { if (wrong == null) Stretches(); return; }
            if (wrong == null) Fill(_read); _at = _reading; _read = null; return;
        }
        if (_ask != null)
        {
            var ask = _ask; _ask = null; _reading = -1; State = "looking for streams...";
            _hand = new Thread(() => { try { ask(_runs, _pools); } catch (Exception e) { _wrong = e; } }) { IsBackground = true, Name = "Gems cave streams" }; _hand.Start(); return;
        }
        int best = -1; float near = 1f; for (int k = 0; k < _places.Count; k++) { float d = Away(_places[k], eye) * (k == _at ? 0.7f : 1f); if (d < near) { near = d; best = k; } }   // (the one that has water keeps it a little longer)
        if (best >= 0 && best != _at) Read(best);
        if (Water != null) Clear(Water);
        if (Water != null) Water.Disturb(this, eye + Vector3.down * 1.6f, 0.3f, 1.7f);
    }

    // 1 = as far as a place is still looked for: its reach, and 80 m up or down.
    static float Away(in Place l, Vector3 eye) => Mathf.Max(new Vector2(eye.x - l.at.x, eye.z - l.at.z).magnitude / l.reach, Mathf.Abs(eye.y - l.at.y) / 80f);

    void Read(int k)
    {
        var l = _places[k]; var density = _density; _reading = k; State = "reading the bed...";
        _hand = new Thread(() => { try { _read = new GemsCaveMap(density, l.at, l.size, _lakes, _runs, _pools, GemsWater.Rows); } catch (Exception e) { _wrong = e; } }) { IsBackground = true, Name = "Gems cave water" }; _hand.Start();
    }

    // ---- digging: every hole is remembered, for a square that gets its water later too
    readonly List<Bounds> _holes = new List<Bounds>(), _due = new List<Bounds>(); Thread _digger; GemsRebed _rebed; GemsWater _rebedOf; volatile Exception _slip;
    public void Dug(Bounds b) { Join(_holes, b); if (Water != null) Join(_due, b); }
    static void Join(List<Bounds> all, Bounds b)   // with one that overlaps it, while they stay small
    {
        for (int k = 0; k < all.Count; k++) { if (!all[k].Intersects(b)) continue; var both = all[k]; both.Encapsulate(b); if (both.size.x > 8f || both.size.y > 8f || both.size.z > 8f) continue; all[k] = both; return; }
        all.Add(b);
    }
    void StepDigging()
    {
        if (_digger != null)
        {
            if (_digger.IsAlive) return; _digger = null; var wrong = _slip; _slip = null; if (wrong != null) Debug.LogException(wrong, this); else if (_rebedOf == Water && Water != null) Water.Lay(_rebed); _rebed = null; _rebedOf = null;
        }
        while (_due.Count > 0 && Water != null)
        {
            var b = _due[0]; _due.RemoveAt(0); var r = Water.Rebed(b); if (r == null) continue; var density = _density; _rebed = r; _rebedOf = Water;
            _digger = new Thread(() => { try { r.Read(density); } catch (Exception e) { _slip = e; } }) { IsBackground = true, Name = "Gems cave digging" }; _digger.Start(); return;
        }
    }

    bool _runsHere;
    void Fill(GemsCaveMap b)
    {
        if (Water != null) { Destroy(Water.gameObject); Water = null; }
        if (b.Empty) { State = "no hollow for this water"; Debug.LogWarning($"[GemsCaveLake] No hollow at {b.middle}.", this); return; }
        var go = new GameObject("Gems cave water"); go.transform.SetParent(transform, false); var w = go.AddComponent<GemsWater>(); float size = b.size; _runsHere = b.course != null;
        w.surface = Or(surface, "MarchingCubes/GemsWater"); w.normals = Or(normals, "Hidden/MarchingCubes/GemsWaterNormals"); w.foamMaps = Or(foamMaps, "Hidden/MarchingCubes/GemsFoam"); w.causticMap = Or(causticMap, "Hidden/MarchingCubes/GemsCaustics"); w.under = Or(under, "MarchingCubes/GemsUnder"); w.splash = Or(splash, "MarchingCubes/GemsSplash");
        w.seaLevel = GemsWater.NoSea; w.middle = new Vector2(b.middle.x, b.middle.z); w.dark = 1f; w.caustics = w.bounce = w.shafts = w.windPatches = 0f; w.erosion = 0f; w.surroundingsRadius = 0.5f * size; w.foamArea = new Vector3(b.middle.x, b.middle.z, size);
        if (b.course != null) { w.leaves = b.Leaves; w.rough = _ => GemsCourse.Rough; w.springs = b.course.springs.ConvertAll(f => new GemsWater.Spring { at = f.at, radius = f.radius, gives = f.gives }).ToArray(); }
        w.soft = _ => 0f;   // rock: it does not slide
        Clear(w); w.Build(b.Height, null, b.Still, size, 0.4f, 16f, 100f, b.middle + Vector3.up * 2f); Water = w; _size = size; _due.Clear(); foreach (var o in _holes) if (Mathf.Abs(o.center.x - b.middle.x) < 0.5f * size && Mathf.Abs(o.center.z - b.middle.z) < 0.5f * size && Mathf.Abs(o.center.y - b.middle.y) < 15f) _due.Add(o); State = $"Gems water, {b.Lakes} lakes ({b.Area:F0} m2), {(b.course != null ? b.course.springs.Count : 0)} streams";
    }
    void Clear(GemsWater w)
    {
        w.freshColour = colour; w.freshOpaqueDepth = Mathf.Min(0.3f * clear, 20f); w.freshSight = clear; w.absorb = new Vector3(20f, 3f, 0.5f); w.freshDim = new Vector3(2.1f, 0.62f, 0.60f);   // red goes, green and blue stay
        w.restless = restless; w.shoreFoam = 0f; w.foam = _runsHere ? 1f : 0.3f;   // white only where it runs hard
    }
    static Shader Or(Shader s, string name) => s != null ? s : Shader.Find(name);

    void OnDisable() { _hand?.Join(); _hand = null; _digger?.Join(); _digger = null; _rebed = null; _rebedOf = null; if (Water != null) Destroy(Water.gameObject); Water = null; _at = -1; }
}
