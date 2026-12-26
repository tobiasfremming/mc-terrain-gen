using System;
using UnityEngine;
using UnityEngine.Rendering;

// Chipping a stone in the hand with another one. R takes the stone up before the eyes: the mouse moves the place to strike, the line shows the flake that would come off, a click strikes.
//   The blow goes the way one looks: turned so that it slants under the face, the flake gets longer and leaves a flatter edge.
//   right mouse button held: turn the stone   wheel: roll it   X: other side   R: done
// Also: a stone swung against a stone that lies there (ItemHits), edges that wear, and shaving tinder off a dry stick with a sharp stone. Beside Hands on the camera. STONE.md.
[DefaultExecutionOrder(40)]
public sealed class StoneWork : MonoBehaviour
{
    public KeyCode work = KeyCode.R, flip = KeyCode.X; public int strikeButton = 0, turnButton = 1;
    [Tooltip("Screen heights the aim moves for one step of the mouse axis.")] public float aimSpeed = 0.022f; [Tooltip("deg for one step")] public float turnSpeed = 5f;
    [Tooltip("kg: lighter flakes are only splinters that fly away.")] public float leastFlake = 0.003f; [Tooltip("J: a swung stone breaks another one from here on.")] public float swingBreaks = 4f;
    public bool Working => _item != null;

    const int kLine = 64; const float kSwing = 0.10f;
    Hands _hands; ItemWorld _world; Camera _cam; GrassLabController _lab; SimplePlayerController _player; float _lookLab, _lookPlayer;
    Item _item, _hammer; StonePiece _piece; bool _fromGround, _leaving, _struck; Mesh _mesh; Vector3 _centre; Quaternion _spin = Quaternion.identity, _want = Quaternion.identity; Vector2 _aim; float _far = 0.34f;
    StoneJob _job; float _hitAt = -1f; Vector3 _hitPoint, _hitWay; uint _seed = 1;
    StonePlan _plan; bool _planned, _stale = true; readonly Vector3[] _round = new Vector3[kLine]; Mesh _line; readonly Vector3[] _lv = new Vector3[2 * kLine + 4]; readonly Color[] _lc = new Color[2 * kLine + 4]; Material _lineMaterial; MaterialPropertyBlock _block;
    string _say = "", _state = "", _hint = ""; StoneTold _saidTold; StoneBlow _saidBlow; int _saidLength; bool _fresh = true; float _shaveAt; int _hintKey = -1;
    StoneJob _swing; ItemBody _swingBody; Item _swingItem; StoneMeshes.Made _swingMade; StoneJob _drop; Matrix4x4 _dropAt; StoneMeshes.Made _dropMade, _fitMade; StoneSkin _fitSkin; bool _rest;       // rest: this frame has done enough

    public static StoneWork Ensure(Hands h) { var w = h.GetComponent<StoneWork>(); return w != null ? w : h.gameObject.AddComponent<StoneWork>(); }
    void Start() { _hands = GetComponent<Hands>(); _cam = GetComponent<Camera>(); _world = ItemWorld.Ensure(); _lab = GetComponentInParent<GrassLabController>(); _player = GetComponentInParent<SimplePlayerController>(); _block = new MaterialPropertyBlock(); }
    void OnEnable() { ItemHits.Happened += OnHit; }
    void OnDisable() { ItemHits.Happened -= OnHit; if (_item != null) { if (_fromGround) ItemWorld.Discard(_item); Free(); } _job = _swing = _drop = null; _dropMade?.Drop(); _swingMade?.Drop(); _fitMade?.Drop(); _dropMade = _swingMade = _fitMade = null; }
    void OnDestroy() { if (_mesh != null) Destroy(_mesh); if (_line != null) Destroy(_line); if (_lineMaterial != null) Destroy(_lineMaterial); if (_chip != null) Destroy(_chip); }

