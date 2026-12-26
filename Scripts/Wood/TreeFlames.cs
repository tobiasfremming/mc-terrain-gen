using System;
using System.Collections.Generic;
using UnityEngine;

// The flames of burning trees that get no fluid: tongues all along every limb that burns, taller where more burns, drawn in one call (Shaders/Wood/WoodFlames.shader). Where a FireSite stands they are faint and the fluid is seen.
// Each limb has a tongue every third of a metre, some strong, some weak (Spot); Wood.shader lets the bark glow under the same ones, so flame and glow keep together.
public static class TreeFlames
{
    public struct Tongue { public Vector3 at; public float high; public Vector3 wind; public float wide; public float seed, bright, back, pad; }      // m, its foot; m/s; back: m towards the eye, out of the wood it stands on. As in WoodFlames.shader
    public const int Stride = 48, Most = 640;
    public const float Apart = 0.35f;

    // How strong tongue k of a segment is, 0.3 .. 1, and how many it has. Wood.shader has the same sums: change both.
    public static float Spot(int segment, int k) { float x = segment * 0.618034f + k * 0.7548777f; return 0.3f + 0.7f * (x - Mathf.Floor(x)); }
    // Where it stands, in tongues from the segment's beginning: not evenly.
    public static float Place(int segment, int k) { float x = segment * 0.381966f + k * 0.5698403f; return k + 0.5f + 0.7f * (x - Mathf.Floor(x) - 0.5f); }
    public static int Count(float length) => Mathf.Clamp((int)(length / Apart + 0.5f), 1, 8);
    // m a flame of so many kW stands (Heskestad, without what its width takes off).
    static float Height(float kw) => 0.235f * Mathf.Pow(kw, 0.4f);

    static float s_least = 0.004f;       // the smallest that is shown, height / distance: rises when there are too many
    static float Rnd(int a, int b) => WoodMath.Hash01((uint)a * 7919u + 3u, (uint)b + 17u);

    // Fills 'to', back: how many. fluid: the pieces that burn in a FireSite now.
    public static int Fill(TreeFire fire, Vector3 eye, float within, HashSet<FireWood.Part> fluid, Tongue[] to)
    {
        int n = 0, wanted = 0; float least = s_least;
        foreach (var b in fire.burns)
        {
            if (b.kw < 0.5f) continue; var sh = b.shape; Vector3 wind = Vector3.zero; bool asked = false; bool awake = fire.world.Tree(b.tree) is WoodTree t && t.awake > 0;
            for (int i = 0; i < b.wood.Length; i++)
            {
                var p = b.wood[i]; var q = b.tuft[i]; bool wood = p.flame > 0.04f, leaves = q != null && q.flame > 0.04f; if (!wood && !leaves) continue; Vector3 a = p.log.a, e = p.log.b, mid = q != null ? 0.5f * (q.log.a + q.log.b) : a; float far = Vector3.Distance(0.5f * (a + e), eye); if (far > within) continue;
                if (awake && !fire.world.Rod(b.tree, i, out a, out e, out mid)) continue; if (!asked) { asked = true; wind = fire.world.wind(0.5f * (a + e)); } float fades = Mathf.Clamp01(4f - 4f * far / within); far = Mathf.Max(far, 0.5f); int seg = sh.segmentOf[i];
                if (wood)
                {
                    int m = Count(sh.segments[seg].Length); float each = TreeFire.Power(p, false) / m, shown = fluid != null && fluid.Contains(p) ? 0.3f : 1f, r = p.log.Radius, apart = Vector3.Distance(a, e) / m;
                    for (int k = 0; k < m; k++) { float s = Spot(seg, k), high = Mathf.Min(1.35f * Height(each * 1.5f * s) + r, 2.4f); Add(Vector3.Lerp(a, e, Place(seg, k) / m), high, Mathf.Clamp(0.5f * apart + 0.6f * r, 0.28f * high, 0.7f * high), r, s, shown * Mathf.Clamp01(3f * p.flame), b.tree * 1000 + seg * 8 + k); }
                }
                if (leaves)
                {
                    float kw = TreeFire.Power(q, true), pad = q.log.ra / 0.35f, shown = fluid != null && fluid.Contains(q) ? 0.3f : 1f; int m = Mathf.Clamp((int)(2.5f * pad + 0.5f), 1, 3);
                    for (int k = 0; k < m; k++) { Vector3 off = new Vector3(Rnd(seg, 3 * k) - 0.5f, 0.5f * (Rnd(seg, 3 * k + 1) - 0.5f), Rnd(seg, 3 * k + 2) - 0.5f) * (1.2f * pad); float s = Spot(seg, 9 + k), high = Mathf.Min(1.2f * Height(kw * s / m), 2.4f); Add(mid + off, high, 0.36f * high, 0f, s, shown * Mathf.Clamp01(3f * q.flame), b.tree * 1000 + seg * 8 + 500 + k); }
                }
                void Add(Vector3 at, float high, float wide, float back, float s, float bright, int seed)
                {
                    float size = high / far; if (size < least) return; wanted++; if (n >= to.Length) return;
                    to[n++] = new Tongue { at = at, high = high, wind = wind, wide = wide, seed = 6.2832f * Rnd(seed, 5), bright = bright * fades * Mathf.Clamp01(3f * (size / least - 1f)) * (0.55f + 0.45f * s), back = back };
                }
            }
        }
        // the limit creeps to where they just fit, so that none winks out
        s_least = Mathf.Clamp(wanted > 0.9f * to.Length ? s_least * 1.08f : wanted < 0.7f * to.Length ? s_least * 0.97f : s_least, 0.004f, 0.2f); return n;
    }
}
