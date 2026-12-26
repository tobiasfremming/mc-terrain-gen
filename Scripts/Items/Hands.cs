using System;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable] public sealed class HandKeys
{
    [Tooltip("Strikes the flint on a bottle in the hand. While there is a StoneWork its key counts: one key for both.")] public KeyCode work = KeyCode.R;
    public KeyCode take = KeyCode.E, drop = KeyCode.G, blow = KeyCode.B, chop = KeyCode.C, tilt = KeyCode.LeftShift, firstSlot = KeyCode.Alpha1;
    [Tooltip("Mouse button that uses what is in the hand: strikes the flint, puts a thing down (a short click), swings it (held, with the mouse moved).")] public int use = 0;
}

// The player's hands: looks at things, picks up, carries, puts down, strikes the flint, blows. On the camera, with any of the project's controllers.
//   E take (put down, when both arms are full)   click use / put down   hold the button and move the mouse: swing it (HandsSwing.cs)   wheel turn, Shift + wheel tilt while a thing is about to be put down, else next slot
//   1-8 slot (again: empty hands)   G drop, held: throw   C chop   B blow
// Nothing is done while flying, swimming or with the mouse free. On a planet things can be dropped but not put down (Placing knows only one up).
[DefaultExecutionOrder(50)]
public sealed partial class Hands : MonoBehaviour
{
    public HandKeys keys = new HandKeys();
    public float reach = 2.8f, throwSpeed = 6f;
    public readonly Bag bag = new Bag();
    [NonSerialized] public bool lent;                   // something else uses the hands for now (StoneWork): nothing is taken, swung or drawn here
    public static bool Full { get; private set; }      // something in the hand: others leave the left mouse button alone (BreakLab.HandsFull)

    // for the UI
    public string Label { get; private set; } = ""; public string Hint { get; private set; } = ""; public float Drawn { get; private set; } public bool Busy { get; private set; }
    public float Shown { get; private set; }           // Time.time of the last change of what is carried
    public string Message { get; private set; } = ""; public float MessageUntil { get; private set; }

    ItemWorld _world; Camera _cam; GrassLabController _lab; SimplePlayerController _player; readonly Placing _placing = new Placing(); readonly Things _near = new Things();
    bool _locked, _drawing, _swallow; float _yaw, _tilt, _drawAt, _dropAt = -1f, _chopAt, _breath = 1f, _walk, _run, _fast; int _chops, _version = -1, _spark; ItemBody _chopped;
    ItemBody _body; Pick _pick; IItemSource _source; bool _hit; Vector3 _hitAt; Placed _placed; bool _ghost; float _aimY;
    MaterialPropertyBlock _block; Mesh _dot; struct Spark { public Vector3 at, v; public float left, life; } readonly Spark[] _sparks = new Spark[48];
    static readonly RaycastHit[] s_hits = new RaycastHit[24];

    public static Hands Ensure(Camera cam) { var h = cam.GetComponent<Hands>(); return h != null ? h : cam.gameObject.AddComponent<Hands>(); }
    public void Say(string what, float seconds = 2.5f) { Message = what; MessageUntil = Time.time + seconds; }

    void Start() { _cam = GetComponent<Camera>(); _world = ItemWorld.Ensure(); _lab = GetComponentInParent<GrassLabController>(); _player = GetComponentInParent<SimplePlayerController>(); _placing.ground = Ground; _block = new MaterialPropertyBlock(); if (GetComponent<HandsUi>() == null) gameObject.AddComponent<HandsUi>(); }
    void OnDisable() { Pace(1f); LetGo(); if (_world != null) _world.held?.Hold(null); _armItem = null; if (_world != null) _world.looked = null; Full = false; }
    // The scene is put back: nothing is held or done any more, no spark flies. What `goes` comes out of the bag into `to` (big things in the arms always do); the caller throws it away, a frame later: this one still shows it.
    public void Empty(Predicate<Item> goes, System.Collections.Generic.List<Item> to)
    {
        LetGo(); _ghost = _drawing = false; Drawn = 0f; _dropAt = -1f; for (int i = 0; i < _sparks.Length; i++) _sparks[i].left = 0f; if (_world != null) { _world.held?.PutOut(); _world.held?.Hold(null); } _armItem = null; bag.InHand?.wick?.PutOut(false);
        bag.TakeOut(i => goes(i) || !lent && i == bag.Arms, to); if (!lent) bag.Select(-1);
    }
    void OnDestroy() { if (_dot != null) Destroy(_dot); for (Item i; ; ) { if (bag.Arms == null && bag.InHand == null) { int k = 0; while (k < Bag.Slots && bag.Count(k) == 0) k++; if (k == Bag.Slots) break; bag.Select(k); } i = bag.Release(); if (i != null) ItemWorld.Discard(i); } }

