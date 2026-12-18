using System.Collections.Generic;
using UnityEngine;

// Spray shed by a falling sheet along its whole drop (water: mist round, user request): droplets and wisps leave the
// sheet's face and edges as it breaks up - few near the lip, more and bigger towards the foot (the rate along the fall
// grows as (s/drop)^2). One CPU-emitted particle system per fall (EmitParams, no allocation), world space, lit like the
// foot mist (URP Particles/Simple Lit: the sun, or only a lantern / local lights underground), bounded by maxParticles.
// Emits only while the camera is within `activeRange`.
public class WaterFallSpray : MonoBehaviour
{
    public float activeRange = 160f;

    Vector3[] _spine;
    float[] _fall;            // metres fallen at each spine point
    Vector3 _lipDir, _across;
    float _width, _drop, _v0, _rate, _acc;
    Color _tint;
    ParticleSystem _ps;
    uint _rng = 0x9E3779B9u;

    // scale: the fall's mist scale (MistScale: sqrt(drop x width) normalised); rate in particles per second.
    public void Set(List<Vector3> spine, Vector3 lipDir, float width, float v0, float scale, Material mat, Color tint)
    {
        _spine = spine.ToArray();
        _fall = new float[_spine.Length];
        for (int i = 0; i < _spine.Length; i++) _fall[i] = _spine[0].y - _spine[i].y;
        _drop = Mathf.Max(0.5f, _fall[_fall.Length - 1]);
        _lipDir = lipDir; _across = Vector3.Cross(Vector3.up, lipDir).normalized;
        _width = width; _v0 = v0; _tint = tint;
        _rate = Mathf.Clamp(40f * scale, 2f, 90f);
        _ps = gameObject.AddComponent<ParticleSystem>();
        _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = _ps.main;
        main.loop = true;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = Mathf.Clamp(Mathf.RoundToInt(60f + 260f * scale), 40, 400);
        main.gravityModifier = 0.35f;   // drag: spray falls slower than the sheet
        var em = _ps.emission; em.enabled = false;
        var shape = _ps.shape; shape.enabled = false;
        var col = _ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        var size = _ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.7f, 1f, 1.9f));   // wisps spread
        var r = GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _ps.Play();
    }

    float Rand() { _rng ^= _rng << 13; _rng ^= _rng >> 17; _rng ^= _rng << 5; return (_rng & 0xFFFFFF) / 16777215f; }

    Vector3 At(float s)
    {
        for (int i = 0; i + 1 < _spine.Length; i++)
            if (_fall[i + 1] >= s)
            {
                float t = Mathf.InverseLerp(_fall[i], _fall[i + 1], s);
                return Vector3.Lerp(_spine[i], _spine[i + 1], t);
            }
        return _spine[_spine.Length - 1];
    }

    void Update()
    {
        if (_ps == null || _spine == null) return;
        var cam = Camera.main;
        if (cam != null && (cam.transform.position - _spine[_spine.Length / 2]).sqrMagnitude > activeRange * activeRange) return;
        _acc += _rate * Time.deltaTime;
        var ep = new ParticleSystem.EmitParams();
        while (_acc >= 1f)
        {
            _acc -= 1f;
            // where along the fall: density ~ (s/drop)^2 (inverse CDF: s = drop * u^(1/3))
            float s = _drop * Mathf.Pow(Rand(), 1f / 3f);
            float f01 = s / _drop;
            float edgeSide = Rand() < 0.5f ? -1f : 1f;
            float across = Rand() < 0.45f ? edgeSide * (0.5f + 0.1f * Rand()) : (Rand() - 0.5f);   // edges shed more
            Vector3 p = At(s) + _across * (across * _width * (1f + 0.35f * f01)) + _lipDir * (0.15f + 0.3f * Rand());
            float vFall = Mathf.Sqrt(_v0 * _v0 + 19.62f * s);
            Vector3 v = Vector3.down * (0.45f * vFall) + _lipDir * (0.5f + 1.5f * Rand()) + _across * (edgeSide * Rand() * 1.2f);
            bool wisp = Rand() < 0.35f + 0.4f * f01;   // mist puffs, more towards the foot; else droplets
            ep.position = p;
            ep.velocity = wisp ? v * 0.4f + Vector3.up * 0.3f : v;
            ep.startSize = wisp ? Mathf.Lerp(0.8f, 2.6f, f01) * (0.7f + 0.6f * Rand()) : 0.15f + 0.35f * Rand();
            ep.startLifetime = wisp ? 1.5f + 2.5f * Rand() : 0.5f + 0.8f * Rand();
            var c = _tint; c.a *= wisp ? 0.04f + 0.05f * f01 : 0.3f;   // faint wisps: the mist builds up
            ep.startColor = c;
            _ps.Emit(ep, 1);
        }
    }
}
