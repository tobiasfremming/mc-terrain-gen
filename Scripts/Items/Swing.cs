using System;
using UnityEngine;

// The held thing on the end of an arm: it follows the mouse with weight. Plain sums in the space of the eye (x right, y up, z ahead), no Unity calls: tested offline.
// Two angles, yaw and pitch of the thing seen from the shoulder, each a spring with a limit to its force: light things are where the mouse wants them at once,
// heavy ones come late and swing wide.
public sealed class Swing
{
    public float yaw = -12f, pitch = 64f, yawSpeed, pitchSpeed;     // deg, deg/s
    public float ready;                                             // 0 carried .. 1 held out in front
    public bool on;                                                 // the button is held
    public float pull;                                              // m the hand is drawn back: a wall, a drawn blow
    public float grip = 0.12f;                                      // m from the held end to the hand
    public bool flip;                                               // held by the thin end (the thick one is hot)
    public float toward; Vector3 _goal;                             // 0..1: the hand brings a bottle's cloth to this place (Toward)
    float _toYaw, _toPitch;                                         // where the mouse has moved it to, from the ready pose

    public const float MouseTurns = 4.5f;                           // deg for one step of the mouse axis (the view turns 2 to 2.5)
    const float kArm = 0.27f, kStiff = 320f, kForce = 90f;          // kg m2 of the arm itself, N m a rad, N m

    // A press of the button is a click until this says so. It asks for a real movement or a longer hold, so that a click with an unquiet hand stays a click.
    public static bool Begins(float held, float travel) => held > 0.12f && travel > 1.2f || held > 0.35f || travel > 3f;

    public void Take(Item it) { yawSpeed = pitchSpeed = ready = pull = toward = _toYaw = _toPitch = 0f; on = false; Rest(it, 0f, out yaw, out pitch); grip = Grip(it); }
    static float Grip(Item it) => !it.Lies ? 0f : Mathf.Min(0.12f, 0.2f * it.length);
    static bool Big(Item it) => !Bag.ForBag(it);
    static void Rest(Item it, float ready, out float yaw, out float pitch) { bool big = Big(it); yaw = Mathf.Lerp(big ? 84f : -12f, big ? 8f : -4f, ready); pitch = Mathf.Lerp(big ? 5f : it.Lies ? 64f : 10f, big ? 4f : it.Lies ? 24f : 8f, ready); }
    // From the hand to the middle of the thing, m.
    float Middle(Item it) => it.Lies ? Mathf.Lerp(Big(it) ? 0f : 0.5f * it.length - grip, 0.5f * it.length - (Big(it) ? 0.25f * it.length : grip), ready) : it.radius * 0.6f;

    // kg m2 about the shoulder.
    public float Inertia(Item it) { float r = 0.5f + Middle(it); return kArm + it.Mass * (r * r + (it.Lies ? it.length * it.length / 12f : 0f)); }
    // The mass a blow carries this far from the shoulder, kg.
    public float Carries(Item it, float far) => Inertia(it) / Mathf.Max(far * far, 0.09f);
    public float Speed => Mathf.Sqrt(yawSpeed * yawSpeed + pitchSpeed * pitchSpeed) * Mathf.Deg2Rad;      // rad/s
    public bool Calm(Item it) { Rest(it, 0f, out float y, out float p); return !on && ready < 0.05f && Mathf.Abs(y - yaw) + Mathf.Abs(p - pitch) < 6f && Speed < 0.3f; }

    // mouse: steps of the axes since the last frame.
    public void Aim(Vector2 mouse) { if (!on) { _toYaw = _toPitch = 0f; return; } _toYaw = Mathf.Clamp(_toYaw + mouse.x * MouseTurns, -95f, 95f); _toPitch = Mathf.Clamp(_toPitch + mouse.y * MouseTurns, -75f, 70f); }

    public void Step(Item it, float dt)
    {
        ready = Mathf.MoveTowards(ready, on ? 1f : 0f, dt / (on ? 0.12f : 0.3f)); Rest(it, ready, out float y, out float p); y += _toYaw; p += _toPitch;
        float I = Inertia(it), damp = 2f * Mathf.Lerp(0.85f, 0.42f, Mathf.InverseLerp(0.4f, 6f, I)) * Mathf.Sqrt(kStiff * I); int n = Mathf.Max(1, Mathf.CeilToInt(dt * 400f)); float h = dt / n;
        for (int i = 0; i < n; i++) { One(ref yaw, ref yawSpeed, y); One(ref pitch, ref pitchSpeed, p); }
        pitch = Mathf.Clamp(pitch, -88f, 100f);
        void One(ref float at, ref float speed, float to) { const float D = Mathf.Deg2Rad; float f = Mathf.Clamp(kStiff * (to - at) * D - damp * speed * D, -kForce, kForce); speed += f / I / D * h; at += speed * h; }
    }
    // It met something: back to where it was free, and a share of the speed is left (below 0: it springs back).
    public void Back(float toYaw, float toPitch, float left) { yaw = toYaw; pitch = toPitch; yawSpeed *= left; pitchSpeed *= left; }