    bool OnFoot => !(_lab != null && _lab.Flying) && !(_player != null && (_player.flyMode || _player.Swimming));

    void Update()
    {
        // a click that catches the mouse (GrassLabController, SimplePlayerController run before this) is not a click on anything
        bool locked = Cursor.lockState == CursorLockMode.Locked; if (locked && !_locked) _swallow = true; if (!Input.GetMouseButton(keys.use)) _swallow = false; _locked = locked;
        Busy = locked && OnFoot && !lent; Full = lent || Busy && bag.InHand != null; if (bag.Version != _version) { _version = bag.Version; Shown = Time.time; Pace(bag.Pace); }
        Sparks(); if (!Busy) { _world.looked = null; Label = Hint = ""; _ghost = _drawing = false; Drawn = 0f; _dropAt = -1f; LetGo(); if (_player != null && _player.Swimming) { _world.held?.PutOut(); bag.InHand?.wick?.PutOut(true); } if (bag.InHand != null && (_world.held != null && _world.held.Flame > 0f || bag.InHand.wick != null && bag.InHand.wick.Lit)) { Swinging(bag.InHand); Carried(); } return; }
        Look(); var item = bag.InHand; Flames(item); if (Flinting(item)) { Swinging(item); Words(); Carried(); FlintLook(); return; } bool click = Press(item);
        if (_ghost = item != null && !_arm.on && !_atFlame && !_toFire && item.kind != ItemKind.Flint && _hit && PlanetGravity.UpAt(_hitAt) == Vector3.up) Ghost(item); Slots(item); Same(item);
        if (Input.GetKeyDown(keys.take)) { if (bag.Arms != null) { if (_ghost) PutDown(); } else Take(); }
        else if (click && _ghost) PutDown();
        Strike(item); Swinging(bag.InHand); Drop(); Chop(); Blow(); Same(item); Words(); Carried();
    }

    // Put down, dropped, burnt up or another slot since the ghost was made: it stands for nothing now.
    void Same(Item item) { if (bag.InHand != item || item == null) _ghost = false; }

    // ---- looking -------------------------------------------------------------------------------------------------------
    void Look()
    {
        var ray = new Ray(transform.position, transform.forward); _body = null; _source = null; _hit = false; float near = reach; int n = Physics.RaycastNonAlloc(ray, s_hits, reach, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < n; i++)
        {
            if (s_hits[i].distance >= near || Mine(s_hits[i].collider)) continue; var b = ItemWorld.Of(s_hits[i].collider); if (b == null && s_hits[i].collider.isTrigger) continue; near = s_hits[i].distance; _body = b; _hit = true; _hitAt = s_hits[i].point;
        }
        // thin things: a little beside the point is good enough
        if (_body == null) { n = Physics.SphereCastNonAlloc(ray, 0.07f, s_hits, Mathf.Min(near + 0.08f, reach), ~0, QueryTriggerInteraction.Collide); float best = 1e9f; for (int i = 0; i < n; i++) { var b = ItemWorld.Of(s_hits[i].collider); if (b != null && s_hits[i].distance < best && s_hits[i].distance > 0f) { best = s_hits[i].distance; _body = b; } } }
        bool wood = bag.InHand == null || bag.InHand.kind == ItemKind.Flint || bag.InHand.kind == ItemKind.Tinder || bag.InHand.Lies;
        if (_body == null && wood) foreach (var s in _world.sources) if (s.Aim(ray, near + 0.05f, out var p) && (_source == null || p.distance < _pick.distance)) { _source = s; _pick = p; }
        if (!_hit && _source != null && bag.InHand == null) { _hit = true; _hitAt = _pick.point; }
        // a stone does not ask to be chipped (StoneWork) while the bottle in the hand waits for the flint: the key is the same
        _world.looked = _body != null && Unlit(bag.InHand) && StonePiece.Of(_body.item) != null ? null : _body;
    }
    bool Mine(Collider c) => c is CharacterController || c.transform.IsChildOf(transform.root);

