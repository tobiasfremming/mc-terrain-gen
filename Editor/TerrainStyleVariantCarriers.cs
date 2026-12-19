using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace TerrainGen.Editor
{
    // Per-chunk biome materials plan, Task 3: carrier materials.
    //
    // A player build keeps only the shader_feature variants that some material in the build enables.
    // The MC_STYLE_* keywords are shader_feature_local, and the materials that use them at runtime are
    // copies made in code (MCChunkManager / TerrainStyleMaterials), so nothing in the build would ask
    // for them. A carrier is one SandTerrain material per shipped style mask (BiomeStyleMask.ShippedMasks
    // of the world's union), with exactly that mask's keywords plus whatever non-style keywords the world's
    // terrainMaterial enables (the runtime copies inherit those). BiomeDensityField.styleVariantCarriers
    // references them, so a scene that uses a world pulls its carriers, and with them its variants, into
    // the build. Carriers are never rendered.
    //
    // Editor cost: a carrier compiles its variant whenever it is PREVIEWED (Project-window thumbnail,
    // Inspector preview), and again after every SandTerrain include edit. So:
    //   - every carrier has its exact keywords (a keyword-less one would be the ~600 s all-modules variant);
    //   - all of them live in one folder (Folder) nobody needs to browse;
    //   - they are made only by the menu command below (Task 8 runs it), never on import or domain reload;
    //   - BuildAll never selects, pings or opens one.
    // The build step only checks (BuildCheck); it never generates.
    // Never deletes anything: carriers no world uses any more are listed, not removed.
    public static class TerrainStyleVariantCarriers
    {
        public const string Folder = "Assets/TerrainGen/Materials/StyleVariants";
        public const string ShaderName = "MarchingCubes/Sand Terrain";
        public const string MenuPath = "Marching Cubes/Terrain/Build Style Variant Carriers";
        const string kPrefix = "SandTerrain_";
        const string kKeywordPrefix = "MC_STYLE_";
        const string kLog = "[StyleVariants]";

        // "SandTerrain_SAND+CANYON": the styles of the mask in enum order, named by their keyword without
        // the MC_STYLE_ prefix. Mask 0 is never shipped; it is spelled NONE.
        public static string CarrierName(uint mask)
        {
            var sb = new StringBuilder(kPrefix);
            bool any = false;
            var kw = BiomeStyleMask.StyleKeywords;
            for (int i = 0; i < kw.Length; i++)
            {
                if ((mask & (1u << i)) == 0u) continue;
                if (any) sb.Append('+');
                sb.Append(kw[i], kKeywordPrefix.Length, kw[i].Length - kKeywordPrefix.Length);
                any = true;
            }
            if (!any) sb.Append("NONE");
            return sb.ToString();
        }

        // A world whose terrainMaterial enables non-style keywords (BaseKeywords) needs carriers with
        // those keywords too, because its runtime chunk materials are copies of that material: the name
        // then gets "__" plus the base keywords, sorted, so such carriers never collide with the plain
        // ones another world shares. No base keywords: exactly CarrierName(mask).
        public static string CarrierName(uint mask, IEnumerable<string> baseKeywords)
        {
            string name = CarrierName(mask);
            var b = BaseKeywords(baseKeywords);
            return b.Count == 0 ? name : name + "__" + string.Join("+", b);
        }

        public static string CarrierPath(uint mask) => Folder + "/" + CarrierName(mask) + ".mat";
        public static string CarrierPath(uint mask, IEnumerable<string> baseKeywords) =>
            Folder + "/" + CarrierName(mask, baseKeywords) + ".mat";

        // The non-style keywords of a keyword list (the terrainMaterial's), sorted ordinally, each once.
        public static List<string> BaseKeywords(IEnumerable<string> keywords)
        {
            MaskOfKeywords(keywords, out var foreign);
            var set = new SortedSet<string>(foreign, StringComparer.Ordinal);
            return new List<string>(set);
        }

        // The world's base keywords: what its terrainMaterial enables besides the style keywords.
        public static List<string> BaseKeywords(BiomeDensityField w) =>
            w != null && w.terrainMaterial != null ? BaseKeywords(w.terrainMaterial.shaderKeywords) : new List<string>();

        // Exactly the keywords a carrier of `mask` must enable: the base keywords plus the mask's.
        public static List<string> CarrierKeywords(uint mask, IEnumerable<string> baseKeywords)
        {
            var set = new SortedSet<string>(BaseKeywords(baseKeywords), StringComparer.Ordinal);
            foreach (var k in BiomeStyleMask.Keywords(mask)) set.Add(k);
            return new List<string>(set);
        }

        // Pure: null when the carrier's non-style keywords are exactly `baseKeywords`; `mask` is the style
        // mask its keywords spell either way.
        public static string CarrierKeywordProblem(IEnumerable<string> carrierKeywords, IEnumerable<string> baseKeywords,
                                                   out uint mask)
        {
            mask = MaskOfKeywords(carrierKeywords, out var foreign);
            var have = new SortedSet<string>(foreign, StringComparer.Ordinal);
            var want = new SortedSet<string>(BaseKeywords(baseKeywords), StringComparer.Ordinal);
            if (have.SetEquals(want)) return null;
            var extra = new List<string>(); foreach (var k in have) if (!want.Contains(k)) extra.Add(k);
            var missing = new List<string>(); foreach (var k in want) if (!have.Contains(k)) missing.Add(k);
            var parts = new List<string>();
            if (extra.Count > 0) parts.Add($"has non-style keywords the terrainMaterial lacks ({string.Join(" ", extra)})");
            if (missing.Count > 0) parts.Add($"lacks the terrainMaterial's keywords ({string.Join(" ", missing)})");
            return string.Join(", ", parts);
        }

        // Pure: null when the shader's MC_STYLE_* keywords are exactly BiomeStyleMask.StyleKeywords (a
        // style added to one side only would leave its variant uncarried, or a carrier keyword unknown).
        public static string ShaderStyleKeywordProblem(IEnumerable<string> shaderKeywordNames)
        {
            var styles = new HashSet<string>(BiomeStyleMask.StyleKeywords, StringComparer.Ordinal);
            var inShader = new SortedSet<string>(StringComparer.Ordinal);
            if (shaderKeywordNames != null)
                foreach (var k in shaderKeywordNames)
                    if (k != null && k.StartsWith(kKeywordPrefix, StringComparison.Ordinal)) inShader.Add(k);
            var missing = new List<string>(); foreach (var k in BiomeStyleMask.StyleKeywords) if (!inShader.Contains(k)) missing.Add(k);
            var unknown = new List<string>(); foreach (var k in inShader) if (!styles.Contains(k)) unknown.Add(k);
            if (missing.Count == 0 && unknown.Count == 0) return null;
            var parts = new List<string>();
            if (missing.Count > 0) parts.Add($"{ShaderName} does not declare {string.Join(" ", missing)}");
            if (unknown.Count > 0) parts.Add($"{ShaderName} declares {string.Join(" ", unknown)}, unknown to BiomeStyleMask.StyleKeywords");
            return string.Join("; ", parts);
        }

        // The style mask a keyword list spells. Any keyword that is not one of the nine style keywords is
        // returned in `foreign` (for a carrier: exactly its world's BaseKeywords).
        public static uint MaskOfKeywords(IEnumerable<string> keywords, out List<string> foreign)
        {
            foreign = new List<string>();
            uint m = 0u;
            if (keywords == null) return 0u;
            var kw = BiomeStyleMask.StyleKeywords;
            foreach (var k in keywords)
            {
                if (string.IsNullOrEmpty(k)) continue;
                int s = Array.IndexOf(kw, k);
                if (s >= 0) m |= 1u << s;
                else foreign.Add(k);
            }
            return m;
        }

        // Pure staleness diff: null when `have` is exactly `expected` (as a set, each mask once).
        // A 0 in `have` is a keyword-less carrier, the all-modules variant: never wanted.
        public static string StaleReason(IReadOnlyCollection<uint> expected, IReadOnlyList<uint> have)
        {
            var want = new SortedSet<uint>(expected ?? (IReadOnlyCollection<uint>)Array.Empty<uint>());
            var got = new SortedSet<uint>();
            var dup = new SortedSet<uint>();
            if (have != null)
                foreach (var m in have)
                    if (!got.Add(m)) dup.Add(m);
            var parts = new List<string>();
            var missing = new List<string>();
            foreach (var m in want) if (!got.Contains(m)) missing.Add(CarrierName(m));
            var extra = new List<string>();
            foreach (var m in got) if (!want.Contains(m)) extra.Add(m == 0u ? "a keyword-less carrier (all-modules variant)" : CarrierName(m));
            if (missing.Count > 0) parts.Add($"{missing.Count} of {want.Count} carriers missing ({string.Join(", ", missing)})");
            if (extra.Count > 0) parts.Add($"unexpected {string.Join(", ", extra)}");
            if (dup.Count > 0)
            {
                var d = new List<string>();
                foreach (var m in dup) d.Add(CarrierName(m));
                parts.Add($"duplicated {string.Join(", ", d)}");
            }
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }

        // Worlds that render with SandTerrain need carriers. A world with no terrainMaterial falls back
        // to the chunk prefab's material, which the world cannot see: it is skipped (every world in the
        // repo sets one).
        public static bool UsesSandTerrain(BiomeDensityField w) =>
            w != null && w.terrainMaterial != null && w.terrainMaterial.shader != null &&
            w.terrainMaterial.shader.name == ShaderName;

        // Every mask the world can ever ask for (BiomeStyleMask.ShippedMask rounds every chunk mask into
        // this list). The union does not depend on planet or flat selection, so From(w, null) serves
        // planets too.
        public static List<uint> ExpectedMasks(BiomeDensityField w)
        {
            if (!UsesSandTerrain(w)) return new List<uint>();
            var p = BiomeStyleMaskParams.From(w, null);
            var list = BiomeStyleMask.ShippedMasks(BiomeStyleMask.UnionMask(p));
            list.Remove(0u);
            return list;
        }

        // Disables all nine style keywords and anything else enabled, then enables the base keywords and
        // the mask's: the carrier's keyword set is exactly CarrierKeywords(mask, baseKeywords). True if
        // anything changed. Compiles nothing.
        public static bool ApplyKeywords(Material m, uint mask, IEnumerable<string> baseKeywords = null)
        {
            if (m == null) return false;
            var before = new SortedSet<string>(m.shaderKeywords ?? Array.Empty<string>(), StringComparer.Ordinal);
            var want = new SortedSet<string>(CarrierKeywords(mask, baseKeywords), StringComparer.Ordinal);
            foreach (var k in before) if (!want.Contains(k)) m.DisableKeyword(k);
            foreach (var k in BiomeStyleMask.StyleKeywords) m.DisableKeyword(k);
            foreach (var k in want) m.EnableKeyword(k);
            return !before.SetEquals(want);
        }

        // True when the world's carriers are exactly its shipped masks: one non-null SandTerrain material
        // per mask, keywords exactly the terrainMaterial's non-style keywords plus that mask's (runtime chunk
        // materials are copies of the terrainMaterial), and (for a world that is an asset) each carrier an
        // asset too, since a build drops a reference to an in-memory material. Also stale: a SandTerrain
        // whose MC_STYLE_* keywords are not exactly BiomeStyleMask.StyleKeywords.
        public static bool IsFresh(BiomeDensityField w, out string why)
        {
            if (w == null) { why = "no world"; return false; }
            if (!UsesSandTerrain(w))
            {
                why = "terrainMaterial is not " + ShaderName + "; no carriers needed";
                return true;
            }
            var expected = ExpectedMasks(w);
            var baseKw = BaseKeywords(w);
            var have = new List<uint>();
            var problems = new List<string>();
            string shaderProblem = ShaderStyleKeywordProblem(w.terrainMaterial.shader.keywordSpace.keywordNames);
            if (shaderProblem != null) problems.Add(shaderProblem);
            bool persistentWorld = EditorUtility.IsPersistent(w);
            var arr = w.styleVariantCarriers ?? Array.Empty<Material>();
            for (int i = 0; i < arr.Length; i++)
            {
                var c = arr[i];
                if (c == null) { problems.Add($"styleVariantCarriers[{i}] is empty"); continue; }
                if (c.shader == null || c.shader.name != ShaderName)
                {
                    problems.Add($"carrier {c.name} uses shader '{(c.shader != null ? c.shader.name : "none")}', not {ShaderName}");
                    continue;
                }
                string kwProblem = CarrierKeywordProblem(c.shaderKeywords, baseKw, out uint m);
                if (kwProblem != null) problems.Add($"carrier {c.name} {kwProblem}");
                if (persistentWorld && !EditorUtility.IsPersistent(c)) problems.Add($"carrier {c.name} is not an asset");
                have.Add(m);
            }
            string diff = StaleReason(expected, have);
            if (diff != null) problems.Insert(0, diff);
            why = problems.Count == 0 ? $"{expected.Count} carriers up to date" : string.Join("; ", problems);
            return problems.Count == 0;
        }

        // Every BiomeDensityField asset under `folders` (default: all of Assets), plus the surface of
        // every PlanetField there that is one, each once, in path order.
        public static List<BiomeDensityField> ProjectWorlds(string[] folders = null)
        {
            folders = folders ?? new[] { "Assets" };
            var seen = new HashSet<BiomeDensityField>();
            var list = new List<BiomeDensityField>();
            void Add(BiomeDensityField w)
            {
                if (w != null && EditorUtility.IsPersistent(w) && seen.Add(w)) list.Add(w);
            }
            foreach (var guid in AssetDatabase.FindAssets("t:BiomeDensityField", folders))
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                    Add(o as BiomeDensityField);
            foreach (var guid in AssetDatabase.FindAssets("t:PlanetField", folders))
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                    if (o is PlanetField pf) Add(pf.surface as BiomeDensityField);
            list.Sort((a, b) => string.CompareOrdinal(AssetDatabase.GetAssetPath(a), AssetDatabase.GetAssetPath(b)));
            return list;
        }

        [MenuItem(MenuPath)]
        public static void BuildAll()
        {
            var shader = Shader.Find(ShaderName);
            if (shader == null) { Debug.LogError($"{kLog} shader {ShaderName} not found; nothing built."); return; }
            string shaderProblem = ShaderStyleKeywordProblem(shader.keywordSpace.keywordNames);
            if (shaderProblem != null) Debug.LogError($"{kLog} {shaderProblem}. Carriers are built from BiomeStyleMask.StyleKeywords; fix the two lists first.");
            EnsureFolder(Folder);

            int worlds = 0, created = 0, updated = 0, repointed = 0;
            var used = new HashSet<string>();
            var toSave = new List<UnityEngine.Object>(); // only what this run changed; never other dirty assets
            var report = new StringBuilder();
            foreach (var w in ProjectWorlds())
            {
                if (!UsesSandTerrain(w)) continue;
                worlds++;
                var masks = ExpectedMasks(w); // sorted ascending
                var baseKw = BaseKeywords(w);
                var arr = new Material[masks.Count];
                for (int k = 0; k < masks.Count; k++)
                {
                    uint m = masks[k];
                    string path = CarrierPath(m, baseKw);
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (mat == null)
                    {
                        mat = new Material(shader);
                        ApplyKeywords(mat, m, baseKw);
                        AssetDatabase.CreateAsset(mat, path); // writes the file: nothing left to save
                        created++;
                    }
                    else
                    {
                        bool changed = false;
                        if (mat.shader != shader) { Undo.RecordObject(mat, "Build Style Variant Carriers"); mat.shader = shader; changed = true; }
                        if (!SameKeywords(mat, m, baseKw)) { Undo.RecordObject(mat, "Build Style Variant Carriers"); ApplyKeywords(mat, m, baseKw); changed = true; }
                        if (changed) { EditorUtility.SetDirty(mat); toSave.Add(mat); updated++; }
                    }
                    arr[k] = mat;
                    used.Add(path);
                }
                if (!SameArray(w.styleVariantCarriers, arr))
                {
                    Undo.RecordObject(w, "Build Style Variant Carriers");
                    w.styleVariantCarriers = arr;
                    EditorUtility.SetDirty(w);
                    toSave.Add(w);
                    repointed++;
                }
                report.Append($"\n  {AssetDatabase.GetAssetPath(w)}: {arr.Length} carriers" +
                              (baseKw.Count > 0 ? $" (+ terrainMaterial keywords {string.Join(" ", baseKw)})" : ""));
            }
            // SaveAssetIfDirty, not SaveAssets: the user may have other unsaved edits open. Saving a world
            // also writes any unsaved edit of that same world, which cannot be split off.
            foreach (var o in toSave) AssetDatabase.SaveAssetIfDirty(o);

            var orphans = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { Folder }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!used.Contains(p)) orphans.Add(p);
            }
            orphans.Sort(string.CompareOrdinal);
            Debug.Log($"{kLog} {worlds} worlds, {used.Count} carriers in {Folder} ({created} created, {updated} updated), " +
                      $"{repointed} worlds re-pointed.{report}" +
                      (orphans.Count > 0 ? $"\n  Unused carriers, kept (this tool never deletes): {string.Join(", ", orphans)}" : "") +
                      $"\n  Do not select, open or browse the carriers: every Inspector preview or Project-window thumbnail of one compiles its SandTerrain variant.");
        }

        static bool SameKeywords(Material m, uint mask, IEnumerable<string> baseKeywords)
        {
            var have = new SortedSet<string>(m.shaderKeywords ?? Array.Empty<string>(), StringComparer.Ordinal);
            return have.SetEquals(CarrierKeywords(mask, baseKeywords));
        }

        static bool SameArray(Material[] a, Material[] b)
        {
            if (a == null || b == null) return a == b || (a == null ? b.Length == 0 : a.Length == 0);
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            int slash = folder.LastIndexOf('/');
            string parent = folder.Substring(0, slash);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, folder.Substring(slash + 1));
        }

        // Fails a player build while any world's carriers are stale: a missing carrier means its variant
        // is not in the build, and chunks with that mask would fall back to another variant.
        public class BuildCheck : IPreprocessBuildWithReport
        {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report)
            {
                foreach (var w in ProjectWorlds())
                    if (!IsFresh(w, out string why))
                        throw new BuildFailedException($"{kLog} {w.name}: {why}. Run {MenuPath}.");
            }
        }
    }
}
