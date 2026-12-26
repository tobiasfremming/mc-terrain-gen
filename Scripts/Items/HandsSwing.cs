using System.Collections.Generic;
using UnityEngine;

// Holding a thing out and swinging it (Swing), what it meets on the way (ItemHits), and fire on it (IHeldFire).
// Button held and mouse moved: it follows the mouse and the view turns only a little. A short click without a movement is still a click.
public sealed partial class Hands
{
    [Header("Swinging")]
    [Tooltip("Share of the usual turning of the view while something is swung.")] [Range(0f, 1f)] public float viewTurns = 0.22f;
    [Tooltip("m/s: slower than this a touch is only a touch, no blow.")] public float hitsFrom = 0.8f;
    public Swing Arm => _arm;

    readonly Swing _arm = new Swing(); Item _armItem; bool _pressed, _wasSwing, _known, _warm; float _pressAt, _travel, _lean, _lastTouch, _warnAt; Vector3 _hand, _at, _wasAt; Quaternion _q, _wasQ; int _touching; float _lookLab, _lookPlayer;
    ItemHit _hitNow; Rigidbody _hitBody;

    // ---- a bottle's cloth and a flame -----------------------------------------------------------------------------------------
    // Looking at a flame, the button brings the cloth to it for as long as it is held: no swing, no putting down.
    readonly List<OpenFlame> _flames = new List<OpenFlame>(); bool _atFlame, _flameNear, _toFire; Vector3 _flameAt;
    void Flames(Item it)
    {
        _atFlame = _flameNear = false; var w = it?.wick; if (w == null || w.Spent || _world.fire == null) { _toFire = false; return; }
        const float far = 3.2f; Vector3 eye = transform.position; _flames.Clear(); _world.fire.Flames(eye, far, _flames); if (w.Lit && _known) OpenFlame.Without(_flames, _at + _q * Bottle.Cloth, 0.2f);
        _atFlame = OpenFlame.Seen(_flames, eye, transform.forward, _hit ? Mathf.Min(far, (_hitAt - eye).magnitude + 0.15f) : far); if (w.Lit || !_atFlame && !_toFire) return;
        if (OpenFlame.Goal(_flames, transform.TransformPoint(_arm.Cloth(it, _lean)), eye, out _flameAt)) _flameNear = _arm.Reaches(it, _lean, transform.InverseTransformPoint(_flameAt));
    }

    // True: the button was only clicked.
    bool Press(Item item)
    {
        if (item == null || item.kind == ItemKind.Flint) { _pressed = _arm.on = false; return false; }
        if (Time.time < _quiet) { _pressed = _arm.on = false; return false; } if (_toFire) { if (!Input.GetMouseButton(keys.use)) _toFire = false; return false; }
        if (_atFlame && !item.wick.Lit && Input.GetMouseButtonDown(keys.use) && !_swallow) { _toFire = true; _pressed = _arm.on = false; if (!_flameNear) Say("go nearer to the flame"); return false; }
        if (Input.GetMouseButtonDown(keys.use) && !_swallow) { _pressed = true; _pressAt = Time.time; _travel = 0f; } if (!_pressed) return false;
        var mouse = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")); _travel += Mathf.Abs(mouse.x) + Mathf.Abs(mouse.y);
        if (Input.GetMouseButtonUp(keys.use) || !Input.GetMouseButton(keys.use)) { _pressed = false; bool click = !_arm.on; _arm.on = false; return click; }
        if (!_arm.on && Swing.Begins(Time.time - _pressAt, _travel)) _arm.on = true; _arm.Aim(mouse); return false;
    }
    void LetGo() { FlintDone(); _pressed = _arm.on = _toFire = _atFlame = false; View(false); _known = false; }

    void View(bool swinging)
    {
        if (swinging == _wasSwing) return; _wasSwing = swinging;
        if (_lab != null) { if (swinging) { _lookLab = _lab.lookSensitivity; _lab.lookSensitivity *= viewTurns; } else _lab.lookSensitivity = _lookLab; }
        if (_player != null) { if (swinging) { _lookPlayer = _player.mouseSensitivity; _player.mouseSensitivity *= viewTurns; } else _player.mouseSensitivity = _lookPlayer; }
    }