    void Take()
    {
        if (_body != null)
        {
            var it = _body.item; bool cloth = it.wick != null && it.wick.Lit; if (cloth && (bag.InHand != null || bag.SlotOf(it) >= 0)) { Say("it burns: empty your hands first"); return; } string why = bag.Room(it.kind, it.Mass, Bag.ForBag(it), !cloth && it.Hot || it.along == null && _body.stage == CampStage.Flaming, it.name); if (why != null) { Say(why); return; }
            it = _world.Lift(_body); _body = null; if ((why = bag.Take(it)) != null) { Say(why); _world.Spawn(it, _hitAt + Vector3.up * 0.1f, Quaternion.identity); } return;
        }
        if (_source == null) return; string no = bag.Room(_pick.kind, _pick.mass, _pick.small, false); if (no != null) { Say(no); return; }
        var got = _source.Take(_pick); if (got == null) { Say("it does not come loose"); return; } ItemMeshes.Dress(got); if ((no = bag.Take(got)) != null) { Say(no); _world.Spawn(got, _pick.point + Vector3.up * 0.15f, ItemMath.Along(ItemMath.Ahead(transform.eulerAngles.y + 90f), got.roll, 0f)); }
    }

    // ---- putting down ------------------------------------------------------------------------------------------------------
    void Ghost(Item it)
    {
        float wheel = Input.mouseScrollDelta.y; if (wheel != 0f && it.kind != ItemKind.Tinder) { if (it.Lies && Input.GetKey(keys.tilt)) _tilt = Mathf.Clamp(_tilt + 7.5f * wheel, 0f, 82.5f); else _yaw = Mathf.Repeat(_yaw + 7.5f * wheel, 360f); }
        _aimY = _hitAt.y; _world.Near(_hitAt, 1.6f, _near); float face = transform.eulerAngles.y; _placed = _placing.Find(it, _hitAt, face + _yaw + (_tilt > 12f ? 0f : it.Lies ? 90f : 0f), _tilt, _near);
        if (_placed.ok && !it.Soft && Blocked(it)) { _placed.ok = false; _placed.why = "something is in the way"; }
        ItemMeshes.Dress(it); ItemBody.Fill(_block, it, 0f, _placed.ok ? 0.6f : 0.3f); float f = it.Lies ? it.Thin : 1f; var rp = new RenderParams(_world.MaterialOf(it)) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
        Graphics.RenderMesh(rp, it.mesh, 0, Matrix4x4.TRS(_placed.at, _placed.turn, new Vector3(f, 1f, f))); if (it.wick != null) BottleMeshes.Draw(it, _placed.at, _placed.turn, _placed.ok ? 0.6f : 0.3f);
    }
    // The ground and everything that never moves, straight below; items are Placing's business.
    float Ground(float x, float z)
    {
        int n = Physics.RaycastNonAlloc(new Vector3(x, _aimY + 0.6f, z), Vector3.down, s_hits, 3f, ~0, QueryTriggerInteraction.Ignore); float y = float.NegativeInfinity;
        for (int i = 0; i < n; i++) if (s_hits[i].point.y > y && !Mine(s_hits[i].collider) && ItemWorld.Of(s_hits[i].collider) == null) y = s_hits[i].point.y;
        return y > -1e9f ? y : _aimY;
    }
    static readonly Collider[] s_touch = new Collider[16];
    bool Blocked(Item it)
    {
        for (int i = 0; i < it.chain.Length; i++)
        {
            var c = it.Part(i, _placed.at, _placed.turn); Vector3 lift = Vector3.up * (0.4f * c.Radius); int n = Physics.OverlapCapsuleNonAlloc(Vector3.Lerp(c.a, c.b, 0.12f) + lift, Vector3.Lerp(c.a, c.b, 0.98f) + lift, 0.55f * c.Radius, s_touch, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++) if (ItemWorld.Of(s_touch[k]) == null) return true;      // a wall, a rock, the player
        }
        return false;
    }
    void PutDown() { if (!_placed.ok) { Say(_placed.why); return; } var it = bag.Release(); if (it != null) _world.KeepBurning(_world.Place(it, _placed)); _ghost = false; }

    void Slots(Item held)
    {
        for (int i = 0; i < Bag.Slots; i++) if (Input.GetKeyDown(keys.firstSlot + i) && MayStow()) { bag.Select(i); _tilt = 0f; }
        float wheel = Input.mouseScrollDelta.y; if (!_ghost && !_arm.on && wheel != 0f && MayStow()) { bag.Step(wheel > 0f ? -1 : 1); _tilt = 0f; }
    }

