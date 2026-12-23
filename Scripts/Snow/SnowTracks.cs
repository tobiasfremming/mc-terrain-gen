using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// What feet leave prints in: SnowField, SandSystem. under: the middle of the underside, along: half its length and which way it points; leave and rim: of the snow only;
// stands: it is known to touch the ground.
public interface ISoftGround
{
    bool Press(Vector3 under, float radius, Vector2 along, float leave, float rim, SnowShape shape = SnowShape.Round, int side = 1, int toes = 0, bool stands = false);
}

// Who walks in the snow, or the sand: whoever tramples grass (GrassBender: the player, rolling balls), creatures (planted feet, low bellies), rigid bodies. Everything is
// pressed where it stands, so nothing here has to know how high the snow is: what is above it leaves no mark. Main thread, no garbage.
sealed class SnowTracks
{
    struct Walker { public GrassBender who; public CharacterController body; public Vector3 last, print; public float walked, speed; public int side, seen; public bool ball, stood; }

    const float kReach = 60f, kReachCreatures = 150f, kWide = 0.11f, kFoot = 0.058f, kFootLong = 0.098f, kJump = 4f;     // m. Beyond the window: only remembered
    static readonly Vector2 s_out = new Vector2(Mathf.Cos(8f * Mathf.Deg2Rad), Mathf.Sin(8f * Mathf.Deg2Rad));        // feet point outwards
    readonly Walker[] _walkers = new Walker[16];
    readonly Vector3[] _last = new Vector3[1024];        // where a leg, a belly, a body last pressed, by a hash: two on one place only press more often
    readonly Collider[] _hits = new Collider[256];
    readonly List<Rigidbody> _bodies = new List<Rigidbody>(64);
    readonly List<Collider> _bodyColliders = new List<Collider>(64);
    CharacterController _player;
    Camera _of;
    float _lookIn;
    readonly bool _sand;

    public SnowTracks(bool sand) => _sand = sand;

    public void Tick(ISoftGround f, float leave, float rim, Vector3 viewer, float depth, float dt)
    {
        Walkers(f, rim, viewer, depth, leave, dt);
        Creatures(f, rim, viewer, depth, leave);
        Bodies(f, rim, viewer, leave, dt);
    }

    static bool Near(Vector3 p, Vector3 viewer, float reach = kReach) => Mathf.Abs(p.x - viewer.x) < reach && Mathf.Abs(p.z - viewer.z) < reach;

    // Moved more than this since its last mark?
    bool Moved(int key, Vector3 p, float by, out Vector3 last)
    {
        ref var l = ref _last[(uint)key * 2654435769u >> 22]; last = l;
        if ((l - p).sqrMagnitude < by * by) return false;
        l = p; return true;
    }

    // ---- the player and other walkers ----------------------------------------------------------------------------------

    void Walkers(ISoftGround f, float rim, Vector3 viewer, float depth, float leave, float dt)
    {
        var all = GrassBender.Active; bool walks = false;
        for (int i = 0; i < all.Count; i++)
        {
            var b = all[i];
            if (b == null || !b.isActiveAndEnabled || !Near(b.transform.position, viewer)) continue;
            int k = Find(b, null, b.Foot);
            if (k < 0) continue;
            if (_walkers[k].ball) Ball(f, rim, ref _walkers[k], b, leave); else { walks = true; Walk(f, rim, ref _walkers[k], b.Foot, depth, leave, dt); }
        }
        if (walks) return;
        // no grass in this scene: the character the camera sits on
        var cam = Camera.main;
        if (cam != _of) { _of = cam; _player = cam != null ? cam.GetComponentInParent<CharacterController>() : null; }
        if (_player == null) return;
        var foot = _player.transform.TransformPoint(_player.center) - Vector3.up * (0.5f * _player.height + _player.skinWidth);
        int p = Find(null, _player, foot);
        if (p >= 0) Walk(f, rim, ref _walkers[p], foot, depth, leave, dt);
    }

