// The Vesper Tuner (rev 3 task 5): what Save writes. Collect = the tuned values (the model's changes from the asset, plus
// every name an earlier Vesper.tuning.json already tuned, at the model's value), keyed by Vesper.py's tunable names;
// ToJson / ParseJson = Vesper.tuning.json (a flat object: a number, or an array of numbers; joints whole); Diff = the
// summary Save logs, one line per changed tunable: "NAME: old → new".
// And the store that keeps play-mode values past the end of play mode (a domain reload): VesperTunerStore over a
// key-value backend (the Editor's: SessionState, in VesperTunerWindow.cs; tests: memory).
// Pure: no UnityEditor (the offline harness compiles this folder).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TerrainGen.EditorTools
{
    public static class VesperTuner
    {
        public const string kTuningFile = "Vesper.tuning.json";

        // The values Save writes: the model's changes from the asset, and every tunable `earlier` (the current
        // Vesper.tuning.json, may be null) names - at the model's current value - in Vesper.py's order.
        public static Dictionary<string, float[]> Collect(VesperTunerModel model, IDictionary<string, float[]> earlier)
        {
            Dictionary<string, float[]> changed = model.Changed();
            var d = new Dictionary<string, float[]>();
            foreach (Tunable t in VesperTunables.All)
                if (changed.ContainsKey(t.Name) || (earlier != null && earlier.ContainsKey(t.Name)))
                    d[t.Name] = model.Get(t.Name);
            return d;
        }

        // ------------------------------------------------------------ Vesper.tuning.json

        public static string ToJson(IDictionary<string, float[]> values)
        {
            var names = new List<string>(values.Keys);
            names.Sort((a, b) =>
            {
                int ia = VesperTunables.IndexOf(a), ib = VesperTunables.IndexOf(b);
                if (ia < 0) ia = int.MaxValue; if (ib < 0) ib = int.MaxValue;
                return ia != ib ? ia.CompareTo(ib) : string.CompareOrdinal(a, b);
            });
            if (names.Count == 0) return "{}\n";
            var sb = new StringBuilder("{\n");
            for (int i = 0; i < names.Count; i++)
            {
                sb.Append("  \"").Append(names[i]).Append("\": ").Append(Format(names[i], values[names[i]]));
                sb.Append(i + 1 < names.Count ? ",\n" : "\n");
            }
            return sb.Append("}\n").ToString();
        }

        // A value as written: a joint whole, a number shortest (it reads back as the same float), a vector or list [a, b].
        public static string Format(string name, float[] v)
        {
            if (v == null) return "-";
            Tunable t = VesperTunables.Find(name);
            bool whole = t != null && t.Kind == TunableKind.Joint;
            bool array = t != null ? t.Kind == TunableKind.Vector || t.Kind == TunableKind.List : v.Length != 1;
            if (!array) return Number(v[0], whole);
            var sb = new StringBuilder("[");
            for (int i = 0; i < v.Length; i++) { if (i > 0) sb.Append(", "); sb.Append(Number(v[i], whole)); }
            return sb.Append(']').ToString();
        }

        public static string Number(float x, bool whole = false)
        {
            if (whole) return ((int)Math.Round(x)).ToString(CultureInfo.InvariantCulture);
            if (x == 0f) return "0";
            for (int p = 6; p <= 9; p++)
            {
                string s = x.ToString("G" + p, CultureInfo.InvariantCulture);
                if (float.Parse(s, CultureInfo.InvariantCulture) == x) return s.Contains("E") ? x.ToString("0.#########", CultureInfo.InvariantCulture) : s;
            }
            return x.ToString("R", CultureInfo.InvariantCulture);
        }

        // A flat JSON object of name -> number | [numbers]. Throws FormatException on anything else.
        public static Dictionary<string, float[]> ParseJson(string json)
        {
            var d = new Dictionary<string, float[]>();
            int i = 0;
            Ws(json, ref i);
            Expect(json, ref i, '{');
            Ws(json, ref i);
            if (Peek(json, i) == '}') { i++; Ws(json, ref i); End(json, i); return d; }
            while (true)
            {
                Ws(json, ref i);
                string key = Str(json, ref i);
                Ws(json, ref i);
                Expect(json, ref i, ':');
                Ws(json, ref i);
                if (Peek(json, i) == '[')
                {
                    i++;
                    var list = new List<float>();
                    Ws(json, ref i);
                    if (Peek(json, i) != ']')
                        while (true)
                        {
                            Ws(json, ref i);
                            list.Add(Num(json, ref i));
                            Ws(json, ref i);
                            if (Peek(json, i) == ',') { i++; continue; }
                            break;
                        }
                    Expect(json, ref i, ']');
                    d[key] = list.ToArray();
                }
                else d[key] = new[] { Num(json, ref i) };
                Ws(json, ref i);
                if (Peek(json, i) == ',') { i++; continue; }
                Expect(json, ref i, '}');
                Ws(json, ref i);
                End(json, i);
                return d;
            }
        }

        static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';
        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        static void End(string s, int i) { if (i != s.Length) throw new FormatException($"tuning JSON: trailing text at {i}"); }
        static void Expect(string s, ref int i, char c)
        {
            if (Peek(s, i) != c) throw new FormatException($"tuning JSON: '{c}' expected at {i}");
            i++;
        }

        static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var sb = new StringBuilder();
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length) i++;
                sb.Append(s[i++]);
            }
            Expect(s, ref i, '"');
            return sb.ToString();
        }

        static float Num(string s, ref int i)
        {
            int a = i;
            while (i < s.Length && ("+-.eE".IndexOf(s[i]) >= 0 || char.IsDigit(s[i]))) i++;
            if (i == a || !float.TryParse(s.Substring(a, i - a), NumberStyles.Float, CultureInfo.InvariantCulture, out float x))
                throw new FormatException($"tuning JSON: a number expected at {a}");
            return x;
        }

        // ------------------------------------------------------------ the summary

        // One line per tunable whose value differs ("NAME: old → new"), in Vesper.py's order.
        public static List<string> Diff(IDictionary<string, float[]> before, IDictionary<string, float[]> after)
        {
            var names = new List<string>();
            foreach (Tunable t in VesperTunables.All) if (before.ContainsKey(t.Name) || after.ContainsKey(t.Name)) names.Add(t.Name);
            var lines = new List<string>();
            foreach (string n in names)
            {
                before.TryGetValue(n, out float[] a); after.TryGetValue(n, out float[] b);
                if (VesperTunerModel.Same(a, b)) continue;
                lines.Add($"{n}: {Format(n, a)} → {Format(n, b)}");
            }
            return lines;
        }
    }

    // ------------------------------------------------------------ the play-mode store

    public interface IVesperTunerBackend
    {
        string Get(string key);
        void Set(string key, string value);   // null removes
    }

    // Keeps the tuner's values (the model's changes from the asset, as JSON) where a domain reload cannot lose them: every
    // edit in play mode is kept, and the edit-mode tuner restores them after play mode ends.
    public sealed class VesperTunerStore
    {
        public const string kKey = "MarchingCubes.VesperTuner.Values";
        public const string kAssetKey = "MarchingCubes.VesperTuner.AssetValues";   // the asset's values they were kept against
        readonly IVesperTunerBackend backend;

        public VesperTunerStore(IVesperTunerBackend backend) { this.backend = backend ?? throw new ArgumentNullException(nameof(backend)); }

        public void Keep(VesperTunerModel model)
        {
            Dictionary<string, float[]> d = model.Changed();
            backend.Set(kKey, d.Count == 0 ? null : VesperTuner.ToJson(d));
            backend.Set(kAssetKey, d.Count == 0 ? null : Fingerprint(model));
        }

        public bool HasValues => !string.IsNullOrEmpty(backend.Get(kKey));

        // Puts the kept values on the model (names it does not know are skipped). False: nothing kept.
        public bool Restore(VesperTunerModel model)
        {
            string s = backend.Get(kKey);
            if (string.IsNullOrEmpty(s)) return false;
            // kept against another Vesper.asset (regenerated, or a branch switched since): stale, dropped
            string a = backend.Get(kAssetKey);
            if (a != null && a != Fingerprint(model)) { Clear(); return false; }
            Dictionary<string, float[]> d;
            try { d = VesperTuner.ParseJson(s); }
            catch (FormatException) { return false; }
            var known = new Dictionary<string, float[]>();
            foreach (var kv in d) if (VesperTunables.Find(kv.Key) is Tunable t && kv.Value.Length == t.Length) known[kv.Key] = kv.Value;
            if (known.Count == 0) return false;
            model.SetAll(known);
            return true;
        }

        public void Clear() { backend.Set(kKey, null); backend.Set(kAssetKey, null); }

        // the asset's tunable values (the model's baseline) as one string: FNV-1a over their JSON
        static string Fingerprint(VesperTunerModel model)
        {
            var d = new Dictionary<string, float[]>();
            foreach (var kv in model.Baseline) d[kv.Key] = kv.Value;
            uint h = 2166136261;
            foreach (char c in VesperTuner.ToJson(d)) { h ^= c; h *= 16777619; }
            return h.ToString("x8");
        }
    }
}