    void Drop()
    {
        if (Input.GetKeyDown(keys.drop) && bag.InHand != null) _dropAt = Time.time; if (_dropAt < 0f || !Input.GetKeyUp(keys.drop)) return;
        float held = Time.time - _dropAt; _dropAt = -1f; var it = bag.Release(); if (it == null) return; float far = Mathf.Max(0.5f, it.Lies ? 0.75f : 0.5f); if (Physics.SphereCast(transform.position, 0.12f, transform.forward, out var h, far, ~0, QueryTriggerInteraction.Ignore)) far = Mathf.Max(0.1f, h.distance - it.radius);
        float power = Mathf.InverseLerp(0.25f, 1.2f, held); var b = _world.Spawn(it, transform.position + transform.forward * far + Vector3.down * 0.3f, it.Lies || it.kind == ItemKind.Twigs ? ItemMath.Along(ItemMath.Ahead(transform.eulerAngles.y + 90f), it.roll, 0f) : Quaternion.identity);
        _world.KeepBurning(b); if (b.rb.isKinematic) return; b.rb.linearVelocity = transform.forward * (power * (it.wick != null ? Bottle.Throw : Mathf.Min(throwSpeed, 45f / Mathf.Max(it.Mass, 1f)))) + Vector3.up * power; b.rb.angularVelocity = transform.right * (power * (it.wick != null ? 9f : 2f));
    }

    void Chop()
    {
        if (!Input.GetKeyDown(keys.chop) || Time.time < _chopAt || bag.Arms != null) return; _chopAt = Time.time + 0.35f;
        if (_body != null && _body.item.Lies)
        {
            if (_chopped != _body) { _chopped = _body; _chops = 0; } int need = Mathf.Clamp(Mathf.CeilToInt(_body.item.radius / 0.035f), 1, 5); if (++_chops < need) { Say("chop " + _chops + " of " + need, 1f); return; }
            _chopped = null; if (!_world.Chop(_body, _hit ? _hitAt : _body.transform.position)) Say(_body.item.Hot ? "too hot" : "too short to chop"); _body = null;
        }
        else if (_source != null && !_source.Chop(_pick)) Say("it cannot be chopped there");
    }

    // ---- fire --------------------------------------------------------------------------------------------------------------
    void Strike(Item it)
    {
        if (it == null || it.kind != ItemKind.Flint) { _drawing = false; Drawn = 0f; return; }
        if (Input.GetMouseButtonDown(keys.use) && !_swallow) { _drawing = true; _drawAt = Time.time; } Drawn = _drawing ? Mathf.Clamp01((Time.time - _drawAt) / 0.7f) : 0f; if (!_drawing || !Input.GetMouseButtonUp(keys.use)) return;
        float power = Drawn; _drawing = false; Drawn = 0f; Vector3 from = transform.TransformPoint(0.05f, -0.22f, 0.5f), to = _hit ? _hitAt : transform.position + transform.forward * 1.5f; Fly(from, to, 6 + (int)(12 * power));
        if (!_hit || _world.fire == null) { Say(Flint.Say(LightFail.Nothing)); return; }
        var nest = _body != null && _body.item.wick != null ? _body : Nest(to); var air = _world.fire.Air(to); bool any = nest != null; var wick = any ? nest.item.wick : null; if (wick != null && (wick.Lit || wick.Spent)) { if (wick.Spent) Say("the cloth is burnt up"); return; } var kind = any ? nest.item.kind : ItemKind.Tinder; if (any && nest.stage == CampStage.Flaming) return;
        LightFail why; float chance = wick != null ? Flint.Cloth(wick.Wet, air.wind.magnitude, air.rain, power, out why) : Flint.Chance(any, kind, any ? nest.item.state.water : 0f, air.wind.magnitude, air.rain, power, out why); if (UnityEngine.Random.value >= chance) { Say(Flint.Say(why)); return; }
        if (wick != null) { Say(wick.Light() ? "the cloth burns" : Flint.Say(LightFail.TooWet)); return; }
        Vector3 at = nest.transform.position; _aimY = at.y; _world.BeginFire(new Vector3(at.x, Ground(at.x, at.z), at.z)); Say(_world.fire.Ignite(at, Flint.Joules, Flint.Radius) > 0f ? Flint.Say(LightFail.None) : Flint.Say(LightFail.TooWet));
    }
    // What the sparks fall on: grass or twigs within a hand's breadth first, else the thing itself.
    ItemBody Nest(Vector3 p)
    {
        ItemBody best = null; float most = 1e9f;
        foreach (var b in _world.bodies) { if (!b.item.Soft) continue; float d = (b.transform.position - p).magnitude - 0.5f * b.item.length + (b.item.kind == ItemKind.Tinder ? 0f : 0.05f); if (d < 0.08f && d < most) { most = d; best = b; } }
        return best != null ? best : _body;
    }
    void Blow()
    {
        bool on = Input.GetKey(keys.blow) && _hit && _hitAt != Vector3.zero; _breath = Mathf.Clamp01(_breath + Time.deltaTime * (on ? -0.3f : 0.6f)); if (!on || _world.fire == null) return;
        if (!_world.fire.Has(_hitAt)) { Say("nothing glows here"); return; } if (_breath <= 0.02f) { Say("out of breath", 1f); return; }
        Vector3 mouth = transform.position + Vector3.down * 0.1f, way = (_hitAt - mouth).normalized; if ((_hitAt - mouth).sqrMagnitude > 4f) { Say("come closer, crouch over it"); return; }
        _world.fire.Blow(mouth, way, Mathf.Clamp01(_breath * 3f), Time.deltaTime);
    }