    // Moves the held thing by one picture, in steps so short that it cannot pass through a branch.
    void Swinging(Item it)
    {
        View(_arm.on); if (it == null) { _armItem = null; _known = false; _world.held?.Hold(null); return; }
        if (it != _armItem) { _armItem = it; _arm.Take(it); _arm.flip = it.along != null && it.along[0].heat > it.along[it.along.Length - 1].heat; if (NextIsHot(it)) _arm.grip = 0.03f; _known = false; _warm = false; _touching = 0; _world.held?.Hold(it); }
        float dt = Mathf.Min(Time.deltaTime, 0.05f); if (dt <= 0f) return; float down = Mathf.Clamp01(-transform.forward.y * 1.4f); _lean = Mathf.MoveTowards(_lean, _arm.on ? down : 0f, dt * 4f); if (!_arm.on) _arm.Aim(default); _arm.Toward(_flinting || _toFire && _flameNear && Unlit(it), _flinting ? kBefore : transform.InverseTransformPoint(_flameAt), dt);
        float far = 0.55f + it.length, moved = (_arm.Speed + (_arm.on ? 4f : 0f)) * far * dt; bool live = _arm.on || _arm.Speed > 0.5f; int n = live ? Mathf.Clamp(Mathf.CeilToInt(moved / Mathf.Clamp(2.2f * it.radius, 0.03f, 0.10f)), 2, 12) : 1; float h = dt / n; bool blocked = false;
        for (int k = 0; k < n; k++)
        {
            float y0 = _arm.yaw, p0 = _arm.pitch; _arm.Step(it, h); World(it); if (!Touches(it)) { Keep(); continue; }
            blocked = true; float y1 = _arm.yaw, p1 = _arm.pitch; Vector3 v = Moving(_hitNow.point, h); if (live) Strike(it, v);
            // it slides along what it met, if it can
            _arm.yaw = y1; _arm.pitch = p0; World(it); if (Mathf.Abs(y1 - y0) > 1e-3f && !Touches(it)) { _arm.pitchSpeed *= -0.1f; Keep(); continue; }
            _arm.yaw = y0; _arm.pitch = p1; World(it); if (Mathf.Abs(p1 - p0) > 1e-3f && !Touches(it)) { _arm.yawSpeed *= -0.1f; Keep(); continue; }
            _arm.Back(y0, p0, _left); World(it); if (!Touches(it)) { Keep(); continue; }
            _arm.pull = Mathf.Min(_arm.pull + 2.5f * h, 0.42f); World(it); Keep(); break;      // walked or turned into it: the hand gives way
        }
        if (!blocked) { float was = _arm.pull; _arm.pull = Mathf.Max(0f, _arm.pull - 1.5f * dt); if (was > 0f) { World(it); if (Touches(it)) { _arm.pull = was; World(it); } } }
        if (_arm.on) _world.looked = null; if (_smash) { _smash = false; Smash(it); return; } Burn(it);
    }
    float _left = -0.15f;      // share of the speed that is left after the blow

    void Keep() { _wasAt = _at; _wasQ = _q; _known = true; }
    void World(Item it) { _arm.Pose(it, _lean, out var hand, out var at, out var q); _hand = transform.TransformPoint(hand); _at = transform.TransformPoint(at); _q = transform.rotation * q; }
    Vector3 Moving(Vector3 p, float h) { if (!_known) return Vector3.zero; Quaternion c = new Quaternion(-_q.x, -_q.y, -_q.z, _q.w); return (p - (_wasAt + _wasQ * (c * (p - _at)))) / h; }

