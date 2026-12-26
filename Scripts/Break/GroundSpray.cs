using UnityEngine;

// The first dirt of a blast: it leaves the ground in the very frame of the flash, while the real hole is still being worked out, and hides the ground until that is there. One set of lumps for all
// blasts, made once, for a hole of radius 1 under gravity 1; the shader makes it as big and as slow as the hole will be. They fall apart in the air, and nothing of them stays.
public static class GroundSpray
{
    public const int Big = 460, Count = 960;        // the big ones first
    public static GroundClod[] Make()
    {
        uint r = 88675123u; float Rnd() { r ^= r << 13; r ^= r >> 17; r ^= r << 5; return (r & 0xFFFFFF) / 16777216f; } var all = new GroundClod[Count];
        for (int i = 0; i < Count; i++)
        {
            bool big = i < Big; float w = 6.2831853f * Rnd(), at = 0.92f * Mathf.Sqrt(Rnd()), c = Mathf.Cos(w), s = Mathf.Sin(w), size = big ? Mathf.Lerp(0.105f, 0.24f, Rnd() * Rnd()) : Mathf.Lerp(0.02f, 0.075f, Rnd()), rise = Mathf.Lerp(big ? 0.3f : 1.2f, big ? 2.2f : 3.2f, Rnd()) * (1.15f - 0.45f * at), side = at * Mathf.Lerp(0.5f, 1.1f, Rnd()) + 0.12f * Rnd();
            var k = new GroundClod { from = new Vector3(c * at, s * at, 0.1f * size), speed = new Vector3(c * side, s * side, rise), start = big ? 0f : 0.12f * Rnd(), size = size, colour = new Vector3(Rnd(), Mathf.Lerp(0.72f, 1.05f, Rnd()), 0f) };
            var q = new Vector4(Rnd() - 0.5f, Rnd() - 0.5f, Rnd() - 0.5f, Rnd() - 0.5f).normalized; k.turn = new Quaternion(q.x, q.y, q.z, q.w); k.land = k.start + 2f * rise; k.rest = k.from + k.speed * (2f * rise); all[i] = k;
        }
        return all;
    }
    // For a hole of this radius: how long one unit of time is, s
    public static float Slow(float radius, float gravity) => Mathf.Sqrt(radius / Mathf.Max(gravity, 0.1f));
    public const float Lasts = 7f;                  // units of time until the last one is down
}