    void Update()
    {
        _rest = false; Chips(); Drop(); if (!_rest) Swung(); if (_item == null) { Idle(); return; }
        if (_fitMade != null) { if (_fitMade.Ready) { var m = _fitMade; _fitMade = null; Leave(_fitSkin, m); return; } Draw(); return; } if (!_rest) StoneMeshes.Warm();
        if (Cursor.lockState != CursorLockMode.Locked || _lab != null && _lab.Flying || _player != null && (_player.flyMode || _player.Swimming)) _leaving = true; else if (Input.GetKeyDown(work)) _leaving = true; else Turn();
        if (!_rest && _drop == null && _job != null && _job.Done && (_hitAt < 0f || Time.time - _hitAt >= kSwing)) { var j = _job; _job = null; if (Finish(j)) return; }
        if (_hitAt >= 0f && _job == null && Time.time - _hitAt > 2.2f * kSwing) _hitAt = -1f;
        if (_leaving && _job == null) { if (!_struck) { Leave(null, null); return; } _job = new StoneJob { piece = _piece, fit = true }.Start(); _fit = true; }
        if (_job == null && !_leaving && !_rest) { Plan(); if (Input.GetMouseButtonDown(strikeButton) && _hitAt < 0f && _planned) Strike(); } Draw();
    }
    bool _fit; CharacterController _body;

    // ---- taking up and putting back --------------------------------------------------------------------------------------------------
    static bool Stone(Item i) => StonePiece.Of(i) != null; static bool Flakes(Item i) => StonePiece.Of(i)?.kind.breaks == RockBreaks.Flakes;
    void Idle()
    {
        if (!_hands.Busy) { Hint(0, ""); return; } var hand = _hands.bag.InHand; var body = _world.looked; var seen = body != null ? body.item : null; bool shave = CanShave(hand, body);
        if (shave) Hint(1, work + " shave tinder off it"); else if (Stone(seen) && Stone(hand)) Hint(2, work + " chip it with the stone in your hand"); else if (Stone(hand) && Flakes(hand) && seen == null) Hint(3, work + " chip it"); else Hint(0, "");
        if (!Input.GetKeyDown(work) || _hands.Arm.on) return; if (shave) { Shave(hand, body); return; } if (Stone(hand) || Stone(seen)) Begin(hand, body);
    }
    void Hint(int key, string s) { if (key != _hintKey) { _hintKey = key; _hint = s; } }

