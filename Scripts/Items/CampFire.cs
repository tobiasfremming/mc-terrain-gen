using System;
using System.Collections.Generic;
using UnityEngine;

public enum CampStage { Cold, Smoking, Flaming, Embers, Ash }

// One straight part of a burning thing, in the world. A crooked log is several with the same id.
public struct FirePart
{
    public int id, part; public Vector3 a, b; public float ra, rb;
    public float wood, water, heat, charred, fineness;      // kg dry wood, kg/kg, deg C, 0..1, 1 log .. 20 dry grass
    public CampStage stage;                                 // comes back from the fire
    // At 1/8, 3/8, 5/8, 7/8 of the way from a to b: deg C, charred, share left since it was put there; and the side the heat comes from (world, length 0..1). All zero: nobody measured, even all along.
    public Vector4 heats, chars, lefts; public Vector3 hotSide;
}
public struct CampAir { public Vector3 wind; public float rain, wet; }     // shelter counted in; wet: the ground, 0..1

// The fire as items see it. Behind it is the real one (FireSiteLink) or the stand-in (PracticeFire). Wind, shelter, rain and going out are decided there.
public interface ICampFire
{
    bool Has(Vector3 point);                                // is there a fireplace
    void Begin(Vector3 point);                              // makes one
    bool Put(in FirePart f); bool Move(int id, int part, Vector3 a, Vector3 b); bool Take(int id, int part, out FirePart was); bool Get(int id, int part, out FirePart now);
    void PutStone(int id, Vector3 centre, Vector3 half, Quaternion turn); void TakeStone(int id);
    float Ignite(Vector3 point, float joules, float radius); void Blow(Vector3 mouth, Vector3 way, float strength, float dt); CampAir Air(Vector3 point);
    float HeatAt(Vector3 point);                            // W/m2 in or right over the flames and embers there: 55000 in a full flame
    float Around(Vector3 point);                            // W/m2 of everything that burns, trees and burning ground too, on a small thing there
    void Flames(Vector3 point, float within, List<OpenFlame> into);     // adds every open flame no further than this from the point: torches and things in a hand too
    bool Room(Vector3 point);                               // may one more fire begin here
    void Feel();                                            // about five times a second: heat from outside reaches the wood in the fireplaces
    float Warmth(Vector3 point);                            // W/m2 of its glow on things beside it
}

// Stand-in fire, so that items can be tried and tested without the real one. Simple, not measured: things warm each other, fine things burn fast,
// wet ones first have to dry, a thick log needs company, a gale takes the heat away, stones upwind give shelter.
public sealed class PracticeFire : ICampFire
{
    public Vector3 wind; public float rain, wet;
    struct Solid { public int id; public Vector3 at; public float r; }
    struct Own { public float most; public bool burns; }
    FirePart[] _p = new FirePart[32]; Own[] _o = new Own[32]; float[] _gain = new float[32]; int _n; Solid[] _s = new Solid[32]; int _ns; Vector3 _place; bool _has; float _blow; Vector3 _blowAt;
    public int Count => _n;

