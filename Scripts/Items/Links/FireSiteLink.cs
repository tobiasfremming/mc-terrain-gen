using System;
using System.Collections.Generic;
using UnityEngine;

// Items on the real fire: finds or makes the FireSite a thing belongs to, and hands it over in the site's own words.
public sealed class FireSiteLink : ICampFire
{
    public const float Reach = 1.2f;                        // m round a heap that still belongs to it
    public Action<FireSite> made;                           // a lab gives a new site its wind, rain and shaders
    readonly Dictionary<int, FireSite> _of = new Dictionary<int, FireSite>(); readonly List<FireSite> _mine = new List<FireSite>();
    public List<FireSite> Mine => _mine;

    // Fires on the ground only: a torch in a hand is no fireplace.
    static FireSite Near(Vector3 p, float within)
    {
        FireSite best = null; foreach (var s in FireSite.All) { if (!s.onGround) continue; float d = (p - s.transform.position).magnitude; foreach (var q in s.Wood.parts) d = Mathf.Min(d, FireWood.Distance(p, q.log.a, q.log.b) - q.log.Radius); if (d <= within) { within = d; best = s; } } return best;
    }
    public float HeatAt(Vector3 p) { float q = 0f; foreach (var s in FireSite.All) if (s.onGround && (s.transform.position - p).sqrMagnitude < 16f) q += s.HeatAt(p); return Mathf.Min(q, 55e3f); }
    // Trees, burning ground and other fireplaces; without `own`. Things in a hand do not count: they light what they touch (ItemWorld.Kindle).
    static float Outside(Vector3 p, FireSite own)
    {
        float q = 0f; foreach (var s in FireSite.All) { if (s == own || !s.onGround || s.Power < 0.05f) continue; Vector3 from = s.Heart; float away = (p - from).sqrMagnitude; if (away < 400f) q += Mathf.Max(s.HeatAt(p), FireHeat.Plume(p - from, s.Power, s.WindAtFire)) + FireHeat.Glow(away, s.Power); }
        for (int i = 0; i < FireHeat.Others.Count; i++) q += FireHeat.Others[i](p); return Mathf.Min(q, 60e3f);
    }
    public float Around(Vector3 p) => Outside(p, null);
    // Of wood, of shapes (a torch, a lit stick, a bottle's cloth) and of what others let burn in a site (trees, fuel). A flame that was put out counts no more, though its gas still shows.
    public void Flames(Vector3 p, float within, List<OpenFlame> into)
    {
        foreach (var s in FireSite.All)
        {
            if ((s.Heart - p).sqrMagnitude > (within + 8f) * (within + 8f) || !s.Burns) continue; Vector3 w = s.WindAtFire; float high = OpenFlame.High(s.Power) * Mathf.Clamp(s.fluid.length, 0.5f, 2f);
            foreach (var q in s.Wood.parts) if (q.flame > 0.05f) Add(OpenFlame.Over(q.log.a, q.log.b, q.log.Radius, high * Mathf.Clamp01(2f * q.flame), w));
            if (s.lit && s.ShapeFlame > 0.1f) foreach (var q in s.shapes) if (q.burns > 0f) Add(OpenFlame.Over(s.transform.TransformPoint(q.a), s.transform.TransformPoint(q.b), q.radius, OpenFlame.Small(q.radius), w));
            foreach (var q in s.flames) if (q.flame > 0.05f) Add(OpenFlame.Over(q.a, q.b, q.radius, OpenFlame.Small(q.radius), w));
        }
        void Add(in OpenFlame f) { if (f.Gap(p) <= within) into.Add(f); }
    }
    public const int MostFires = 8;                         // fireplaces that burn at once and began by themselves: each costs a fluid
    public bool Room(Vector3 p) { if (Has(p)) return true; int n = 0; foreach (var s in FireSite.All) if (s.onGround && s.Burns) n++; return n < MostFires; }
    public void Feel() { foreach (var s in FireSite.All) if (s.onGround) foreach (var f in s.Wood.parts) { float q = Outside(0.5f * (f.log.a + f.log.b), s); f.heated = q > 500f ? q : 0f; } }
    // A good campfire sends out some 12 kW.
    public float Warmth(Vector3 p) { float q = 0f; foreach (var s in FireSite.All) { if (!s.onGround) continue; float d = (s.transform.position - p).sqrMagnitude; if (d < 9f) q += 12e3f * s.Wood.Strength / (12.6f * Mathf.Max(d, 0.16f)); } return q; }

