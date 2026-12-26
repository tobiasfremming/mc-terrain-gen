using System;
using System.Collections.Generic;
using UnityEngine;

// The bottles of a scene (Bottle.cs) on the real fire: lights their cloths, draws the small flames, breaks them, and hands the fuel on. Made by the lab: BottleFires.Ensure.
[DefaultExecutionOrder(55)]       // after Hands
public sealed class BottleFires : MonoBehaviour
{
    public static BottleFires Instance { get; private set; }
    public Action<FireSite> made;                       // a lab gives a new flame its shaders
    public Func<Vector3> wind;                          // the scene's own wind, as fires take it; null: what blows at the flame
    const int kMost = 4;                                // flames at once; a bottle more still burns, but is not drawn
    sealed class Light { public FireSite site; public Wick of; public Transform on; public float until, idle, speed; public bool used, known; public Vector3 at; }
    readonly List<Light> _lights = new List<Light>(); ItemWorld _world; Item _held; float _touch; Vector3 _heldAt; Quaternion _heldTurn; bool _heldNow, _known; float _heldSpeed; int _warm = 3;

    public static BottleFires Ensure(ItemWorld world, Action<FireSite> made) { if (Instance == null) Instance = new GameObject("Bottles").AddComponent<BottleFires>(); Instance._world = world; Instance.made = made; return Instance; }
    void OnEnable() { Instance = this; Bottles.Flame += Touched; }
    void OnDisable() { Bottles.Flame -= Touched; if (Instance == this) Instance = null; }

    static Vector3 Cloth(Vector3 at, Quaternion q) => at + q * Bottle.Cloth;
    // What a bottle's cloth is now, for the item's look and for everybody who asks whether it burns.
    static void Tell(Item it) { it.state.heat = it.wick.Heat; it.state.charred = it.wick.Charred; }

    // The one in the hand, every frame.
    public void Hold(Item it, Vector3 at, Quaternion q, float dt)
    {
        _heldSpeed = _known && _held == it && dt > 0f ? Mathf.Min((Cloth(at, q) - Cloth(_heldAt, _heldTurn)).magnitude / dt, 20f) : 0f; _held = it; _heldAt = at; _heldTurn = q; _heldNow = _known = true; One(it, at, q, _heldSpeed, 0.25f, dt);
    }
    static readonly List<OpenFlame> s_near = new List<OpenFlame>();
    // near: m from a flame within which the cloth catches. More in the hand, where one means it.
    void One(Item it, Vector3 at, Quaternion q, float own, float near, float dt)
    {
        var w = it.wick; if (_world.fire == null) return; Vector3 p = Cloth(at, q); var air = _world.fire.Air(p); float heat = 0f; if (!w.Lit && !w.Spent) { s_near.Clear(); _world.fire.Flames(p, near, s_near); heat = Mathf.Max(_world.fire.Around(p), OpenFlame.Heat(s_near, p, near)); }
        w.Step(heat, air.wind.magnitude, own, air.rain, dt); Tell(it); if (w.Lit) Flame(w, at, q, air);
    }
    void Touched(Vector3 p, float joules, float reach) { foreach (var b in _world.bodies) if (b.item.wick != null && !b.item.wick.Lit && (Cloth(b.transform.position, b.transform.rotation) - p).sqrMagnitude < (reach + 0.06f) * (reach + 0.06f)) b.item.wick.Light(); }

    void Update()
    {
        if (_warm > 0 && Camera.main is Camera cam) { _warm--; BottleMeshes.Warm(cam.transform); }
        if (_world == null) return; float dt = Mathf.Min(Time.deltaTime, 0.1f); foreach (var l in _lights) l.used = false; if (!_heldNow) { _held = null; _known = false; } else if (_held != null && _held.wick.Lit) Flame(_held.wick, _heldAt, _heldTurn, _world.fire.Air(_heldAt)); _heldNow = false;
        bool touch = Time.time >= _touch; if (touch) _touch = Time.time + 0.2f;
        for (int i = _world.bodies.Count - 1; i >= 0; i--)
        {
            var b = _world.bodies[i]; if (b.item.wick == null) continue; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; One(b.item, at, q, b.rb.linearVelocity.magnitude, 0.1f, dt);
            if (touch && _world.fire != null) { float hot = _world.fire.Around(at); if (b.item.wick.Cracks(hot, ItemMath.Hash01(b.item.seed, 9u), 0.2f)) { Broken(b, new BottleBlow { at = at, turn = q, point = at + Vector3.down * Bottle.Wide, normal = Vector3.up, lit = hot > 9e3f }); continue; } }
            if (touch && b.item.wick.Lit && b.rb.linearVelocity.sqrMagnitude < 1f) _world.Kindle(Cloth(at, q), 150f * b.item.wick.Flame, 0.05f);
        }
        foreach (var l in _lights) if (Time.time < l.until && !l.used) Rest(l); foreach (var l in _lights) if (!l.used) { l.of = null; l.site.lit = false; l.idle += dt; if (l.idle > 1.2f && l.site.gameObject.activeSelf) l.site.gameObject.SetActive(false); }
    }