    // The cloth of a bottle goes to a flame and stays there while `go`; else back. goal: where the cloth should be.
    public const float Far = 1.8f;                                  // m from the shoulder of one who stands upright to the hand, at most: the arm, and leaning in
    static readonly Vector3 kShoulder = new Vector3(0.22f, -0.27f, 0.02f);
    public void Toward(bool go, Vector3 goal, float dt) { if (go) _goal = toward <= 0f ? goal : Vector3.Lerp(_goal, goal, 1f - Mathf.Exp(-12f * dt)); toward = Mathf.MoveTowards(toward, go ? 1f : 0f, 3f * dt); }
    // Where the cloth is while the hand is not on its way to a flame; and does the arm reach that far?
    public Vector3 Cloth(Item it, float lean) { float t = toward; toward = 0f; Pose(it, lean, out _, out var at, out var q); toward = t; return at + q * Bottle.Cloth; }
    public bool Reaches(Item it, float lean, Vector3 goal) { float t = toward; toward = 0f; Pose(it, lean, out var hand, out var at, out var q); toward = t; return (hand + goal - at - q * Bottle.Cloth - kShoulder).magnitude < Far + 0.05f; }

    static Vector3 Way(float yaw, float pitch) { float y = yaw * Mathf.Deg2Rad, p = pitch * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(y) * Mathf.Cos(p), Mathf.Sin(p), Mathf.Cos(y) * Mathf.Cos(p)); }
    // lean: 0..1, how far one looks down: the arm goes down and out, so that a stick reaches a fire on the ground.
    public void Pose(Item it, float lean, out Vector3 hand, out Vector3 at, out Quaternion q)
    {
        bool big = Big(it); Vector3 d = Way(yaw, pitch), arm = Way(yaw * 0.55f * ready, -5f + (pitch * 0.45f - 8f) * ready);
        Vector3 shoulder = big ? it.Lies ? new Vector3(0f, -0.5f, 0.05f) : new Vector3(0f, -0.34f, 0.16f) /* a keg or a crate: its top in the lower part of the picture */ : kShoulder; hand = shoulder + arm * (0.46f + (0.12f + 0.34f * lean) * ready - pull) + new Vector3(0f, -0.16f, 0.06f) * (lean * ready);
        float y = yaw * Mathf.Deg2Rad; var x = new Vector3(Mathf.Cos(y), 0f, -Mathf.Sin(y)); Vector3 up = flip ? -d : d;
        q = it.Lies ? ItemMath.Frame(x, up, Vector3.Cross(x, up)) * ItemMath.Turn(Vector3.up, -it.roll) : ItemMath.Frame(x, Vector3.Cross(d, x), d); at = hand + d * Middle(it);
        if (toward <= 0f) return; Vector3 to = Vector3.ClampMagnitude(hand + _goal - at - q * Bottle.Cloth - shoulder, Far), by = (shoulder + to - hand) * (Mathf.SmoothStep(0f, 1f, toward) * Mathf.Clamp01(1f - pull / 0.42f)); hand += by; at += by;
    }
}

// Something in the hand met something. One for each contact; whoever cares listens: trees, stones on stones, fires, later animals and sounds.
public struct ItemHit
{
    public Item item;               // what was swung
    public float share;             // which part of it: 0 the thick end .. 1 the thin end
    public Vector3 point, normal;   // world; normal: from the thing hit towards the item
    public Vector3 way;             // where the item was going, unit
    public float speed;             // m/s there
    public float mass;              // kg behind the blow at that place, arm counted in
    public float energy;            // J
    public float impulse;           // N s it gives, if the thing stands still afterwards or flies off
    public Collider collider;       // null: a tree (they have none)
    public Item other;              // the other item, when it was one
    public ItemBody body;
    public object source; public int tree, rod;     // the source's own numbers (WoodLink: tree and rod)
}
public static class ItemHits { public static event Action<ItemHit> Happened; public static void Tell(in ItemHit h) { var one = h; Listeners.Each(Happened, l => l(one)); } }

// Things without colliders that a swung item can meet. a-b: the middle of the item now, a at the hand. Many times a frame: no allocation.
public interface ISwingTarget { bool Meets(Vector3 a, Vector3 b, float radius, out ItemHit hit); }