    int Find(GrassBender b, CharacterController c, Vector3 foot)
    {
        int free = 0, now = Time.frameCount;
        for (int i = 0; i < _walkers.Length; i++)
        {
            if (_walkers[i].seen > 0 && ReferenceEquals(_walkers[i].who, b) && ReferenceEquals(_walkers[i].body, c)) { _walkers[i].seen = now; return i; }
            if (_walkers[i].seen < _walkers[free].seen) free = i;
        }
        if (_walkers[free].seen >= now - 1 && _walkers[free].seen > 0) return -1;
        // a camera or a character walks; a thing with a mesh of its own and no legs rolls
        bool ball = b != null && b.TryGetComponent<MeshRenderer>(out _) && !b.TryGetComponent<CharacterController>(out _);
        _walkers[free] = new Walker { who = b, body = c, last = foot, print = foot, side = 1, seen = Mathf.Max(1, now), ball = ball };
        return free;
    }

    void Walk(ISoftGround f, float rim, ref Walker w, Vector3 foot, float depth, float leave, float dt)
    {
        var step = new Vector2(foot.x - w.last.x, foot.z - w.last.z); float way = step.magnitude; w.last = foot;
        if (way > kJump) { w.print = foot; w.walked = 0f; w.stood = false; return; }
        w.walked += way; w.speed = Mathf.Lerp(w.speed, dt > 0f ? way / dt : 0f, 1f - Mathf.Exp(-10f * dt));
        var ahead = new Vector2(foot.x - w.print.x, foot.z - w.print.z);
        if (w.walked >= Mathf.Clamp(0.42f + 0.08f * w.speed, 0.55f, 1.2f) && ahead.sqrMagnitude > 1e-4f)
        {
            ahead.Normalize(); w.walked = 0f; w.print = foot; w.stood = false; w.side = -w.side;
            // in deep snow the foot drags on its way in
            if (depth > 0.08f)
            {
                float drag = Mathf.Lerp(0.12f, 0.22f, (depth - 0.08f) / 0.15f), back = 0.13f + drag;
                f.Press(foot + new Vector3(w.side * kWide * ahead.y - back * ahead.x, 0f, -w.side * kWide * ahead.x - back * ahead.y), 0.055f, drag * ahead, Mathf.Max(leave, 0.5f), 0f, SnowShape.Drag);
            }
            Sole(f, rim, foot, ahead, w.side, leave);
        }
        else if (!w.stood && w.speed < 0.15f && w.walked > 0.2f && ahead.sqrMagnitude > 1e-4f)
        {
            // comes to a halt: both feet
            ahead.Normalize(); w.stood = true; w.walked = 0f; w.print = foot;
            Sole(f, rim, foot, ahead, 1, leave); Sole(f, rim, foot, ahead, -1, leave);
        }
    }

    static void Sole(ISoftGround f, float rim, Vector3 foot, Vector2 ahead, int side, float leave) =>
        f.Press(foot + new Vector3(side * kWide * ahead.y, -0.04f, -side * kWide * ahead.x), kFoot,
            kFootLong * new Vector2(ahead.x * s_out.x + side * ahead.y * s_out.y, ahead.y * s_out.x - side * ahead.x * s_out.y), leave, rim, SnowShape.Boot, side);

    void Ball(ISoftGround f, float rim, ref Walker w, GrassBender b, float leave)
    {
        Vector3 foot = b.Foot, d = foot - w.print; float r = Mathf.Max(0.05f, 0.7f * b.footOffset);
        if (d.sqrMagnitude < 0.09f * r * r) return;
        if (d.sqrMagnitude > kJump * kJump) { w.print = foot; return; }
        if (f.Press(foot - 0.5f * d, r, new Vector2(0.5f * d.x, 0.5f * d.z), leave, rim)) w.print = foot;
    }

    // ---- creatures -----------------------------------------------------------------------------------------------------

