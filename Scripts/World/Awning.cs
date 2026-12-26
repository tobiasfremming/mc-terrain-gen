using System;
using System.Collections.Generic;
using UnityEngine;

// A bit of shade: a cloth over poles and beams that people have cut from trees (Branches.cs). Five kinds, each different for each seed. Any thread.
// Where they stand in a hamlet: AwningPlan.cs; drawn by WorldAwnings.cs
public sealed class Awning
{
    public enum Kind { LeanTo, Four, Sail, Long, Ridge }
    // at, turn: its middle and where its front looks, degrees from north to east, as the houses of StoneVillage. half: what it takes of the ground to both sides and to the front and back. house: whose wall a lean-to hangs on
    public struct Site { public Kind kind; public Vector2 at, half; public float turn; public uint seed; public int house; }
    public Branches wood; public ClothSpec cloth; public ClothLook look;      // positions from the middle of the site, in the scene's directions

    static float U(uint a, uint b) => Branches.U(a, b, 61); static float In(uint seed, uint k, float a, float b) => Mathf.Lerp(a, b, U(seed, k));
    // The cloth goes over one after another of these. on: where it lies, x metres to the side of the cloth's middle; held: where it is tied, the same x; spread: where on the cloth that is, if not x; slack: how much longer than the way it is from the one before
    sealed class Over { public Func<float, Vector3> on; public float[] held, spread; public float slack; }

