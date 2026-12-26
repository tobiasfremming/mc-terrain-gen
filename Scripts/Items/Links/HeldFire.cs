using System;
using UnityEngine;

// The burning thing in the hand on the real fire: Brand decides what burns, one small FireSite follows it and draws the flame, and what it touches is lit.
public sealed class HeldFire : IHeldFire
{
    readonly ItemWorld _world; readonly Brand _brand = new Brand(); readonly Action<FireSite> _made; readonly Func<Vector3, float> _heat; FireSite _site; float _out;
    public HeldFire(ItemWorld world, Action<FireSite> made) { _world = world; _made = made; _heat = p => _world.fire.HeatAt(p); }
    public float Flame => _brand.item != null ? _brand.Flame : 0f; public float ToHand => _brand.item != null ? _brand.ToHand : 9f; public bool TooHot => _brand.TooHot; public int Broke => _brand.Broke;

    public void Hold(Item it) { if (_brand.item == it) return; _brand.Hold(it); }
    public void PutOut() => _brand.PutOut();
    public void Lost(int end) => _brand.Lost(end);
    public bool Step(Vector3 at, Quaternion q, float hand, float dt)
    {
        Item it = _brand.item; if (it == null || _world.fire == null) { Show(at, q, dt); return false; } var air = _brand.Warm || _brand.Flame > 0f ? _world.fire.Air(at) : default;
        bool news = _brand.Step(at, q, hand, _heat, air.wind, air.rain, dt); if (news && _brand.Flame > 0.1f) { Vector3 tip = at + q * _brand.To; float J = 260f * _brand.Flame; _world.Kindle(tip, J, 0.06f); Vector3 mid = at + q * _brand.Hottest; if ((mid - tip).sqrMagnitude > 0.0036f) _world.Kindle(mid, J, 0.05f); }
        Show(at, q, dt); return news;
    }
    void Show(Vector3 at, Quaternion q, float dt)
    {
        float f = Flame; _out = f > 0.04f ? 0f : _out + dt; if (_site == null) { if (f <= 0.04f) return; Make(); } bool show = _out < 1.5f; if (_site.gameObject.activeSelf != show) _site.gameObject.SetActive(show); if (!show) return;
        Vector3 a = _brand.From, b = _brand.To; if (f > 0.04f) { Vector3 mid = 0.5f * (a + b); _site.transform.SetPositionAndRotation(at + q * mid, q); var s = _site.shapes[0]; s.a = a - mid; s.b = b - mid; s.radius = Mathf.Max(0.012f, _brand.Thick); s.burns = Mathf.Clamp01(0.25f + 0.65f * f); _site.shapes[0] = s; _site.Changed(); } else _site.transform.SetPositionAndRotation(at + q * (0.5f * (a + b)), q);
        _site.lit = f > 0.04f; _site.lampStrength = Mathf.Lerp(0.4f, 1f, f);
    }
    void Make()
    {
        var go = new GameObject("Held flame"); go.SetActive(false); go.transform.SetParent(_world.transform, false); _site = go.AddComponent<FireSite>(); _made?.Invoke(_site); _site.onGround = false; _site.quality = FireQuality.Low; _site.box = new Vector3(0.7f, 1f, 0.7f); _site.rate = 60; _site.lampShadows = false; _site.lampRange = 9f; _site.holds = 40f;     // Brand puts it out
        _site.fluid.turbulenceFineness = 2f; _site.fluid.burnRate = 1.6f; _site.fluid.gustSize = 0.9f; _site.look.detailFineness = 3f; _site.shapes.Clear(); _site.shapes.Add(new FireFluid3D.Shape { radius = 0.02f, solid = true, burns = 0.8f, skin = 0.025f, patch = 0.07f, speed = 0.5f, upperSide = 0.2f }); go.SetActive(true);
    }
    // At once, without the gas that is left.
    public void Clear() { PutOut(); Hold(null); _out = 9f; if (_site != null) { _site.lit = false; _site.gameObject.SetActive(false); } }
    public FireSite Site => _site;
}