    // ---- flames --------------------------------------------------------------------------------------------------------------
    Light Free()
    {
        foreach (var l in _lights) if (l.of == null && !l.used && Time.time >= l.until) return l; if (_lights.Count >= kMost) return null;
        var go = new GameObject("Cloth flame"); go.SetActive(false); go.transform.SetParent(transform, false); var s = go.AddComponent<FireSite>(); made?.Invoke(s); s.onGround = false; s.quality = FireQuality.Medium; s.box = new Vector3(0.4f, 0.6f, 0.4f); s.rate = 60; s.lampShadows = false; s.lampRange = 7f; s.holds = 40f;      // Wick puts it out
        s.fluid.turbulenceFineness = 2f; s.fluid.burnRate = 1.6f; s.fluid.gustSize = 0.9f; s.look.detailFineness = 3f; s.shapes.Clear(); s.shapes.Add(new FireFluid3D.Shape { radius = 0.018f, solid = true, burns = 0.8f, skin = 0.02f, patch = 0.05f, speed = 0.5f, upperSide = 0.2f }); var n = new Light { site = s }; _lights.Add(n); return n;
    }
    void Flame(Wick w, Vector3 at, Quaternion q, in CampAir air)
    {
        Light l = null; foreach (var o in _lights) if (o.of == w) { l = o; break; } if (l == null) { l = Free(); if (l == null) return; l.of = w; l.on = null; l.until = 0f; l.known = false; } l.used = true; l.idle = 0f;
        Vector3 a = at + q * Bottle.Mouth, b = at + q * (Bottle.Cloth + 0.012f * Vector3.up); Set(l, 0.5f * (a + b), 0.5f * (a - b), 0.5f * (b - a), 0.018f, w.Flame, air);
    }
    void Set(Light l, Vector3 mid, Vector3 a, Vector3 b, float r, float flame, in CampAir air)
    {
        var s = l.site; s.transform.SetPositionAndRotation(mid, Quaternion.identity); var k = s.shapes[0]; k.a = a; k.b = b; k.radius = r; k.burns = Mathf.Clamp01(0.25f + 0.6f * flame); s.shapes[0] = k; s.wind = wind != null ? wind() : air.wind; s.rain = air.rain; s.lit = true;
        // A cloth gives little gas: in the wind that it feels, its own way counted in, it burns up sooner, so the flame leans and stays small. Never quicker than that: a thrown one has a tail.
        float dt = Time.deltaTime; if (dt > 0f) { float felt = (s.WindAtFire - (l.known ? Vector3.ClampMagnitude((mid - l.at) / dt, 12f) : Vector3.zero)).magnitude; l.speed = l.known ? Mathf.Lerp(l.speed, felt, 1f - Mathf.Exp(-dt / 0.06f)) : felt; l.at = mid; l.known = true; }
        s.fluid.burnRate = r > 0.03f ? 1.6f : Mathf.Min(4f + 2.6f * l.speed, 14f); s.lampStrength = Mathf.Lerp(0.2f, 0.7f, flame); s.Changed(); if (!s.gameObject.activeSelf) s.gameObject.SetActive(true);
    }
    // On the broken neck, or on the ground while there is no real fuel: it dies down by itself.
    void Rest(Light l) { Vector3 p = l.on != null ? l.on.position : l.site.transform.position; l.used = true; l.idle = 0f; var k = l.site.shapes[0]; Set(l, p, k.a, k.b, k.radius, Mathf.Clamp01(0.35f * (l.until - Time.time)), _world.fire.Air(p)); }
    void Leave(Vector3 at, Transform on, Vector3 a, Vector3 b, float r, float seconds) { var l = Free(); if (l == null) return; l.known = false; l.on = on; l.until = Time.time + seconds; l.used = true; l.idle = 0f; Set(l, at, a, b, r, 1f, _world.fire.Air(at)); }

    // Every cloth out, and no small flame left on a neck or on the ground.
    public void Clear()
    {
        if (_world != null) foreach (var b in _world.bodies) if (b != null && b.item.wick != null) { b.item.wick.PutOut(false); Tell(b.item); } _held = null; _heldNow = _known = false;
        foreach (var l in _lights) { l.of = null; l.on = null; l.until = 0f; l.used = l.known = false; l.site.lit = false; l.site.gameObject.SetActive(false); }
    }

    // ---- breaking ---------------------------------------------------------------------------------------------------------------
    public void Broken(ItemBody b, BottleBlow k) { if (!_world.bodies.Contains(b)) return; Item it = _world.Lift(b); Broken(it, k); }
    // The item is out of the world and out of the hand by now.
    public void Broken(Item it, BottleBlow k)
    {
        k.lit |= it.wick.Lit; k.litres = it.liquid.Litres; k.splash = Bottle.Onward(k.velocity, k.normal); k.neck = null; foreach (var l in _lights) if (l.of == it.wick) { l.of = null; l.until = 0f; } it.wick.PutOut(false);
        // a failure of theirs is logged; the bottle is gone all the same
        try { Bottles.Smash?.Invoke(ref k); } catch (Exception e) { Debug.LogException(e); } if (k.lit && k.neck != null) Leave(k.neck.position, k.neck, new Vector3(0f, -0.01f, 0f), new Vector3(0f, 0.02f, 0f), 0.016f, 7f);
        if (Bottles.Spill != null) { try { Bottles.Spill(k.point, k.normal, k.splash, k.litres, k.lit); } catch (Exception e) { Debug.LogException(e); } }
        else if (k.lit) { Vector3 way = Vector3.ProjectOnPlane(k.splash, k.normal); way = way.sqrMagnitude > 0.01f ? way.normalized * 0.16f : Vector3.Cross(k.normal, Vector3.right) * 0.12f; Leave(k.point + k.normal * 0.02f, null, -0.4f * way, way, 0.045f, 9f); _world.Kindle(k.point + k.normal * 0.03f, 6000f, 0.25f); }      // stand-in
        ItemWorld.Discard(it);
    }
}