    static readonly Collider[] s_met = new Collider[12];
    // Is it in something? Fills _hitNow. The part next to the hand does not count.
    bool Touches(Item it)
    {
        if (it.Soft && !_arm.on) return false; int links = it.chain.Length;
        for (int i = 0; i < links; i++)
        {
            if (it.skin != null && links > 3 && (_arm.flip ? i >= links - 2 : i < 2)) continue; var c = it.Part(i, _at, _q); if (it.skin == null && it.Lies && Bag.ForBag(it)) { bool atHand = (_arm.flip ? i == links - 1 : i == 0); if (atHand) { Vector3 along = _arm.flip ? c.a - c.b : c.b - c.a; float l = along.magnitude, cut = Mathf.Min(0.22f, 0.7f * l); if (_arm.flip) c.b += along / l * cut; else c.a += along / l * cut; } }
            float r = 0.85f * c.Radius; int n = Physics.OverlapCapsuleNonAlloc(c.a, c.b, r, s_met, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++) { var o = s_met[k]; if (Mine(o)) continue; Meet(it, o, c, r); return true; }
            if (it.Soft) continue; Vector3 a = _arm.flip ? c.b : c.a, b = _arm.flip ? c.a : c.b;
            for (int k = 0; k < _world.targets.Count; k++) if (_world.targets[k].Meets(a, b, r, out _hitNow)) { _hitBody = null; Vector3 v = _known ? _hitNow.point - _wasAt - _wasQ * (new Quaternion(-_q.x, -_q.y, -_q.z, _q.w) * (_hitNow.point - _at)) : Vector3.zero; if (_hitNow.normal == Vector3.zero) _hitNow.normal = v.sqrMagnitude > 1e-10f ? -v.normalized : -transform.forward; return true; }
        }
        return false;
    }
    void Meet(Item it, Collider o, in ItemCapsule c, float r)
    {
        _hitNow = default; _hitNow.collider = o; _hitBody = o.attachedRigidbody; _hitNow.body = ItemWorld.Of(o); _hitNow.other = _hitNow.body != null ? _hitNow.body.item : null; Vector3 on = 0.5f * (c.a + c.b), p;
        if (o is MeshCollider m && !m.convex || o is TerrainCollider)
        {   // the ground, a boulder: where a line along the thing goes in
            Vector3 d = c.b - c.a; float l = d.magnitude; if (l > 1e-3f && o.Raycast(new Ray(c.a - d / l * 0.1f, d / l), out var h, l + 0.1f + r) || o.Raycast(new Ray(transform.position, on - transform.position), out h, 4f)) { _hitNow.point = h.point; _hitNow.normal = h.normal; return; }
            _hitNow.point = c.b; _hitNow.normal = Vector3.up; return;
        }
        p = o.ClosestPoint(on); for (int i = 0; i < 3; i++) { Vector3 d = c.b - c.a; on = c.a + d * Mathf.Clamp01(Vector3.Dot(p - c.a, d) / Mathf.Max(d.sqrMagnitude, 1e-8f)); p = o.ClosestPoint(on); } Vector3 n = on - p; _hitNow.point = p; _hitNow.normal = n.sqrMagnitude > 1e-10f ? n.normalized : -transform.forward;
    }

    // One blow for each contact.
    void Strike(Item it, Vector3 v)
    {
        int what = _hitNow.collider != null ? _hitNow.collider.GetInstanceID() : 31 * _hitNow.tree + 7; float speed = v.magnitude; bool again = what == _touching && Time.time - _lastTouch < 0.18f; _touching = what; _lastTouch = Time.time; _left = -0.12f;
        if (speed < 0.01f) return; float far = (_hitNow.point - transform.TransformPoint(0.22f, -0.27f, 0f)).magnitude, own = _arm.Carries(it, far), other = _hitBody != null && !_hitBody.isKinematic ? _hitBody.mass : 1e4f; Vector3 way = v / speed;
        // held into a pile it only leans on it; a blow is what the arm swings. The step of a picture alone says nothing: a stick may be put in within one
        float arm = _arm.on ? _arm.Speed * far : 0f, push = Mathf.Lerp(0.12f, 6f, Mathf.InverseLerp(1.5f, 4f, arm)); speed = Mathf.Min(speed, _arm.Speed * far + 2f);
        if (other < 1e3f) _left = Mathf.Clamp(own / (own + other) - 0.2f, -0.1f, 0.8f); if (speed < hitsFrom || again) return; float J = 1.2f * speed * own * other / (own + other);
        if (_hitNow.body != null && _hitNow.body.stands && arm > 1.5f && J > 1.2f + 6f * _hitNow.body.item.Mass) _hitNow.body.Stand(false);
        if (_hitBody != null && !_hitBody.isKinematic) _hitBody.AddForceAtPosition(way * Mathf.Min(J, push * _hitBody.mass), _hitNow.point, ForceMode.Impulse);
        _hitNow.item = it; _hitNow.way = way; _hitNow.speed = speed; _hitNow.mass = own; _hitNow.energy = 0.5f * own * speed * speed; _hitNow.impulse = J; Quaternion c = new Quaternion(-_q.x, -_q.y, -_q.z, _q.w); _hitNow.share = Mathf.Clamp01((c * (_hitNow.point - _at)).y / Mathf.Max(it.length, 0.01f) + 0.5f);
        if (_hitNow.other != null && _hitNow.other.state.heat > 350f || it.Lit) Fly(_hitNow.point, _hitNow.point + Vector3.up * 0.3f + way * 0.2f, 6 + (int)Mathf.Min(speed, 10f)); ItemHits.Tell(_hitNow);
        if (it.wick != null && arm > 1.5f && Bottle.Breaks(speed * Mathf.Abs(Vector3.Dot(way, _hitNow.normal)), false)) { _smash = true; _smashed = _hitNow; }
    }
    // A bottle swung hard against something breaks in the hand.
    bool _smash; ItemHit _smashed;
    void Smash(Item it)
    {
        if (BottleFires.Instance == null || bag.InHand != it) return; bag.Release(); LetGo(); _armItem = null; _ghost = false; var h = _smashed; BottleFires.Instance.Broken(it, new BottleBlow { at = _at, turn = _q, velocity = h.way * h.speed, point = h.point, normal = h.normal, speed = h.speed, on = h.collider });
    }