    void Begin(Item hand, ItemBody body)
    {
        if (_swing != null) return;       // a worker still has a stone
        var seen = body != null && Stone(body.item) ? body.item : null; if (!Stone(hand)) hand = null; Item it, hammer;
        // of the two stones the one that flakes is worked, the other one strikes
        if (seen != null && hand != null) { bool own = Flakes(hand) && !Flakes(seen); it = own ? hand : seen; hammer = own ? seen : hand; } else { it = hand ?? seen; hammer = Hammer(it); }
        if (hammer == null) { _hands.Say("it takes a second stone to strike with"); return; } if (!Knap.Fits(it)) { _hands.Say("too big to hold and chip"); return; }
        if (hammer == seen && !Lift(body)) return; _fromGround = it == seen; if (_fromGround) _world.Lift(body);
        _item = it; _hammer = hammer; _piece = StonePiece.Of(it); _struck = _leaving = _fit = false; _hitAt = -1f; _planned = false; _stale = true; _aim = new Vector2(0f, 0.04f); _state = _say = ""; _fresh = true; _hands.lent = true; Look(false);
        // seen a little from above, as it lay in the hand
        _spin = _want = Quaternion.Euler(-50f, 0f, 0f) * Inverse(_piece.turn); _far = 0.24f + 1.3f * it.radius; _job = new StoneJob { piece = _piece, grid = _piece.field == null ? StoneMeshes.Grid(_piece) : null }.Start(); _centre = _piece.middle;
    }
    static Quaternion Inverse(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
    bool Lift(ItemBody b) { string no = _hands.bag.Room(b.item.kind, b.item.Mass, Bag.ForBag(b.item), b.item.Hot, b.item.name); if (no != null) { _hands.Say(no); return false; } var it = _world.Lift(b); no = _hands.bag.Take(it); if (no != null) { _world.Spawn(it, b.transform.position, b.transform.rotation); _hands.Say(no); return false; } return true; }
    // The best stone in the bag to strike with.
    Item Hammer(Item not)
    {
        Item best = null; float most = 0f; for (int s = 0; s < Bag.Slots; s++) { var i = _hands.bag.Top(s); if (i == not || !Stone(i)) continue; float f = Knap.Force(i.stoneMass, StonePiece.Of(i).kind) * (StonePiece.Of(i).worked ? 0.3f : 1f); if (f > most) { most = f; best = i; } } return best;
    }
    void Look(bool free)
    {
        if (_lab != null) { if (!free) { _lookLab = _lab.lookSensitivity; _lab.lookSensitivity = 0f; } else _lab.lookSensitivity = _lookLab; }
        if (_player != null) { if (!free) { _lookPlayer = _player.mouseSensitivity; _player.mouseSensitivity = 0f; } else _player.mouseSensitivity = _lookPlayer; }
    }
    void Free() { if (_hands != null) _hands.lent = false; Look(true); _item = _hammer = null; _piece = null; _hintKey = -1; }
    // Back into the hand, or down before the feet when there is no room.
    void Leave(StoneSkin k, StoneMeshes.Made m)
    {
        var it = _item; bool ground = _fromGround; if (k != null) StoneMeshes.Dress(it, _piece, k, m); if (!_piece.worked) _piece.field = null; Free(); var bag = _hands.bag;
        if (!ground) { if (k == null || bag.InHand != it || bag.Count(bag.Selected) < 2) { bag.Changed(); return; } bag.Release(); }        // it lay on others like it, and is something else now: a slot of its own
        if (bag.Take(it) == null) { if (!ground) for (int i = 0; i < Bag.Slots; i++) if (bag.Top(i) == it && bag.Selected != i) { bag.Select(i); break; } }
        else _world.Spawn(it, transform.position + transform.forward * 0.5f + Vector3.down * 0.3f, Quaternion.identity);
    }

    // ---- aiming ------------------------------------------------------------------------------------------------------------------------
    void Turn()
    {
        var m = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")); float wheel = Input.mouseScrollDelta.y; if (Input.GetMouseButton(turnButton)) _want = Quaternion.AngleAxis(-m.x * turnSpeed, Vector3.up) * Quaternion.AngleAxis(m.y * turnSpeed, Vector3.right) * _want; else if (m != Vector2.zero) { _aim += m * aimSpeed; _aim.x = Mathf.Clamp(_aim.x, -0.42f, 0.42f); _aim.y = Mathf.Clamp(_aim.y, -0.42f, 0.42f); _stale = true; }
        if (wheel != 0f) _want = Quaternion.AngleAxis(-12f * wheel, Vector3.forward) * _want; if (Input.GetKeyDown(flip)) _want = Quaternion.AngleAxis(180f, Vector3.up) * _want;
        if (Quaternion.Angle(_spin, _want) > 0.05f) { _spin = Quaternion.Slerp(_spin, _want, 1f - Mathf.Exp(-18f * Time.deltaTime)); _stale = true; }
    }
    // the stone's grid in the space of the eye
    Matrix4x4 Pose() { Quaternion q = transform.rotation * _spin; float give = _hitAt < 0f ? 0f : 0.012f * Mathf.Clamp01(1f - Mathf.Abs(Time.time - _hitAt - kSwing) / kSwing); return Matrix4x4.TRS(transform.TransformPoint(0f, -0.02f, _far) + give * _hitWay - q * _centre, q, Vector3.one); }
    void Plan()
    {
        if (!_stale) return; _stale = false; _planned = false; Quaternion back = Inverse(_spin); float high = 2f * Mathf.Tan(0.5f * _cam.fieldOfView * Mathf.Deg2Rad); Vector3 way = back * new Vector3(_aim.x * high, _aim.y * high, 1f).normalized, eye = back * new Vector3(0f, 0.02f, -_far) + _centre;
        if (!StoneFast.Ray(_piece.field, eye, way, 1f, out var at)) { Told(StoneTold.NoEdge, 0, 0); _line?.Clear(); return; }
        _plan = Knap.Plan(_piece.field, at, _piece.kind, Knap.Force(_hammer.stoneMass, StonePiece.Of(_hammer).kind), _piece.worn, _seed, way); _planned = true; Told(_plan.told, _plan.blow, Mathf.RoundToInt(_plan.length * 200f)); if (_plan.length > 0f) StoneFast.Outline(_piece.field, _plan.crack, _round); Line();
    }
    void Told(StoneTold t, StoneBlow b, int length)
    {
        if (!_fresh && t == _saidTold && b == _saidBlow && length == _saidLength) return; _fresh = false; _saidTold = t; _saidBlow = b; _saidLength = length; string kind = _piece.kind.displayName.ToLowerInvariant();
        _say = !_planned ? "" : t == StoneTold.Flake ? b == StoneBlow.Trim ? "trim: a small chip off the edge" : b == StoneBlow.End ? "knocks the end off: a flat top to strike from" : b == StoneBlow.Halves ? "breaks it in two!" : b == StoneBlow.Long ? $"long flake, about {length * 0.5f:0.#} cm" : $"short flake, about {length * 0.5f:0.#} cm" : t == StoneTold.TooBlunt ? "will crush, too blunt here: look for a flatter edge" : t == StoneTold.TooDeep ? "too far in for this hammer: nearer to the edge" : t == StoneTold.Crumbles ? "will crush: " + kind + " only crumbles" : t == StoneTold.Full ? "nothing more to be had from it" : "will crush: no edge near";
    }
    void Line()
    {
        if (_line == null) { _line = new Mesh { name = "Flake line" }; _line.MarkDynamic(); } _line.Clear(); Vector3 eye = Inverse(_spin) * new Vector3(0f, 0.02f, -_far) + _centre; Color c = _plan.told == StoneTold.Flake && _plan.blow == StoneBlow.Halves ? new Color(1f, 0.55f, 0.15f, 0.9f) : _plan.told == StoneTold.Flake ? new Color(1f, 0.95f, 0.75f, 1f) : _plan.told == StoneTold.TooDeep ? new Color(1f, 0.55f, 0.15f, 0.8f) : new Color(1f, 0.25f, 0.2f, 0.7f); bool round = _plan.length > 0f; int n = round ? kLine : 0;
        for (int i = 0; i < n; i++) { Vector3 p = _round[i], d = _round[(i + 1) % kLine] - _round[(i + kLine - 1) % kLine], see = (eye - p).normalized, w = Vector3.Cross(d, see); w = w.sqrMagnitude > 1e-14f ? w.normalized * 0.00055f : Vector3.zero; p += see * 0.0006f; _lv[2 * i] = p - w; _lv[2 * i + 1] = p + w; _lc[2 * i] = _lc[2 * i + 1] = c; }
        // the place itself: a small diamond
        Vector3 at = _plan.at, s = (eye - at).normalized, x = Vector3.Cross(s, Mathf.Abs(s.y) < 0.9f ? Vector3.up : Vector3.right).normalized * 0.0013f, y = Vector3.Cross(s, x); at += s * 0.0008f; _lv[2 * n] = at - x; _lv[2 * n + 1] = at + y; _lv[2 * n + 2] = at + x; _lv[2 * n + 3] = at - y; for (int i = 0; i < 4; i++) _lc[2 * n + i] = c;
        if (_lt[round ? 1 : 0] == null) { var t = new int[6 * n + 6]; for (int i = 0; i < n; i++) { int a = 2 * i, b = 2 * ((i + 1) % kLine); t[6 * i] = a; t[6 * i + 1] = a + 1; t[6 * i + 2] = b; t[6 * i + 3] = b; t[6 * i + 4] = a + 1; t[6 * i + 5] = b + 1; } int e = 6 * n, v = 2 * n; t[e] = v; t[e + 1] = v + 1; t[e + 2] = v + 2; t[e + 3] = v; t[e + 4] = v + 2; t[e + 5] = v + 3; _lt[round ? 1 : 0] = t; }
        _line.SetVertices(_lv, 0, 2 * n + 4); _line.SetColors(_lc, 0, 2 * n + 4); _line.SetTriangles(_lt[round ? 1 : 0], 0, false); _line.bounds = new Bounds(_centre, Vector3.one * 0.5f);
    }
    readonly int[][] _lt = new int[2][];

    // ---- the blow ------------------------------------------------------------------------------------------------------------------------
    void Strike()
    {
        var M = Pose(); _hitAt = Time.time; _hitPoint = _plan.at; _hitWay = -M.MultiplyVector(Normal(_plan.at)); _seed++; _stale = true; if (_plan.told != StoneTold.Flake && _plan.told != StoneTold.Crumbles) return;
        _job = new StoneJob { piece = _piece, strike = true, plan = _plan, seed = _seed }.Start();       // it is ready before the hammer lands
    }
    Vector3 Normal(Vector3 at) => StoneFast.Look(_piece.field, at, out var l) ? l.platform : Vector3.up;

    // True: the work is over.
    bool Finish(StoneJob j)
    {
        if (j.fault != null) { Debug.LogException(j.fault); _hands.Say("it does not work on this stone"); if (_piece.field == null) _piece.worked = _struck = false; Leave(null, null); return true; }
        if (j.skin == null) { var it = _item; bool held = !_fromGround && _hands.bag.InHand == it; Chip(Pose(), _piece.kind, _centre, Vector3.up, 20); Free(); if (held) _hands.bag.Release(); if (held || _fromGround) ItemWorld.Discard(it); _hands.Say("it falls to bits"); return true; }
        if (_fit) { _fit = false; _fitSkin = j.skin; _fitMade = StoneMeshes.Make(j.skin); return false; } _rest = true;
        if (_mesh == null) _mesh = new Mesh { name = "Stone in work" }; StoneMeshes.Upload(j.skin, _mesh); _centre = Vector3.Lerp(_centre, j.skin.centre, j.strike ? 0.5f : 1f); _piece.shape = j.skin.shape; _stale = _fresh = true; _planned = false; var s = j.skin.shape;
        _state = !_piece.worked ? $"{s.name}  {s.mass * 1000f:0} g" : s.edge >= 0.01f ? $"{s.name}  {s.mass * 1000f:0} g   edge {s.edge * 100f:0.#} cm, sharpness {s.sharp * 100f:0} %" : $"{s.name}  {s.mass * 1000f:0} g"; if (!j.strike) return false;
        _struck = true; var M = Pose(); bool good = Worth(j); _drop = j; _dropAt = M; Knap.Wear(StonePiece.Of(_hammer), 4f, 1f); Chip(M, _piece.kind, j.plan.at, j.plan.crack.pit != 0 ? Vector3.up : j.plan.crack.o, j.plan.crack.pit != 0 ? 10 : good ? 5 : 8); return false;
    }
    bool Worth(StoneJob j) => j.flakeSkin != null && j.flakeSkin.shape.mass >= leastFlake && j.flakeSkin.shape.length >= 0.022f;       // smaller ones are only splinters
    // The flake as a thing of its own, at the place it broke off. Shared out: its meshes one frame after the stone, its body when the collider is cooked.
    void Drop()
    {
        if (_drop == null) return; var j = _drop; if (!Worth(j)) { _drop = null; return; } if (_dropMade == null) { _dropMade = StoneMeshes.Make(j.flakeSkin); _rest = true; return; } if (!_dropMade.Ready) return;
        _rest = true; _drop = null; var it = new Item { kind = ItemKind.Stone, seed = j.seed }; StoneMeshes.Dress(it, j.flake, j.flakeSkin, _dropMade); _dropMade = null; var M = _dropAt;
        Quaternion q = M.rotation; var b = _world.Spawn(it, M.MultiplyPoint3x4(j.flake.middle), q * j.flake.turn); if (!b.rb.isKinematic) { b.rb.linearVelocity = q * j.plan.crack.o * 0.5f + q * j.plan.crack.a * 0.4f; b.rb.angularVelocity = q * j.plan.crack.w * 5f; b.rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; } if (_body == null) _body = GetComponentInParent<CharacterController>(); if (_body != null && b.TryGetComponent<Collider>(out var c)) Physics.IgnoreCollision(c, _body);      // it starts close before the chest
        _hands.Say($"{it.name}, {j.flake.shape.length * 100f:0.#} cm");
    }

    // ---- a stone swung against a stone ------------------------------------------------------------------------------------------------------
    void OnHit(ItemHit h)
    {
        var own = StonePiece.Of(h.item); float hard = h.collider == null || h.other != null && h.other.Burns ? 0.05f : h.other != null ? 1f : 0.3f;       // wood, stone, ground
        if (own != null && own.worked) { float was = own.Sharpness; Knap.Wear(own, h.energy, hard); if (was > 0.12f && own.Sharpness <= 0.12f) _hands.Say("its edge is gone: strike a new one"); }
        var other = StonePiece.Of(h.other); if (own == null || other == null || h.body == null || _swing != null || _drop != null || _item != null) return;
        bool fits = Knap.Fits(h.other); if (!fits || h.energy < swingBreaks) { if (h.energy < 0.8f) return; Chip(Matrix4x4.TRS(h.point, Quaternion.identity, Vector3.one), other.kind, Vector3.zero, h.normal, 5); _hands.Say(fits ? "too soft a blow: swing harder" : "too big to break like this"); return; }
        var t = h.body.transform; Vector3 Local(Vector3 d) => other.turn * (Inverse(t.rotation) * d); Vector3 way = -Local(h.normal).normalized; _swingBody = h.body; _swingItem = h.other;
        _swing = new StoneJob { piece = other, grid = other.field == null ? StoneMeshes.Grid(other) : null, plans = true, fit = true, from = other.middle + Local(h.point - t.position) - way * 0.03f, way = way, force = Knap.Force(h.mass, own.kind) * Mathf.Clamp(Mathf.Sqrt(h.energy / 12f), 0.3f, 1.5f), seed = ++_seed }.Start();
    }
    void Swung()
    {
        if (_swing == null || !_swing.Done) return; var j = _swing; var b = _swingBody; var p = j.piece; void Over() { _swing = null; _swingBody = null; _swingMade = null; } if (j.fault != null) { Over(); Debug.LogException(j.fault); return; } if (!p.worked) p.field = null; if (j.skin == null) { Over(); return; }
        if (_swingMade == null) { _swingMade = StoneMeshes.Make(j.skin); _rest = true; return; } if (!_swingMade.Ready) return; var m = _swingMade; Over(); _rest = true;
        if (b == null) { if (_swingItem.mesh != null) StoneMeshes.Dress(_swingItem, p, j.skin, m); else m.Drop(); return; }       // it was picked up meanwhile
        Vector3 at = b.transform.position; Quaternion q = b.transform.rotation * Inverse(p.turn); Vector3 zero = at - q * p.middle; var M = Matrix4x4.TRS(zero, q, Vector3.one); var it = _world.Lift(b); StoneMeshes.Dress(it, p, j.skin, m); _world.Spawn(it, zero + q * p.middle, q * p.turn); bool flake = j.told == StoneTold.Flake && Worth(j); if (flake) { _drop = j; _dropAt = M; }
        Chip(M, p.kind, j.plan.at, j.plan.crack.pit != 0 ? -j.way : j.plan.crack.o, 10); if (!flake) _hands.Say(Why(j.told, p.kind));
    }
    static string Why(StoneTold t, RockKind k) => t == StoneTold.TooBlunt ? "too blunt there: hit it near a flatter edge" : t == StoneTold.TooDeep ? "too deep: hit it nearer to the edge" : t == StoneTold.Crumbles ? k.displayName.ToLowerInvariant() + " only crumbles" : t == StoneTold.Full ? "nothing more to be had from it" : t == StoneTold.Flake ? "only a splinter came off" : "no edge near: hit it at its rim";

    // ---- a first use of an edge ----------------------------------------------------------------------------------------------------------------
    static bool CanShave(Item hand, ItemBody b) { var p = StonePiece.Of(hand); return p != null && p.Sharpness > 0.25f && p.EdgeLength > 0.015f && b != null && b.item.kind == ItemKind.Stick && !b.inFire && b.item.along == null && b.item.state.heat < 60f; }
    void Shave(Item hand, ItemBody b)
    {
        if (Time.time < _shaveAt) return; _shaveAt = Time.time + 0.5f; var s = b.item; if (s.state.water > 0.3f) { _hands.Say("too green, it will not burn"); return; } if (s.Left < 0.4f) { _hands.Say("nothing left to shave"); return; }
        float wood = Mathf.Min(0.03f, 0.12f * s.woodAtFirst); s.state.wood -= wood; b.Slim(true); var t = Item.DryGrass(s.state.water, s.seed + (uint)Time.frameCount); t.name = "wood shavings"; t.woodAtFirst = t.state.wood = Mathf.Max(wood, 0.02f); t.tint = new Color(1f, 0.86f, 0.66f); Knap.Wear(StonePiece.Of(hand), 3f, 0.05f);
        if (_hands.bag.Take(t) != null) _world.Spawn(t, b.transform.position + Vector3.up * (s.radius + 0.05f), Quaternion.identity); _hands.Say("wood shavings: they catch a spark", 1.5f);
    }

    // ---- looks --------------------------------------------------------------------------------------------------------------------------------
    void Draw()
    {
        if (_item == null) return; var M = Pose(); ItemBody.Fill(_block, _item, 0f, 0f); bool ready = _mesh != null && _mesh.vertexCount > 0 && _piece.field != null && !(_job != null && !_struck && _hitAt < 0f); var rp = new RenderParams(_piece.kind.Material) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
        if (ready) Graphics.RenderMesh(rp, _mesh, 0, M); else Graphics.RenderMesh(rp, _item.mesh, 0, M * Matrix4x4.TRS(_piece.middle, _piece.turn, Vector3.one));
        // the hammer waits above the place and comes down on it
        float t = _hitAt < 0f ? 0f : (Time.time - _hitAt) / kSwing, near = t <= 0f ? 0f : t < 1f ? t * t : Mathf.Clamp01(2f - t); Vector3 rest = transform.TransformPoint(0.13f + 0.5f * _item.radius, 0.05f, _far + 0.03f), up = transform.up, hit = M.MultiplyPoint3x4(_hitPoint) - _hitWay * (_hammer.radius * 0.8f); Vector3 at = Vector3.Lerp(rest, hit, near); ItemBody.Fill(_block, _hammer, 0f, 0f); var hk = StonePiece.Of(_hammer).kind;
        Graphics.RenderMesh(new RenderParams(hk.Material) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, _hammer.mesh, 0, Matrix4x4.TRS(at, transform.rotation * Quaternion.Euler(20f, 40f, 35f * (1f - near)), Vector3.one));
        if (_job != null || !_planned || _hitAt >= 0f || _line == null || _line.vertexCount == 0) return; if (_lineMaterial == null) { var s = Shader.Find("MarchingCubes/StoneLine"); if (s == null) return; _lineMaterial = new Material(s) { hideFlags = HideFlags.HideAndDontSave }; }
        Graphics.RenderMesh(new RenderParams(_lineMaterial) { shadowCastingMode = ShadowCastingMode.Off }, _line, 0, M);
    }

    struct Bit { public Vector3 at, v, axis; public float angle, spin, size, left, floor; public RockKind kind; } readonly Bit[] _bits = new Bit[36]; int _next; Mesh _chip; static readonly RaycastHit[] s_hits = new RaycastHit[8];
    void Chip(Matrix4x4 M, RockKind kind, Vector3 at, Vector3 way, int n)
    {
        Vector3 p = M.MultiplyPoint3x4(at), d = M.MultiplyVector(way); float floor = p.y - 1.6f; int c = Physics.RaycastNonAlloc(p, Vector3.down, s_hits, 4f, ~0, QueryTriggerInteraction.Ignore); float best = 1e9f; for (int i = 0; i < c; i++) if (!(s_hits[i].collider is CharacterController) && s_hits[i].distance < best) { best = s_hits[i].distance; floor = s_hits[i].point.y; }
        for (int i = 0; i < n; i++) _bits[_next = (_next + 1) % _bits.Length] = new Bit { at = p, v = d * UnityEngine.Random.Range(0.4f, 1.8f) + UnityEngine.Random.insideUnitSphere * 0.9f + Vector3.up * 0.4f, axis = UnityEngine.Random.onUnitSphere, spin = UnityEngine.Random.Range(300f, 1400f), size = UnityEngine.Random.Range(0.0012f, 0.0045f), left = UnityEngine.Random.Range(4f, 7f), floor = floor, kind = kind };
    }
    void Chips()
    {
        float dt = Time.deltaTime; bool set = false; if (_chip == null) _chip = ChipMesh();
        for (int i = 0; i < _bits.Length; i++)
        {
            ref Bit b = ref _bits[i]; if (b.left <= 0f) continue; b.left -= dt; if (b.at.y > b.floor + 0.3f * b.size) { b.v += Vector3.down * (9.8f * dt); b.at += b.v * dt; b.angle += b.spin * dt; if (b.at.y <= b.floor + 0.3f * b.size) b.at.y = b.floor + 0.3f * b.size; }
            if (!set) { set = true; _block.Clear(); _block.SetVector("_ItemState", new Vector4(0f, 15f, 0f, 0f)); _block.SetColor("_ItemTint", Color.white); }
            Graphics.RenderMesh(new RenderParams(b.kind.Material) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, _chip, 0, Matrix4x4.TRS(b.at, Quaternion.AngleAxis(b.angle, b.axis), Vector3.one * (b.size * Mathf.Clamp01(2f * b.left))));
        }
    }
    static Mesh ChipMesh()
    {
        var p = new[] { new Vector3(1f, 0f, 0.1f), new Vector3(-0.5f, 0.05f, 0.8f), new Vector3(-0.7f, 0f, -0.7f), new Vector3(0f, 0.35f, 0f), new Vector3(0.1f, -0.15f, 0f) }; int[] t = { 0, 3, 1, 1, 3, 2, 2, 3, 0, 1, 4, 0, 2, 4, 1, 0, 4, 2 }; var v = new Vector3[18]; var n = new Vector3[18]; var c = new Color32[18]; var u = new Vector4[18]; var f = new int[18];
        for (int i = 0; i < 18; i += 3) { Vector3 a = p[t[i]], b = p[t[i + 1]], d = p[t[i + 2]], m = Vector3.Cross(b - a, d - a).normalized; if (Vector3.Dot(m, a + b + d) < 0f) { var s = b; b = d; d = s; m = -m; } v[i] = a; v[i + 1] = b; v[i + 2] = d; for (int k = 0; k < 3; k++) { n[i + k] = m; c[i + k] = new Color32(255, 255, 0, 255); u[i + k] = new Vector4(0.01f * v[i + k].x, 0.01f * v[i + k].y, 0.01f * v[i + k].z, 0.01f); f[i + k] = i + k; } }
        var mesh = new Mesh { name = "Stone chip" }; mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetColors(c); mesh.SetUVs(1, u); mesh.SetTriangles(f, 0); mesh.RecalculateBounds(); return mesh;
    }

    GUIStyle _style; static readonly GUIContent s_text = new GUIContent();
    void Text(float y, string s, float a) { if (string.IsNullOrEmpty(s)) return; s_text.text = s; var r = new Rect(0.5f * Screen.width - 400f, y, 800f, 22f); GUI.color = new Color(0f, 0f, 0f, 0.7f * a); GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), s_text, _style); GUI.color = new Color(1f, 1f, 1f, a); GUI.Label(r, s_text, _style); GUI.color = Color.white; }
    void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return; _style ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 }; if (_item == null) { Text(0.5f * Screen.height + 62f, _hint, 0.6f); return; }
        float y = 0.86f * Screen.height; Text(y, _job != null && _hitAt < 0f && !_struck ? "" : _say, 0.95f); Text(y + 22f, _state, 0.9f); Text(y + 44f, (_plan.lean > 0.5f && _planned ? "slanting blow: long and flat   " : "") + "click strike   mouse aim   right button turn   wheel roll   " + flip + " other side   " + work + " done", 0.6f);
    }
}