    public bool Has(Vector3 p) => _has && (p - _place).sqrMagnitude < 1.5f * 1.5f;
    public void Begin(Vector3 p) { _place = p; _has = true; }
    int Find(int id, int part) { for (int i = 0; i < _n; i++) if (_p[i].id == id && _p[i].part == part) return i; return -1; }
    public bool Put(in FirePart f)
    {
        int i = Find(f.id, f.part); if (i < 0) { if (_n == _p.Length) { Array.Resize(ref _p, 2 * _n); Array.Resize(ref _o, 2 * _n); Array.Resize(ref _gain, 2 * _n); } i = _n++; _o[i] = new Own { most = Mathf.Max(f.wood / Mathf.Max(1f - 0.9f * f.charred, 0.1f), 1e-4f), burns = f.heat > 300f }; }
        _p[i] = f; if (_p[i].fineness <= 0f) _p[i].fineness = 1f; return true;
    }
    public bool Move(int id, int part, Vector3 a, Vector3 b) { int i = Find(id, part); if (i < 0) return false; _p[i].a = a; _p[i].b = b; return true; }
    public bool Get(int id, int part, out FirePart f) { int i = Find(id, part); f = i < 0 ? default : _p[i]; return i >= 0; }
    public bool Take(int id, int part, out FirePart f) { int i = Find(id, part); f = i < 0 ? default : _p[i]; if (i < 0) return false; _p[i] = _p[--_n]; _o[i] = _o[_n]; return true; }
    public void PutStone(int id, Vector3 centre, Vector3 half, Quaternion turn) { TakeStone(id); if (_ns == _s.Length) Array.Resize(ref _s, 2 * _ns); _s[_ns++] = new Solid { id = id, at = centre, r = (half.x + half.y + half.z) / 3f }; }
    public void TakeStone(int id) { for (int i = 0; i < _ns; i++) if (_s[i].id == id) { _s[i] = _s[--_ns]; return; } }

    // A stone shelters what lies downwind of it, up to eight times its size away.
    public CampAir Air(Vector3 p)
    {
        float speed = wind.magnitude, open = 1f;
        if (speed > 0.01f) { Vector3 d = wind / speed; for (int i = 0; i < _ns; i++) { Vector3 v = p - _s[i].at; float along = Vector3.Dot(v, d); if (along <= 0f || along > 8f * _s[i].r) continue; float off = (v - d * along).magnitude / (1.6f * _s[i].r); if (off < 1f) open *= 1f - 0.75f * (1f - off * off) * (1f - along / (8f * _s[i].r)); } }
        return new CampAir { wind = wind * open, rain = rain, wet = wet };
    }

    public float Ignite(Vector3 point, float joules, float radius)
    {
        int best = -1; float most = 0f; for (int i = 0; i < _n; i++) { float gap = ItemMath.Gap(new ItemCapsule(point, point, radius, radius), new ItemCapsule(_p[i].a, _p[i].b, _p[i].ra, _p[i].rb)); if (gap > 0.03f) continue; float s = _p[i].fineness * Mathf.Max(0f, 1f - _p[i].water * 3f); if (s > most) { most = s; best = i; } }
        if (best < 0) return 0f; ref FirePart f = ref _p[best]; f.heat += joules * f.fineness * 0.012f * Mathf.Clamp01(1f - 3f * f.water); return Mathf.Clamp01(most / 20f);
    }
    public float HeatAt(Vector3 p) { float q = 0f; for (int i = 0; i < _n; i++) if (_o[i].burns) { float gap = ItemMath.Gap(new ItemCapsule(p, p, 0f, 0f), new ItemCapsule(_p[i].a, _p[i].b, _p[i].ra, _p[i].rb)); q += 40e3f * Mathf.Exp(-Mathf.Max(gap, 0f) / 0.1f); } return Mathf.Min(q, 55e3f); }
    public void Flames(Vector3 p, float within, List<OpenFlame> into) { for (int i = 0; i < _n; i++) if (_o[i].burns) { var f = OpenFlame.Over(_p[i].a, _p[i].b, 0.5f * (_p[i].ra + _p[i].rb), 0.5f, wind); if (f.Gap(p) <= within) into.Add(f); } }
    public float Around(Vector3 p) => Mathf.Max(HeatAt(p), Warmth(p)); public bool Room(Vector3 p) => !_has || Has(p); public void Feel() { }
    public float Warmth(Vector3 p) { float q = 0f; for (int i = 0; i < _n; i++) if (_o[i].burns) q += 1500f / (12.6f * Mathf.Max((0.5f * (_p[i].a + _p[i].b) - p).sqrMagnitude, 0.16f)); return q; }
    public void Blow(Vector3 mouth, Vector3 way, float strength, float dt) { _blow = strength; _blowAt = mouth + way * 0.7f; }