    // ground: height at a place of the plan, from the same level as the site. hut, floor: of a lean-to
    public static Awning Build(Site s, Func<float, float, float> ground, StoneVillage.House house = default, float floor = 0f)
    {
        uint seed = s.seed; float turn = s.turn * Mathf.Deg2Rad; var right = new Vector3(Mathf.Cos(turn), 0f, -Mathf.Sin(turn)); var front = new Vector3(Mathf.Sin(turn), 0f, Mathf.Cos(turn)); Vector3 P(float x, float y, float z) => right * x + front * z + Vector3.up * y; float Ground(Vector3 p) => ground(s.at.x + p.x, s.at.y + p.z);
        var w = new Branches(); var o = new Awning { wood = w, look = Dyed(seed) }; var over = new List<Over>(); float a = s.half.x - 0.3f, b = s.half.y - 0.3f, most = -1e9f, least = 1e9f; for (int i = 0; i < 5; i++) { float g = Ground(P(i == 4 ? 0f : (i & 1) == 0 ? a : -a, 0f, i == 4 ? 0f : i < 2 ? b : -b)); most = Mathf.Max(most, g); least = Mathf.Min(least, g); } float level = 0.65f * most + 0.35f * least; uint k = 100; float J(float by) => by * (2f * U(seed, k++) - 1f);
        // a forked pole under a spot, its foot on its own bit of ground
        Vector3 Pole(Vector3 top, float r, Vector3 along, float lean = 0f) { var foot = top + lean * new Vector3(top.x, 0f, top.z).normalized + new Vector3(J(0.12f), 0f, J(0.12f)); foot.y = Ground(foot) - 0.3f; w.Stubs(w.Fork(foot, top, r, along, 0.035f, TerrainNoise.Hash(seed, k++, 1u)), 0.3f, TerrainNoise.Hash(seed, k++, 2u)); return top; }
        // a beam in the forks of two or more poles
        Branches.Limb Beam(float r, params Vector3[] tops) { var up = Vector3.up * (0.9f * r); var way = (tops[tops.Length - 1] - tops[0]).normalized; var by = new Vector3[tops.Length]; for (int i = 0; i < by.Length; i++) by[i] = tops[i] + up; bool other = U(seed, k++) < 0.5f; var p = tops[0] + up - way * In(seed, k++, 0.16f, 0.4f); var q = tops[tops.Length - 1] + up + way * In(seed, k++, 0.16f, 0.4f); if (other) { (p, q) = (q, p); Array.Reverse(by); } var l = w.Grow(p, q, 1.1f * r, 0.75f * r, 0.03f, TerrainNoise.Hash(seed, k++, 3u), by); w.Stubs(l, 0.25f, TerrainNoise.Hash(seed, k++, 4u)); foreach (var t in tops) w.Lash(t + 0.6f * up, way, Vector3.up, 1.1f * r, r, TerrainNoise.Hash(seed, k++, 5u)); return l; }
        // the cloth over a beam that runs along 'side', and how it is tied to it
        Over Lying(Branches.Limb l, Vector3 side, float half, float slack, int ties) => new Over { on = x => Top(l, side, x), held = Even(0.94f * half, ties), slack = slack };
        // sticks from one beam to the next, under the cloth
        void Sticks(Branches.Limb p, Branches.Limb q, Vector3 side, float half, int n, float r, float askew) { for (int i = 0; i < n; i++) { float x = n == 1 ? 0f : Mathf.Lerp(-0.85f, 0.85f, i / (n - 1f)) * half; var u = Top(p, side, x + J(askew)); var v = Top(q, side, x + J(askew)); float t = r * In(seed, k++, 0.7f, 1.3f); var d = (v - u).normalized; w.Stubs(w.Grow(u + Vector3.up * t - d * In(seed, k++, 0.1f, 0.35f), v + Vector3.up * t + d * In(seed, k++, 0.1f, 0.35f), t, 0.6f * t, 0.03f, TerrainNoise.Hash(seed, k++, 6u), u + Vector3.up * t, v + Vector3.up * t), 0.2f, TerrainNoise.Hash(seed, k++, 7u)); } }
        float high; switch (s.kind)
        {
            case Kind.Four:
            {
                high = level + In(seed, 1, 2.05f, 2.35f); float back = high + In(seed, 2, 0f, 0.4f), r = In(seed, 3, 0.04f, 0.055f); var l = Beam(0.8f * r, Pole(P(-a + J(0.12f), back + J(0.08f), -b + J(0.1f)), r, right), Pole(P(a + J(0.12f), back + J(0.08f), -b + J(0.1f)), r, right)); var m = Beam(0.8f * r, Pole(P(-a + J(0.12f), high + J(0.08f), b + J(0.1f)), r, right), Pole(P(a + J(0.12f), high + J(0.08f), b + J(0.1f)), r, right)); int n = U(seed, 4) < 0.45f ? 0 : U(seed, 5) < 0.5f ? 2 : 6; if (n > 0) Sticks(l, m, right, a - 0.24f, n, n > 3 ? 0.012f : 0.022f, n > 3 ? 0.22f : 0.08f);
                over.Add(Lying(l, right, a - 0.17f, 0f, 4)); over.Add(Lying(m, right, a - 0.17f, n > 3 ? 0.03f : n > 0 ? 0.05f : In(seed, 6, 0.05f, 0.13f), 4)); o.Hang(over, a - 0.17f, In(seed, 7, 0.1f, 0.3f), In(seed, 8, 0.2f, 0.45f), front, seed); break;
            }
            case Kind.LeanTo:
            {
                float hut = house.turn * Mathf.Deg2Rad, c = Mathf.Cos(hut), sn = Mathf.Sin(hut), wall = Mathf.Max(floor, level) + In(seed, 1, 2.0f, 2.25f); var h = house.hut; var mid = new Vector3(house.at.x - s.at.x, 0f, house.at.y - s.at.y); high = level + In(seed, 2, 1.85f, 2.0f); wall = Mathf.Max(wall, high + 0.15f);
                // out along a line until the stones end
                Vector3 Wall(float x) { var q = P(x, 0f, 0f) - mid; float across = Vector3.Dot(q, right), z0 = 0f, z1 = h.room + h.wall + 0.8f; float inside(float z) { var p = right * across + front * z; return h.Inside(new Vector3(p.x * c - p.z * sn, wall - floor, p.x * sn + p.z * c)); } while (z1 > z0 + 0.1f && inside(z1) < 0f) z1 -= 0.05f; var e = mid + right * across + front * (z1 + 0.05f); e.y = wall; return e; }
                float r = In(seed, 3, 0.04f, 0.052f), wide = 0.94f * (a - 0.17f); int ties = Mathf.Max(4, Mathf.RoundToInt(2f * wide / 0.42f) + 1); var at = Even(wide, ties); var pegs = new Vector3[ties]; for (int i = 0; i < ties; i++) { pegs[i] = Wall(at[i]) + Vector3.up * J(0.05f); var into = (new Vector3(mid.x, pegs[i].y, mid.z) - pegs[i]).normalized; w.Grow(pegs[i] + into * 0.22f + Vector3.down * 0.05f, pegs[i] - into * 0.09f - Vector3.up * 0.012f, 0.015f, 0.011f, 0.05f, TerrainNoise.Hash(seed, (uint)i, 8u)).holds = false; }
                Vector3 On(float x) { float t = Mathf.Clamp((x + wide) / (2f * wide) * (ties - 1), 0f, ties - 1.001f); int i = (int)t; var p = Vector3.Lerp(pegs[i], pegs[i + 1], t - i); return p + right * (x - Mathf.Clamp(x, -wide, wide)); }
                var m = Beam(0.8f * r, Pole(P(-a + J(0.1f), high + J(0.06f), b + J(0.08f)), r, right), Pole(P(a + J(0.1f), high + J(0.06f), b + J(0.08f)), r, right)); int n = U(seed, 4) < 0.5f ? 0 : 3; for (int i = 0; i < n; i++) { float x = (i - 1) * 0.62f * a; var u = On(x) - Vector3.up * 0.1f - front * 0.03f; var v = Top(m, right, x) + Vector3.up * 0.016f; w.Grow(u, v + (v - u).normalized * In(seed, k++, 0.1f, 0.35f), 0.02f, 0.012f, 0.03f, TerrainNoise.Hash(seed, k++, 6u), v); }
                var spread = new float[ties]; for (int i = 1; i < ties; i++) spread[i] = spread[i - 1] + (pegs[i] - pegs[i - 1]).magnitude; float half = 0.5f * spread[ties - 1]; for (int i = 0; i < ties; i++) spread[i] -= half;      // the wall is round: its side of the cloth is the longer one
                over.Add(new Over { on = On, held = at, spread = spread }); over.Add(Lying(m, right, a - 0.17f, In(seed, 6, 0.04f, 0.1f), 4)); o.Hang(over, a - 0.17f, 0.07f, In(seed, 8, 0.25f, 0.5f), front, seed); 
                // the wall itself, as thick as it is at each height, so that the cloth does not sag into it
                float Out(float y) { float o1 = h.room + h.wall + 0.8f; while (o1 > 0.3f) { bool any = false; for (int i = -2; i <= 2 && !any; i++) { float t = turn + 0.2f * i - hut; any = h.Inside(new Vector3(o1 * Mathf.Sin(t), y - floor, o1 * Mathf.Cos(t))) >= 0f; } if (any) break; o1 -= 0.02f; } return o1; }
                for (int i = 0; i < 4; i++) { float y0 = wall - 1.2f + 0.35f * i, y1 = y0 + 0.35f; o._more.Add(new ClothPole { a = new Vector3(mid.x, y0, mid.z), b = new Vector3(mid.x, y1, mid.z), ra = Out(y0), rb = Out(y1) }); } break;
            }
            case Kind.Long:
            {
                high = level + In(seed, 1, 2.0f, 2.3f); int n = a > 2.4f ? 4 : 3; float r = In(seed, 3, 0.038f, 0.05f); float slack = In(seed, 6, 0.05f, 0.11f); for (int i = 0; i < n; i++) { float x = Mathf.Lerp(-a, a, i / (n - 1f)), y = high + J(0.1f); var l = Beam(0.75f * r, Pole(P(x + J(0.1f), y + J(0.05f), -b + J(0.08f)), r, front), Pole(P(x + J(0.1f), y + J(0.05f), b + J(0.08f)), r, front)); over.Add(Lying(l, -front, b - 0.15f, i == 0 ? 0f : slack * In(seed, 20 + (uint)i, 0.7f, 1.3f), 4)); } o.Hang(over, b - 0.15f, In(seed, 7, 0.15f, 0.4f), In(seed, 8, 0.15f, 0.4f), right, seed); break;
            }
            case Kind.Ridge:
            {
                high = level + In(seed, 1, 2.2f, 2.5f); float r = In(seed, 3, 0.042f, 0.055f), low = In(seed, 2, 1.05f, 1.35f); var l = Beam(0.85f * r, Pole(P(-a + J(0.08f), high + J(0.06f), J(0.08f)), r, right), Pole(P(a + J(0.08f), high + J(0.06f), J(0.08f)), r, right));
                Over Edge(float z) { var top = new Vector3[3]; for (int i = 0; i < 3; i++) { var q = P((i - 1) * 0.94f * (a - 0.15f) + J(0.02f), 0f, z + J(0.06f)); q.y = Ground(q) + low + J(0.08f); top[i] = q; var foot = q + front * (0.16f * Mathf.Sign(z)) + right * J(0.06f); foot.y = Ground(foot) - 0.3f; var head = q + front * (0.1f * Mathf.Sign(z)) + Vector3.up * 0.04f; w.Stubs(w.Grow(foot, head + (head - foot).normalized * 0.12f, 0.028f, 0.018f, 0.05f, TerrainNoise.Hash(seed, k++, 9u)), 0.3f, TerrainNoise.Hash(seed, k++, 10u)); w.Loop(head, (head - foot).normalized, 0.026f, 2, seed + k); w.Cord(q, head, 0f, seed + k); } return new Over { on = x => { float t = Mathf.Clamp(x / (0.94f * (a - 0.15f)), -1f, 1f); return (t < 0f ? Vector3.Lerp(top[1], top[0], -t) : Vector3.Lerp(top[1], top[2], t)) + right * (x - 0.94f * (a - 0.15f) * t); }, held = new[] { -0.94f * (a - 0.15f), 0f, 0.94f * (a - 0.15f) }, slack = 0.035f }; }
                over.Add(Edge(-b + 0.1f)); over.Add(Lying(l, right, a - 0.15f, 0.035f, 3)); over.Add(Edge(b - 0.1f)); o.Hang(over, a - 0.15f, 0.07f, 0.07f, front, seed); break;
            }
            default:
            {
                // three corners, one of them high. The cloth is cut hollow along its sides, so that it stays tight
                var c = new Vector3[3]; var on = new Vector2[3]; for (int i = 0; i < 3; i++) { float t = 6.2832f * (i / 3f + 0.06f * J(1f)); var p = P(0.98f * a * Mathf.Sin(t), level + (i == 0 ? In(seed, 1, 2.9f, 3.3f) : In(seed, 1 + (uint)i, 2.05f, 2.35f)), 0.98f * b * Mathf.Cos(t)); Pole(p, In(seed, 5 + (uint)i, 0.045f, 0.06f), Vector3.Cross(new Vector3(p.x, 0f, p.z), Vector3.up), -0.08f); var hold = p + Vector3.up * 0.03f; var way = (new Vector3(0f, 0.93f * hold.y + 0.07f * level, 0f) - hold).normalized; c[i] = hold + way * 0.24f; w.Loop(p - Vector3.up * 0.05f, Vector3.up, 0.05f, 4, seed + (uint)i); w.Cord(p, c[i], 0f, seed); }
                float ab = (c[1] - c[0]).magnitude, ac = (c[2] - c[0]).magnitude, bc = (c[2] - c[1]).magnitude, more = 1f + In(seed, 9, 0.015f, 0.05f), x2 = (ab * ab + ac * ac - bc * bc) / (2f * ab); on[0] = Vector2.zero; on[1] = new Vector2(0f, ab) * more; on[2] = new Vector2(Mathf.Sqrt(Mathf.Max(0f, ac * ac - x2 * x2)), x2) * more; var m = (on[0] + on[1] + on[2]) / 3f; var rim = new List<Vector2>(); float hollow = In(seed, 10, 0.05f, 0.1f);
                for (int i = 0; i < 3; i++) { Vector2 p = on[i], q = on[(i + 1) % 3]; var side = m - 0.5f * (p + q); side = (side - (q - p) * (Vector2.Dot(side, q - p) / (q - p).sqrMagnitude)).normalized; for (int j = 0; j < 14; j++) { float t = j / 14f; rim.Add(Vector2.Lerp(p, q, t) + side * (4f * hollow * (q - p).magnitude * t * (1f - t))); } }
                Vector3 Start(Vector2 q) { var u = on[1] - on[0]; var v = on[2] - on[0]; q -= on[0]; float d = u.x * v.y - u.y * v.x, y = (q.x * v.y - q.y * v.x) / d, z = (u.x * q.y - u.y * q.x) / d; return c[0] * (1f - y - z) + c[1] * y + c[2] * z; }
                o.cloth = new ClothSpec { outline = rim.ToArray(), pins = new[] { (on[0], c[0]), (on[1], c[1]), (on[2], c[2]) }, start = Start }; break;
            }
        }
        var poles = new List<ClothPole>(w.Poles()); poles.AddRange(o._more); o.cloth.poles = poles.ToArray(); o.cloth.seed = seed; o.cloth.weight = In(seed, 40, 0.28f, 0.42f); return o;
    }
    readonly List<ClothPole> _more = new List<ClothPole>();
    static float[] Even(float half, int n) { var o = new float[n]; for (int i = 0; i < n; i++) o[i] = Mathf.Lerp(-half, half, i / (n - 1f)); return o; }
    // The bark over a beam x metres along 'side' from the middle of the site; past its ends straight on
    static Vector3 Top(Branches.Limb l, Vector3 side, float x)
    {
        int n = l.p.Length; bool turned = Vector3.Dot(l.p[n - 1] - l.p[0], side) < 0f; for (int i = 0; i + 1 < n; i++) { int a = turned ? n - 1 - i : i, b = turned ? a - 1 : a + 1; float p = Vector3.Dot(l.p[a], side), q = Vector3.Dot(l.p[b], side); if (x > q && i + 2 < n) continue; float t = Mathf.Clamp01((x - p) / Mathf.Max(1e-4f, q - p)); var o = Vector3.Lerp(l.p[a], l.p[b], t) + Vector3.up * (Mathf.Lerp(l.r[a], l.r[b], t) * 1.05f); return o + side * (x - Vector3.Dot(o, side)); } return l.p[0];
    }

