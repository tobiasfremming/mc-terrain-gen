using UnityEngine;

// On the camera: a blast throws the player back and shakes the view. Works with GrassLabController and SimplePlayerController by what they offer to everybody (Teleport; CharacterController.Move and CharacterGravity.SetVertical); neither is changed.
[DefaultExecutionOrder(-250)]       // before the controllers: they must find the view as they left it
public sealed class BlastPush : MonoBehaviour
{
    public bool push = true, shake = true; [Tooltip("kg")] public float mass = 75f; [Tooltip("m2 turned to the blast")] public float area = 0.7f;
    GrassLabController _lab; CharacterController _body; CharacterGravity _fall; Vector3 _v; float _shake, _y; bool _air, _moved; Quaternion _view;

    public static BlastPush Ensure(Camera cam) { var b = cam.GetComponent<BlastPush>(); return b != null ? b : cam.gameObject.AddComponent<BlastPush>(); }
    void Start() { _lab = GetComponentInParent<GrassLabController>(); _body = GetComponentInParent<CharacterController>(); _fall = GetComponentInParent<CharacterGravity>(); }
    void OnEnable() => Explosion.Happened += Hit;
    void OnDisable() { Explosion.Happened -= Hit; Back(); _v = Vector3.zero; _shake = 0f; }

    float Eye => _lab != null ? _lab.settings.eyeHeight : _body != null ? Mathf.Max(transform.position.y - _body.bounds.min.y, 0.5f) : 1.6f;
    void Hit(ExplosionHit e)
    {
        Vector3 eye = transform.position, chest = eye + Vector3.down * (0.35f * Eye), way = chest - e.point; float d = way.magnitude; if (d > 2f * e.radius) return; float p = Explosion.Push(e.energy, Mathf.Max(d, 0.5f)), open = Blast.Open(e.point, chest, p, transform.root);
        if (shake) _shake = Mathf.Min(_shake + 0.18f * Mathf.Sqrt(p) * Mathf.Lerp(0.5f, 1f, open), 3.5f);        // the ground carries half of it round every wall
        if (!push || d > e.radius || _lab != null && _lab.Flying || !Blast.Dry(eye + Vector3.down * (Eye - 0.05f))) return; float v = Blast.Speed(p * open, e.heave, mass, area); if (v < 0.25f) return;
        way.y = 0f; way = way.sqrMagnitude > 0.01f ? way.normalized : -transform.forward; _v += way * v; _v = Vector3.ClampMagnitude(new Vector3(_v.x, 0f, _v.z), 14f) + Vector3.up * Mathf.Max(_v.y, Mathf.Min(0.4f * v, 5f)); _air = true; _y = float.NegativeInfinity; if (_fall != null) _fall.SetVertical(Mathf.Max(_fall.VerticalVelocity, _v.y));
    }

    void Update() => Back();
    void Back() { if (!_moved) return; _moved = false; transform.localRotation = _view; }
    void LateUpdate()
    {
        using var clocked = BlastClock.Of("BlastPush.LateUpdate");
        float dt = Mathf.Min(Time.deltaTime, 0.05f); if (_v != Vector3.zero && dt > 0f) Fly(dt); if (_shake < 0.02f) { _shake = 0f; return; } _shake *= Mathf.Exp(-3.2f * dt); float t = Time.time * 17f; _view = transform.localRotation; _moved = true;
        transform.localRotation = _view * Quaternion.Euler(_shake * (Mathf.PerlinNoise(t, 0.3f) * 2f - 1f), _shake * (Mathf.PerlinNoise(0.7f, t) * 2f - 1f), 0.6f * _shake * (Mathf.PerlinNoise(t, 7.1f) * 2f - 1f));
    }
    void Fly(float dt)
    {
        if (_body != null && _fall != null) { Vector3 to = new Vector3(_v.x, 0f, _v.z); if (_body.enabled) _body.Move(to * dt); Slow(dt, _fall.IsGrounded); return; }
        if (_lab == null || _lab.Flying) { _v = Vector3.zero; return; }
        // the controller takes a new place but no speed: this keeps the speed, and where the ground is shows by its putting us higher than we were left
        Vector3 p = transform.position; if (_air && _v.y <= 0f && p.y >= _y) { _air = false; _v.y = 0f; } Vector3 step = _v * dt; if (_air) _v.y += _lab.settings.gravity * dt; Vector3 flat = new Vector3(step.x, 0f, step.z); float l = flat.magnitude;
        if (l > 1e-5f && Physics.SphereCast(p + Vector3.down * (0.4f * Eye), 0.25f, flat / l, out var h, l + 0.1f, ~0, QueryTriggerInteraction.Ignore) && (h.rigidbody == null || h.rigidbody.isKinematic || h.rigidbody.mass > 40f)) { Vector3 n = h.normal; n.y = 0f; if (n.sqrMagnitude > 0.01f) { n.Normalize(); float into = Vector3.Dot(_v, n); if (into < 0f) _v -= n * into; } step.x = step.z = 0f; }
        var a = transform.eulerAngles; p += step; _y = p.y; _lab.Teleport(p, a.y, a.x > 180f ? a.x - 360f : a.x, false); Slow(dt, !_air);
    }
    void Slow(float dt, bool ground) { float k = Mathf.Exp(-(ground ? 5f : 0.25f) * dt); _v.x *= k; _v.z *= k; if (ground && _v.x * _v.x + _v.z * _v.z < 0.09f) _v = Vector3.zero; }
}
