using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

// A bare trunk, felled before anybody looks: a stump and a log that lies beside it. For labs (GroundBreakLab).
public static class GroundLogs
{
    // L-system text of a trunk without limbs, a little crooked
    public static string Trunk(float length, float radius, int parts = 7)
    {
        var s = new StringBuilder("#iterations 0\n#axiom:"); string N(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        s.Append($" !({N(2f * radius)}) F(0.4)");      // short: it is the stump, and the saw goes in right above it
        for (int i = 0; i < parts; i++) s.Append($" !({N(2f * radius * (0.97f - 0.25f * i / parts))}) &({N(3f * Mathf.Sin(2.1f * i + 1f))}) /(70) F({N((length - 0.4f) / parts)})"); return s.Append('\n').ToString();
    }

    // Fells it, runs the wood until it lies, and takes the thin end off. Do it before other trees stand in this world: they would live through these seconds too.
    public static bool Lay(WoodWorld w, int tree, Vector3 way) { bool lies = false; foreach (bool done in Laying(w, tree, way, float.MaxValue)) lies = done; return lies; }
    // The same in pieces of about so many ms: false: go on in the next frame; true: it lies. Ends without true: it did not fall.
    public static IEnumerable<bool> Laying(WoodWorld w, int tree, Vector3 way, float ms)
    {
        w.viewer = Foot(w, tree); if (!w.Fell(tree, way)) yield break; var t = w.Tree(tree); if (t == null) yield break; var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int turn = 0; turn < 2; turn++)
        {
            for (int i = 0; i < 1500 && (i < 30 || t.Awake); i++) { w.Step(1f / 60f); if (watch.Elapsed.TotalMilliseconds < ms) continue; yield return false; if (w.Tree(tree) != t) yield break; w.viewer = Foot(w, tree); watch.Restart(); }
            int top = t.count - 1; if (turn == 0) { if (t.Root(top) == 0) yield break; if (!w.Chop(tree, t.Root(top), t.PointAt(top, 0.5f)) || t.Root(top) == 0) break; w.Vanish(tree, t.Root(top)); }
        }
        yield return true;
    }
    static Vector3 Foot(WoodWorld w, int tree) { w.Place(tree, out var foot, out _, out _); return foot; }
}