    // Cut to go over all of them. wide: half of it, along the beams; before, after: m that hang over the first and the last; to: the way it goes, level
    void Hang(List<Over> over, float wide, float before, float after, Vector3 to, uint seed)
    {
        const float more = 1.035f; int n = over.Count; var v = new float[n]; for (int i = 1; i < n; i++) { float d = 0f; for (int j = -2; j <= 2; j++) d = Mathf.Max(d, (over[i].on(0.45f * j * wide) - over[i - 1].on(0.45f * j * wide)).magnitude); v[i] = v[i - 1] + d * (1f + over[i].slack); }
        // its sides are not quite straight: it has been cut by hand and pulled about
        float half = more * wide + 0.08f, low = v[0] - before, high = v[n - 1] + after; var rim = new List<Vector2>(); float Off(float t, uint k) => 0.05f * TerrainNoise.GNoise(t * 1.1f + 7.3f * k, 0.5f, seed); int m = 10; for (int i = 0; i < m; i++) rim.Add(new Vector2(-half + Off(i, 1), Mathf.Lerp(low, high, i / (float)m))); for (int i = 0; i < m; i++) rim.Add(new Vector2(Mathf.Lerp(-half, half, i / (float)m), high + Off(i, 2))); for (int i = 0; i < m; i++) rim.Add(new Vector2(half + Off(i, 3), Mathf.Lerp(high, low, i / (float)m))); for (int i = 0; i < m; i++) rim.Add(new Vector2(Mathf.Lerp(half, -half, i / (float)m), low + Off(i, 4)));
        const float up = 0.2f; var pins = new List<(Vector2, Vector3)>(); for (int i = 0; i < n; i++) for (int j = 0; j < over[i].held.Length; j++) { float x = over[i].held[j]; var p = over[i].on(x) + Vector3.up * 0.013f; pins.Add((new Vector2(more * (over[i].spread != null ? over[i].spread[j] : x), v[i]), p)); if (before > 0.075f || i > 0) if (after > 0.075f || i + 1 < n) { var side = over[i].on(x + 0.05f) - over[i].on(x - 0.05f); wood.Loop(p + Vector3.down * 0.03f, side.normalized, 0.04f, 1, seed + (uint)pins.Count); } }
        // held along its own edge: that edge must not run past the pins by more than a hem
        cloth = new ClothSpec { outline = rim.ToArray(), pins = pins.ToArray(), start = q =>      // held up over all of it, or it would begin half through a beam
        {
            float x = q.x / more; if (q.y <= v[0]) return over[0].on(x) + to * (q.y - v[0]) + Vector3.up * up; if (q.y >= v[n - 1]) return over[n - 1].on(x) + to * (q.y - v[n - 1]) + Vector3.up * up; int i = 0; while (q.y > v[i + 1]) i++; float t = (q.y - v[i]) / (v[i + 1] - v[i]); return Vector3.Lerp(over[i].on(x), over[i + 1].on(x), t) + Vector3.up * up;
        } };
    }