    // ---- fire on it ---------------------------------------------------------------------------------------------------------
    void Burn(Item it)
    {
        if (it.wick != null) { Cloth(it); return; } var f = _world.held; if (f == null || !it.Burns) return; float held = Bag.ForBag(it) ? _arm.grip : Mathf.Lerp(0.5f, 0.25f, _arm.ready) * it.length, hand = _arm.flip ? it.length - held : held; bool news = f.Step(_at, _q, hand - (it.Lies ? it.chain[0].ra : 0f), Time.deltaTime); if (!news) return;
        if (f.Broke != 0)
        {
            int end = f.Broke; Vector3 tip = _at + _q * new Vector3(0f, end * 0.5f * it.length, 0f); Fly(tip, tip + Vector3.down * 0.8f, 10); ItemMeshes.Dress(it); bool left = it.Shorten(end > 0, out float from, out float to, out float shift); ItemMeshes.Shorten(it, from, to, shift); bag.Changed();
            if (!left) { bag.Release(); ItemWorld.Discard(it); Say("it is burnt up"); return; } f.Lost(end); _known = false;
        }
        bool near = f.ToHand < Brand.Near; if (near && !_warm && Time.time > _warnAt) { _warnAt = Time.time + 4f; Say("the fire comes near your hand", 3f); } _warm = near; float want = near || NextIsHot(it) ? 0.03f : Mathf.Min(0.12f, 0.2f * it.length); if (it.Lies && Bag.ForBag(it)) _arm.grip = Mathf.MoveTowards(_arm.grip, want, 0.02f);
        if (!f.TooHot) return; Say("too hot, you let go"); bag.Release(); LetGo(); var b = _world.Spawn(it, _at, _q); if (!b.rb.isKinematic) b.rb.linearVelocity = transform.forward * 0.6f; _world.KeepBurning(b); f.Hold(null); _armItem = null;
    }
    // A bottle's burning cloth: a warning long before the hand lets go.
    void Cloth(Item it)
    {
        var b = BottleFires.Instance; if (b == null) return; var w = it.wick; bool was = w.Lit; b.Hold(it, _at, _q, Time.deltaTime); if (!was && w.Lit) Say("the cloth burns"); else if (was && !w.Lit) Say(w.Spent ? "the cloth is burnt up" : w.Wet > 0.5f ? "the rain has put it out" : "the wind has blown it out"); if (!w.Lit) return;
        if (w.Burned > Wick.Warns && Time.time > _warnAt) { _warnAt = Time.time + 4f; Say(w.Burned > 0.5f * (Wick.Warns + Wick.Hurts) ? "it burns your hand: throw it!" : "it gets hot: throw it soon", 3f); }
        if (w.Burned < Wick.Hurts) return; Say("too hot, you let go"); bag.Release(); LetGo(); _ghost = false; _armItem = null; var o = _world.Spawn(it, _at, _q); o.rb.linearVelocity = transform.forward * 0.6f;
    }
    // The wood right before the hand is too hot to take hold of: it stays at the very end.
    bool NextIsHot(Item it) => it.along != null && it.Lies && it.along[_arm.flip ? it.along.Length - 2 : 1].heat > 55f;
    // Something that burns does not go into the bag.
    bool MayStow() { var it = bag.InHand; if (it != null && it.wick != null) { if (!it.wick.Lit) return true; Say("it burns: throw it or put it down"); return false; } if (it == null || it.along == null || it.state.heat < 120f && (_world.held == null || _world.held.Flame < 0.02f)) { if (it != null && it.along != null) { for (int i = 0; i < it.along.Length; i++) it.along[i].heat = 15f; it.Weather(Vector3.zero); it.Gather(); } return true; } Say("it burns: drop it, put it down or let it go out"); return false; }
}
