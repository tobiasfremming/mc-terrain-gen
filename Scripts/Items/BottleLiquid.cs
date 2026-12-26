using UnityEngine;

// What is in a bottle: how much, how its surface lies, how it sloshes. No fluid is simulated: the surface is a plane whose normal hangs on a damped pendulum, and it always lies as high as the volume asks for.
// Plain sums, no Unity calls: tested offline. Shaders/Items/Bottle.shader draws it.
public sealed class BottleLiquid
{
    public float fill;                                          // 0..1 of the room inside, up to the brim
    public float Litres => fill * Bottle.Room;
    public Vector3 Normal { get; private set; } = Vector3.up;   // of the surface, world
    public float Foam { get; private set; }                     // 0..1: bubbles after hard shaking
    public float Ripple { get; private set; }                   // 0..1: small waves
    public float Age { get; private set; }                      // s, for the waves and bubbles
    Vector3 _turns, _at, _v, _a, _steady; bool _known; Vector3 _solvedFor; float _solved, _solvedFill = -1f;
    public BottleLiquid(float fill) { this.fill = Mathf.Clamp01(fill); }

    // up: away from the ground where the bottle is. Once a frame, with where it is drawn.
    public void Step(Vector3 at, Quaternion q, Vector3 up, float dt)
    {
        if (dt <= 0f) return; dt = Mathf.Min(dt, 0.1f); Age += dt; Vector3 v = (at - _at) / dt; bool jumped = !_known || v.sqrMagnitude > 40f * 40f; _at = at; if (jumped) { bool first = !_known; _known = true; _v = _a = _steady = Vector3.zero; if (first) Normal = up; return; }
        Vector3 a = Vector3.ClampMagnitude((v - _v) / dt, 60f); _v = v; _a = Vector3.Lerp(_a, a, 1f - Mathf.Exp(-dt / 0.035f)); _steady = Vector3.Lerp(_steady, _a, 1f - Mathf.Exp(-dt / 0.5f));
        // what the liquid feels: its weight and the push of the glass. Falling freely it feels nothing and keeps its surface.
        Vector3 felt = 9.81f * up + _a; float g = felt.magnitude; Vector3 want = g > 0.5f ? felt / g : Normal; float lying = 1f - Mathf.Abs(Vector3.Dot(q * Vector3.up, up));
        float w = Mathf.Lerp(20f, 9f, lying) * Mathf.Sqrt(Mathf.Min(g / 9.81f, 3f)), damp = 2f * 0.13f * Mathf.Max(w, 6f);      // a wave to and fro in 7 cm, and along a lying bottle
        int n = Mathf.CeilToInt(dt * 120f); float h = dt / n;
        for (int i = 0; i < n; i++) { Vector3 pull = want - Normal * Vector3.Dot(want, Normal); if (Vector3.Dot(want, Normal) < 0f) pull = pull.sqrMagnitude > 1e-6f ? pull.normalized : Vector3.Cross(Normal, Mathf.Abs(Normal.x) < 0.7f ? Vector3.right : Vector3.forward).normalized; _turns += (w * w * pull - damp * _turns) * h; _turns = Vector3.ClampMagnitude(_turns, 14f); Vector3 to = (Normal + _turns * h).normalized; _turns -= to * Vector3.Dot(_turns, to); Normal = to; }
        float shaken = (_a - _steady).magnitude; Foam = Mathf.Clamp01(Foam * Mathf.Exp(-dt / 2.2f) + Mathf.Max(0f, shaken - 14f) * 0.25f * dt); Ripple = Mathf.Clamp01(Ripple * Mathf.Exp(-dt / 0.7f) + (Mathf.Max(0f, shaken - 2f) * 0.10f + 0.02f * _turns.sqrMagnitude) * dt);
        if (Ripple < 0.004f && _turns.sqrMagnitude < 1e-4f && (want - Normal).sqrMagnitude < 1e-5f) { Normal = want; _turns = Vector3.zero; }
    }

    // The surface in the bottle's own space: normal, and how far along it.
    public Vector4 Plane(Quaternion q, bool still, Vector3 up)
    {
        Vector3 n = Quaternion.Inverse(q) * (still ? up : Normal); if (still) { float s = Level(n, fill); return new Vector4(n.x, n.y, n.z, s); }
        if (_solvedFill != fill || (n - _solvedFor).sqrMagnitude > 1e-8f) { _solved = Level(n, fill); _solvedFor = n; _solvedFill = fill; } return new Vector4(n.x, n.y, n.z, _solved);
    }

    // ---- volume ---------------------------------------------------------------------------------------------------------------------
    const int kSlices = 80; static float[] s_y, s_r; static float s_dy, s_all;
    static void Slices()
    {
        var p = Bottle.Inside; float lo = p[0].y, hi = p[p.Length - 1].y; s_dy = (hi - lo) / kSlices; var y = new float[kSlices]; var r = new float[kSlices]; s_all = 0f; int k = 1;
        for (int i = 0; i < kSlices; i++)
        {
            y[i] = lo + (i + 0.5f) * s_dy; while (k < p.Length - 1 && p[k].y < y[i]) k++; r[i] = Mathf.Lerp(p[k - 1].x, p[k].x, (y[i] - p[k - 1].y) / Mathf.Max(p[k].y - p[k - 1].y, 1e-6f)); s_all += Mathf.PI * r[i] * r[i] * s_dy;
        }
        s_y = y; s_r = r;
    }
    public static float RoomInside() { if (s_r == null) Slices(); return 1000f * s_all; }        // litres
    // m3 below the plane n.x = level, and how fast that grows with the level (the surface, m2). n of length 1.
    static float Below(Vector3 n, float level, out float surface)
    {
        float s = Mathf.Sqrt(Mathf.Max(0f, 1f - n.y * n.y)), sum = 0f; surface = 0f;
        for (int i = 0; i < kSlices; i++)
        {
            float r = s_r[i], side = Mathf.Max(s, 0.5f * s_dy * Mathf.Abs(n.y) / r), u = (level - n.y * s_y[i]) / (side * r);      // at least as wide as a slice is high: standing, a slice fills bit by bit
            if (u <= -1f) continue; if (u >= 1f) { sum += Mathf.PI * r * r; continue; } float c = Mathf.Sqrt(1f - u * u); sum += r * r * (Mathf.Acos(-u) + u * c); surface += 2f * r * c / side;
        }
        surface *= s_dy; return sum * s_dy;
    }
    public static float Volume(Vector3 n, float level) { if (s_r == null) Slices(); return 1000f * Below(n, level, out _); }
    public static float Level(Vector3 n, float fill)
    {
        if (s_r == null) Slices(); float want = Mathf.Clamp01(fill) * s_all, reach = Bottle.Wide + 0.5f * Bottle.Height, lo = -reach, hi = reach, h = 0f; if (fill <= 0f) return lo; if (fill >= 1f) return hi;
        for (int i = 0; i < 40; i++) { float over = Below(n, h, out float a) - want; if (Mathf.Abs(over) < 2e-4f * s_all) break; if (over > 0f) hi = h; else lo = h; float to = a > 1e-6f ? h - over / a : lo; h = to > lo && to < hi ? to : 0.5f * (lo + hi); }
        return h;
    }
}
