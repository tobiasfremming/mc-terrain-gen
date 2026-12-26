using System;
using UnityEngine;

// Swimming for a lab that walks with GrassLabController (which stays as it is): while the camera is in water deep enough to
// float, this switches the walk controller off, moves the camera itself, and hands back when the feet reach the ground.
// Swim where you look (WASD), Space or E up, Q down, Shift faster. All motion is in the pure Step function (tests).
// Runs right after the controller (-200), before WindField and the lab.
[DefaultExecutionOrder(-190)]
public class LabSwimmer : MonoBehaviour
{
    public struct State { public Vector3 pos, vel; public bool swimming; }
    public struct Wish { public Vector2 move; public float vertical; public bool fast; public float yaw, pitch; }

    [Serializable]
    public struct Settings
    {
        public float speed, fastSpeed, drag, floatAbove, floorGap, eyeHeight, startDepth, standDepth;
        public static Settings Default => new()
        {
            speed = 2.4f, fastSpeed = 5.5f, drag = 3f,
            floatAbove = 0.12f,      // the eye over the flat surface when floating
            floorGap = 0.35f,        // the eye never nearer the sea floor
            eyeHeight = 1.6f,
            startDepth = 1.45f,      // walking in: swims from here (the eye is then 0.15 m over the water: no drop)
            standDepth = 1.15f,      // swimming in: stands up from here. Lower than startDepth: no flicker at the waterline
        };
    }

    // One step. ground and water give heights over (x, z) (water far under the ground = none); keepOut pushes a point out of
    // rocks; keepIn holds x, z inside the place. swimming false afterwards = standing at walking height. swell: how far the
    // waves lift the surface there (m); one floats on it, but where to stand up goes by the still water: no flicker in the surf.
    public static State Step(State s, Wish w, float dt, Func<float, float, float> ground, Func<float, float, float> water, Func<Vector3, Vector3> keepOut, Func<float, float, Vector2> keepIn, Settings k, Func<float, float, float> swell = null)
    {
        float yr = w.yaw * Mathf.Deg2Rad, pr = w.pitch * Mathf.Deg2Rad;
        var look = new Vector3(Mathf.Sin(yr) * Mathf.Cos(pr), -Mathf.Sin(pr), Mathf.Cos(yr) * Mathf.Cos(pr));
        var right = new Vector3(Mathf.Cos(yr), 0f, -Mathf.Sin(yr));
        Vector2 mv = Vector2.ClampMagnitude(w.move, 1f);
        Vector3 wish = Vector3.ClampMagnitude(look * mv.y + right * mv.x + Vector3.up * Mathf.Clamp(w.vertical, -1f, 1f), 1f);
        bool idle = wish.sqrMagnitude < 0.01f;
        wish *= w.fast ? k.fastSpeed : k.speed;

        Vector3 p = s.pos;
        float level = water(p.x, p.z), depth, lift = swell != null ? swell(p.x, p.z) : 0f;
        // at rest near the surface one floats up to it; deeper one hangs still and can look at things
        if (idle && level + lift - p.y < 0.7f) wish.y = Mathf.Clamp((level + lift + k.floatAbove - p.y) * 2f, 0f, 1.2f);
        s.vel = Vector3.Lerp(s.vel, wish, 1f - Mathf.Exp(-k.drag * dt));
        p += s.vel * dt;
        if (keepOut != null) p = keepOut(p);
        if (keepIn != null) { var q = keepIn(p.x, p.z); p.x = q.x; p.z = q.y; }

        float g = ground(p.x, p.z);
        level = water(p.x, p.z);
        depth = level - g;
        if (depth < k.standDepth)
        {
            // shallow: the feet find the ground, the eye rises to walking height without a jump
            float stand = g + k.eyeHeight, y = Mathf.MoveTowards(p.y, stand, 2.2f * dt);
            p.y = Mathf.Max(y, g + k.floorGap);
            s.vel.y = 0f;
            s.swimming = Mathf.Abs(p.y - stand) > 0.02f;
            if (!s.swimming) p.y = stand;
        }
        else
        {
            float top = level + lift + k.floatAbove;
            if (p.y > top) { p.y = Mathf.Max(top, Mathf.MoveTowards(s.pos.y, top, 2.2f * dt)); s.vel.y = Mathf.Min(s.vel.y, 0f); }
            if (p.y < g + k.floorGap) { p.y = g + k.floorGap; s.vel.y = Mathf.Max(s.vel.y, 0f); }
            s.swimming = true;
        }
        s.pos = p;
        return s;
    }

