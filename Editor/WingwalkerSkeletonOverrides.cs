// The Wingwalker Skeleton Editor's overrides (WingwalkerSkeletonEditor.cs): the Undo-able state of
// Tools~/SpeciesGen/Wingwalker.overrides.json (format: WingwalkerOverrides.py), in its own file so Unity finds the
// ScriptableObject's script.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    // ------------------------------------------------------------------ the overrides (Undo-able state, saved as JSON)
    public sealed class WingwalkerSkeletonOverrides : ScriptableObject
    {
        [Serializable] public struct Spine { public int joint; public float arc; }
        // a fin / pouch point in the FINAL terms (WingwalkerOverrides.place): carried by final spine joint `joint` (after the
        // pouch's shift) at (height, along) up / forward in its frame - it rides that joint through spine edits. `legacy`: an
        // older entry (arc, height, root: the measurement's terms before the shift) read from the file and written back as it
        // was until the point is edited (python WingwalkerOverrides.py --migrate converts a file)
        [Serializable] public struct Chain { public int index, joint; public float height, along; public bool legacy; public float arc; public int root; }

        public List<Spine> spine = new List<Spine>();
        public List<Chain> fin = new List<Chain>();
        public List<Chain> pouch = new List<Chain>();
        // (2026-10-30) the keel bone under the chest (final terms only; written only when it has entries)
        public List<Chain> keel = new List<Chain>();
        // spineHeight: joint -> metres added to its final rest height (the up / down drag)
        [Serializable] public struct Lift { public int joint; public float dy; }
        public List<Lift> spineHeight = new List<Lift>();
        // a limb ("arm" / "hind"): each field replaces Wingwalker.py's tuned value when its flag is set (right side's terms,
        // attach-joint frame, x out; the left mirrors). upper / lower = upper / forearm or thigh / shin; extra = clubHeight
        // (arm) or hock (hind); rest = the contact's (out, forward); the arm's club angle: clubLean (deg, the wrist back over
        // the contact toward the shoulder) and clubOutward (m, the contact out to the side of the wrist)
        [Serializable]
        public sealed class Limb
        {
            public bool hasPole, hasSocket, hasUpper, hasLower, hasRest, hasExtra, hasClubLean, hasClubOutward;
            public Vector3 pole, socket; public Vector2 rest; public float upper, lower, extra, clubLean, clubOutward;
            public int Count => (hasPole ? 1 : 0) + (hasSocket ? 1 : 0) + (hasUpper ? 1 : 0) + (hasLower ? 1 : 0) + (hasRest ? 1 : 0) + (hasExtra ? 1 : 0)
                              + (hasClubLean ? 1 : 0) + (hasClubOutward ? 1 : 0);
            public void Clear() { hasPole = hasSocket = hasUpper = hasLower = hasRest = hasExtra = hasClubLean = hasClubOutward = false; }
        }
        public Limb arm = new Limb(), hind = new Limb();
        public static readonly string[] LimbNames = { "arm", "hind" };
        public static readonly string[][] LimbFields = { new[] { "upper", "forearm", "clubHeight" }, new[] { "thigh", "shin", "hock" } };
        public Limb LimbOf(int i) => i == 0 ? arm : hind;

        public static readonly string[] ChainNames = { "fin", "pouch", "keel" };
        public const int ChainCount = 3;
        public List<Chain> ChainList(int c) => c == 0 ? fin : c == 1 ? pouch : keel;
        // a chain on the back (the fin) or under the body (the pouch, the keel)
        public static bool Dorsal(int c) => c == 0;
        public int Count => spine.Count + fin.Count + pouch.Count + keel.Count + spineHeight.Count + (arm.Count > 0 ? 1 : 0) + (hind.Count > 0 ? 1 : 0);

        public float LiftOf(int j) { foreach (Lift l in spineHeight) if (l.joint == j) return l.dy; return 0f; }
        public bool HasLift(int j) => spineHeight.Exists(l => l.joint == j);
        public void SetLift(int j, float dy)
        {
            spineHeight.RemoveAll(l => l.joint == j);
            spineHeight.Add(new Lift { joint = j, dy = dy });
            spineHeight.Sort((a, b) => a.joint.CompareTo(b.joint));
        }
        public void ClearLift(int j) => spineHeight.RemoveAll(l => l.joint == j);

        public bool TryGetSpine(int j, out float arc)
        {
            foreach (Spine s in spine) if (s.joint == j) { arc = s.arc; return true; }
            arc = 0f; return false;
        }

        public void SetSpine(int j, float arc)
        {
            ClearSpine(j);
            spine.Add(new Spine { joint = j, arc = arc });
            spine.Sort((a, b) => a.joint.CompareTo(b.joint));
        }

        public void ClearSpine(int j) => spine.RemoveAll(s => s.joint == j);

        public bool TryGetChain(int c, int k, out Chain e)
        {
            foreach (Chain x in ChainList(c)) if (x.index == k) { e = x; return true; }
            e = default; return false;
        }

        public void SetChain(int c, Chain e)
        {
            List<Chain> l = ChainList(c);
            l.RemoveAll(x => x.index == e.index);
            l.Add(e);
            l.Sort((a, b) => a.index.CompareTo(b.index));
        }

        public void ClearChain(int c, int k) => ChainList(c).RemoveAll(x => x.index == k);
        // (only for loading a file into this object: the editor has no button that clears the user's edits)
        void ClearAll() { spine.Clear(); fin.Clear(); pouch.Clear(); keel.Clear(); spineHeight.Clear(); arm.Clear(); hind.Clear(); }

        // sections this editor does not know (another tool's, a newer format): kept as read and written back unchanged, so
        // saving never drops them
        [NonSerialized] public Dictionary<string, object> extra = new Dictionary<string, object>();

        static string F(float x) => Math.Round(x, 5).ToString("0.#####", CultureInfo.InvariantCulture);

        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"spine\": {");
            for (int i = 0; i < spine.Count; i++)
                sb.Append(i == 0 ? "\n" : ",\n").Append("    \"").Append(spine[i].joint).Append("\": ").Append(F(spine[i].arc));
            sb.Append(spine.Count > 0 ? "\n  }" : "}");
            for (int c = 0; c < ChainCount; c++)
            {
                List<Chain> l = ChainList(c);
                if (c >= 2 && l.Count == 0) continue;   // (the keel: only when set, so a file without it stays as it was)
                sb.Append(",\n  \"").Append(ChainNames[c]).Append("\": {");
                for (int i = 0; i < l.Count; i++)
                {
                    sb.Append(i == 0 ? "\n" : ",\n").Append("    \"").Append(l[i].index).Append("\": {");
                    if (l[i].legacy) sb.Append("\"arc\": ").Append(F(l[i].arc)).Append(", \"height\": ").Append(F(l[i].height)).Append(", \"root\": ").Append(l[i].root);
                    else sb.Append("\"joint\": ").Append(l[i].joint).Append(", \"height\": ").Append(F(l[i].height)).Append(", \"along\": ").Append(F(l[i].along));
                    sb.Append('}');
                }
                sb.Append(l.Count > 0 ? "\n  }" : "}");
            }
            // the newer sections only when set: a file without them stays as the user had it
            if (spineHeight.Count > 0)
            {
                sb.Append(",\n  \"spineHeight\": {");
                for (int i = 0; i < spineHeight.Count; i++)
                    sb.Append(i == 0 ? "\n" : ",\n").Append("    \"").Append(spineHeight[i].joint).Append("\": ").Append(F(spineHeight[i].dy));
                sb.Append("\n  }");
            }
            for (int li = 0; li < 2; li++)
            {
                Limb L = LimbOf(li);
                if (L.Count == 0) continue;
                var f = new List<string>();
                if (L.hasPole) f.Add($"\"pole\": [{F(L.pole.x)}, {F(L.pole.y)}, {F(L.pole.z)}]");
                if (L.hasSocket) f.Add($"\"socket\": [{F(L.socket.x)}, {F(L.socket.y)}, {F(L.socket.z)}]");
                if (L.hasUpper) f.Add($"\"{LimbFields[li][0]}\": {F(L.upper)}");
                if (L.hasLower) f.Add($"\"{LimbFields[li][1]}\": {F(L.lower)}");
                if (L.hasRest) f.Add($"\"rest\": [{F(L.rest.x)}, {F(L.rest.y)}]");
                if (L.hasExtra) f.Add($"\"{LimbFields[li][2]}\": {F(L.extra)}");
                if (li == 0 && L.hasClubLean) f.Add($"\"clubLean\": {F(L.clubLean)}");
                if (li == 0 && L.hasClubOutward) f.Add($"\"clubOutward\": {F(L.clubOutward)}");
                sb.Append(",\n  \"").Append(LimbNames[li]).Append("\": {").Append(string.Join(", ", f)).Append('}');
            }
            if (extra != null)
                foreach (var kv in extra) sb.Append(",\n  ").Append(WwJson.Write(kv.Key)).Append(": ").Append(WwJson.Write(kv.Value));
            sb.Append("\n}\n");
            return sb.ToString();
        }

        // Fill from the file's JSON; a chain entry's missing fields take the measured point's (on the overridden spine).
        public void FromJson(string text, WingwalkerMeasure m)
        {
            ClearAll();
            if (extra == null) extra = new Dictionary<string, object>();
            extra.Clear();
            if (string.IsNullOrWhiteSpace(text)) return;
            var root = WwJson.Parse(text) as Dictionary<string, object>;
            if (root == null) throw new FormatException("the overrides file is not a JSON object");
            foreach (string key in root.Keys)
                if (key != "spine" && key != "spineHeight" && Array.IndexOf(LimbNames, key) < 0 && Array.IndexOf(ChainNames, key) < 0)
                {
                    extra[key] = root[key];
                    Debug.LogWarning($"Wingwalker overrides: unknown section \"{key}\" kept as it is (not editable here)");
                }
            if (root.TryGetValue("spine", out object so) && so is Dictionary<string, object> sd)
                foreach (var kv in sd)
                {
                    if (int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int j) && j >= 0 && j < m.n && !(kv.Value is Dictionary<string, object>) && !(kv.Value is List<object>) && kv.Value != null)
                        SetSpine(j, (float)Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture));
                    else Debug.LogWarning($"Wingwalker overrides: skipped spine entry \"{kv.Key}\" (joint 0..{m.n - 1} -> arc expected)");
                }
            if (root.TryGetValue("spineHeight", out object ho) && ho is Dictionary<string, object> hd)
                foreach (var kv in hd)
                {
                    if (int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int j) && j >= 0 && j < m.n && kv.Value is double dy)
                        SetLift(j, (float)dy);
                    else Debug.LogWarning($"Wingwalker overrides: skipped spineHeight entry \"{kv.Key}\" (joint 0..{m.n - 1} -> metres expected)");
                }
            for (int li = 0; li < 2; li++)
            {
                if (!root.TryGetValue(LimbNames[li], out object lo) || !(lo is Dictionary<string, object> ld)) continue;
                Limb L = LimbOf(li);
                foreach (var kv in ld)
                {
                    var l = kv.Value as List<object>;
                    bool vec3 = l != null && l.Count == 3 && l.TrueForAll(x => x is double), vec2 = l != null && l.Count == 2 && l.TrueForAll(x => x is double);
                    bool num = kv.Value is double;
                    string[] f = LimbFields[li];
                    if (kv.Key == "pole" && vec3) { L.pole = new Vector3((float)(double)l[0], (float)(double)l[1], (float)(double)l[2]); L.hasPole = true; }
                    else if (kv.Key == "socket" && vec3) { L.socket = new Vector3((float)(double)l[0], (float)(double)l[1], (float)(double)l[2]); L.hasSocket = true; }
                    else if (kv.Key == "rest" && vec2) { L.rest = new Vector2((float)(double)l[0], (float)(double)l[1]); L.hasRest = true; }
                    else if (kv.Key == f[0] && num) { L.upper = (float)(double)kv.Value; L.hasUpper = true; }
                    else if (kv.Key == f[1] && num) { L.lower = (float)(double)kv.Value; L.hasLower = true; }
                    else if (kv.Key == f[2] && num) { L.extra = (float)(double)kv.Value; L.hasExtra = true; }
                    else if (li == 0 && kv.Key == "clubLean" && num) { L.clubLean = (float)(double)kv.Value; L.hasClubLean = true; }
                    else if (li == 0 && kv.Key == "clubOutward" && num) { L.clubOutward = (float)(double)kv.Value; L.hasClubOutward = true; }
                    else Debug.LogWarning($"Wingwalker overrides: skipped {LimbNames[li]}.{kv.Key}");
                }
            }
            float[] s1 = WingwalkerSkeleton.ClampArcs(m, this);
            for (int c = 0; c < ChainCount; c++)
            {
                if (!root.TryGetValue(ChainNames[c], out object co) || !(co is Dictionary<string, object> cd)) continue;
                WingwalkerMeasure.Point[] pts = m.chains[c];
                // (the keel is not measured: its points come from the generator; any index is kept, the generator checks it)
                bool measured = pts.Length > 0;
                foreach (var kv in cd)
                {
                    if (!int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) || k < 0 || measured && k >= pts.Length || !(kv.Value is Dictionary<string, object> e))
                    {
                        Debug.LogWarning($"Wingwalker overrides: skipped {ChainNames[c]} entry \"{kv.Key}\" (point 0..{pts.Length - 1} -> {{joint, height, along}} expected)");
                        continue;
                    }
                    if (e.ContainsKey("joint") || e.ContainsKey("along"))
                    {
                        // the final terms: all three, nothing else
                        if (e.Count != 3 || !e.TryGetValue("joint", out object fj) || !e.TryGetValue("height", out object fh) || !e.TryGetValue("along", out object fa))
                        {
                            Debug.LogWarning($"Wingwalker overrides: skipped {ChainNames[c]} entry \"{kv.Key}\" (joint, height, along: all three, nothing else)");
                            continue;
                        }
                        int jj = Convert.ToInt32(fj, CultureInfo.InvariantCulture);
                        if (jj < 0 || jj >= m.n) { Debug.LogWarning($"Wingwalker overrides: {ChainNames[c]}.{k} joint {jj} out of range 0..{m.n - 1}, skipped"); continue; }
                        SetChain(c, new Chain { index = k, joint = jj, height = (float)Convert.ToDouble(fh, CultureInfo.InvariantCulture), along = (float)Convert.ToDouble(fa, CultureInfo.InvariantCulture) });
                        continue;
                    }
                    if (!measured) { Debug.LogWarning($"Wingwalker overrides: skipped {ChainNames[c]} entry \"{kv.Key}\" (this chain takes the final terms only: joint, height, along)"); continue; }
                    var ch = new Chain { index = k, legacy = true, root = pts[k].joint, height = pts[k].y, arc = s1[pts[k].joint] - pts[k].z };
                    if (e.TryGetValue("arc", out object a)) ch.arc = (float)Convert.ToDouble(a, CultureInfo.InvariantCulture);
                    if (e.TryGetValue("height", out object h)) ch.height = (float)Convert.ToDouble(h, CultureInfo.InvariantCulture);
                    if (e.TryGetValue("root", out object r))
                    {
                        int rj = Convert.ToInt32(r, CultureInfo.InvariantCulture);
                        if (rj < 0 || rj >= m.n) Debug.LogWarning($"Wingwalker overrides: {ChainNames[c]}.{k} root {rj} out of range, clamped to 0..{m.n - 1}");
                        ch.root = Mathf.Clamp(rj, 0, m.n - 1);
                    }
                    SetChain(c, ch);
                }
            }
        }
    }
}