    // What plants, earth and a small beast give: raw linen, ochre, madder and rust, woad; long in the sun
    static readonly Color[] kDyes = { new Color(0.56f, 0.49f, 0.37f), new Color(0.47f, 0.28f, 0.10f), new Color(0.31f, 0.095f, 0.05f), new Color(0.10f, 0.15f, 0.23f) };
    public static ClothLook Dyed(uint seed)
    {
        float f = U(seed, 59);      // flax and sheep they have; silk has come a long way
        float u = U(seed, 50); int d = u < 0.4f ? 0 : u < 0.62f ? 1 : u < 0.82f ? 2 : 3, e = d == 0 ? 1 + (int)(2.999f * U(seed, 51)) : 0; float t = U(seed, 52); int kind = t < 0.3f ? 0 : t < 0.5f ? 1 : t < 0.78f ? 2 : 3; Color Own(Color c, uint k) => c * In(seed, k, 0.85f, 1.12f);
        return new ClothLook { dye = Own(kDyes[d], 53), stripe = Own(kDyes[e], 54), kind = kind, fibre = f < 0.55f ? 0 : f < 0.9f ? 1 : 2, period = kind == 3 ? In(seed, 55, 0.3f, 0.5f) : In(seed, 55, 0.24f, 0.6f), wide = kind == 1 ? In(seed, 56, 0.05f, 0.12f) : In(seed, 56, 0.25f, 0.5f), faded = In(seed, 57, 0.15f, 0.6f), own = U(seed, 58) };
    }
}
