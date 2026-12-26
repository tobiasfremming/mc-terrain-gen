using System.Collections.Generic;
using UnityEngine;

public enum ChargeModel { Sticks, Keg, Crate }

// One kind of explosive as plain numbers, assets in Config/Break/Explosives. The blast itself is Explosion.At: how far it reaches grows with the cube root of the energy.
[CreateAssetMenu(menuName = "Marching Cubes/Explosive")]
public sealed class Explosive : ScriptableObject
{
    [Tooltip("Energy, in sticks of dynamite (0.9 MJ).")] [Range(0.1f, 1000f)] public float sticks = 1f;
    [Tooltip("0 sudden, it shatters .. 1 slow like black powder: it pushes and throws more and shatters less.")] [Range(0f, 1f)] public float heave;
    [Tooltip("0 the usual .. 1 very much.")] [Range(0f, 1f)] public float smoke;
    [Tooltip("s until it goes off.")] [Range(0.5f, 30f)] public float fuse = 4f;
    [Tooltip("kg to carry.")] [Range(0.1f, 60f)] public float mass = 0.25f;
    public ChargeModel model;
    public float Energy => sticks * Explosion.Stick;

    public static readonly string[] Names = { "Dynamite 1", "Dynamite 3", "Dynamite 10", "Powder keg", "Crate charge" };
    public static Explosive Make(string name)
    {
        var e = CreateInstance<Explosive>(); e.name = name; switch (name)
        {
            case "Dynamite 3": e.sticks = 3f; e.mass = 0.7f; break;
            case "Dynamite 10": e.sticks = 10f; e.mass = 2.2f; e.fuse = 5f; break;
            case "Powder keg": e.sticks = 20f; e.heave = 0.8f; e.smoke = 1f; e.fuse = 6f; e.mass = 9.5f; e.model = ChargeModel.Keg; break;
            case "Crate charge": e.sticks = 100f; e.smoke = 0.3f; e.fuse = 8f; e.mass = 27f; e.model = ChargeModel.Crate; break;
        }
        return e;
    }
    // Any strength: looks, weight and fuse follow from it.
    public static Explosive Of(float sticks)
    {
        var e = CreateInstance<Explosive>(); e.name = sticks < 10f ? $"charge of {sticks:0.#}" : $"charge of {sticks:0}"; e.sticks = sticks; e.mass = Mathf.Clamp(0.05f + 0.22f * sticks, 0.1f, 55f); e.fuse = Mathf.Clamp(3f + 2.2f * Mathf.Log10(Mathf.Max(sticks, 1f)), 3f, 10f); e.model = sticks > 30f ? ChargeModel.Crate : ChargeModel.Sticks; return e;
    }

    // As a thing for the hand (Item.origin is the Charge). It lies on its flat side, like a stone.
    public Item Thing()
    {
        var s = new ToolShape(); Vector3 half; int n = Mathf.Clamp(Mathf.RoundToInt(sticks), 1, 10); if (model == ChargeModel.Keg) half = s.Keg(0.13f, 0.17f); else if (model == ChargeModel.Crate) half = s.Crate(new Vector3(0.21f, 0.12f, 0.15f) * Mathf.Clamp(Mathf.Pow(sticks / 100f, 1f / 3f), 0.7f, 1.7f)); else half = s.Sticks(n, sticks < 1f ? Mathf.Max(0.35f, sticks) : 1f);
        var hull = s.Hull(); var cord = s.Cord(new Vector3(model == ChargeModel.Sticks ? half.x : 0f, model == ChargeModel.Sticks ? 0f : half.y, 0f), model == ChargeModel.Sticks);
        return new Item { kind = ItemKind.Stone, name = name, half = half, length = 2f * Mathf.Max(half.x, half.z), radius = Mathf.Max(half.x, half.z), stoneMass = mass, state = new ItemState { heat = 15f }, mesh = s.Mesh(name), ownsMesh = true, hull = hull, origin = new Charge { kind = this, cord = cord }, chain = new[] { new ItemCapsule(new Vector3(-Mathf.Max(half.x - half.y, 0f), 0f, 0f), new Vector3(Mathf.Max(half.x - half.y, 0f), 0f, 0f), half.y, half.y) } };
    }
}