    void Creatures(ISoftGround f, float rim, Vector3 viewer, float depth, float leave)
    {
        var world = CreatureWorld.Instance;
        if (world == null) return;
        var sims = world.Sims;
        for (int i = 0; i < sims.Count; i++)
        {
            var c = sims[i];
            if (c == null || c.Mode != FlightMode.Ground || !Near(c.Joints[0], viewer, kReachCreatures)) continue;
            int key = RuntimeHelpers.GetHashCode(c) * 97; var sp = c.Species; float size = c.SizeScale;
            var way = c.Travel; var ahead = 0.002f * new Vector2(way.x, way.z).normalized;       // a paw is round: only which way it points
            for (int l = 0; l < c.Legs.Length && l < sp.legs.Length; l++)
            {
                ref var leg = ref c.Legs[l];
                if (leg.stepping || leg.footNormal.y < 0.5f) continue;
                float r = Mathf.Max(1.6f * sp.legs[l].lowerRadius, 0.35f * sp.legs[l].footLength) * size;
                if (r > 0.012f && Moved(key + l, leg.foot, 0.4f * r, out _)) f.Press(leg.foot, r, ahead, leave, rim, sp.legs[l].toeCount > 0 ? SnowShape.Paw : SnowShape.Round, sp.legs[l].side, sp.legs[l].toeCount, true);
            }
            if (_sand) { Trails(f, c, sp, size, key + 48, depth); continue; }
            // a low belly ploughs
            for (int j = 0; j + 1 < c.Joints.Length && j < sp.joints.Length; j++)
            {
                float low = (sp.joints[j].clearance - sp.joints[j].halfHeight) * size, r = 0.8f * sp.joints[j].halfWidth * size;
                if (low > 1.5f * depth || r < 0.03f || c.Up[j].y < 0.6f) continue;
                Vector3 p = c.Joints[j], to = 0.5f * (c.Joints[j + 1] - p);
                if (Moved(key + 48 + j, p, 0.6f * r, out _)) f.Press(p + 0.5f * to - Vector3.up * (sp.joints[j].halfHeight * size), r, 0.5f * new Vector2(to.x, to.z), Mathf.Max(leave, 0.1f), 0.5f * rim);
            }
        }
    }

    // In sand what hangs low leaves one trail, however many joints come by: the broadest that is down, and the last one, the tail. Each stretch is as long as the way since the
    // last one and they overlap by half, so along is that way.
    void Trails(ISoftGround f, CreatureSim c, CreatureSpecies sp, float size, int key, float depth)
    {
        int belly = -1, tail = -1; float broad = 0f;
        for (int j = 0; j < c.Joints.Length && j < sp.joints.Length; j++)
        {
            if ((sp.joints[j].clearance - sp.joints[j].halfHeight) * size > depth || c.Up[j].y < 0.6f) continue;
            tail = j; if (sp.joints[j].halfWidth > broad) { broad = sp.joints[j].halfWidth; belly = j; }
        }
        if (belly >= 0) Trail(f, c, sp, size, key, belly); if (tail > belly && sp.joints[tail].halfWidth < 0.6f * broad) Trail(f, c, sp, size, key + 1, tail);
    }
    void Trail(ISoftGround f, CreatureSim c, CreatureSpecies sp, float size, int key, int j)
    {
        float r = Mathf.Max(0.8f * sp.joints[j].halfWidth * size, 0.02f); var p = c.Joints[j] - Vector3.up * (sp.joints[j].halfHeight * size);
        if (!Moved(key, p, Mathf.Clamp(0.4f * r, 0.035f, 0.12f), out var last)) return;
        var way = new Vector2(p.x - last.x, p.z - last.z); if (way.sqrMagnitude < 0.36f) f.Press(p, r, way, 0f, 0f, SnowShape.Drag, 1, 0, true);
    }

    // ---- rigid bodies --------------------------------------------------------------------------------------------------

    void Bodies(ISoftGround f, float rim, Vector3 viewer, float leave, float dt)
    {
        _lookIn -= dt;
        if (_lookIn <= 0f)
        {
            _lookIn = 0.25f; _bodies.Clear(); _bodyColliders.Clear();
            int n = Physics.OverlapSphereNonAlloc(viewer, 25f, _hits, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i]; _hits[i] = null; var r = c.attachedRigidbody;
                if (r == null || r.isKinematic || _bodies.Count >= 64 || _bodies.Contains(r) || r.TryGetComponent<CharacterController>(out _)) continue;
                _bodies.Add(r); _bodyColliders.Add(c);
            }
        }
        for (int i = 0; i < _bodies.Count; i++)
        {
            if (_bodies[i] == null || _bodyColliders[i] == null || _bodies[i].IsSleeping()) continue;
            var b = _bodyColliders[i].bounds; float r = 0.7f * Mathf.Min(b.extents.x, b.extents.z);
            var p = new Vector3(b.center.x, b.min.y, b.center.z);
            if (r < 0.02f || !Moved(RuntimeHelpers.GetHashCode(_bodies[i]) * 31 + 7, p, Mathf.Max(0.02f, 0.3f * r), out var last)) continue;
            var d = p - last; if (d.sqrMagnitude > 4f) d = Vector3.zero;
            f.Press(p - 0.5f * d, r, new Vector2(0.5f * d.x, 0.5f * d.z), leave, rim);
        }
    }
}