    // ---- small looks -----------------------------------------------------------------------------------------------------------
    void Fly(Vector3 from, Vector3 to, int n) { float t = 0.16f + 0.05f * (to - from).magnitude; for (int i = 0; i < n; i++) _sparks[_spark = (_spark + 1) % _sparks.Length] = new Spark { at = from, v = (to - from) / t + Vector3.up * (4.9f * t) + UnityEngine.Random.insideUnitSphere * 1.1f, life = 0f, left = t * UnityEngine.Random.Range(0.8f, 2f) }; }
    void Sparks()
    {
        float dt = Time.deltaTime; bool set = false;
        for (int i = 0; i < _sparks.Length; i++)
        {
            ref Spark s = ref _sparks[i]; if (s.left <= 0f) continue; s.left -= dt; s.life += dt; s.v += Vector3.down * (9.8f * dt); s.at += s.v * dt; if (_dot == null) { _dot = new Mesh { name = "Spark", vertices = new[] { new Vector3(1, 0, 0), new Vector3(-0.5f, 0, 0.87f), new Vector3(-0.5f, 0, -0.87f), Vector3.up, Vector3.down }, triangles = new[] { 0, 2, 3, 2, 1, 3, 1, 0, 3, 2, 0, 4, 1, 2, 4, 0, 1, 4 }, colors32 = new Color32[5] }; _dot.RecalculateNormals(); }
            if (!set) { set = true; _block.Clear(); _block.SetVector("_ItemState", new Vector4(1f, 1250f, 0f, 0f)); _block.SetColor("_ItemTint", Color.white); }
            var rp = new RenderParams(_world.Material) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off }; float w = 0.0022f; Graphics.RenderMesh(rp, _dot, 0, Matrix4x4.TRS(s.at, Quaternion.FromToRotation(Vector3.up, s.v), new Vector3(w, Mathf.Max(0.004f, s.v.magnitude * 0.006f), w)));
        }
    }
    void Carried()
    {
        var it = bag.InHand; if (it == null) return; bool arms = bag.Arms != null; if (_ghost && !arms && !it.Lit && _arm.Calm(it)) return; ItemMeshes.Dress(it); ItemBody.Fill(_block, it, 0f, 0f); float f = it.Lies ? it.Thin : 1f;
        Vector3 at = _at + transform.up * (0.01f * Mathf.Sin(Time.time * 5f) * (1f - _arm.ready) * (1f - _arm.toward)) - transform.forward * (0.10f * Drawn);
        Graphics.RenderMesh(new RenderParams(_world.MaterialOf(it)) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, it.mesh, 0, Matrix4x4.TRS(at, _q, new Vector3(f, 1f, f))); if (it.wick != null) { it.liquid.Step(at, _q, PlanetGravity.UpAt(at), Time.deltaTime); BottleMeshes.Draw(it, at, _q, 1f); }
    }

    // Slower with a load. Changes the controller's public speeds and puts them back.
    void Pace(float k)
    {
        if (_lab != null) { if (_walk == 0f) { _walk = _lab.settings.walkSpeed; _run = _lab.settings.runSpeed; } _lab.settings.walkSpeed = _walk * k; _lab.settings.runSpeed = bag.Arms != null ? _walk * k : _run * k; if (k >= 1f) _walk = 0f; }
        if (_player != null) { if (_fast == 0f) { _fast = _player.sprintSpeed; _walk = _player.walkSpeed; } _player.walkSpeed = _walk * k; _player.sprintSpeed = bag.Arms != null ? _walk * k : _fast * k; if (k >= 1f) _fast = 0f; }
    }

    // ---- words: made anew only when they change -----------------------------------------------------------------------------------
    int _wordKey = -1, _wordHeld; ItemBody _wordBody; IItemSource _wordSource; int _wordA, _wordB;
    void Words()
    {
        var it = bag.InHand; int key = (it != null ? 1 + (int)it.kind : 0) + (_ghost ? 16 : 0) + (bag.Arms != null ? 32 : 0) + (_tilt > 12f ? 64 : 0) + (_body != null ? ((int)_body.stage + 1) * 128 + (_body.item.wick != null ? _body.item.wick.Lit ? 1 : _body.item.wick.Spent ? 2 : _body.item.wick.Wet > 0.4f ? 3 : 0 : (int)(_body.item.state.water * 10f)) * 1024 + (int)(_body.item.Mass * 5f) * 65536 : 0);
        var held = it?.wick; int light = held == null || held.Lit || held.Spent ? 0 : !_atFlame ? 1 : _flameNear ? 2 : 3; if (light > 0) light += _flinting ? 16 : FlintInBag() != null ? 8 : 0; bool cloth = it != null && it.kind == ItemKind.Flint && _body != null && _body.item.wick != null && !_body.item.wick.Lit && !_body.item.wick.Spent;
        if (key == _wordKey && light == _wordHeld && _body == _wordBody && _source == _wordSource && (_source == null || _wordA == _pick.a && _wordB == _pick.b)) return; _wordKey = key; _wordHeld = light; _wordBody = _body; _wordSource = _source; _wordA = _pick.a; _wordB = _pick.b;
        Label = _body != null ? Name(_body) : _source != null ? _pick.name + (_pick.mass > 0.3f ? $"  {_pick.mass:0.#} kg" : "") : "";
        bool see = _body != null || _source != null, wood = _body != null ? _body.item.Lies : _source != null && _pick.kind <= ItemKind.Stick; string s = "";
        if (_flinting) { Hint = "click strike   mouse aim   " + WorkKey + " done"; Label = ""; return; } if (_ghost && it.wick != null) s = "click put down"; else if (_ghost) s = (bag.Arms != null ? keys.take + " or click" : "click") + " put down   hold and move: swing   wheel turn" + (it.Lies ? "   Shift + wheel tilt" : ""); else if (it != null && it.kind == ItemKind.Flint) s = cloth ? "hold and let go: light the cloth" : "hold and let go: strike"; if (light > 0) s = ((light & 7) == 1 ? (light > 7 ? WorkKey + " light it with the flint, or hold the cloth to a flame" : "hold the cloth to a flame to light it   " + WorkKey + ": you need a flint") : (light & 7) == 2 ? "hold the button: light the cloth" : "go nearer: light the cloth") + (s.Length > 0 ? "   " + s : ""); if (it != null && it.wick != null) s += (s.Length > 0 ? "   " : "") + "hold " + keys.drop + ": throw";
        if (see && bag.Arms == null) s += (s.Length > 0 ? "   " : "") + keys.take + " take" + (wood ? "   " + keys.chop + " chop" : ""); if (_body != null && (_body.stage == CampStage.Embers || _body.stage == CampStage.Smoking)) s += "   " + keys.blow + " blow"; Hint = s;
    }
    static string Name(ItemBody b)
    {
        var i = b.item; string s = i.name + (i.Mass > 0.3f ? $"  {i.Mass:0.#} kg" : ""); if (i.wick != null) return s + (i.wick.Lit ? ", the cloth burns" : i.wick.Spent ? ", cloth burnt up" : i.wick.Wet > 0.4f ? ", cloth wet" : ""); if (!i.Burns) return s + StonePiece.About(i); if (b.stage == CampStage.Flaming) return s + ", burning"; if (b.stage == CampStage.Embers) return s + ", glowing";
        return s + (i.state.water > 0.45f ? ", green and wet" : i.state.water > 0.25f ? ", damp" : ", dry") + (i.state.charred > 0.3f ? ", charred" : "");
    }
}
