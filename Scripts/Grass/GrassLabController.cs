using System;
using UnityEngine;

// Walk / fly controller for the GrassLab camera. All motion lives in the pure
// Step function so it can be tested without a scene; the MonoBehaviour only
// gathers input (classic Input API), applies mouse look and writes the camera.
// Runs before WindField (-100) and GrassLab (0) so the cull sees this frame's camera.
[DefaultExecutionOrder(-200)]
public class GrassLabController : MonoBehaviour
{
    [Serializable]
    public struct Settings
    {
        public float walkSpeed, runSpeed, flySpeed, flyFastSpeed, jumpHeight, gravity, eyeHeight;

        public static Settings Default => new Settings
        {
            walkSpeed = 4f, runSpeed = 9f, flySpeed = 10f, flyFastSpeed = 35f,
            jumpHeight = 1.1f, gravity = -20f, eyeHeight = 1.6f,
        };
    }

    public struct State { public Vector3 pos; public Vector3 vel; public bool flying; public bool grounded; }

    public struct Input { public Vector2 move; public float vertical; public bool jump; public bool run; public float yaw; }

    const float kFlyFloor = 0.3f, kLedge = 0.6f;   // m: with walls, a drop higher than this is fallen down

    // One fixed step. move.x strafes right, move.y goes forward, both on the yaw plane.
    // walls: null where the ground is one height at each place. Else (from, to) -> how far the eye gets, in ground with cliffs, roofs and tunnels.
    public static State Step(State s, Input i, float dt, Func<float, float, float> ground, float halfExtent, Settings k, Func<Vector3, Vector3, Vector3> walls = null)
    {
        float yr = i.yaw * Mathf.Deg2Rad;
        var fwd = new Vector3(Mathf.Sin(yr), 0f, Mathf.Cos(yr));
        var right = new Vector3(fwd.z, 0f, -fwd.x);
        Vector2 mv = Vector2.ClampMagnitude(i.move, 1f);
        Vector3 dir = right * mv.x + fwd * mv.y;

        Vector3 p = s.pos;
        if (s.flying)
        {
            float sp = i.run ? k.flyFastSpeed : k.flySpeed;
            s.vel = dir * sp + Vector3.up * (Mathf.Clamp(i.vertical, -1f, 1f) * sp);
            p += s.vel * dt;
            s.grounded = false;
        }
        else
        {
            float sp = i.run ? k.runSpeed : k.walkSpeed;
            float vy = s.vel.y;
            if (s.grounded && i.jump) { vy = Mathf.Sqrt(2f * -k.gravity * k.jumpHeight); s.grounded = false; }
            s.vel = new Vector3(dir.x * sp, vy, dir.z * sp);
            p.x += s.vel.x * dt;
            p.z += s.vel.z * dt;
            if (s.grounded) s.vel.y = 0f;
            else
            {
                // Exact for constant acceleration, so the jump peak does not depend on dt.
                p.y += vy * dt + 0.5f * k.gravity * dt * dt;
                s.vel.y = vy + k.gravity * dt;
            }
        }

        p.x = Mathf.Clamp(p.x, -halfExtent, halfExtent);
        p.z = Mathf.Clamp(p.z, -halfExtent, halfExtent);
        if (walls != null) { Vector3 q = walls(s.pos, p); if (q.y < p.y - 1e-4f && s.vel.y > 0f) s.vel.y = 0f; p = q; }
        float g = ground(p.x, p.z);
        if (s.flying)
        {
            p.y = Mathf.Max(p.y, g + kFlyFloor);
        }
        else
        {
            float floor = g + k.eyeHeight;
            if (walls != null && s.grounded && floor < p.y - kLedge) s.grounded = false;
            if (s.grounded || (p.y <= floor && s.vel.y <= 0f))
            {
                // Glued to the ground while walking, which also follows downhill slopes.
                p.y = floor; s.vel.y = 0f; s.grounded = true;
            }
        }
        s.pos = p;
        return s;
    }

    public Settings settings = Settings.Default;
    public float lookSensitivity = 2f;

    State _s;
    float _yaw, _pitch;
    Func<float, float, float> _ground; Func<Vector3, Vector3, Vector3> _walls;
    float _half;

    public bool Flying => _s.flying;

    // The labs' panels: true for a point (GUI coordinates) that is theirs. A click there is not a wish to look around: it would take the mouse
    // from the slider under it.
    public static event Func<Vector2, bool> PanelAt;
    public static bool OnPanel(Vector2 gui)
    {
        if (PanelAt != null) foreach (Func<Vector2, bool> f in PanelAt.GetInvocationList()) if (f(gui)) return true;
        return false;
    }

    public void Init(Func<float, float, float> ground, float halfExtent, Func<Vector3, Vector3, Vector3> walls = null)
    {
        _ground = ground; _half = halfExtent; _walls = walls;
        var t = transform;
        var e = t.eulerAngles;
        _yaw = e.y; _pitch = e.x > 180f ? e.x - 360f : e.x;
        _s = new State { pos = t.position, flying = false, grounded = false };
    }

    // Puts the rig at pos looking along yaw / pitch (degrees, pitch > 0 looks down), walking or flying (GpuFloraLab's jump
    // keys; flying keeps an overview where it is). Call after Init.
    public void Teleport(Vector3 pos, float yaw, float pitch, bool flying)
    {
        _yaw = yaw;
        _pitch = Mathf.Clamp(pitch, -89f, 89f);
        _s = new State { pos = pos, flying = flying, grounded = false };
        transform.SetPositionAndRotation(pos, Quaternion.Euler(_pitch, _yaw, 0f));
    }

    void Update()
    {
        if (_ground == null) return;

        Vector3 mouse = UnityEngine.Input.mousePosition;
        if (UnityEngine.Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked && !OnPanel(new Vector2(mouse.x, Screen.height - mouse.y)))
            Cursor.lockState = CursorLockMode.Locked;
        if (UnityEngine.Input.GetKeyDown(KeyCode.Escape)) Cursor.lockState = CursorLockMode.None;
        if (UnityEngine.Input.GetKeyDown(KeyCode.F)) { _s.flying = !_s.flying; _s.vel = Vector3.zero; }

        if (Cursor.lockState == CursorLockMode.Locked)
        {
            _yaw += UnityEngine.Input.GetAxis("Mouse X") * lookSensitivity;
            _pitch = Mathf.Clamp(_pitch - UnityEngine.Input.GetAxis("Mouse Y") * lookSensitivity, -89f, 89f);
        }

        var inp = new Input
        {
            move = new Vector2(Axis(KeyCode.D, KeyCode.A), Axis(KeyCode.W, KeyCode.S)),
            vertical = Axis(KeyCode.E, KeyCode.Q),
            jump = UnityEngine.Input.GetKey(KeyCode.Space),
            run = UnityEngine.Input.GetKey(KeyCode.LeftShift),
            yaw = _yaw,
        };
        _s = Step(_s, inp, Mathf.Min(Time.unscaledDeltaTime, 0.1f), _ground, _half, settings, _walls);

        transform.SetPositionAndRotation(_s.pos, Quaternion.Euler(_pitch, _yaw, 0f));
    }

    static float Axis(KeyCode pos, KeyCode neg) =>
        (UnityEngine.Input.GetKey(pos) ? 1f : 0f) - (UnityEngine.Input.GetKey(neg) ? 1f : 0f);
}
