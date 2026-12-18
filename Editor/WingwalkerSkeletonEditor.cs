// Wingwalker Skeleton Editor (Marching Cubes/Wingwalker Skeleton Editor): the user's hand edits to the Wingwalker's
// skeleton, on top of the measurement. In edit mode it draws the creature in the Scene view (at a chosen spot and scale,
// facing +Z) AS IT STANDS AT SPAWN:
//  - the spine, its sections, the back fin's and the throat skin's chain points from Tools~/SpeciesGen/Wingwalker.preview.json,
//    which Wingwalker.py writes on every run with the final rest data exactly as the asset gets it (every post-process:
//    the front crouch, the neck drop, the head levelling, the ridged sections, the tail scaling, the pouch's joint shift);
//  - the wing arms and hind legs from the real runtime: a CreatureSim of Config/Creatures/Wingwalker.asset spawned on flat
//    ground and ticked once (the same IK and pole the game uses; WingwalkerPose).
// Click a spine joint and drag it: the spine bends like a flexible rod (the neighbours follow over a wide smooth falloff -
// "Bend spread" - every segment keeps its length, pinned joints hold; the sections turn to stay square to the bent spine and
// the fin, pouch and limbs ride their joints, live); Shift+drag: that joint up / down only; Ctrl+drag: along the body, the
// spacing; a fin / pouch joint in the midline plane; with a fin / pouch joint selected, its root cube along the body; a limb
// joint (both sides mirror). While dragging the preview follows the mouse; on mouse-up the edit is saved to
// Tools~/SpeciesGen/Wingwalker.overrides.json - the state it replaces kept first in Tools~/SpeciesGen/WingwalkerOverridesHistory/
// (WingwalkerOverridesHistory: Undo last change / Redo / Revert to when the editor was opened, on disk, so they survive
// closing the window; there is NO button that clears every edit) - and Wingwalker.py re-runs in the background
// (VesperTunerPython: python on PATH, else py -3); the asset is reimported and the preview reloaded, so the drawing ends up
// identical to the real result. A chain point whose result missed the drag by > 0.5 mm (held by its neighbours) is
// corrected and regenerated again (at most 3 passes).
// "Show creature": the real skin drawn with the skeleton (WingwalkerCreaturePreview: the game's mesh, material and skinning,
// standing as drawn here, rebuilt on each regenerate; during a drag its bones ride the dragged skeleton - approximate, the
// regenerated creature replaces it). "Skeleton on top" draws the joints over the skin; they are pickable through it either way.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    // ------------------------------------------------------------------ the measurement (WingwalkerMeasure.json)
    public sealed class WingwalkerMeasure
    {
        public struct Point { public int joint; public float y, z; }
        public int n, A;
        public float headCap, tailTip;
        public float[] seg, clear, cy;
        public float[][] radii;
        public Point[][] chains = new Point[WingwalkerSkeletonOverrides.ChainCount][];   // 0 fin, 1 pouch, 2 keel (not measured: empty)

        static float Fl(object o) => (float)Convert.ToDouble(o, CultureInfo.InvariantCulture);
        static float[] Arr(object o) { var l = (List<object>)o; var a = new float[l.Count]; for (int i = 0; i < a.Length; i++) a[i] = Fl(l[i]); return a; }

        public static WingwalkerMeasure Load(string path)
        {
            var d = (Dictionary<string, object>)WwJson.Parse(File.ReadAllText(path));
            var m = new WingwalkerMeasure
            {
                n = Convert.ToInt32(d["joints"], CultureInfo.InvariantCulture), headCap = Fl(d["headCapLength"]),
                tailTip = Fl(d["tailTipLength"]), seg = Arr(d["segmentLengths"]), clear = Arr(d["clearance"]), cy = Arr(d["sectionCentreY"]),
            };
            var rows = (List<object>)d["sectionRadii"];
            m.radii = new float[rows.Count][];
            for (int j = 0; j < rows.Count; j++) m.radii[j] = Arr(rows[j]);
            m.A = m.radii[0].Length;
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
            {
                if (!d.TryGetValue(WingwalkerSkeletonOverrides.ChainNames[c], out object cm)) { m.chains[c] = new Point[0]; continue; }
                var pts = (List<object>)((Dictionary<string, object>)cm)["points"];
                m.chains[c] = new Point[pts.Count];
                for (int k = 0; k < pts.Count; k++)
                {
                    var p = (List<object>)pts[k];
                    float[] o = Arr(p[1]);
                    m.chains[c][k] = new Point { joint = Convert.ToInt32(p[0], CultureInfo.InvariantCulture), y = o[1], z = o[2] };
                }
            }
            if (m.seg.Length != m.n - 1 || m.clear.Length != m.n || m.cy.Length != m.n || m.radii.Length != m.n)
                throw new FormatException("WingwalkerMeasure.json: per-joint arrays do not match its joint count");
            return m;
        }

        public float[] Arcs()
        {
            var s = new float[n];
            s[0] = headCap;
            for (int j = 1; j < n; j++) s[j] = s[j - 1] + seg[j - 1];
            return s;
        }
    }

    // ------------------------------------------------------------------ the preview skeleton (= WingwalkerOverrides.py)
    public sealed class WingwalkerSkeleton
    {
        public const float MinGap = 0.01f;   // WingwalkerOverrides.MIN_GAP
        public const float ChainMinGap = 0.002f;   // WingwalkerOverrides.CHAIN_MIN_GAP
        public float[] s0, s1, clear, cy;
        public float[][] radii;
        public Vector3[] axis;               // the measured joints laid out (local, scale 1): the axis polyline
        public Vector3[] P;                  // the joints (local, scale 1)
        public Quaternion[] Q;
        public int[][] root = new int[WingwalkerSkeletonOverrides.ChainCount][];
        public float[][] height = new float[WingwalkerSkeletonOverrides.ChainCount][], arc = new float[WingwalkerSkeletonOverrides.ChainCount][];
        public Vector3[][] chain = new Vector3[WingwalkerSkeletonOverrides.ChainCount][];
        float zShift;

        // = WingwalkerOverrides.clamp_arcs
        public static float[] ClampArcs(WingwalkerMeasure m, WingwalkerSkeletonOverrides ov)
        {
            float[] s0 = m.Arcs(), o = (float[])s0.Clone();
            int n = m.n;
            float end = s0[n - 1] + m.tailTip;
            for (int j = 0; j < n; j++)
            {
                if (!ov.TryGetSpine(j, out float want)) continue;
                int next = -1;
                for (int i = j + 1; i < n; i++) if (!ov.TryGetSpine(i, out _)) { next = i; break; }
                float hi = next >= 0 ? s0[next] - MinGap * (next - j) : end - MinGap * (n - j);
                float lo = j > 0 ? o[j - 1] + MinGap : MinGap;   // the snout and tail tips stay put (head cap / tail tip change)
                o[j] = Mathf.Max(lo, Mathf.Min(want, hi));
            }
            return o;
        }

        static float[] Slopes(float[] x, float[] y)
        {
            int n = x.Length;
            var d = new float[n];
            if (n < 2) return d;
            var dl = new float[n - 1];
            for (int k = 0; k < n - 1; k++) dl[k] = (y[k + 1] - y[k]) / Mathf.Max(1e-9f, x[k + 1] - x[k]);
            d[0] = dl[0]; d[n - 1] = dl[n - 2];
            for (int k = 1; k < n - 1; k++)
            {
                if (dl[k - 1] * dl[k] <= 0f) continue;
                float h0 = x[k] - x[k - 1], h1 = x[k + 1] - x[k], w1 = 2f * h1 + h0, w2 = h1 + 2f * h0;
                d[k] = (w1 + w2) / (w1 / dl[k - 1] + w2 / dl[k]);
            }
            return d;
        }

        static float Interp(float[] x, float[] y, float[] d, float t)
        {
            int n = x.Length;
            if (t <= x[0]) return y[0];
            if (t >= x[n - 1]) return y[n - 1];
            int k = 0;
            while (k < n - 2 && x[k + 1] <= t) k++;
            float h = x[k + 1] - x[k], f = (t - x[k]) / h, f2 = f * f, f3 = f2 * f;
            return (2f * f3 - 3f * f2 + 1f) * y[k] + (f3 - 2f * f2 + f) * h * d[k] + (-2f * f3 + 3f * f2) * y[k + 1] + (f3 - f2) * h * d[k + 1];
        }

        // the measured axis at arc s (linear between the measured joints, carried straight on past the ends)
        public Vector3 Axis(float s)
        {
            int n = s0.Length, k = 0;
            while (k < n - 2 && s0[k + 1] < s) k++;
            float f = (s - s0[k]) / Mathf.Max(1e-6f, s0[k + 1] - s0[k]);
            return axis[k] + (axis[k + 1] - axis[k]) * f;
        }

        public float tailTip;
        public float ArcEnd => s0[s0.Length - 1] + tailTip;

        public static WingwalkerSkeleton Build(WingwalkerMeasure m, WingwalkerSkeletonOverrides ov)
        {
            int n = m.n;
            var k = new WingwalkerSkeleton { s0 = m.Arcs(), tailTip = m.tailTip };
            k.s1 = ClampArcs(m, ov);
            k.clear = (float[])m.clear.Clone(); k.cy = (float[])m.cy.Clone();
            k.radii = new float[n][];
            for (int j = 0; j < n; j++) k.radii[j] = (float[])m.radii[j].Clone();
            float[] dC = Slopes(k.s0, m.clear), dY = Slopes(k.s0, m.cy);
            var dR = new float[m.A][];
            for (int i = 0; i < m.A; i++)
            {
                var y = new float[n];
                for (int j = 0; j < n; j++) y[j] = m.radii[j][i];
                dR[i] = Slopes(k.s0, y);
            }
            for (int j = 0; j < n; j++)
            {
                if (k.s1[j] == k.s0[j]) continue;
                k.clear[j] = Interp(k.s0, m.clear, dC, k.s1[j]);
                k.cy[j] = Interp(k.s0, m.cy, dY, k.s1[j]);
                for (int i = 0; i < m.A; i++)
                {
                    var y = new float[n];
                    for (int jj = 0; jj < n; jj++) y[jj] = m.radii[jj][i];
                    k.radii[j][i] = Mathf.Max(1e-4f, Interp(k.s0, y, dR[i], k.s1[j]));
                }
            }
            // the measured axis: joint 0 at the front, each segment its length, the joints at their measured heights
            k.axis = new Vector3[n];
            for (int j = 1; j < n; j++)
            {
                float L = m.seg[j - 1], dy = m.clear[j] - m.clear[j - 1];
                float dz = Mathf.Sqrt(Mathf.Max(L * L - dy * dy, 0.09f * L * L));
                k.axis[j] = new Vector3(0f, m.clear[j], k.axis[j - 1].z - dz);
            }
            k.axis[0] = new Vector3(0f, m.clear[0], 0f);
            k.zShift = -k.Axis(0.5f * k.s0[n - 1]).z;   // the body's middle (by arc) over the spot
            for (int j = 0; j < n; j++) k.axis[j].z += k.zShift;
            k.P = new Vector3[n]; k.Q = new Quaternion[n];
            for (int j = 0; j < n; j++) k.P[j] = k.s1[j] == k.s0[j] ? k.axis[j] : k.Axis(k.s1[j]);
            for (int j = 0; j < n; j++)
            {
                Vector3 fwd = k.P[Mathf.Max(0, j - 1)] - k.P[Mathf.Min(n - 1, j + 1)];
                k.Q[j] = Quaternion.LookRotation(fwd.sqrMagnitude > 1e-12f ? fwd : Vector3.forward, Vector3.up);
            }
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
            {
                WingwalkerMeasure.Point[] pts = m.chains[c];
                k.root[c] = new int[pts.Length]; k.height[c] = new float[pts.Length]; k.arc[c] = new float[pts.Length];
                k.chain[c] = new Vector3[pts.Length];
                var over = new bool[pts.Length];
                for (int p = 0; p < pts.Length; p++)
                {
                    int r = pts[p].joint; float h = pts[p].y, a = k.s1[r] - pts[p].z;
                    // (an entry in the final terms rides its final joint - after the pouch's shift, so this measured-terms
                    // sketch is only near for the pouch; the editor draws and maps chains from the preview)
                    if (ov.TryGetChain(c, p, out WingwalkerSkeletonOverrides.Chain e))
                    {
                        if (e.legacy) { r = Mathf.Clamp(e.root, 0, n - 1); a = e.arc; }
                        else { r = Mathf.Clamp(e.joint, 0, n - 1); a = k.s1[r] - e.along; }
                        h = e.height; over[p] = true;
                    }
                    k.root[c][p] = r; k.height[c][p] = h; k.arc[c][p] = a;
                }
                // = WingwalkerOverrides.clamp_chain: an overridden point never passes its neighbours along the body
                var raw = (float[])k.arc[c].Clone();
                for (int p = 0; p < pts.Length; p++)
                {
                    if (!over[p]) continue;
                    int next = -1;
                    for (int i = p + 1; i < pts.Length; i++) if (!over[i]) { next = i; break; }
                    float hi = next >= 0 ? raw[next] - ChainMinGap * (next - p) : float.PositiveInfinity;
                    float lo = p > 0 ? k.arc[c][p - 1] + ChainMinGap : float.NegativeInfinity;
                    k.arc[c][p] = Mathf.Max(lo, Mathf.Min(raw[p], hi));
                }
                for (int p = 0; p < pts.Length; p++)
                {
                    int r = k.root[c][p];
                    k.chain[c][p] = k.P[r] + k.Q[r] * new Vector3(0f, k.height[c][p], k.s1[r] - k.arc[c][p]);
                }
            }
            return k;
        }

        // joint j's section outline (local, scale 1): down the right side, back up the left
        public Vector3[] Outline(int j)
        {
            int A = radii[j].Length;
            var o = new Vector3[2 * A - 1];
            for (int q = 0; q < o.Length; q++)
            {
                int i = q < A ? q : 2 * A - 2 - q;
                float side = q < A ? 1f : -1f, t = Mathf.PI * i / (A - 1), r = radii[j][i];
                o[q] = P[j] + Q[j] * new Vector3(side * r * Mathf.Sin(t), cy[j] + r * Mathf.Cos(t), 0f);
            }
            return o;
        }

        // a chain point's root marker: on its root joint's section, at the top (fin) or the bottom (pouch)
        public Vector3 RootMarker(int c, int p)
        {
            int j = root[c][p], A = radii[j].Length;
            float y = WingwalkerSkeletonOverrides.Dorsal(c) ? cy[j] + radii[j][0] : cy[j] - radii[j][A - 1];
            return P[j] + Q[j] * new Vector3(0f, y, 0f);
        }
    }

    // ------------------------------------------------------------------ a small JSON reader (dict, list, double, string)
    public static class WwJson
    {
        // the text of a parsed value (dict, list, double, string, bool, null): what Parse reads back the same
        public static string Write(object v)
        {
            switch (v)
            {
                case null: return "null";
                case bool b: return b ? "true" : "false";
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case string str:
                    var sb = new StringBuilder("\"");
                    foreach (char ch in str)
                    {
                        if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                        else if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                    }
                    return sb.Append('"').ToString();
                case Dictionary<string, object> dict:
                    var parts = new List<string>();
                    foreach (var kv in dict) parts.Add(Write(kv.Key) + ": " + Write(kv.Value));
                    return "{" + string.Join(", ", parts) + "}";
                case List<object> list:
                    var items = new List<string>();
                    foreach (object o in list) items.Add(Write(o));
                    return "[" + string.Join(", ", items) + "]";
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }

        public static object Parse(string s) { int i = 0; object v = Value(s, ref i); Ws(s, ref i); if (i != s.Length) throw new FormatException("JSON: trailing text at " + i); return v; }
        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        static void Expect(string s, ref int i, char c) { Ws(s, ref i); if (i >= s.Length || s[i] != c) throw new FormatException($"JSON: '{c}' expected at {i}"); i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON: unexpected end");
            char c = s[i];
            if (c == '{')
            {
                i++; var d = new Dictionary<string, object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    if (!(Value(s, ref i) is string key)) throw new FormatException("JSON: key expected at " + i);
                    Expect(s, ref i, ':');
                    d[key] = Value(s, ref i);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                i++; var l = new List<object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return l;
                }
            }
            if (c == '"')
            {
                i++; var sb = new StringBuilder();
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char e = s[++i];
                        if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                        else sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e);
                        i++;
                    }
                    else sb.Append(s[i++]);
                }
                i++;
                return sb.ToString();
            }
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == st) throw new FormatException("JSON: unexpected '" + c + "' at " + i);
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    // ------------------------------------------------------------------ the preview (Wingwalker.preview.json; WingwalkerPreview.py)
    // The final rest data as the asset has it, laid out as CreatureSim spawns the species (scale 1, facing +Z), the origin
    // on the ground under the body's middle: z = arcOrigin - the arc from the snout tip. Its drag -> override conversions
    // are the twins of WingwalkerPreview.py's drag_to_spine / drag_to_chain.
    public sealed class WingwalkerPreview
    {
        public sealed class ChainPoint { public int joint, root; public Vector3 offset, pos, rootPos; public float pitch; }
        public sealed class Chain { public int shift; public float anchorArc, axialScale; public ChainPoint[] pts; }
        // a limb's values as the asset has them (right side's terms); extra = clubHeight (arm) or hock (hind)
        public sealed class Limb { public int joint; public Vector3 socket, pole, rest, restAsked; public float upper, lower, extra, clubLeanDeg, clubOutward, hockRollDeg, hockLeanDeg, reachShare, gaitShare; }

        public int n, A;
        public float arcOrigin, spawnOffsetZ;
        public Vector3[] pos, spawnPos;   // standing (the sim's first tick: segments at their own lengths) / spawn layout
        public float[] pitch, arc, seg, cy, lift;
        public float[] bendLimit;          // deg per joint (null: an older preview - no limits shown)
        public int rigidHead;              // the head's rigid joints (0: an older preview) - the chain drag moves them as one
        public float[][] radii;
        public readonly Chain[] chains = new Chain[WingwalkerSkeletonOverrides.ChainCount];   // 0 fin, 1 pouch, 2 keel (empty in an older preview)
        public Limb arm, hind;

        static float Fl(object o) => (float)Convert.ToDouble(o, CultureInfo.InvariantCulture);
        static float[] Arr(object o) { var l = (List<object>)o; var a = new float[l.Count]; for (int i = 0; i < a.Length; i++) a[i] = Fl(l[i]); return a; }
        static Vector3 V(object o) { float[] a = Arr(o); return new Vector3(a[0], a[1], a[2]); }
        static int I(object o) => Convert.ToInt32(o, CultureInfo.InvariantCulture);

        public static WingwalkerPreview Load(string path)
        {
            var d = (Dictionary<string, object>)WwJson.Parse(File.ReadAllText(path));
            if (I(d["version"]) != 1) throw new FormatException("Wingwalker.preview.json: unknown version (run Apply)");
            var sp = (Dictionary<string, object>)d["spine"];
            var pv = new WingwalkerPreview
            {
                n = I(d["joints"]), A = I(d["angles"]), arcOrigin = Fl(d["arcOrigin"]), spawnOffsetZ = Fl(d["spawnOffsetZ"]),
                pitch = Arr(sp["pitch"]), arc = Arr(sp["arc"]), seg = Arr(sp["segmentLengths"]), cy = Arr(sp["sectionCentreY"]),
                lift = Arr(sp["lift"]),
            };
            var ps = (List<object>)sp["pos"];
            pv.pos = new Vector3[ps.Count];
            var sps = (List<object>)sp["spawnPos"];
            pv.spawnPos = new Vector3[sps.Count];
            for (int j = 0; j < sps.Count; j++) pv.spawnPos[j] = V(sps[j]);
            for (int j = 0; j < ps.Count; j++) pv.pos[j] = V(ps[j]);
            if (sp.TryGetValue("bendLimitDeg", out object bl)) pv.bendLimit = Arr(bl);
            if (sp.TryGetValue("rigidHeadJoints", out object rh)) pv.rigidHead = I(rh);
            var rows = (List<object>)sp["sectionRadii"];
            pv.radii = new float[rows.Count][];
            for (int j = 0; j < rows.Count; j++) pv.radii[j] = Arr(rows[j]);
            var ch = (Dictionary<string, object>)d["chains"];
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
            {
                if (!ch.TryGetValue(WingwalkerSkeletonOverrides.ChainNames[c], out object co)) { pv.chains[c] = new Chain { axialScale = 1f, pts = new ChainPoint[0] }; continue; }
                var cd = (Dictionary<string, object>)co;
                var pl = (List<object>)cd["points"];
                var C = new Chain { shift = I(cd["shift"]), anchorArc = Fl(cd["anchorArc"]), axialScale = Fl(cd["axialScale"]), pts = new ChainPoint[pl.Count] };
                for (int k = 0; k < pl.Count; k++)
                {
                    var p = (Dictionary<string, object>)pl[k];
                    C.pts[k] = new ChainPoint { joint = I(p["joint"]), root = I(p["root"]), offset = V(p["offset"]), pos = V(p["pos"]), rootPos = V(p["rootPos"]), pitch = Fl(p["pitch"]) };
                }
                pv.chains[c] = C;
            }
            var a = (Dictionary<string, object>)d["arm"];
            pv.arm = new Limb
            {
                joint = I(a["joint"]), socket = V(a["socket"]), pole = V(a["pole"]), rest = V(a["rest"]), restAsked = V(a["restAsked"]),
                upper = Fl(a["upper"]), lower = Fl(a["forearm"]), extra = Fl(a["clubHeight"]), clubLeanDeg = Fl(a["clubLeanDeg"]), clubOutward = Fl(a["clubOutward"]),
                reachShare = a.TryGetValue("reachShare", out object ar) ? Fl(ar) : 0f, gaitShare = a.TryGetValue("gaitShare", out object ag) ? Fl(ag) : 0f,
            };
            var h = (Dictionary<string, object>)d["hind"];
            pv.hind = new Limb
            {
                joint = I(h["joint"]), socket = V(h["socket"]), pole = V(h["pole"]), rest = V(h["rest"]), restAsked = V(h["restAsked"]),
                upper = Fl(h["thigh"]), lower = Fl(h["shin"]), extra = Fl(h["hock"]), hockRollDeg = Fl(h["hockRollDeg"]), hockLeanDeg = Fl(h["hockLeanDeg"]),
                reachShare = h.TryGetValue("reachShare", out object hr) ? Fl(hr) : 0f, gaitShare = h.TryGetValue("gaitShare", out object hg) ? Fl(hg) : 0f,
            };
            if (pv.pos.Length != pv.n || pv.radii.Length != pv.n || pv.seg.Length != pv.n - 1)
                throw new FormatException("Wingwalker.preview.json: per-joint arrays do not match its joint count");
            return pv;
        }

        // a frame pitched p up (x right; CreatureSim.Basis for a forward in the midline plane): local -> world and back
        public static Vector3 Turn(float p, Vector3 o)
        {
            float c = Mathf.Cos(p), s = Mathf.Sin(p);
            return new Vector3(o.x, o.y * c + o.z * s, -o.y * s + o.z * c);
        }

        public static Vector3 Unturn(float p, Vector3 v)
        {
            float c = Mathf.Cos(p), s = Mathf.Sin(p);
            return new Vector3(v.x, v.y * c - v.z * s, v.y * s + v.z * c);
        }

        // = WingwalkerPreview.point_pitch (AttachedChain's PointRotation for pitch-only frames)
        public float PointPitch(int j, float oz, bool end)
        {
            if (end) oz = 0f;
            int a; float f;
            if (oz > 0f && j > 0) { a = j - 1; f = Mathf.Clamp01(1f - oz / Mathf.Max(1e-5f, seg[j - 1])); }
            else if (oz < 0f && j < n - 1) { a = j; f = Mathf.Clamp01(-oz / Mathf.Max(1e-5f, seg[j])); }
            else { a = Mathf.Min(j, n - 2); f = j == a ? 0f : 1f; }
            f = f * f * (3f - 2f * f);
            return pitch[a] + (pitch[a + 1] - pitch[a]) * f;
        }

        // = WingwalkerPreview.chain_solve / chain_weights: the spine as a flexible rod. Joint j goes to the target's height
        // (its z is not used: Wingwalker.py lays the body from the snout back with every segment its own length, so a joint's
        // place along the body follows from the heights - sliding along is the Ctrl drag); every other joint moves up / down by
        // its share of that move (ChainWeights: a smooth cosine falloff over `spread` joints either way, reaching 0 at the
        // nearest pinned joint on a side; the rigid head moves as one body), each segment at most kSteepestDeg steep (held
        // outward from j), then the joints laid out from joint 0's z back with each segment its own length - exactly what the
        // generator lays from these heights. `start`: the joints (x kept). `over` gets "joint (bend / limit)" for each joint
        // bent past its limit and further than it was (Wingwalker.py raises those limits to hold the shape).
        public const int kChainSpread = 10;
        const float kSteepestDeg = 75f;

        public static float BendFalloff(int k, int spread) => spread <= 0 || k >= spread ? 0f : 0.5f * (1f + Mathf.Cos(Mathf.PI * k / spread));

        public static float[] ChainWeights(int n, int j, int spread, ICollection<int> pins, int head)
        {
            bool inHead = head > 0 && j < head;
            int lead = inHead ? head - 1 : j, lo = -1, hi = n;
            if (pins != null)
                foreach (int p0 in pins)
                {
                    if (p0 < 0 || p0 >= n || p0 == j || inHead && p0 < head) continue;
                    int p = head > 0 && p0 < head ? head - 1 : p0;   // a pinned head joint pins the whole head
                    if (p < lead) lo = Mathf.Max(lo, p);
                    else if (p > lead) hi = Mathf.Min(hi, p);
                }
            var w = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (i == lead) w[i] = 1f;
                else if (i < lead) { if (i > lo) w[i] = BendFalloff(lead - i, lo < 0 ? spread : Mathf.Min(spread, lead - lo)); }
                else if (i < hi) w[i] = BendFalloff(i - lead, hi >= n ? spread : Mathf.Min(spread, hi - lead));
            }
            if (head > 0) for (int i = 0; i < Mathf.Min(head, n); i++) w[i] = w[head - 1];
            return w;
        }

        public Vector3[] ChainDrag(Vector3[] start, int j, Vector3 target, int spread, List<string> over, ICollection<int> pins = null)
        {
            int nn = start.Length;
            float dy = target.y - start[j].y, steep = Mathf.Sin(kSteepestDeg * Mathf.Deg2Rad);
            float[] w = ChainWeights(nn, j, spread, pins, rigidHead);
            var y = new float[nn];
            for (int i = 0; i < nn; i++) y[i] = start[i].y + dy * w[i];
            for (int i = j - 1; i >= 0; i--) { float m = seg[i] * steep; y[i] = y[i + 1] + Mathf.Clamp(y[i] - y[i + 1], -m, m); }
            for (int i = j + 1; i < nn; i++) { float m = seg[i - 1] * steep; y[i] = y[i - 1] + Mathf.Clamp(y[i] - y[i - 1], -m, m); }
            var P = new Vector3[nn];
            P[0] = new Vector3(start[0].x, y[0], start[0].z);
            for (int i = 1; i < nn; i++)
            {
                float L = seg[i - 1], d = y[i] - y[i - 1];
                P[i] = new Vector3(start[i].x, y[i], P[i - 1].z - Mathf.Sqrt(Mathf.Max(L * L - d * d, 0.0625f * L * L)));
            }
            if (over != null && bendLimit != null)
            {
                float[] b0 = Bends(start), b1 = Bends(P);
                for (int i = 0; i < nn; i++)
                    if (Mathf.Abs(b1[i]) > bendLimit[i] + 0.05f && Mathf.Abs(b1[i]) > Mathf.Abs(b0[i]) + 0.05f) over.Add($"{i} ({Mathf.Abs(b1[i]):F0} / {bendLimit[i]:F0} deg)");
            }
            return P;
        }

        // the frames' pitch for the joints moved start -> P: each joint's pitch turned by how much its segment toward the head
        // turned (joint 0 by its first segment's) - the sections and everything riding a joint turn with the bend
        public float[] BentPitch(Vector3[] start, Vector3[] P)
        {
            int nn = P.Length;
            var o = (float[])pitch.Clone();
            if (nn < 2) return o;
            float Seg(Vector3[] q, int i) => Mathf.Atan2(q[i - 1].y - q[i].y, q[i - 1].z - q[i].z);
            for (int i = 1; i < nn; i++) o[i] += Seg(P, i) - Seg(start, i);
            o[0] += Seg(P, 1) - Seg(start, 1);
            return o;
        }

        // per joint: the signed angle (deg) between its two segments in the midline plane (0 at the ends)
        public static float[] Bends(Vector3[] P)
        {
            var o = new float[P.Length];
            for (int i = 1; i < P.Length - 1; i++)
                o[i] = (Mathf.Atan2(P[i - 1].y - P[i].y, P[i - 1].z - P[i].z) - Mathf.Atan2(P[i].y - P[i + 1].y, P[i].z - P[i + 1].z)) * Mathf.Rad2Deg;
            return o;
        }

        // = drag_to_spine: a spine joint dragged to z -> its override arc
        public float DragToSpine(int j, float y, float z) =>
            arc[j] - ((y - pos[j].y) * Mathf.Sin(pitch[j]) + (z - pos[j].z) * Mathf.Cos(pitch[j]));

        // the joint's forward (toward the head) in the midline plane
        public Vector3 Forward(int j) => new Vector3(0f, Mathf.Sin(pitch[j]), Mathf.Cos(pitch[j]));

        // this preview with the body as the sim stands it (its spine joints and frames: the tail's first sway, the trunk's
        // grounding), every chain point and root marker re-carried on it - what the editor draws and maps drags against
        public WingwalkerPreview Posed(Vector3[] spine, float[] framePitch)
        {
            var o = (WingwalkerPreview)MemberwiseClone();
            o.pos = (Vector3[])spine.Clone(); o.pitch = (float[])framePitch.Clone();
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
            {
                Chain C = chains[c], N = new Chain { shift = C.shift, anchorArc = C.anchorArc, axialScale = C.axialScale, pts = new ChainPoint[C.pts.Length] };
                for (int k = 0; k < C.pts.Length; k++)
                {
                    ChainPoint q = C.pts[k];
                    int j = q.joint;
                    float pp = o.PointPitch(j, q.offset.z, k == 0 || k == C.pts.Length - 1);
                    float y = WingwalkerSkeletonOverrides.Dorsal(c) ? cy[j] + radii[j][0] : cy[j] - radii[j][radii[j].Length - 1];
                    N.pts[k] = new ChainPoint
                    {
                        joint = j, root = q.root, offset = q.offset, pitch = pp,
                        pos = o.pos[j] + Turn(pp, q.offset), rootPos = o.pos[j] + Turn(o.pitch[j], new Vector3(0f, y, 0f)),
                    };
                }
                o.chains[c] = N;
            }
            return o;
        }

        // = drag_to_chain: chain c's point k dragged to (y, z) on the midline, carried by `root` (the joint before the
        // pouch's shift) -> its override entry in the FINAL terms: final joint root + shift, the offset in its frame (the
        // point rides that joint through spine edits; no rescale applies to it, so one pass is exact)
        public WingwalkerSkeletonOverrides.Chain DragToChain(int c, int k, float y, float z, int root)
        {
            Chain C = chains[c];
            ChainPoint pt = C.pts[k];
            int j = Mathf.Clamp(root + C.shift, 0, n - 1);
            bool end = k == 0 || k == C.pts.Length - 1;
            var d = new Vector3(0f, y - pos[j].y, z - pos[j].z);
            float oz = j == pt.joint ? pt.offset.z : 0f;
            Vector3 o = d;
            for (int it = 0; it < 8; it++) { o = Unturn(PointPitch(j, oz, end), d); oz = o.z; }
            return new WingwalkerSkeletonOverrides.Chain { index = k, joint = j, height = o.y, along = o.z };
        }

        // joint j's section outline at `at` (preview space, scale 1): down the right side, back up the left
        public Vector3[] Outline(int j, Vector3 at)
        {
            int na = radii[j].Length;
            var o = new Vector3[2 * na - 1];
            for (int q = 0; q < o.Length; q++)
            {
                int i = q < na ? q : 2 * na - 2 - q;
                float side = q < na ? 1f : -1f, t = Mathf.PI * i / (na - 1), r = radii[j][i];
                o[q] = at + Turn(pitch[j], new Vector3(side * r * Mathf.Sin(t), cy[j] + r * Mathf.Cos(t), 0f));
            }
            return o;
        }

        public float HalfWidth(int j)
        {
            float w = 0f;
            for (int i = 0; i < radii[j].Length; i++) w = Mathf.Max(w, radii[j][i] * Mathf.Sin(Mathf.PI * i / (radii[j].Length - 1)));
            return w;
        }
    }

    // ------------------------------------------------------------------ the limbs as the game stands them (the real runtime)
    // A CreatureSim of the asset spawned on flat ground (CreatureRestPose.Sim's layout), ticked once (1 ms: the first tick
    // re-lays the spawned chain from the head back by the segments' own lengths and grounds it) and its bones written once
    // (CreatureFlight.WriteBones lays the walked wing arm: the wrist held up over the club's contact), read back into
    // preview space (+ spawnOffsetZ: joint 0 is the anchor of both). This is the creature as it stands in game.
    public sealed class WingwalkerPose
    {
        // one limb: socket (s), elbow / knee (m), wrist / hock (e), club contact / foot (c), its attach joint and frame
        // (spawnJointPos / spawnAttach: the attach joint at spawn, where the feet were planted - the rest point is laid there)
        public struct Limb { public int side, joint; public Vector3 s, m, e, c, jointPos, spawnJointPos; public Quaternion attach, spawnAttach; }
        public readonly Limb[][] limbs = { new Limb[2], new Limb[2] };   // [0 arm, 1 hind][0 left, 1 right]
        public Vector3[] spawnSpine;                                       // the spine joints at spawn (before the tick)
        public Vector3[] spine;                                            // the spine joints standing (after it)
        public float[] pitch;                                              // their frames' pitch (rad, forward above level)

        public static WingwalkerPose Build(CreatureSpecies asset, float offsetZ)
        {
            CreatureSpecies sp = UnityEngine.Object.Instantiate(asset);   // a fresh compile (the asset may have just been reimported)
            sp.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var sim = new CreatureSim(sp, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward, 1f, 1);
                var off = new Vector3(0f, 0f, offsetZ);
                int n = sim.Joints.Length;
                var k = new WingwalkerPose { spawnSpine = new Vector3[n], spine = new Vector3[n], pitch = new float[n] };
                for (int j = 0; j < n; j++) k.spawnSpine[j] = sim.Joints[j] + off;
                var spawnRot = (Quaternion[])sim.Rotations.Clone();
                sim.Tick(1e-3f, sim.Joints[0]);
                sim.WriteBoneWorld(new Matrix4x4[sim.Species.BoneCount], 0);
                for (int j = 0; j < n; j++)
                {
                    k.spine[j] = sim.Joints[j] + off;
                    Vector3 f = sim.Rotations[j] * Vector3.forward;
                    k.pitch[j] = Mathf.Atan2(f.y, Mathf.Sqrt(f.x * f.x + f.z * f.z));
                }
                CreatureSpecies rt = sp.Compiled.Runtime;
                var isArm = new bool[rt.legs.Length];
                for (int w = 0; w < rt.WingCount; w++) isArm[rt.wings[w].leg] = true;
                for (int l = 0; l < rt.legs.Length; l++)
                {
                    LegSpec s = rt.legs[l];
                    LegState st = sim.Legs[l];
                    k.limbs[isArm[l] ? 0 : 1][s.side < 0 ? 0 : 1] = new Limb
                    {
                        side = s.side, joint = s.attachJoint, s = st.shoulder + off, m = st.elbow + off, e = st.ankle + off, c = st.foot + off,
                        jointPos = sim.Joints[s.attachJoint] + off, attach = sim.Rotations[s.attachJoint],
                        spawnJointPos = k.spawnSpine[s.attachJoint], spawnAttach = spawnRot[s.attachJoint],
                    };
                }
                return k;
            }
            finally { UnityEngine.Object.DestroyImmediate(sp); }
        }
    }

    // ------------------------------------------------------------------ limb joints <-> limb overrides
    // The limb as four points (preview space) and the override values they make, in the right side's terms. The sim's
    // TwoBoneIK puts the elbow / knee on the socket-end line's point turned toward the pole made perpendicular to it, at the
    // distances the two bone lengths give: so bones |m - s| and |e - m| and a pole whose perpendicular points at m put the
    // middle joint exactly at m. The arm's end (the wrist) hangs over the contact by the club (FingerWing / CreatureFlight
    // .HandOffset: up clubHeight, back toward the socket clubHeight x tan clubLean, in by clubOutward); the hind leg's hock
    // stands over the foot along its own lean (CreatureLegs.AnkleLift), hock long.
    public static class WingwalkerLimbs
    {
        public struct Points { public Vector3 s, m, e, c; }
        public struct Values { public Vector3 socket, pole; public Vector2 rest; public float upper, lower, extra, clubLean, clubOutward; }
        public const float kMinBone = 0.05f, kMinExtra = 0.03f;   // m at scale 1: the shortest bone, club height / hock

        public static Points Of(WingwalkerPose.Limb a) => new Points { s = a.s, m = a.m, e = a.e, c = a.c };

        static Vector3 Mirror(Vector3 v, int side) { v.x *= side; return v; }

        // the pole that turns the middle joint to m: `pole` with its part perpendicular to the socket-end line turned toward m
        // (its length and its part along the line kept: the least change)
        public static Vector3 PoleFor(WingwalkerPose.Limb a, Points q, Vector3 pole)
        {
            Vector3 dir = (q.e - q.s).normalized;
            Vector3 u = Vector3.ProjectOnPlane(q.m - q.s, dir).normalized;
            Vector3 pw = a.attach * Mirror(pole, a.side);
            Vector3 nw = dir * Vector3.Dot(pw, dir) + u * Mathf.Max(1e-3f, Vector3.ProjectOnPlane(pw, dir).magnitude);
            return Mirror(Quaternion.Inverse(a.attach) * nw, a.side);
        }

        // the values these points make (li 0 arm, 1 hind); `pole` = the pole now in effect
        public static Values ValuesOf(int li, WingwalkerPose.Limb a, Points q, Vector3 pole)
        {
            Quaternion ia = Quaternion.Inverse(a.attach);
            var v = new Values
            {
                socket = Mirror(ia * (q.s - a.jointPos), a.side),
                upper = (q.m - q.s).magnitude, lower = (q.e - q.m).magnitude,
                pole = PoleFor(a, q, pole),
                extra = li == 0 ? q.e.y - q.c.y : (q.e - q.c).magnitude,
            };
            // the rest: the contact is the attach-frame rest point dropped straight down (flat ground; y ignored), so its
            // ground x, z are the frame's right and forward axes' ground parts times the rest's x and z - in the attach joint's
            // spawn frame: the feet are planted at spawn and stay there while the first tick re-lays the body
            Vector3 r = a.spawnAttach * Vector3.right, f = a.spawnAttach * Vector3.forward;
            float dx = q.c.x - a.spawnJointPos.x, dz = q.c.z - a.spawnJointPos.z, det = r.x * f.z - f.x * r.z;
            float x = (dx * f.z - f.x * dz) / det, z = (r.x * dz - dx * r.z) / det;
            v.rest = new Vector2(x * a.side, z);
            if (li == 0) Club(a, q, out v.clubLean, out v.clubOutward);
            return v;
        }

        // the club's angle from the wrist over its contact (CreatureFlight.HandOffset inverted, flat ground): the wrist is up
        // h, back toward the shoulder h x tan(lean) and in by `outward` from the contact (its back and in directions on the
        // ground, which need not be square: a 2 x 2 solve)
        public static void Club(WingwalkerPose.Limb a, Points q, out float leanDeg, out float outward)
        {
            Vector3 o = q.e - q.c;
            Vector3 back = Vector3.ProjectOnPlane(q.s - q.c, Vector3.up);
            back = back.sqrMagnitude > 1e-12f ? back.normalized : Vector3.ProjectOnPlane(a.attach * Vector3.back, Vector3.up).normalized;
            Vector3 inw = Vector3.ProjectOnPlane(a.attach * Vector3.right * -a.side, Vector3.up).normalized;
            float det = back.x * inw.z - back.z * inw.x;
            float b = Mathf.Abs(det) > 1e-6f ? (o.x * inw.z - o.z * inw.x) / det : Vector3.Dot(o, back);
            outward = Mathf.Abs(det) > 1e-6f ? (back.x * o.z - back.z * o.x) / det : 0f;
            leanDeg = Mathf.Atan2(b, Mathf.Max(1e-6f, o.y)) * Mathf.Rad2Deg;
        }

        // the wrist over a contact (CreatureFlight.HandOffset on flat ground)
        public static Vector3 WristOver(WingwalkerPose.Limb a, WingwalkerPreview.Limb arm, Vector3 s, Vector3 c, float h)
        {
            Vector3 back = Vector3.ProjectOnPlane(s - c, Vector3.up);
            back = back.sqrMagnitude > 1e-12f ? back.normalized : Vector3.ProjectOnPlane(a.attach * Vector3.back, Vector3.up).normalized;
            Vector3 o = Vector3.up * h + back * (h * Mathf.Tan(Mathf.Clamp(arm.clubLeanDeg, 0f, 80f) * Mathf.Deg2Rad));
            Vector3 inw = Vector3.ProjectOnPlane(a.attach * Vector3.right * -a.side, Vector3.up);
            if (arm.clubOutward > 0f && inw.sqrMagnitude > 1e-12f) o += inw.normalized * arm.clubOutward;
            return c + o;
        }

        // the contact under a wrist held h high (WristOver inverted: its back direction depends on the contact, a few passes)
        public static Vector3 ContactUnder(WingwalkerPose.Limb a, WingwalkerPreview.Limb arm, Vector3 s, Vector3 wrist, Vector3 guess)
        {
            float h = wrist.y - guess.y;
            Vector3 c = guess;
            for (int i = 0; i < 12; i++) c += wrist - WristOver(a, arm, s, c, h);
            c.y = guess.y;
            return c;
        }

        // the hock's direction from the foot (CreatureLegs.AnkleLift / Roll on flat ground): up leaned toward the body's
        // forward by the push-off roll for a foot behind the socket (hockRollDeg x its share of kRollAt x the reach) less the
        // standing slant hockLeanDeg
        public static Vector3 HockDir(WingwalkerPose.Limb a, WingwalkerPreview.Limb hind, Vector3 s, Vector3 c, float reach)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(a.attach * Vector3.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-10f) return Vector3.up;
            fwd.Normalize();
            float behind = Vector3.Dot(s - c, fwd) / Mathf.Max(1e-5f, reach);
            float ang = hind.hockRollDeg * Mathf.Deg2Rad * Mathf.Clamp01(behind / 0.35f) - hind.hockLeanDeg * Mathf.Deg2Rad;
            return Vector3.up * Mathf.Cos(ang) + fwd * Mathf.Sin(ang);
        }

        // the hind leg with its hock at e and its middle joint m kept: the foot on the ground under the hock along the hock's
        // lean (which depends on the foot: a few passes); the metatarsus takes the length that reaches the ground
        public static Vector3 FootUnder(WingwalkerPose.Limb a, WingwalkerPreview.Limb hind, Points q)
        {
            float reach = (q.m - q.s).magnitude + (q.e - q.m).magnitude;
            Vector3 c = q.c;
            for (int i = 0; i < 12; i++)
            {
                Vector3 d = HockDir(a, hind, q.s, c, reach);
                float y0 = c.y;
                c = q.e - d * ((q.e.y - y0) / Mathf.Max(0.05f, d.y));
                c.y = y0;
            }
            return c;
        }

        // the hock over foot c, hock long (the shin follows it: a few passes)
        public static Vector3 HockOver(WingwalkerPose.Limb a, WingwalkerPreview.Limb hind, Points q, Vector3 c, float hock)
        {
            Vector3 e = q.e;
            for (int i = 0; i < 12; i++)
            {
                float reach = (q.m - q.s).magnitude + (e - q.m).magnitude;
                e = c + HockDir(a, hind, q.s, c, reach) * hock;
            }
            return e;
        }

        // joint i (0 socket, 1 elbow / knee, 2 wrist / hock, 3 contact / foot) moved to `to`, the others kept. The arm: only
        // that joint moves - only the bones beside it change (a wrist drag: the forearm and the club, its contact held; a
        // contact drag: the club's height / angle, the wrist held). The hind leg's hock slides along its lean over the foot,
        // its foot follows the hock when the socket or the knee moves (the sim leans the hock from them)
        public static Points Move(int li, WingwalkerPose.Limb a, WingwalkerPreview.Limb pl, Points q, int i, Vector3 to)
        {
            float hock = (q.e - q.c).magnitude;
            switch (i)
            {
                case 0: q.s = to; break;
                case 1: q.m = to; break;
                case 2:
                    if (li == 0) q.e = to;
                    else
                    {
                        float t = Mathf.Max(kMinExtra, Vector3.Dot(to - q.c, (q.e - q.c).normalized));
                        q.e = HockOver(a, pl, new Points { s = q.s, m = q.m, e = q.c + (q.e - q.c).normalized * t, c = q.c }, q.c, t);
                    }
                    break;
                default:
                    to.y = q.c.y;
                    q.c = to;
                    if (li == 1) q.e = HockOver(a, pl, q, q.c, hock);
                    return q;
            }
            if (li == 1 && i < 2) q.c = FootUnder(a, pl, q);
            return q;
        }

        // sanity: bones long enough, the club / hock not collapsed, the elbow on the outer side of its socket-end line (arm) or
        // the knee ahead of it (hind) and a pole that agrees (Leg2Bone / DrakeLeg: a front limb's pole z < 0, a hind's > 0)
        public const float kElbowClear = 0.03f;   // m: the elbow at least this far outside the body's widest half-width
        public const float kMaxClubLean = 60f;    // deg: FingerWing.clubLeanDeg's range (WingwalkerOverrides.CLUB_LEAN_MAX)

        public static string Problem(int li, WingwalkerPose.Limb a, Points q, Values v, float bodyHalfWidth)
        {
            if (v.upper < kMinBone || v.lower < kMinBone) return $"bones at least {kMinBone * 100f:F0} cm";
            if (v.extra < kMinExtra) return li == 0 ? "the wrist must stay above the club's contact" : "the hock must stay above the foot";
            // (FingerWing.Validate: clubLeanDeg 0..60, clubOutward >= 0)
            if (li == 0 && v.clubLean < -0.05f) return "the club can't lean forward of straight under the wrist (drag the contact back toward the shoulder)";
            if (li == 0 && v.clubLean > kMaxClubLean) return $"the club leans at most {kMaxClubLean:F0} deg back from the wrist";
            if (li == 0 && v.clubOutward < -1e-3f) return "the club's contact can't come inside the wrist (drag it outward)";
            Vector3 dir = (q.e - q.s).normalized;
            Vector3 u = Quaternion.Inverse(a.attach) * Vector3.ProjectOnPlane(q.m - q.s, dir).normalized;
            if (li == 0 && (u.x * a.side < 0.05f || v.pole.z > -0.01f)) return "the elbow can't flip inward or forward";
            if (li == 0 && (Quaternion.Inverse(a.attach) * (q.m - a.jointPos)).x * a.side < bodyHalfWidth + kElbowClear) return "the elbow can't go inside the body";
            if (li == 1 && (u.z < 0.05f || v.pole.z < 0.01f)) return "the knee can't flip backward";
            return null;
        }

        // the limb carried by a spine edit (the editor's preview while a spine joint is dragged; the regenerated result replaces
        // it): the socket and the pole rigid with the attach joint (moved jointFrom -> jointTo, pitched by dPitch rad nose-up),
        // the contact / foot on the ground where the joint's frame carries it, the wrist / hock over it as before, the middle
        // joint by the sim's IK
        public static Points Ride(WingwalkerPose.Limb a, Points q, Vector3 pole, Vector3 jointFrom, Vector3 jointTo, float dPitch)
        {
            Quaternion R = Quaternion.AngleAxis(-dPitch * Mathf.Rad2Deg, Vector3.right);
            Vector3 Rigid(Vector3 p) => jointTo + R * (p - jointFrom);
            var o = new Points { s = Rigid(q.s) };
            o.c = Rigid(q.c); o.c.y = q.c.y;
            o.e = o.c + (q.e - q.c);
            o.m = TwoBoneIK.Solve(o.s, o.e, (q.m - q.s).magnitude, (q.e - q.m).magnitude, R * (a.attach * Mirror(pole, a.side)), out _);
            return o;
        }

        // the points mirrored to the other side (the body is symmetric about x = 0 in preview space)
        public static Points Mirrored(Points q)
        {
            Vector3 M(Vector3 p) => new Vector3(-p.x, p.y, p.z);
            return new Points { s = M(q.s), m = M(q.m), e = M(q.e), c = M(q.c) };
        }
    }

    // ------------------------------------------------------------------ the window and the Scene-view handles
    public sealed class WingwalkerSkeletonEditor : EditorWindow
    {
        const string kAsset = "Assets/TerrainGen/Config/Creatures/Wingwalker.asset";
        const string kPrefPython = "WingwalkerSkeletonEditor.python";
        const double kDebounce = 0.4;        // s: a regeneration waits this long after the last edit
        const float kFixTolerance = 0.0005f; // m: a chain point further than this from its drag is corrected and regenerated
        const int kFixPasses = 3;
        enum Kind { None, Spine, Chain, Root, Limb }
        static readonly string[][] kJointNames = { new[] { "shoulder", "elbow", "wrist", "club contact" }, new[] { "hip socket", "knee", "hock", "foot" } };

        [SerializeField] Vector3 origin = Vector3.zero;
        [SerializeField] float scale = 4f;
        [SerializeField] bool showSections = true;
        [SerializeField] Kind selKind = Kind.None;
        [SerializeField] int selChain, selIndex;      // Limb: selChain = limb x 2 + side, selIndex = its joint (0..3)

        WingwalkerSkeletonOverrides ov;
        WingwalkerMeasure measure;
        WingwalkerSkeleton sk;            // the overrides on the measurement (clamping, the selection's override values)
        WingwalkerPreview pv;
        WingwalkerPose pose;
        string loadError, poseError, staleNote, limbNote, regenError, chainNote, output = "";
        Vector2 outScroll;
        int dragGroup = -1;
        bool shiftDrag;
        // a spine drag: 0 bend (chain), 1 Shift = that joint up / down, 2 Ctrl = along the body (spacing)
        int spineMode;
        [SerializeField] int bendSpread = WingwalkerPreview.kChainSpread;
        [SerializeField] List<int> pins = new List<int>();   // spine joints that hold their height while the spine is bent
        [SerializeField] bool pinGirdles;                     // ... and the shoulders' and hips' joints
        [SerializeField] bool showHelp = true;
        // the rendered creature (WingwalkerCreaturePreview): built on each load / regenerate, re-posed only while dragging
        [SerializeField] bool showCreature = true, skeletonOnTop = true;
        [SerializeField] float seeThrough;
        WingwalkerCreaturePreview creature;
        string creatureError;
        // the overrides file as it was when the editor was opened (Revert); survives domain reloads, not closing the window
        [SerializeField] string openedText; [SerializeField] bool openedSet, openedExisted;
        WingwalkerOverridesHistory history;
        string savedJson;                  // ov's JSON as last loaded / saved: Save writes only a real change
        WingwalkerPreview view;            // what is drawn: the preview, or it re-posed on the spine edit in hand
        Vector3[] chainStart, chainHold;   // the spine at the drag's start / as the bend puts it (until the regenerated preview)
        float[] liftStart; bool[] liftHad;
        bool chainFix;                     // after the regeneration: each moved joint's height checked against chainHold
        static readonly int kHash = "WingwalkerSkeletonEditor".GetHashCode();

        // the edit shown until the regenerated preview replaces it
        Kind holdKind = Kind.None; int holdChain, holdIndex, holdRoot; Vector3 holdPos;
        int holdLimb = -1; WingwalkerLimbs.Points holdPts;      // holdLimb = limb x 2 + side
        // a drag target re-checked after each regeneration (a chain point: refined; a limb joint: reported)
        bool fixActive; int fixChain, fixIndex, fixRoot, fixPass; float fixY, fixZ;
        bool fixSpine, fixLift;   // a spine joint's drag (along the body, or up / down): fixIndex its joint, fixY / fixZ its target
        bool limbCheck; int checkLimb, checkJoint; Vector3 checkPos;
        // the background regeneration
        Thread regen;
        volatile bool regenDone;
        VesperTunerPython.Result regenResult;
        double regenDue = -1;

        static string TG => Path.GetFullPath("Assets/TerrainGen");
        static string GenDir => Path.Combine(TG, "Tools~", "SpeciesGen");
        static string OverridesPath => Path.Combine(GenDir, "Wingwalker.overrides.json");
        static string PreviewPath => Path.Combine(GenDir, "Wingwalker.preview.json");
        static string HistoryDir => Path.Combine(GenDir, "WingwalkerOverridesHistory");
        bool Busy => regen != null || regenDue >= 0;

        [MenuItem("Marching Cubes/Wingwalker Skeleton Editor")]
        static void Open() => GetWindow<WingwalkerSkeletonEditor>("Wingwalker Skeleton");

        void OnEnable()
        {
            ov = CreateInstance<WingwalkerSkeletonOverrides>();
            ov.hideFlags = HideFlags.HideAndDontSave;
            history = new WingwalkerOverridesHistory(OverridesPath, HistoryDir);
            if (!openedSet)
            {
                openedExisted = File.Exists(OverridesPath);
                openedText = openedExisted ? File.ReadAllText(OverridesPath) : "";
                openedSet = true;
            }
            try { history.Snapshot(); }   // the state as opened is in the history before anything changes it
            catch (Exception e) { Debug.LogError("Wingwalker Skeleton Editor: could not keep a history copy in " + HistoryDir + ": " + e.Message); }
            Reload();
            SceneView.duringSceneGui += OnSceneGui;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.update += Poll;
        }

        void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.update -= Poll;
            DisposeCreature();   // (also before a domain reload: nothing of it outlives the window)
            if (ov != null) { Undo.ClearUndo(ov); DestroyImmediate(ov); }
            SceneView.RepaintAll();
        }

        void Reload()
        {
            loadError = null;
            try
            {
                measure = WingwalkerMeasure.Load(Path.Combine(GenDir, "WingwalkerMeasure.json"));
                ov.FromJson(File.Exists(OverridesPath) ? File.ReadAllText(OverridesPath) : "", measure);
                savedJson = ov.ToJson();
                Rebuild();
            }
            catch (Exception e) { loadError = e.Message; measure = null; sk = null; }
            LoadPreview();
            SceneView.RepaintAll();
        }

        void LoadPreview()
        {
            pv = null; pose = null; poseError = staleNote = null;
            DisposeCreature();
            if (!File.Exists(PreviewPath)) { poseError = "No Wingwalker.preview.json yet: press Apply (it runs Wingwalker.py, which writes it)."; return; }
            try { pv = WingwalkerPreview.Load(PreviewPath); }
            catch (Exception e) { poseError = "Wingwalker.preview.json: " + e.Message; return; }
            var asset = AssetDatabase.LoadAssetAtPath<CreatureSpecies>(kAsset);
            if (asset == null) { poseError = kAsset + " not found"; return; }
            try { pose = WingwalkerPose.Build(asset, pv.spawnOffsetZ); }
            catch (Exception e) { poseError = "Could not stand the creature up: " + e.Message; return; }
            BuildCreature(asset);
            // the preview and the asset come from the same run: their spawn spines agree (else the asset was regenerated
            // without the preview, or by an older Wingwalker.py)
            float worst = 0f;
            for (int j = 0; j < Mathf.Min(pv.n, pose.spawnSpine.Length); j++) worst = Mathf.Max(worst, (pose.spawnSpine[j] - pv.spawnPos[j]).magnitude);
            if (pose.spawnSpine.Length != pv.n || worst > 1e-3f)
            {
                staleNote = $"The preview and {Path.GetFileName(kAsset)} disagree (spine off by {worst * 1000f:F1} mm): press Apply.";
                return;
            }
            // draw and map against the body as the sim stands it (the preview's own standing layout differs by the first
            // tick's grounding and tail sway: a centimetre or so)
            pv = pv.Posed(pose.spine, pose.pitch);
        }

        void Rebuild() { if (measure != null) sk = WingwalkerSkeleton.Build(measure, ov); }

        // the rendered creature from the asset as it is now (once per load / regenerate; off: nothing built)
        void BuildCreature(CreatureSpecies asset)
        {
            DisposeCreature();
            if (!showCreature || asset == null || pv == null) return;
            var mat = AssetDatabase.LoadAssetAtPath<Material>(WingwalkerCreaturePreview.kMaterial);
            if (mat == null) { creatureError = WingwalkerCreaturePreview.kMaterial + " not found: the creature is not drawn."; return; }
            try
            {
                creature = WingwalkerCreaturePreview.Build(asset, mat, pv.spawnOffsetZ);
                creature.Place(origin, scale);
                creature.SetSeeThrough(seeThrough);
            }
            catch (Exception e) { creature = null; creatureError = "Could not build the creature's skin: " + e.Message; }
        }

        void DisposeCreature()
        {
            creatureError = null;
            if (creature == null) return;
            creature.Dispose();
            creature = null;
        }

        // the creature placed and posed as the skeleton is drawn: the regenerated result as built, or - an edit in hand - its
        // bones riding the dragged skeleton (spine joints moved and turned, limb segments turned onto the dragged ones)
        void UpdateCreature()
        {
            if (creature == null) return;
            creature.Visible = showCreature;
            creature.Place(origin, scale);
            creature.SetSeeThrough(seeThrough);
            bool spineHeld = holdKind == Kind.Spine || chainHold != null;
            if (pv == null || !spineHeld && holdLimb < 0) { creature.ResetPose(); return; }
            UpdateView();
            var P = new Vector3[pv.n];
            for (int j = 0; j < pv.n; j++) P[j] = SpinePos(j);
            WingwalkerLimbs.Points[] limbs = null;
            if (pose != null)
            {
                limbs = new WingwalkerLimbs.Points[4];
                for (int ls = 0; ls < 4; ls++) limbs[ls] = LimbPts(ls / 2, ls % 2);
            }
            creature.Pose(pv.pos, pv.pitch, P, View.pitch, limbs);
        }

        // write the overrides when they changed - through the history: the state it replaces is kept first
        void Save()
        {
            string json = ov.ToJson();
            if (json == savedJson) return;
            try { history.Save(json); savedJson = json; }
            catch (Exception e) { Debug.LogError("Wingwalker Skeleton Editor: could not write " + OverridesPath + " (or its history copy): " + e.Message); }
        }

        void ClearHolds()
        {
            holdKind = Kind.None; holdLimb = -1; fixActive = limbCheck = fixSpine = chainFix = false; chainHold = null; chainNote = null;
        }

        // a state from the history is now in the file (Undo / Redo / Revert): edit it from here, regenerate
        void ApplyState(string text, string what)
        {
            ClearHolds();
            Record(what);
            try { ov.FromJson(text, measure); }
            catch (Exception e) { Debug.LogError("Wingwalker Skeleton Editor: " + what + ": " + e.Message); Reload(); return; }
            savedJson = ov.ToJson();
            output = what + ": " + OverridesPath;
            Rebuild();
            regenDue = EditorApplication.timeSinceStartup;
            Repaint(); SceneView.RepaintAll();
        }

        void UndoLast()
        {
            Save();   // (an edit not yet written is a state too)
            string t = history.Undo();
            if (t != null) ApplyState(t, "Undo last change");
        }

        void RedoNext()
        {
            string t = history.Redo();
            if (t != null) ApplyState(t, "Redo");
        }

        void RevertToOpened()
        {
            if (!openedExisted || openedText == null) return;
            Save();
            history.Save(openedText);   // a new state like any edit: Undo brings the reverted one back
            ApplyState(openedText, "Revert to when the editor was opened");
        }

        // the joints a spine bend holds: the user's pins, and the girdles' joints when asked
        List<int> PinSet()
        {
            var o = new List<int>(pins);
            if (pinGirdles && pv != null) { o.Add(pv.arm.joint); o.Add(pv.hind.joint); }
            return o;
        }

        bool IsPinned(int j) => pins.Contains(j) || pinGirdles && pv != null && (j == pv.arm.joint || j == pv.hind.joint);

        // an edit is done (mouse-up, a number field, Reset, Undo): save it and regenerate shortly
        void Commit(double delay = kDebounce)
        {
            Rebuild(); Save();
            regenDue = EditorApplication.timeSinceStartup + delay;
            Repaint(); SceneView.RepaintAll();
        }

        void OnUndoRedo()
        {
            if (ov == null) return;
            ClearHolds();
            Commit();
        }

        void Record(string what) => Undo.RecordObject(ov, what);

        // ---------------------------------------------------------------- the background regeneration
        void Poll()
        {
            if (regen != null)
            {
                if (!regenDone) return;
                regen = null;
                FinishRegen(regenResult);
            }
            if (regenDue >= 0 && EditorApplication.timeSinceStartup >= regenDue && GUIUtility.hotControl == 0) StartRegen();
        }

        void StartRegen()
        {
            regenDue = -1;
            Save();
            string py = EditorPrefs.GetString(kPrefPython, ""), script = Path.Combine(GenDir, "Wingwalker.py"), tg = TG;
            string kit = VesperTunerPython.KitScripts(null, Path.GetDirectoryName(Path.GetFullPath("Assets")));
            regenDone = false;
            // a dedicated thread (not the thread pool: the repo's rule for blocking workers); python only, no Unity calls
            regen = new Thread(() =>
            {
                VesperTunerPython.Result r;
                try { r = VesperTunerPython.Run(py, kit, script, tg); }
                catch (Exception e) { r = new VesperTunerPython.Result { Error = "Could not run python: " + e.Message }; }
                regenResult = r;
                regenDone = true;
            }) { IsBackground = true, Name = "Wingwalker.py" };
            regen.Start();
            Repaint();
        }

        void FinishRegen(VesperTunerPython.Result r)
        {
            output = r.ToString();
            if (!r.Ok)
            {
                holdKind = Kind.None; holdLimb = -1; fixActive = limbCheck = fixSpine = chainFix = false; chainHold = null;
                // shown in the window and the Scene view until a run succeeds: the asset and the drawing are the last good run's
                string[] lines = output.Replace("\r", "").Split('\n');
                regenError = "Wingwalker.py FAILED - the last edit was NOT applied (the creature and the drawing are the last good run's; "
                             + "the edit is still in Wingwalker.overrides.json: press Undo last change, or change it):\n"
                             + string.Join("\n", lines, Mathf.Max(0, lines.Length - 8), Mathf.Min(8, lines.Length)).Trim();
                Debug.LogError("Wingwalker Skeleton Editor: Wingwalker.py failed - the edit was not applied\n" + output);
                Repaint(); SceneView.RepaintAll(); return;
            }
            regenError = null;
            AssetDatabase.ImportAsset(kAsset, ImportAssetOptions.ForceUpdate);
            bool settled = regenDue < 0;   // no newer edit waiting: show the real result
            if (settled) { holdKind = Kind.None; holdLimb = -1; }
            Vector3[] chainWant = chainHold;
            if (settled) chainHold = null;
            LoadPreview();
            output += "\nReimported " + kAsset + (EditorApplication.isPlaying ? " - respawn the creature (or restart play mode) to see it." : ".");
            if (fixActive && pv != null && settled)
            {
                Vector3 got = pv.chains[fixChain].pts[fixIndex].pos;
                float err = new Vector2(got.y - fixY, got.z - fixZ).magnitude;
                if (err > kFixTolerance && ++fixPass < kFixPasses)
                {
                    // off the drag (a chain point is written in the final terms, so one pass is exact unless its neighbours
                    // held it): the same drag on the new preview, regenerated again (the
                    // drag's own Undo step already holds the state before it)
                    ov.SetChain(fixChain, pv.DragToChain(fixChain, fixIndex, fixY, fixZ, fixRoot));
                    output += $"\n{WingwalkerSkeletonOverrides.ChainNames[fixChain]} {fixIndex}: {err * 1000f:F2} mm off the drag - refined, regenerating.";
                    Commit(0);
                }
                else
                {
                    if (err > kFixTolerance) output += $"\n{WingwalkerSkeletonOverrides.ChainNames[fixChain]} {fixIndex}: {err * 1000f:F1} mm off the drag (held by its neighbours).";
                    fixActive = false;
                }
            }
            if (fixSpine && pv != null && settled)
            {
                int j = fixIndex;
                Vector3 got = pv.pos[j], want = new Vector3(0f, fixY, fixZ);
                float err = fixLift ? got.y - want.y : Vector3.Dot(got - want, pv.Forward(j));
                if (Mathf.Abs(err) > kFixTolerance && ++fixPass < kFixPasses)
                {
                    // the profile around the joint moved with it (its section and height are re-sampled at the new arc; the
                    // standing layout follows the segments): the same drag on the new preview, regenerated again
                    if (fixLift) ov.SetLift(j, pv.lift[j] - err);
                    else { ov.SetSpine(j, pv.arc[j] + err); ov.SetSpine(j, WingwalkerSkeleton.ClampArcs(measure, ov)[j]); }   // ahead of the target: a longer arc
                    output += $"\nspine joint {j}: {err * 1000f:F2} mm off the drag - refined, regenerating.";
                    Commit(0);
                }
                else
                {
                    if (Mathf.Abs(err) > kFixTolerance) output += $"\nspine joint {j}: {err * 1000f:F1} mm off the drag (held by its neighbours).";
                    fixSpine = false;
                }
            }
            if (chainFix && pv != null && settled && chainWant != null && liftStart != null && chainWant.Length == pv.n)
            {
                // the bend's heights as the sim stands it (its grounding differs from the layout by a little): each moved
                // joint's nudge corrected by its miss, regenerated again (the drag's own Undo step holds the state before it)
                float worst = 0f;
                for (int i = 0; i < pv.n; i++) if (ov.HasLift(i)) worst = Mathf.Max(worst, Mathf.Abs(pv.pos[i].y - chainWant[i].y));
                if (worst > kFixTolerance && ++fixPass < kFixPasses)
                {
                    for (int i = 0; i < pv.n; i++) if (ov.HasLift(i)) ov.SetLift(i, ov.LiftOf(i) - (pv.pos[i].y - chainWant[i].y));
                    output += $"\nspine bend: {worst * 1000f:F2} mm off the drag - refined, regenerating.";
                    chainHold = chainWant;
                    Commit(0);
                }
                else
                {
                    if (worst > kFixTolerance) output += $"\nspine bend: {worst * 1000f:F1} mm off the drag.";
                    chainFix = false;
                }
            }
            limbNote = null;
            if (limbCheck && pose != null && settled)
            {
                WingwalkerPose.Limb a = pose.limbs[checkLimb / 2][checkLimb % 2];
                Vector3 got = checkJoint == 0 ? a.s : checkJoint == 1 ? a.m : checkJoint == 2 ? a.e : a.c;
                float err = (got - checkPos).magnitude;
                if (err > 1e-3f)
                    limbNote = $"The {kJointNames[checkLimb / 2][checkJoint]} landed {err * 100f:F1} cm from where it was put"
                             + (checkLimb / 2 == 0 && (pv.arm.rest - pv.arm.restAsked).sqrMagnitude > 1e-8f || checkLimb / 2 == 1 && (pv.hind.rest - pv.hind.restAsked).sqrMagnitude > 1e-8f
                                ? " (the gait pulled the contact in to its reach)." : ".");
                limbCheck = false;
            }
            Repaint(); SceneView.RepaintAll();
        }

        // ---------------------------------------------------------------- what is drawn (the preview, or the edit in hand)
        Vector3 SpinePos(int j) => chainHold != null && chainHold.Length == pv.n ? chainHold[j] : holdKind == Kind.Spine && holdIndex == j ? holdPos : pv.pos[j];

        Vector3 ChainPos(int c, int p) => (holdKind == Kind.Chain || holdKind == Kind.Root) && holdChain == c && holdIndex == p ? holdPos : View.chains[c].pts[p].pos;

        WingwalkerPreview View => view ?? pv;

        // the preview re-posed on the spine as drawn: a spine edit in hand turns every frame by its bend, so the sections stay
        // square to the bent spine and the fin / pouch points ride their joints (what the regenerated creature will look like)
        void UpdateView()
        {
            view = pv;
            if (pv == null || holdKind != Kind.Spine && chainHold == null) return;
            var P = new Vector3[pv.n];
            for (int j = 0; j < pv.n; j++) P[j] = SpinePos(j);
            view = pv.Posed(P, pv.BentPitch(pv.pos, P));
        }

        int ChainRootJoint(int c, int p) => holdKind == Kind.Root && holdChain == c && holdIndex == p ? holdRoot : pv.chains[c].pts[p].joint;

        bool IsEnd(int c, int p) => p == 0 || p == pv.chains[c].pts.Length - 1;

        Vector3 RootMarker(int c, int p)
        {
            int j = ChainRootJoint(c, p);
            WingwalkerPreview v = View;
            if (j == v.chains[c].pts[p].joint) return v.chains[c].pts[p].rootPos;
            float y = WingwalkerSkeletonOverrides.Dorsal(c) ? v.cy[j] + v.radii[j][0] : v.cy[j] - v.radii[j][v.radii[j].Length - 1];
            return v.pos[j] + WingwalkerPreview.Turn(v.pitch[j], new Vector3(0f, y, 0f));
        }

        // a limb's points as drawn: the edit in hand (its side, and the other side mirrored), else the sim's
        WingwalkerLimbs.Points LimbPts(int li, int side)
        {
            if (holdLimb >= 0 && holdLimb / 2 == li) return holdLimb % 2 == side ? holdPts : WingwalkerLimbs.Mirrored(holdPts);
            WingwalkerPose.Limb a = pose.limbs[li][side];
            if (holdKind == Kind.Spine || chainHold != null)
            {
                // a spine edit in hand: the limb rides its attach joint (the regenerated result replaces this)
                int j = a.joint, k = Mathf.Max(1, j);
                float Pitch(Vector3 front, Vector3 back) => Mathf.Atan2(front.y - back.y, front.z - back.z);
                float dp = Pitch(SpinePos(k - 1), SpinePos(k)) - Pitch(pv.pos[k - 1], pv.pos[k]);
                return WingwalkerLimbs.Ride(a, WingwalkerLimbs.Of(a), (li == 0 ? pv.arm : pv.hind).pole, pv.pos[j], SpinePos(j), dp);
            }
            return WingwalkerLimbs.Of(a);
        }

        static Vector3 Pt(WingwalkerLimbs.Points q, int i) => i == 0 ? q.s : i == 1 ? q.m : i == 2 ? q.e : q.c;

        // ---------------------------------------------------------------- the window
        void OnGUI()
        {
            if (loadError != null)
            {
                EditorGUILayout.HelpBox(loadError, MessageType.Error);
                if (GUILayout.Button("Reload")) Reload();
                return;
            }
            if (sk == null) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                EditorGUILayout.HelpBox("The skeleton is drawn and edited in edit mode only.", MessageType.Info);
            if (poseError != null) EditorGUILayout.HelpBox(poseError, MessageType.Warning);
            if (staleNote != null) EditorGUILayout.HelpBox(staleNote, MessageType.Warning);
            if (regenError != null) EditorGUILayout.HelpBox(regenError, MessageType.Error);
            if (limbNote != null) EditorGUILayout.HelpBox(limbNote, limbNote.StartsWith("Held") ? MessageType.Warning : MessageType.Info);
            if (chainNote != null) EditorGUILayout.HelpBox(chainNote, MessageType.Warning);
            if (creatureError != null) EditorGUILayout.HelpBox(creatureError, MessageType.Warning);
            if (pv != null) foreach (string w in ReachNotes()) EditorGUILayout.HelpBox(w, MessageType.Warning);
            showHelp = EditorGUILayout.Foldout(showHelp, "Controls", true);
            if (showHelp)
                EditorGUILayout.HelpBox("SPINE - drag a joint: the spine bends like a flexible rod; the neighbours follow over 'Bend spread' "
                                        + "joints either way, every segment keeps its length. The sections turn with it and the fin, throat "
                                        + "skin and limbs ride it while you drag. (A hump: drag joint 12 or 13 up.)\n"
                                        + "  Shift+drag = only that joint up / down.   Ctrl+drag = slide it along the body.\n"
                                        + "  Pin a joint (select it, tick Pin) or tick 'Hold shoulders and hips' and the bend stops there.\n"
                                        + "LIMBS - drag a joint: only the bones beside it change; both sides mirror. Club contact = the club's "
                                        + "height and angle; wrist = forearm and club.\n"
                                        + "SAVING - every change is saved. Undo last change / Redo step through the saved states (also after "
                                        + "closing the window); Revert goes back to how it was when you opened this window. Every replaced "
                                        + "state is kept in WingwalkerOverridesHistory/.", MessageType.None);
            bendSpread = EditorGUILayout.IntSlider(new GUIContent("Bend spread (joints)", "How many joints either way a spine drag bends over (0: only the dragged joint moves)"), bendSpread, 0, pv != null ? pv.n : 44);
            pinGirdles = EditorGUILayout.Toggle(new GUIContent("Hold shoulders and hips", "A spine bend stops at the wing arms' and hind legs' joints (they keep their height)"), pinGirdles);
            if (pins.Count > 0)
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Pinned joints: " + string.Join(", ", pins), EditorStyles.miniLabel);
                    if (GUILayout.Button("Unpin all", GUILayout.Width(80))) { pins.Clear(); SceneView.RepaintAll(); }
                }

            EditorGUI.BeginChangeCheck();
            origin = EditorGUILayout.Vector3Field("Spot (ground under the body's middle)", origin);
            scale = Mathf.Max(0.1f, EditorGUILayout.FloatField("Scale", scale));
            showSections = EditorGUILayout.Toggle("Section outlines", showSections);
            bool hadCreature = showCreature;
            showCreature = EditorGUILayout.Toggle(new GUIContent("Show creature", "The real skin (the game's mesh, material and skinning) standing as the skeleton is drawn; rebuilt after each change"), showCreature);
            using (new EditorGUI.DisabledScope(!showCreature))
            {
                skeletonOnTop = EditorGUILayout.Toggle(new GUIContent("Skeleton on top (X-ray)", "Draw the joints and lines over the skin (off: the skin hides what is inside it; the joints stay clickable)"), skeletonOnTop);
                seeThrough = EditorGUILayout.Slider(new GUIContent("See-through", "Dissolve the skin through a fine dither (0: solid)"), seeThrough, 0f, 0.9f);
            }
            if (showCreature && !hadCreature && creature == null && pv != null && pose != null) BuildCreature(AssetDatabase.LoadAssetAtPath<CreatureSpecies>(kAsset));
            if (EditorGUI.EndChangeCheck()) { UpdateCreature(); SceneView.RepaintAll(); }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Spot = Scene view pivot") && SceneView.lastActiveSceneView != null)
                { Vector3 p = SceneView.lastActiveSceneView.pivot; origin = new Vector3(p.x, 0f, p.z); SceneView.RepaintAll(); }
                if (GUILayout.Button("Frame skeleton") && SceneView.lastActiveSceneView != null)
                    SceneView.lastActiveSceneView.Frame(new Bounds(origin + Vector3.up * scale * 0.8f, Vector3.one * scale * 5f), false);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Selected", EditorStyles.boldLabel);
            if (pv != null) DrawSelection();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Overrides: {ov.spine.Count} spine, {ov.spineHeight.Count} height, {ov.fin.Count} fin, {ov.pouch.Count} pouch, {ov.keel.Count} keel"
                                       + (ov.arm.Count > 0 ? $", arm {ov.arm.Count}" : "") + (ov.hind.Count > 0 ? $", hind {ov.hind.Count}" : ""), EditorStyles.miniLabel);
            EditorGUILayout.LabelField(OverridesPath, EditorStyles.miniLabel);
            // the safety net: no button here clears the user's edits; every replaced state is in the history
            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.enabled = GUIUtility.hotControl == 0 && history.CanUndo;
                if (GUILayout.Button(new GUIContent("Undo last change", "Back one saved state (repeatable; works after closing and reopening the window)"))) UndoLast();
                GUI.enabled = GUIUtility.hotControl == 0 && history.CanRedo;
                if (GUILayout.Button(new GUIContent("Redo", "Forward again after Undo"))) RedoNext();
                GUI.enabled = true;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.enabled = openedExisted && File.Exists(OverridesPath) && File.ReadAllText(OverridesPath) != openedText;
                if (GUILayout.Button(new GUIContent("Revert to when I opened the editor", "The overrides as they were when this window opened (undoable: Undo brings the changes back)"))) RevertToOpened();
                GUI.enabled = true;
                if (GUILayout.Button(new GUIContent("Reload from disk", "Read the overrides file again (after editing it by hand)"), GUILayout.Width(110))) Reload();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"{history.Count} saved states kept (the last {WingwalkerOverridesHistory.kKeep})", EditorStyles.miniLabel);
                if (GUILayout.Button("Show history folder", EditorStyles.miniButton, GUILayout.Width(120)) && Directory.Exists(HistoryDir)) EditorUtility.RevealInFinder(HistoryDir);
            }

            EditorGUILayout.Space();
            string py = EditorPrefs.GetString(kPrefPython, "");
            string npy = EditorGUILayout.TextField(new GUIContent("Python (optional)", "Empty: python on PATH, else py -3"), py);
            if (npy != py) EditorPrefs.SetString(kPrefPython, npy);
            GUI.enabled = regen == null;
            if (GUILayout.Button("Apply (run Wingwalker.py, reimport the asset)", GUILayout.Height(26))) Commit(0);
            GUI.enabled = true;
            if (Busy) EditorGUILayout.LabelField("updating... (Wingwalker.py)", EditorStyles.miniBoldLabel);
            outScroll = EditorGUILayout.BeginScrollView(outScroll, GUILayout.MinHeight(80));
            EditorGUILayout.TextArea(output, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        static string F3(Vector3 v) => $"({v.x:F3}, {v.y:F3}, {v.z:F3})";

        // a limb standing past the gait's share of its reach (the edit in hand: its own stretch, else the generator's figure)
        List<string> ReachNotes()
        {
            var o = new List<string>();
            for (int li = 0; li < 2; li++)
            {
                WingwalkerPreview.Limb pl = li == 0 ? pv.arm : pv.hind;
                if (pl.gaitShare <= 0f) continue;
                float share = pl.reachShare;
                if (holdLimb >= 0 && holdLimb / 2 == li) share = (holdPts.e - holdPts.s).magnitude / Mathf.Max(1e-5f, (holdPts.m - holdPts.s).magnitude + (holdPts.e - holdPts.m).magnitude);
                if (share > pl.gaitShare + 1e-4f)
                    o.Add($"The {(li == 0 ? "wing arm" : "hind leg")} stands at {share * 100f:F0} % of its reach (the gait keeps a tuned stance within {pl.gaitShare * 100f:F0} %): "
                          + "it is built as you put it, but it may re-step or tiptoe while standing - bring the " + (li == 0 ? "club contact" : "foot") + " in or lengthen the bones.");
            }
            return o;
        }

        void DrawSelection()
        {
            if (selKind == Kind.None) { EditorGUILayout.LabelField("Click a joint in the Scene view.", EditorStyles.miniLabel); return; }
            if (selKind == Kind.Spine)
            {
                int j = selIndex;
                bool has = ov.TryGetSpine(j, out _), hasLift = ov.HasLift(j);
                EditorGUILayout.LabelField($"Spine joint {j}" + (has || hasLift ? " (overridden)" : " (measured)") + "  - drag: bend; Shift+drag: up / down; Ctrl+drag: along the body");
                EditorGUI.BeginChangeCheck();
                float a = EditorGUILayout.FloatField("Arc from snout (m, scale 1)", sk.s1[j]);
                if (EditorGUI.EndChangeCheck()) { Record("Move Wingwalker joint"); ov.SetSpine(j, a); ov.SetSpine(j, WingwalkerSkeleton.ClampArcs(measure, ov)[j]); Commit(); }
                EditorGUI.BeginChangeCheck();
                float dy = EditorGUILayout.FloatField("Height nudge (m, on the final profile)", ov.LiftOf(j));
                if (EditorGUI.EndChangeCheck()) { Record("Lift Wingwalker joint"); ov.SetLift(j, dy); Commit(); }
                EditorGUILayout.LabelField($"measured arc {sk.s0[j]:F4}; segments {Seg(j - 1)} | {Seg(j)}; at rest {F3(pv.pos[j])} ({pv.pos[j].y:F3} m high)", EditorStyles.miniLabel);
                bool pin = pins.Contains(j);
                bool npin = EditorGUILayout.Toggle(new GUIContent("Pin (holds its height while you bend the spine)", "The bend stops at a pinned joint"), pin);
                if (npin != pin) { if (npin) pins.Add(j); else pins.Remove(j); pins.Sort(); SceneView.RepaintAll(); }
                GUI.enabled = has || hasLift;
                if (GUILayout.Button("Reset joint")) { Record("Reset Wingwalker joint"); ov.ClearSpine(j); ov.ClearLift(j); Commit(); }
                GUI.enabled = true;
                return;
            }
            if (selKind == Kind.Limb)
            {
                int li = selChain / 2, side = selChain % 2;
                WingwalkerSkeletonOverrides.Limb L = ov.LimbOf(li);
                WingwalkerPreview.Limb pl = li == 0 ? pv.arm : pv.hind;
                string[] fn = WingwalkerSkeletonOverrides.LimbFields[li];
                EditorGUILayout.LabelField($"{(li == 0 ? "Wing arm" : "Hind leg")} {(side == 0 ? "L" : "R")}: {kJointNames[li][selIndex]}" + (L.Count > 0 ? $" ({L.Count} overridden)" : " (tuned)") + " - both sides mirror");
                if (pose != null)
                {
                    WingwalkerLimbs.Points q = LimbPts(li, side);
                    for (int i = 0; i < 4; i++) EditorGUILayout.LabelField($"  {kJointNames[li][i]} {F3(Pt(q, i))}", EditorStyles.miniLabel);
                    WingwalkerLimbs.Values v = WingwalkerLimbs.ValuesOf(li, pose.limbs[li][side], q, pl.pole);
                    EditorGUILayout.LabelField($"  {fn[0]} {v.upper:F3} m, {fn[1]} {v.lower:F3} m, {fn[2]} {v.extra:F3} m", EditorStyles.miniBoldLabel);
                    EditorGUILayout.LabelField($"  socket {F3(v.socket)}, pole {F3(v.pole)}, rest ({v.rest.x:F3}, {v.rest.y:F3})", EditorStyles.miniLabel);
                }
                EditorGUILayout.LabelField($"  in the asset: {fn[0]} {pl.upper:F3}, {fn[1]} {pl.lower:F3}, {fn[2]} {pl.extra:F3}, pole {F3(pl.pole)}", EditorStyles.miniLabel);
                GUI.enabled = L.Count > 0;
                if (GUILayout.Button("Reset " + (li == 0 ? "wing arms" : "hind legs"))) { Record("Reset Wingwalker limb"); L.Clear(); Commit(); }
                GUI.enabled = true;
                return;
            }
            int c = selChain, p = selIndex;
            bool hc = ov.TryGetChain(c, p, out _);
            EditorGUILayout.LabelField($"{WingwalkerSkeletonOverrides.ChainNames[c]} joint {p}" + (IsEnd(c, p) ? (p == 0 ? " (start)" : " (end)") : "") + (hc ? " (overridden)" : " (measured)") + (selKind == Kind.Root ? " - root" : ""));
            // the point as the asset has it (final terms: its spine joint and its offset in that joint's frame - it rides the joint)
            WingwalkerPreview.Chain C = pv.chains[c];
            WingwalkerPreview.ChainPoint cp = C.pts[p];
            EditorGUI.BeginChangeCheck();
            float na = EditorGUILayout.FloatField("Along, in its joint's frame (m)", cp.offset.z);
            float nh = EditorGUILayout.FloatField("Height, in its joint's frame (m)", cp.offset.y);
            int nr = EditorGUILayout.IntSlider("Spine joint", cp.joint, 0, measure.n - 1);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Edit Wingwalker chain joint");
                ov.SetChain(c, new WingwalkerSkeletonOverrides.Chain { index = p, joint = nr, height = nh, along = na });
                Commit();
            }
            EditorGUILayout.LabelField($"(the final terms: it rides joint {cp.joint} through spine edits); at rest: {F3(cp.pos)}"
                                       + (IsEnd(c, p) ? ". Drag the cube to attach this end to another spine joint (the end moves with it)." : ". Drag the cube to carry it by another joint (it stays put)."), EditorStyles.wordWrappedMiniLabel);
            GUI.enabled = hc;
            if (GUILayout.Button("Reset joint")) { Record("Reset Wingwalker chain joint"); ov.ClearChain(c, p); Commit(); }
            GUI.enabled = true;
        }

        string Seg(int i) => i < 0 || i >= measure.n - 1 ? "-" : (sk.s1[i + 1] - sk.s1[i]).ToString("F4", CultureInfo.InvariantCulture);

        // ---------------------------------------------------------------- the Scene view
        Vector3 W(Vector3 local) => origin + local * scale;

        void OnSceneGui(SceneView view)
        {
            if (sk == null || pv == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            UpdateView();
            Event ev = Event.current;
            int n = pv.n;
            // the chains' first control (fin, pouch, keel one after another) and their total
            var chainAt = new int[WingwalkerSkeletonOverrides.ChainCount + 1];
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++) chainAt[c + 1] = chainAt[c] + pv.chains[c].pts.Length;
            int nc = chainAt[WingwalkerSkeletonOverrides.ChainCount];

            // the controls, in a fixed order: spine joints, fin joints, pouch joints, keel joints, the selected chain joint's
            // root, the limb joints (limb x 2 + side) x 4
            var ids = new int[n + nc + 1 + 16];
            for (int i = 0; i < ids.Length; i++) ids[i] = GUIUtility.GetControlID(kHash, FocusType.Passive);
            int Id(Kind k, int c, int i) => k == Kind.Spine ? ids[i] : k == Kind.Chain ? ids[n + chainAt[c] + i]
                                          : k == Kind.Root ? ids[n + nc] : ids[n + nc + 1 + c * 4 + i];
            bool rootShown = selKind == Kind.Chain || selKind == Kind.Root;

            if (ev.type == EventType.Layout)
            {
                for (int j = 0; j < n; j++) AddControl(Id(Kind.Spine, 0, j), W(SpinePos(j)), 0.05f);
                for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
                    for (int p = 0; p < pv.chains[c].pts.Length; p++) AddControl(Id(Kind.Chain, c, p), W(ChainPos(c, p)), 0.04f);
                if (rootShown) AddControl(Id(Kind.Root, 0, 0), W(RootMarker(selChain, selIndex)), 0.05f);
                if (pose != null)
                    for (int ls = 0; ls < 4; ls++)
                    {
                        WingwalkerLimbs.Points q = LimbPts(ls / 2, ls % 2);
                        for (int i = 0; i < 4; i++) AddControl(Id(Kind.Limb, ls, i), W(Pt(q, i)), 0.05f);
                    }
            }
            else if (ev.type == EventType.MouseDown && ev.button == 0 && !ev.alt)
            {
                int hit = HandleUtility.nearestControl;
                for (int j = 0; j < n; j++) if (hit == Id(Kind.Spine, 0, j)) Grab(hit, Kind.Spine, 0, j, ev);
                for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
                    for (int p = 0; p < pv.chains[c].pts.Length; p++) if (hit == Id(Kind.Chain, c, p)) Grab(hit, Kind.Chain, c, p, ev);
                if (rootShown && hit == Id(Kind.Root, 0, 0)) Grab(hit, Kind.Root, selChain, selIndex, ev);
                if (pose != null)
                    for (int ls = 0; ls < 4; ls++)
                        for (int i = 0; i < 4; i++) if (hit == Id(Kind.Limb, ls, i)) Grab(hit, Kind.Limb, ls, i, ev);
            }
            else if (ev.type == EventType.MouseDrag && GUIUtility.hotControl != 0 && selKind != Kind.None
                     && GUIUtility.hotControl == Id(selKind, selChain, selIndex))
            {
                Drag(ev.mousePosition);
                ev.Use();
            }
            else if (ev.type == EventType.MouseUp && ev.button == 0 && GUIUtility.hotControl != 0 && selKind != Kind.None
                     && GUIUtility.hotControl == Id(selKind, selChain, selIndex))
            {
                GUIUtility.hotControl = 0;
                if (dragGroup >= 0) { Undo.CollapseUndoOperations(dragGroup); dragGroup = -1; }
                if (selKind == Kind.Root) selKind = Kind.Chain;
                Commit();
                ev.Use();
            }
            else if (ev.type == EventType.Repaint) Draw();
            // after the event's edit: the skin's next frame stands as the skeleton now does (per frame only the bones)
            if (ev.type == EventType.Repaint || ev.type == EventType.Used || GUIUtility.hotControl != 0) UpdateCreature();
        }

        static void AddControl(int id, Vector3 p, float size) =>
            HandleUtility.AddControl(id, HandleUtility.DistanceToCircle(p, HandleUtility.GetHandleSize(p) * size));

        void Grab(int id, Kind k, int c, int i, Event ev)
        {
            GUIUtility.hotControl = id;
            selKind = k; selChain = c; selIndex = i;
            shiftDrag = ev.shift;
            spineMode = ev.shift ? 1 : ev.control || ev.command ? 2 : 0;
            if (k == Kind.Spine && pv != null)
            {
                chainStart = (Vector3[])pv.pos.Clone(); chainHold = null; chainNote = null;
                liftStart = new float[pv.n]; liftHad = new bool[pv.n];
                for (int j = 0; j < pv.n; j++) { liftStart[j] = ov.LiftOf(j); liftHad[j] = ov.HasLift(j); }
            }
            Undo.IncrementCurrentGroup();
            dragGroup = Undo.GetCurrentGroup();
            ev.Use();
            Repaint();
        }

        // the mouse on a plane through `through` with normal `normal`, preview space
        bool OnPlane(Vector2 mouse, Vector3 normal, Vector3 through, out Vector3 local)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(mouse);
            var plane = new Plane(normal, W(through));
            local = default;
            if (!plane.Raycast(ray, out float t)) return false;
            local = (ray.GetPoint(t) - origin) / scale;
            return true;
        }

        bool Midline(Vector2 mouse, out Vector3 local) => OnPlane(mouse, Vector3.right, Vector3.zero, out local);

        void Drag(Vector2 mouse)
        {
            if (selKind == Kind.Limb) { DragLimb(mouse); return; }
            if (!Midline(mouse, out Vector3 local)) return;
            if (selKind == Kind.Spine)
            {
                int j = selIndex;
                Vector3 now = SpinePos(j);
                if (spineMode == 0 && chainStart != null && chainStart.Length == pv.n)
                {
                    // bend: the joint to the mouse, the spine following as a chain (segments keep their lengths, so the arcs
                    // do not change: every joint whose height moved gets its nudge plus the move - one Undo step for the drag)
                    var over = new List<string>();
                    Vector3[] P = pv.ChainDrag(chainStart, j, new Vector3(0f, local.y, local.z), bendSpread, over, PinSet());
                    Record("Bend Wingwalker spine");
                    for (int i = 0; i < pv.n; i++)
                    {
                        float d = P[i].y - chainStart[i].y;
                        if (Mathf.Abs(d) > 1e-6f) ov.SetLift(i, liftStart[i] + d);
                        else if (liftHad[i]) ov.SetLift(i, liftStart[i]);
                        else ov.ClearLift(i);
                    }
                    chainHold = P;
                    chainNote = over.Count > 0 ? "Bent past its walking limit at joint " + string.Join(", ", over) + ": the generator raises those limits to hold your shape." : null;
                    Rebuild();
                    holdKind = Kind.Spine; holdIndex = j; holdPos = P[j];
                    fixActive = fixSpine = false; chainFix = true; fixPass = 0;
                    Repaint();
                    return;
                }
                if (spineMode == 1)
                {
                    // up / down: the nudge on the final profile (spineHeight), its change = the drag's
                    Record("Lift Wingwalker joint");
                    ov.SetLift(j, pv.lift[j] + (local.y - pv.pos[j].y));
                    holdPos = new Vector3(0f, local.y, now.z);
                }
                else
                {
                    // along the body (the joint's own forward): the drag's part along it comes off the joint's arc
                    Vector3 f = pv.Forward(j);
                    Vector3 to = pv.pos[j] + f * Vector3.Dot(local - pv.pos[j], f);
                    Record("Move Wingwalker joint");
                    ov.SetSpine(j, pv.DragToSpine(j, to.y, to.z));
                    float arc = WingwalkerSkeleton.ClampArcs(measure, ov)[j];
                    ov.SetSpine(j, arc);   // store what is used
                    holdPos = pv.pos[j] + f * (pv.arc[j] - arc);
                }
                Rebuild();
                holdKind = Kind.Spine; holdIndex = j;
                fixActive = false;
                fixSpine = true; fixLift = spineMode == 1; fixChain = 0; fixIndex = j; fixPass = 0; fixY = holdPos.y; fixZ = holdPos.z;
                Repaint();
                return;
            }
            int c = selChain, p = selIndex;
            WingwalkerPreview.Chain C = pv.chains[c];
            int root = (holdKind == Kind.Root && holdChain == c && holdIndex == p ? holdRoot : C.pts[p].joint) - C.shift;
            if (selKind == Kind.Root && IsEnd(c, p))
            {
                // a chain end: attach it to the spine joint nearest the mouse; it keeps its offset in its joint's frame (it
                // moves with the attachment). The start stays before the end, both on the body.
                int last = C.pts.Length - 1, lo = Mathf.Max(0, C.shift), hi = Mathf.Min(pv.n, pv.n + C.shift) - 1;
                if (p == 0) hi = Mathf.Min(hi, C.pts[last].joint - 1); else lo = Mathf.Max(lo, C.pts[0].joint + 1);
                int best = -1;
                for (int j = lo; j <= hi; j++)
                    if (best < 0 || Mathf.Abs(pv.pos[j].z - local.z) < Mathf.Abs(pv.pos[best].z - local.z)) best = j;
                if (best < 0) return;
                Vector3 o = C.pts[p].offset;
                Record("Attach Wingwalker chain end");
                ov.SetChain(c, new WingwalkerSkeletonOverrides.Chain { index = p, joint = best, height = o.y, along = o.z });
                Rebuild();
                holdKind = Kind.Root; holdChain = c; holdIndex = p; holdRoot = best;
                holdPos = pv.pos[best] + WingwalkerPreview.Turn(pv.pitch[best], o);
                fixActive = false;
                Repaint();
                return;
            }
            Vector3 target;
            if (selKind == Kind.Chain) target = new Vector3(0f, local.y, local.z);
            else
            {
                // the root: the spine joint nearest the mouse along the body (one the shift keeps on the spine); the point stays
                int best = -1;
                for (int j = Mathf.Max(0, C.shift); j < Mathf.Min(pv.n, pv.n + C.shift); j++)
                    if (best < 0 || Mathf.Abs(pv.pos[j].z - local.z) < Mathf.Abs(pv.pos[best].z - local.z)) best = j;
                if (best < 0) return;
                root = best - C.shift;
                target = ChainPos(c, p);
                holdRoot = best;
            }
            Record(selKind == Kind.Root ? "Move Wingwalker chain root" : "Move Wingwalker chain joint");
            // (final terms; the generator holds it between its neighbours along the body - WingwalkerOverrides.place)
            ov.SetChain(c, pv.DragToChain(c, p, target.y, target.z, root));
            Rebuild();
            holdKind = selKind; holdChain = c; holdIndex = p; holdPos = target;
            if (selKind == Kind.Chain) holdRoot = root + C.shift;
            fixSpine = false; fixActive = true; fixChain = c; fixIndex = p; fixRoot = root; fixPass = 0; fixY = target.y; fixZ = target.z;
            Repaint();
        }

        // a limb joint: it goes where the mouse is (the socket, elbow / knee, wrist on the plane facing the camera through it;
        // the hock along its lean over the foot; the contact / foot on the ground); the other joints stay and only the bones
        // beside it grow, shrink or turn (the arm's club: its height, lean and outward step), the pole following the middle
        // joint. Both sides take the values (mirrored). A move the creature can't stand is held there, with the reason shown.
        void DragLimb(Vector2 mouse)
        {
            if (pose == null) return;
            int li = selChain / 2, side = selChain % 2, i = selIndex;
            WingwalkerPose.Limb a = pose.limbs[li][side];
            WingwalkerPreview.Limb pl = li == 0 ? pv.arm : pv.hind;
            WingwalkerLimbs.Points q = LimbPts(li, side);
            Vector3 cam = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera.transform.forward : Vector3.forward;
            Vector3 at = Pt(q, i), local;
            if (i == 3) { if (!OnPlane(mouse, Vector3.up, new Vector3(0f, q.c.y, 0f), out local)) return; }
            else if (!OnPlane(mouse, cam, at, out local)) return;
            q = WingwalkerLimbs.Move(li, a, pl, q, i, local);
            WingwalkerLimbs.Values v = WingwalkerLimbs.ValuesOf(li, a, q, pl.pole);
            string bad = WingwalkerLimbs.Problem(li, a, q, v, pv.HalfWidth(a.joint));
            if (bad != null) { limbNote = "Held: " + bad + "."; Repaint(); SceneView.RepaintAll(); return; }
            limbNote = null;
            Record("Move Wingwalker " + kJointNames[li][i]);
            WingwalkerSkeletonOverrides.Limb L = ov.LimbOf(li);
            // every value this joint changes (the others keep their override or the tuned value)
            // (the contact / foot always: it is where the limb stands, used as it is - never pulled in by the gait afterwards)
            L.pole = v.pole; L.hasPole = true;
            L.rest = v.rest; L.hasRest = true;
            if (i == 0) { L.socket = v.socket; L.hasSocket = true; L.upper = v.upper; L.hasUpper = true; }
            if (i == 1) { L.upper = v.upper; L.hasUpper = true; L.lower = v.lower; L.hasLower = true; }
            if (i == 2 || li == 1 && i == 3) { L.lower = v.lower; L.hasLower = true; }   // (a hind foot drag moves the hock)
            if (i >= 2 || li == 1) { L.extra = v.extra; L.hasExtra = true; }   // (a hind foot follows its socket / knee: the hock length too)
            if (li == 0 && i != 1)
            {
                // the club's angle: what holds the wrist over the contact (a socket move turns its back direction too)
                L.clubLean = v.clubLean; L.hasClubLean = true; L.clubOutward = Mathf.Max(0f, v.clubOutward); L.hasClubOutward = true;
            }
            holdLimb = selChain; holdPts = q;
            limbCheck = true; checkLimb = selChain; checkJoint = i; checkPos = Pt(q, i);
            Repaint();
        }

        static readonly Color kSection = new Color(0.55f, 0.75f, 1f, 0.45f), kLimb = new Color(1f, 0.85f, 0.45f, 1f);
        static readonly Color kJoint = new Color(0.9f, 0.9f, 0.9f, 1f), kMoved = new Color(1f, 0.55f, 0.1f, 1f), kSel = Color.yellow, kPin = new Color(0.4f, 0.6f, 1f, 1f);
        static readonly Color[] kChain = { new Color(0.2f, 0.95f, 0.9f, 1f), new Color(0.95f, 0.35f, 0.85f, 1f), new Color(1f, 0.75f, 0.25f, 1f) };

        // the skeleton over the skin (X-ray), or depth-tested against it (Skeleton on top off) - picking is by distance to the
        // joints either way, so a hidden joint is still grabbed
        void Draw()
        {
            UnityEngine.Rendering.CompareFunction zt = Handles.zTest;
            Handles.zTest = creature != null && showCreature && !skeletonOnTop ? UnityEngine.Rendering.CompareFunction.LessEqual : UnityEngine.Rendering.CompareFunction.Always;
            try { DrawSkeleton(); }
            finally { Handles.zTest = zt; }
        }

        void DrawSkeleton()
        {
            int n = pv.n;
            // what went wrong, where the user is looking (the window has the same, in full)
            string note = regenError ?? (limbNote != null && limbNote.StartsWith("Held") ? limbNote : chainNote);
            if (note != null)
            {
                Handles.BeginGUI();
                var style = new GUIStyle(EditorStyles.helpBox) { fontSize = 12, wordWrap = true };
                style.normal.textColor = regenError != null ? new Color(1f, 0.45f, 0.4f) : new Color(1f, 0.8f, 0.3f);
                GUI.Label(new Rect(10f, 10f, 520f, regenError != null ? 120f : 44f), note, style);
                Handles.EndGUI();
            }
            // the spine as it stands at spawn, its sections, its joints
            var sp = new Vector3[n];
            for (int j = 0; j < n; j++) sp[j] = W(SpinePos(j));
            Handles.color = kJoint;
            Handles.DrawAAPolyLine(3f, sp);
            if (showSections)
            {
                Handles.color = kSection;
                for (int j = 0; j < n; j++)
                {
                    Vector3[] o = View.Outline(j, SpinePos(j));
                    for (int q = 0; q < o.Length; q++) o[q] = W(o[q]);
                    Handles.DrawPolyLine(o);
                }
            }
            for (int j = 0; j < n; j++)
            {
                bool sel = selKind == Kind.Spine && selIndex == j;
                Handles.color = sel ? kSel : IsPinned(j) ? kPin : ov.TryGetSpine(j, out _) || ov.HasLift(j) ? kMoved : kJoint;
                float size = HandleUtility.GetHandleSize(sp[j]) * (sel ? 0.09f : 0.06f);
                if (IsPinned(j)) Handles.CubeHandleCap(0, sp[j], Quaternion.identity, size * 1.2f, EventType.Repaint);
                else Handles.SphereHandleCap(0, sp[j], Quaternion.identity, size, EventType.Repaint);
                if (sel || j % 5 == 0) Handles.Label(sp[j] + Vector3.down * size * 2f, j.ToString(), EditorStyles.miniLabel);
            }
            // the fin, the throat skin and the keel bone
            for (int c = 0; c < WingwalkerSkeletonOverrides.ChainCount; c++)
            {
                int m = pv.chains[c].pts.Length;
                if (m == 0) continue;   // (an older preview without the keel)
                var w = new Vector3[m];
                for (int p = 0; p < m; p++) w[p] = W(ChainPos(c, p));
                Handles.color = kChain[c];
                Handles.DrawAAPolyLine(3f, w);
                for (int p = 0; p < m; p++)
                {
                    bool sel = (selKind == Kind.Chain || selKind == Kind.Root) && selChain == c && selIndex == p;
                    Handles.color = sel ? kSel : ov.TryGetChain(c, p, out _) ? kMoved : kChain[c];
                    float size = HandleUtility.GetHandleSize(w[p]) * (sel ? 0.07f : IsEnd(c, p) ? 0.065f : 0.05f);
                    if (IsEnd(c, p)) Handles.CubeHandleCap(0, w[p], Quaternion.identity, size, EventType.Repaint);
                    else Handles.SphereHandleCap(0, w[p], Quaternion.identity, size, EventType.Repaint);
                    Handles.color = new Color(kChain[c].r, kChain[c].g, kChain[c].b, 0.35f);
                    Handles.DrawLine(w[p], W(RootMarker(c, p)));
                }
            }
            if (selKind == Kind.Chain || selKind == Kind.Root)
            {
                Vector3 rm = W(RootMarker(selChain, selIndex));
                Handles.color = selKind == Kind.Root ? kSel : kMoved;
                Handles.DrawDottedLine(W(ChainPos(selChain, selIndex)), rm, 2f);
                float size = HandleUtility.GetHandleSize(rm) * 0.08f;
                Handles.CubeHandleCap(0, rm, Quaternion.identity, size, EventType.Repaint);
                int r = ChainRootJoint(selChain, selIndex);
                Handles.Label(rm + Vector3.down * size * 1.5f, (IsEnd(selChain, selIndex) ? "attached to " : "root ") + r
                              + (pv.chains[selChain].shift != 0 ? $" (override {r - pv.chains[selChain].shift})" : ""), EditorStyles.miniLabel);
            }
            if (pose == null) return;
            // the limbs as the game stands them: wing arms socket -> elbow -> wrist -> club contact, hind legs socket -> knee -> hock -> foot
            for (int ls = 0; ls < 4; ls++)
            {
                int li = ls / 2;
                WingwalkerLimbs.Points q = LimbPts(li, ls % 2);
                Handles.color = kLimb;
                Handles.DrawAAPolyLine(3f, W(q.s), W(q.m), W(q.e));
                if (li == 0) Handles.DrawDottedLine(W(q.e), W(q.c), 2f); else Handles.DrawAAPolyLine(3f, W(q.e), W(q.c));
                bool moved = ov.LimbOf(li).Count > 0;
                for (int i = 0; i < 4; i++)
                {
                    bool sel = selKind == Kind.Limb && selChain == ls && selIndex == i;
                    Vector3 p = W(Pt(q, i));
                    Handles.color = sel ? kSel : moved ? kMoved : kLimb;
                    Handles.SphereHandleCap(0, p, Quaternion.identity, HandleUtility.GetHandleSize(p) * (sel ? 0.08f : 0.055f), EventType.Repaint);
                    if (sel) Handles.Label(p + Vector3.down * HandleUtility.GetHandleSize(p) * 0.15f, kJointNames[li][i], EditorStyles.miniLabel);
                }
            }
        }
    }
}