    public void Step(float dt)
    {
        dt = Mathf.Min(dt, 0.1f); for (int i = 0; i < _n; i++) _gain[i] = 0f;
        for (int i = 0; i < _n; i++) for (int k = 0; k < _n; k++)
        {
            if (i == k || !_o[k].burns) continue; float gap = ItemMath.Gap(new ItemCapsule(_p[i].a, _p[i].b, _p[i].ra, _p[i].rb), new ItemCapsule(_p[k].a, _p[k].b, _p[k].ra, _p[k].rb)); if (gap > 0.2f) continue;
            float over = 0.5f * (_p[i].a.y + _p[i].b.y - _p[k].a.y - _p[k].b.y); _gain[i] += (over > 0f ? 1f : 0.55f) * (1f - Mathf.Max(gap, 0f) / 0.2f) * Mathf.Clamp01(_p[k].wood / _o[k].most * 4f) * 520f;
        }
        for (int i = 0; i < _n; i++)
        {
            ref FirePart f = ref _p[i]; ref Own o = ref _o[i]; float left = f.wood / o.most, fine = Mathf.Sqrt(f.fineness), r = Mathf.Max(0.5f * (f.ra + f.rb), 0.005f); CampAir air = Air(0.5f * (f.a + f.b)); float u = air.wind.magnitude;
            float puff = _blow > 0f && (_blowAt - 0.5f * (f.a + f.b)).sqrMagnitude < 0.36f ? _blow : 0f;
            o.burns = left > 0.02f && f.water < 0.25f && (o.burns ? f.heat > 260f : f.heat > 320f);
            // its own flame carries fine things and thin sticks; a log lives on its neighbours' heat
            float self = o.burns ? Mathf.Lerp(300f, 640f, Mathf.InverseLerp(0.05f, 0.012f, r / fine)) : 0f; if (f.charred > 0.3f && f.heat > 90f) self = Mathf.Max(self, puff * 560f);
            float goal = 15f + Mathf.Min(self + _gain[i], 900f) - (self + _gain[i]) * (Mathf.InverseLerp(5f, 11f, u) + 0.8f * air.rain);
            float slow = Mathf.Lerp(1.5f, 90f, Mathf.InverseLerp(0.002f, 0.08f, r / fine)); if (f.water > 0.02f && goal > 100f && f.heat > 90f) { float dry = dt * (goal - 100f) / 500f / slow; f.water = Mathf.Max(0f, f.water - dry); goal = f.water > 0.25f ? Mathf.Min(goal, 110f) : goal; }
            f.heat += (goal - f.heat) * (1f - Mathf.Exp(-dt / (goal > f.heat ? slow : slow * (f.charred > 0.3f ? 2.5f : 1f)))); f.water = Mathf.Min(f.water + dt * air.rain * 0.004f * fine, 1f);
            if (o.burns) { f.wood = Mathf.Max(0f, f.wood - o.most * dt * f.heat / 600f / (24000f * r / f.fineness + 12f)); f.charred = Mathf.Clamp01(Mathf.Max(f.charred, (1f - f.wood / o.most) * 3f)); }
            f.stage = left <= 0.02f ? CampStage.Ash : o.burns ? CampStage.Flaming : f.charred > 0.1f && f.heat > 120f ? CampStage.Embers : f.heat > 100f ? CampStage.Smoking : CampStage.Cold;
        }
        _blow = 0f;
    }
}

// Fire on the thing in the hand. Behind it is HeldFire (Scripts/Items/Links); without one, held things do not burn.
public interface IHeldFire
{
    float Flame { get; }                    // 0..1
    float ToHand { get; }                   // m from the hand to what burns
    bool TooHot { get; }                    // let go
    int Broke { get; }                      // an end has burnt through: -1 the thick one, 1 the thin one; 0 no
    void Hold(Item it); void PutOut(); void Lost(int end);
    bool Step(Vector3 at, Quaternion q, float hand, float dt);      // where it is; hand: m from the thick end. True: its state is new
}