    FireSite Of(int id) => _of.TryGetValue(id, out var s) && s != null ? s : null;
    public bool Has(Vector3 p) => Near(p, Reach) != null;
    public void Begin(Vector3 ground)
    {
        for (int i = _mine.Count - 1; i >= 0; i--) if (_mine[i] == null) _mine.RemoveAt(i); else if (_mine[i].Wood.parts.Count == 0) { UnityEngine.Object.Destroy(_mine[i].gameObject); _mine.RemoveAt(i); }      // burnt out and forgotten
        var s = FireSite.Create(ground); _mine.Add(s); made?.Invoke(s);
    }
    // All fireplaces made here go out. Afterwards, when the wood is gone: `Leave` takes the empty ones away but for one at `keep`, which costs no new fluid.
    public void PutOut() { foreach (var s in _mine) if (s != null) s.PutOut(); }
    public void Leave(Vector3 keep)
    {
        for (int i = _mine.Count - 1; i >= 0; i--) { var s = _mine[i]; if (s != null && (s.Wood.parts.Count > 0 || (s.transform.position - keep).sqrMagnitude < 0.09f)) continue; if (s != null) { s.gameObject.SetActive(false); UnityEngine.Object.Destroy(s.gameObject); } _mine.RemoveAt(i); }
    }
    public bool Put(in FirePart f)
    {
        var s = Of(f.id); if (s == null) s = Near(0.5f * (f.a + f.b), Reach + 0.6f); if (s == null) return false; _of[f.id] = s;
        return s.Put(new FireLog { id = f.id, part = f.part, a = f.a, b = f.b, ra = f.ra, rb = f.rb, wood = f.wood, water = f.water, heat = f.heat, charred = f.charred, fineness = f.fineness, heats = f.heats, chars = f.chars, lefts = f.lefts, hotSide = f.hotSide });
    }
    public bool Move(int id, int part, Vector3 a, Vector3 b) { var s = Of(id); return s != null && s.Move(id, part, a, b); }
    static FirePart Back(in FireLog l) => new FirePart { id = l.id, part = l.part, a = l.a, b = l.b, ra = l.ra, rb = l.rb, wood = l.wood, water = l.water, heat = l.heat, charred = l.charred, fineness = l.fineness, heats = l.heats, chars = l.chars, lefts = l.lefts, hotSide = l.hotSide, stage = (CampStage)(int)l.state };
    public bool Get(int id, int part, out FirePart now) { now = default; var s = Of(id); if (s == null || !s.Get(id, part, out var l)) return false; now = Back(l); return true; }
    public bool Take(int id, int part, out FirePart was) { was = default; var s = Of(id); if (s == null || !s.Take(id, part, out var l)) return false; was = Back(l); return true; }
    public void PutStone(int id, Vector3 centre, Vector3 half, Quaternion turn) { var s = Of(id); if (s == null) s = Near(centre, Reach + Mathf.Max(half.x, half.z)); if (s == null) return; _of[id] = s; s.PutStone(new FireStone { id = id, centre = centre, half = half, turn = turn }); }
    public void TakeStone(int id) { var s = Of(id); if (s != null) s.TakeStone(id); _of.Remove(id); }
    public float Ignite(Vector3 p, float joules, float radius) { var s = Near(p, Reach); return s != null ? s.Ignite(p, joules, radius) : 0f; }
    public void Blow(Vector3 mouth, Vector3 way, float strength, float dt) { var s = Near(mouth + way, Reach + 0.8f); if (s != null) s.Blow(mouth, way, strength, dt); }

    // Where nothing burns yet there is no site to ask: the scene's own wind and sky.
    public Func<Vector3, Vector3> windAt; public Func<float> rainAt;
    public CampAir Air(Vector3 p)
    {
        var s = Near(p, Reach); if (s != null) { var a = s.Air(p); return new CampAir { wind = a.wind, rain = a.rain, wet = a.wet }; }
        Vector3 w = windAt != null ? windAt(p) : Vector3.zero; if (windAt == null && WindField.Instance != null) { Vector2 g = WindField.Instance.GlobalVector; w = new Vector3(g.x, 0f, g.y) * 0.55f; }
        return new CampAir { wind = w, rain = Mathf.Max(rainAt != null ? rainAt() : 0f, SkyWeather.RainAt(p)), wet = SkyWeather.Wetness };
    }
}