public sealed class Charge { public Explosive kind; public Vector3[] cord; public static Charge Of(Item i) => i != null ? i.origin as Charge : null; }

// A charge that lies in the world. With its fuse lit it goes off by itself; a blast near it sets it off too. Picking it up puts the fuse out.
public sealed class Dynamite : MonoBehaviour
{
    public Charge charge; public bool lit; public float left;
    ItemBody _body; float _hot, _ask; ParticleSystem _sparks; Light _light; static Material s_material; static Texture2D s_dot;

    public static Dynamite On(ItemBody b, bool lit) { var c = Charge.Of(b.item); if (c == null) return null; if (!b.TryGetComponent(out Dynamite d)) { d = b.gameObject.AddComponent<Dynamite>(); d._body = b; d.charge = c; d.left = c.kind.fuse; } if (lit) d.Light(); return d; }
    // Puts one there, for scripts and the lab's row.
    public static Dynamite Lay(Explosive kind, Vector3 ground, float yaw, bool lit) { var it = kind.Thing(); var b = ItemWorld.Ensure().Spawn(it, ground + Vector3.up * (it.half.y + 0.004f), BreakMath.Turn(yaw, 0f)); return On(b, lit); }

    bool Keg => charge != null && charge.kind != null && charge.kind.model == ChargeModel.Keg;
    // Flames at the charge light its fuse after a second or two; a warm place beside a fire never does. A keg leaks a little powder: it goes at once. W/m2 and J/m2.
    const float kWarm = 8e3f, kLights = 25e3f, kKeg = 6e3f; float _own = -1f, _calm, _flame; static float s_next;
    public static float Heat(float has, float heat, float dt) => Mathf.Max(0f, has + (Mathf.Min(heat, 60e3f) - kWarm) * dt);
    void Warm()
    {
        if (lit || (_ask += Time.deltaTime) < 0.2f) return; _flame = Mathf.Max(0f, _flame - 0.5f * _ask); Vector3 at = transform.position; float heat = FireHeat.At(at, true); if (Keg) { float r = _body.item.half.x + 0.03f, low = -0.6f * _body.item.half.y; heat = Mathf.Max(heat, FireHeat.At(at + new Vector3(r, low, 0f), true), Mathf.Max(FireHeat.At(at + new Vector3(-r, low, 0f), true), FireHeat.At(at + new Vector3(0f, low, r), true), FireHeat.At(at + new Vector3(0f, low, -r), true))); }
        _hot = Heat(_hot, heat, _ask); _ask = 0f; if (_hot > (Keg ? kKeg : kLights)) Caught();
    }
    void Caught() { if (lit) return; _hot = _flame = 0f; Light(); if (Keg) left = Mathf.Min(left, Random.Range(0.15f, 0.9f)); }
    // An open flame held to it (Bottles.Flame, ten times a second).
    void Touched(Vector3 p, float joules, float reach) { if (lit || _body == null || (p - transform.position).magnitude > _body.item.half.magnitude + reach) return; _flame += 0.1f; if (_flame > (Keg ? 0.25f : 0.8f)) Caught(); }
    void OnEnable() { s_all.Add(this); Explosion.Happened += Near; Bottles.Flame += Touched; }
    void OnDisable() { s_all.Remove(this); Explosion.Happened -= Near; Bottles.Flame -= Touched; }
    // Another keg was due before this one: it goes first. Some have not counted this frame yet.
    static readonly List<Dynamite> s_all = new List<Dynamite>(); int _ticked = -1; bool Sooner() { foreach (var o in s_all) if (o != this && o.lit && o.Keg && o.left - (o._ticked == Time.frameCount ? 0f : Time.deltaTime) < left) return true; return false; }
    void Near(ExplosionHit e)
    {
        if (_body == null || _body.rb == null) return; if (_own < 0f) _own = Random.value; Vector3 at = transform.position, way = at - e.point; float d = way.magnitude; if (d > e.radius) return; float push = Explosion.Push(e.energy, d); bool keg = Keg; float need = Chain.Needs(keg, e.energy / Explosion.Stick) * (keg ? Chain.Own(_own) : 1f);
        if (push < 0.2f * need) return; float open = Blast.Open(e.point, at, push, transform); if (open < 0.99f) open = Mathf.Max(open, Blast.Open(e.point, at + 0.8f * _body.item.half.y * Vector3.up, push, transform)); push *= open;      // a stone in front of its foot does not cover it
        if (push >= need) { float wait = Chain.Delay(keg, d, Random.value); left = lit ? Mathf.Min(left, wait) : wait; lit = true; if (!_body.rb.isKinematic && _body.rb.linearVelocity.sqrMagnitude < 1f) _body.rb.isKinematic = true; return; }      // it goes off where it lies, before the push has moved it
        if (!keg || lit || _body.rb.isKinematic) return; way.y = 0f; way = way.sqrMagnitude > 1e-4f ? way.normalized : Vector3.right; float v = push * 4f * _body.item.half.x * _body.item.half.y / _body.rb.mass; if (Random.value < Chain.Bursts(push / need)) { _burst = way * v; return; }
        _calm = Time.time + 0.3f; float aside = Chain.Aside(Random.value); Vector3 over = Quaternion.AngleAxis(aside * Mathf.Rad2Deg, Vector3.up) * way; _body.rb.AddForceAtPosition(over * (Chain.Tip(v, Random.value) * _body.rb.mass), _body.rb.worldCenterOfMass + _body.item.half.y * Vector3.up, ForceMode.Impulse);      // BreakWorld pushes all of it away
        // its axis will lie along `over`: what is across that rolls it
        if (Chain.Rolls(aside)) { Vector3 across = (way - over * Vector3.Dot(way, over)).normalized; _body.rb.angularDamping = 0.15f; _body.rb.AddForce(across * Chain.Shove(v), ForceMode.VelocityChange); _body.rb.AddTorque(Vector3.up * (Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, across), over)) * Chain.Turns(v)), ForceMode.VelocityChange); }
        Vector3 side = way - over * Vector3.Dot(way, over); if (side.sqrMagnitude < 0.01f) side = Vector3.Cross(Vector3.up, over) * (Random.value < 0.5f ? 1f : -1f); _way = side.normalized; _goes = Chain.Roll(v, aside); _stage = 1; _since = 0f;
    }
    // While it stands and tips its foot rubs away nearly all of the speed, and on its side it is a polygon of staves that soon stops on a flat one. So once it lies the rest of the push sets it rolling, over a third of a second, on a round collider; that goes again when it has come to rest.
    int _stage; float _since, _goes, _still; Vector3 _way; CapsuleCollider _round;       // 1 tipping, 2 gathering speed, 3 rolling out
    void FixedUpdate()
    {
        using var clocked = BlastClock.Of("Dynamite.FixedUpdate");
        if (_stage == 0) return; var b = _body != null ? _body.rb : null; if (b == null || b.isKinematic) { Rest(); return; } float dt = Time.fixedDeltaTime; _since += dt; Vector3 axis = transform.up;
        if (_stage == 1)
        {
            if (_since > 3f) { Rest(); return; } if (Mathf.Abs(axis.y) > 0.2f || Mathf.Abs(b.linearVelocity.y) > 0.4f || !Physics.Raycast(transform.position, Vector3.down, _body.item.half.x + 0.06f, ~(1 << 2), QueryTriggerInteraction.Ignore)) return;
            _stage = 2; _since = _still = 0f; if (_round == null) { _round = gameObject.AddComponent<CapsuleCollider>(); _round.direction = 1; _round.radius = _body.item.half.x + 0.001f; _round.height = 2f * _body.item.half.y; if (TryGetComponent(out MeshCollider hull)) _round.sharedMaterial = hull.sharedMaterial; } b.angularDamping = Chain.Slows;
        }
        Vector3 to = Vector3.ProjectOnPlane(_way, axis); to.y = 0f; if (to.sqrMagnitude < 0.04f) { if (_stage == 2) _stage = 3; } else to.Normalize();
        if (_stage == 2) { float more = Mathf.Clamp(_goes - Vector3.Dot(b.linearVelocity, to), 0f, 5f * dt); b.AddForce(to * more, ForceMode.VelocityChange); b.AddTorque(Vector3.Cross(Vector3.up, to) * (more / _body.item.half.x), ForceMode.VelocityChange); if (_since > 0.35f) _stage = 3; return; }
        _still = b.linearVelocity.sqrMagnitude < 0.015f ? _still + dt : 0f; if (_still > 0.25f || _since > 8f) Rest();
    }
    void Rest() { _stage = 0; if (_round != null) Destroy(_round); _round = null; if (_body != null && _body.rb != null) _body.rb.angularDamping = 0.6f; }
    Vector3? _burst;       // it comes apart in the next Update, not in the middle of a blast or of the physics
    void OnCollisionEnter(Collision c)
    {
        if (!Keg || lit || _burst.HasValue || _body == null || Time.time < _calm) return; float v = c.relativeVelocity.magnitude; if (v < 6f) return; _calm = Time.time + 0.3f; var by = c.rigidbody; if (by != null && Random.value < Chain.Hit(by.mass, v)) { lit = true; left = 0.02f; return; }
        if ((by == null || by.mass > 0.8f) && Random.value < Chain.Knock(v)) _burst = Vector3.zero;
    }

    void Light()
    {
        if (lit) return; lit = true; var go = new GameObject("Fuse") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); _light = go.AddComponent<Light>(); _light.type = LightType.Point; _light.range = 2.2f; _light.color = new Color(1f, 0.72f, 0.4f);
        if (s_material == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit"); if (sh == null) return; const int n = 16; s_dot = new Texture2D(n, n, TextureFormat.RGBA32, false); for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) s_dot.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(1.2f - new Vector2((x + 0.5f) / n - 0.5f, (y + 0.5f) / n - 0.5f).magnitude * 2.4f))); s_dot.Apply();
            s_material = new Material(sh) { mainTexture = s_dot, renderQueue = 3000 }; s_material.SetFloat("_Surface", 1f); s_material.SetFloat("_ZWrite", 0f); s_material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha); s_material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One); s_material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); s_material.SetColor("_BaseColor", new Color(4f, 2.6f, 1.2f, 1f));
        }
        _sparks = go.AddComponent<ParticleSystem>(); _sparks.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); var main = _sparks.main; main.simulationSpace = ParticleSystemSimulationSpace.World; main.maxParticles = 60; main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.4f); main.startSpeed = new ParticleSystem.MinMaxCurve(0.4f, 1.6f); main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.012f); main.gravityModifier = 0.5f;
        var em = _sparks.emission; em.rateOverTime = 70f; var shape = _sparks.shape; shape.shapeType = ParticleSystemShapeType.Sphere; shape.radius = 0.003f; var r = go.GetComponent<ParticleSystemRenderer>(); r.sharedMaterial = s_material; r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.03f; r.lengthScale = 1f; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; _sparks.Play();
    }

    void Update()
    {
        using var clocked = BlastClock.Of("Dynamite.Update");
        if (_burst.HasValue && !lit) { var v = _burst.Value; _burst = null; PowderKeg.Burst(_body, v, charge.kind.sticks); return; } if (!lit) { Warm(); if (!lit) return; } left -= Time.deltaTime; if (_light != null) { float t = Mathf.Clamp01(left / Mathf.Max(charge.kind.fuse, 0.1f)); _light.transform.localPosition = On(charge.cord, t); _light.intensity = Random.Range(0.5f, 1.1f); }
        _ticked = Time.frameCount; if (left > 0f) return; if (Keg) { if (Chain.Wait(s_next, Time.time) > 0f || Sooner()) return; s_next = Time.time + Chain.Apart; } lit = false; Vector3 at = transform.position; var k = charge.kind; float energy = k.Energy, heave = k.heave, smoke = k.smoke; if (_body != null && ItemWorld.Instance != null && ItemWorld.Instance.bodies.Contains(_body)) ItemWorld.Discard(ItemWorld.Instance.Lift(_body)); else Destroy(gameObject); Explosion.At(at, energy, heave, smoke);
    }
    // The fire runs along the cord from its end to the charge.
    static Vector3 On(Vector3[] cord, float t) { float s = t * (cord.Length - 1); int i = Mathf.Min((int)s, cord.Length - 2); return Vector3.Lerp(cord[i], cord[i + 1], s - i); }
}