    // Whether someone walking with the eye at pos should start to swim.
    public static bool ShouldSwim(Vector3 pos, float ground, float water, Settings k) => water - ground >= k.startDepth && pos.y < water + k.startDepth;

    public Settings settings = Settings.Default;
    public Func<bool> Paused;

    GrassLabController _walk;
    Func<float, float, float> _ground, _walkGround, _water, _swell;
    Func<Vector3, Vector3> _keepOut;
    Func<float, float, Vector2> _keepIn;
    State _s;
    float _yaw, _pitch;

    public bool Swimming => _s.swimming;

    // walkGround: the ground the walk controller follows (it may be softer than the floor over rocks).
    public void Init(GrassLabController walk, Func<float, float, float> ground, Func<float, float, float> walkGround, Func<float, float, float> water, Func<Vector3, Vector3> keepOut, Func<float, float, Vector2> keepIn, Func<float, float, float> swell = null)
    {
        _swell = swell; _walk = walk; _ground = ground; _walkGround = walkGround; _water = water; _keepOut = keepOut; _keepIn = keepIn;
        settings.eyeHeight = walk.settings.eyeHeight;
    }

    // Swim from pos, looking along yaw / pitch (the lab's jump keys).
    public void Begin(Vector3 pos, float yaw, float pitch)
    {
        _yaw = yaw; _pitch = Mathf.Clamp(pitch, -89f, 89f);
        _s = new State { pos = pos, swimming = true };
        if (_walk != null) _walk.enabled = false;
        transform.SetPositionAndRotation(pos, Quaternion.Euler(_pitch, _yaw, 0f));
    }

    // Back to the walk controller, wherever the camera is (it is told its place by the caller or by Walk()).
    public void End()
    {
        if (!_s.swimming && (_walk == null || _walk.enabled)) return;
        _s.swimming = false; _s.vel = Vector3.zero;
        if (_walk != null) _walk.enabled = true;
    }

    void OnDisable() { if (_s.swimming) End(); }

    void Update()
    {
        if (_walk == null || (Paused != null && Paused())) return;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        if (!_s.swimming)
        {
            Vector3 p = transform.position;
            Vector2 q = _keepIn(p.x, p.z);
            Vector3 e = transform.eulerAngles;
            float pitch = e.x > 180f ? e.x - 360f : e.x;
            if ((q - new Vector2(p.x, p.z)).sqrMagnitude > 1e-8f)
            {
                p = new Vector3(q.x, _walk.Flying ? p.y : _walkGround(q.x, q.y) + settings.eyeHeight, q.y);
                _walk.Teleport(p, e.y, pitch, _walk.Flying);
            }
            if (!_walk.Flying && ShouldSwim(p, _ground(p.x, p.z), _water(p.x, p.z), settings)) Begin(p, e.y, pitch);
            return;
        }

        Vector3 mouse = Input.mousePosition;
        if (Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked && !GrassLabController.OnPanel(new Vector2(mouse.x, Screen.height - mouse.y))) Cursor.lockState = CursorLockMode.Locked;
        if (Input.GetKeyDown(KeyCode.Escape)) Cursor.lockState = CursorLockMode.None;
        if (Cursor.lockState == CursorLockMode.Locked)
        {
            _yaw += Input.GetAxis("Mouse X") * _walk.lookSensitivity;
            _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * _walk.lookSensitivity, -89f, 89f);
        }
        if (Input.GetKeyDown(KeyCode.F)) { End(); _walk.Teleport(_s.pos, _yaw, _pitch, true); return; }

        var w = new Wish
        {
            move = new Vector2(Axis(KeyCode.D, KeyCode.A), Axis(KeyCode.W, KeyCode.S)),
            vertical = Mathf.Clamp((Input.GetKey(KeyCode.Space) ? 1f : 0f) + Axis(KeyCode.E, KeyCode.Q), -1f, 1f),
            fast = Input.GetKey(KeyCode.LeftShift), yaw = _yaw, pitch = _pitch,
        };
        _s = Step(_s, w, dt, _ground, _water, _keepOut, _keepIn, settings, _swell);
        transform.SetPositionAndRotation(_s.pos, Quaternion.Euler(_pitch, _yaw, 0f));
        if (!_s.swimming)
        {
            _walk.enabled = true;
            _walk.Teleport(new Vector3(_s.pos.x, _walkGround(_s.pos.x, _s.pos.z) + settings.eyeHeight, _s.pos.z), _yaw, _pitch, false);
        }
    }

    static float Axis(KeyCode a, KeyCode b) => (Input.GetKey(a) ? 1f : 0f) - (Input.GetKey(b) ? 1f : 0f);
}
