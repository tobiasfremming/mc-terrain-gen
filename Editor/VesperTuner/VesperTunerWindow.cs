// The Vesper Tuner (rev 3 task 5, docs/superpowers/specs/2026-10-22-vesper-rev3-design.md "The Vesper Tuner"): tune Vesper
// in the Editor by direct manipulation while Tools~/SpeciesGen/Vesper.py stays the source.
//   Menu  Marching Cubes / Vesper Tuner: this window, and the rig in the open scene (VesperTunerRig: drag the handles,
//         scale the spheres; the rest-pose skeleton redraws live).
//   The window: the selected handle's values and its re-attach dropdown (the mother joint), every tunable as a slider /
//         field / joint dropdown by group, Save, Revert, the Python settings.
//   Play mode: the same edits apply live (throttled) to the loaded Vesper.asset in memory, so VesperLab respawns Vesper
//         (CreatureSpecies.Changed); every edit is kept (VesperTunerStore over SessionState) and is back in the tuner after
//         play mode ends. The asset in memory is put back as it was when play mode ends (nothing is written to disk).
//   Save  (edit mode): Vesper.tuning.json = the tuned values (VesperTuner.Collect: the changes, plus every name the file
//         already had), then `python Vesper.py <Assets/TerrainGen>` (VesperTunerPython), the asset reimported, and a diff
//         summary logged (old → new per changed tunable). On a Python failure the earlier JSON is put back.
// Editor-only (TerrainGen.Editor): nothing of it ships; the asset stays the runtime input.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using CreatureKit;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    // The Editor's store backend: SessionState survives domain reloads (play mode), not an Editor restart.
    public sealed class SessionStateBackend : IVesperTunerBackend
    {
        public string Get(string key) { string s = SessionState.GetString(key, ""); return s.Length == 0 ? null : s; }
        public void Set(string key, string value) { if (value == null) SessionState.EraseString(key); else SessionState.SetString(key, value); }
    }

    public sealed class VesperTunerWindow : EditorWindow
    {
        public const string kAssetPath = "Assets/TerrainGen/Config/Creatures/Vesper.asset";
        const string kPrefPython = "MarchingCubes.VesperTuner.Python", kPrefKit = "MarchingCubes.VesperTuner.KitScripts";
        const string kPrefLive = "MarchingCubes.VesperTuner.Live";
        const double kLiveInterval = 0.25;   // s between live applies in play mode

        VesperTunerModel model;
        VesperTunerRig rig;
        readonly VesperTunerStore store = new VesperTunerStore(new SessionStateBackend());
        Vector2 scroll;
        [SerializeField] List<string> openGroups = new List<string>();   // the open foldouts (survive a domain reload)
        string status;
        bool liveDirty;
        [SerializeField] bool wantRig = true;   // false after Remove rig (until Open / Rebuild rig); survives a domain reload
        static bool warnedValidate;
        double nextLive;
        // play mode: the asset's own parts and modules, put back when play mode ends
        List<CreaturePart> savedParts;
        List<CreatureModule> savedModules;

        [MenuItem("Marching Cubes/Vesper Tuner")]
        public static void Open()
        {
            var w = GetWindow<VesperTunerWindow>("Vesper Tuner");
            w.Load();
            w.wantRig = true;
            w.EnsureRig(true);
            w.Show();
        }

        void OnEnable()
        {
            EditorApplication.update += OnUpdate;
            EditorApplication.playModeStateChanged += OnPlayMode;
            SceneView.duringSceneGui += OnSceneGui;
            Selection.selectionChanged += Repaint;
            if (model == null) Load();   // the rig: OnUpdate (EnsureRig when wantRig)
        }

        void OnDisable()
        {
            EditorApplication.update -= OnUpdate;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            SceneView.duringSceneGui -= OnSceneGui;
            Selection.selectionChanged -= Repaint;
            rig?.Dispose();
            PutAssetBack();
        }

        // ------------------------------------------------------------ the model, the rig

        void Load()
        {
            model?.Dispose();
            var asset = AssetDatabase.LoadAssetAtPath<CreatureSpecies>(kAssetPath);
            if (asset == null) { model = null; status = "Missing " + kAssetPath; return; }
            try
            {
                model = new VesperTunerModel(asset);
                if (store.Restore(model)) status = "Restored " + model.Changed().Count + " kept value(s) (play mode / reload).";
            }
            catch (Exception e) { model = null; status = e.Message; Debug.LogException(e); }
        }

        void EnsureRig(bool frame)
        {
            if (model == null) return;
            Vector3 at = Vector3.zero;
            SceneView sv = SceneView.lastActiveSceneView;
            if (sv != null) { at = sv.pivot; at.y = 0f; }
            GameObject existing = VesperTunerRig.Find();
            rig?.Dispose();
            rig = VesperTunerRig.Ensure(model, existing != null ? existing.transform.position : at);
            if (frame && sv != null && rig.Root != null) sv.Frame(new Bounds(rig.Root.position + new Vector3(0f, 2f, -5f), new Vector3(8f, 4f, 14f)), false);
        }

        void Changed()
        {
            store.Keep(model);
            rig?.PlaceAll();
            if (EditorApplication.isPlaying && Live) liveDirty = true;
            SceneView.RepaintAll();
            Repaint();
        }

        bool Live { get => EditorPrefs.GetBool(kPrefLive, true); set => EditorPrefs.SetBool(kPrefLive, value); }

        void OnUpdate()
        {
            if (model == null) return;
            if (wantRig && (rig == null || !rig.Alive)) EnsureRig(false);   // a scene change, a reload
            if (rig != null && rig.Sync() != null) Changed();
            if (rig != null && rig.SkinPending) SceneView.RepaintAll();   // the skin preview rebakes on a repaint once the values settle
            if (liveDirty && EditorApplication.timeSinceStartup >= nextLive) { liveDirty = false; nextLive = EditorApplication.timeSinceStartup + kLiveInterval; ApplyLive(); }
        }

        void OnSceneGui(SceneView sv)
        {
            if (model == null || rig == null) return;
            rig.Draw();
            string id = rig.HandleOf(Selection.activeGameObject);
            if (id != null && rig.Root != null)
            {
                TunerHandle h = model.Handle(id);
                Handles.Label(rig.Root.TransformPoint(h.Position) + Vector3.up * 0.15f, h.Label);
            }
        }

        // ------------------------------------------------------------ play mode

        void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.ExitingPlayMode) PutAssetBack();
            if (s == PlayModeStateChange.EnteredEditMode || s == PlayModeStateChange.EnteredPlayMode)
            {
                Load();          // the asset's values + what the store kept
                if (wantRig) EnsureRig(false);
                if (s == PlayModeStateChange.EnteredPlayMode && model != null && model.Changed().Count > 0 && Live) liveDirty = true;
                Repaint();
            }
        }

        // The tuned parts and modules onto the loaded asset (in memory only), then its OnValidate: CreatureSpecies.Changed
        // makes VesperLab respawn Vesper.
        void ApplyLive()
        {
            if (model == null || !EditorApplication.isPlaying || model.Error != null) return;
            CreatureSpecies a = model.Asset;
            if (savedParts == null) { savedParts = new List<CreaturePart>(a.parts); savedModules = new List<CreatureModule>(a.modules); }
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            model.BuildInto(parts, modules);
            a.parts = parts; a.modules = modules;
            Validate(a);
            status = "Live: applied " + model.Changed().Count + " tuned value(s) to Vesper in play mode.";
        }

        void PutAssetBack()
        {
            if (savedParts == null || model == null) return;
            CreatureSpecies a = model.Asset;
            if (a != null) { a.parts = savedParts; a.modules = savedModules; Validate(a); }
            savedParts = null; savedModules = null;
        }

        static void Validate(CreatureSpecies a)
        {
            MethodInfo m = typeof(CreatureSpecies).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (m != null) { m.Invoke(a, null); return; }
            a.InvalidateCompiled();
            if (!warnedValidate)
            {
                warnedValidate = true;
                Debug.LogWarning("[Vesper Tuner] CreatureSpecies.OnValidate not found: the asset's compiled view is dropped but CreatureSpecies.Changed is not raised, so VesperLab will not respawn Vesper on a live edit (respawn it by hand).");
            }
        }

        // ------------------------------------------------------------ the window

        void OnGUI()
        {
            if (model == null)
            {
                EditorGUILayout.HelpBox(status ?? "No model.", MessageType.Error);
                if (GUILayout.Button("Reload")) { Load(); EnsureRig(true); }
                return;
            }
            Dictionary<string, float[]> changed = model.Changed();
            EditorGUILayout.LabelField("Vesper.py is the source; Save writes Tools~/SpeciesGen/" + VesperTuner.kTuningFile + " and runs it.", EditorStyles.wordWrappedMiniLabel);
            if (model.Error != null) EditorGUILayout.HelpBox("The tuned copy does not compile: " + model.Error, MessageType.Error);
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button(new GUIContent($"Save ({changed.Count} changed)", "Write Vesper.tuning.json, run Vesper.py, reimport Vesper.asset"))) Save();
                if (GUILayout.Button(new GUIContent("Revert", "Back to Vesper.asset's values (forgets the kept values)"))) { model.RevertToAsset(); store.Clear(); Changed(); }
                if (GUILayout.Button(new GUIContent("Rebuild rig", "A fresh rig at the Scene view's pivot"))) { VesperTunerRig.DestroyAll(); wantRig = true; EnsureRig(true); }
                if (GUILayout.Button("Remove rig")) { VesperTunerRig.DestroyAll(); rig?.Dispose(); rig = null; wantRig = false; }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                bool show = EditorGUILayout.ToggleLeft(new GUIContent("Show skin", "The skin (ImplicitSkin + membrane) on the rest pose, rebaked when the values settle"), VesperTunerRig.ShowSkin);
                if (show != VesperTunerRig.ShowSkin) { VesperTunerRig.ShowSkin = show; SceneView.RepaintAll(); }
                if (rig != null && rig.SkinVertices > 0) EditorGUILayout.LabelField($"{rig.SkinVertices} verts, last bake {rig.LastBakeMs:F0} ms", EditorStyles.miniLabel);
            }
            if (EditorApplication.isPlaying)
            {
                bool live = EditorGUILayout.ToggleLeft("Live in play mode (Vesper respawns; kept after play mode)", Live);
                if (live != Live) { Live = live; if (live) liveDirty = true; }
                EditorGUILayout.HelpBox("Play mode: edits are kept when play mode ends. Save after you exit.", MessageType.None);
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            Selected();
            Reattach();
            string group = null; bool open = false;
            foreach (Tunable t in VesperTunables.All)
            {
                if (t.Group != group)
                {
                    group = t.Group;
                    bool was = openGroups.Contains(group);
                    open = was;
                    open = EditorGUILayout.Foldout(open, group + Count(group, changed), true);
                    if (open != was) { if (open) openGroups.Add(group); else openGroups.Remove(group); }
                }
                if (open) Field(t, changed.ContainsKey(t.Name));
            }
            Settings();
            EditorGUILayout.EndScrollView();
        }

        static string Count(string group, Dictionary<string, float[]> changed)
        {
            int n = 0;
            foreach (string k in changed.Keys) if (VesperTunables.Find(k).Group == group) n++;
            return n > 0 ? $"  ({n} changed)" : "";
        }

        void Selected()
        {
            string id = rig?.HandleOf(Selection.activeGameObject);
            if (id == null) { EditorGUILayout.HelpBox("Select a handle in the Scene view: move it (W), scale a sphere (R).", MessageType.None); return; }
            TunerHandle h = model.Handle(id);
            EditorGUILayout.LabelField("Selected: " + h.Label + "  (" + h.Id + ")", EditorStyles.boldLabel);
            foreach (string n in TunablesOf(h)) Field(VesperTunables.Find(n), !VesperTunerModel.Same(model.Values[n], model.Baseline[n]));
            EditorGUILayout.Space();
        }

        // the tunables a handle drives (and its joint: the re-attach dropdown)
        static IEnumerable<string> TunablesOf(TunerHandle h)
        {
            switch (h.Kind)
            {
                case HandleKind.ProfileKey:
                    string k = h.Id.Substring("PROFILE_".Length);
                    return new[] { $"PROFILE_{k}_HEIGHT", $"PROFILE_{k}_HALF_WIDTH", $"PROFILE_{k}_HALF_HEIGHT", $"PROFILE_{k}_SPACING", $"PROFILE_{k}_BEND" };
                case HandleKind.Socket:
                    return h.Id == "ARM_SOCKET" ? new[] { "ARM_JOINT", "ARM_SOCKET_X", "ARM_SOCKET_Y", "ARM_SOCKET_Z" } : new[] { "HIND_JOINT", "HIND_SOCKET" };
                case HandleKind.Rest:
                    return h.Id == "ARM_REST" ? new[] { "ARM_JOINT", "ARM_REST_X", "ARM_REST_Z" } : new[] { "HIND_JOINT", "HIND_REST" };
                case HandleKind.ChainPoint:
                {
                    string C = h.Id.Substring(0, h.Id.IndexOf('_'));
                    return h.Id.EndsWith("_START") ? new[] { C + "_JOINT", C + "_START" } : new[] { C + "_END", C + "_END_OFFSET" };
                }
                default:
                {
                    string C = h.Id.Substring(0, h.Id.IndexOf('_'));
                    return new[] { C + "_RADII" };
                }
            }
        }

        void Reattach()
        {
            EditorGUILayout.LabelField("Re-attach (the mother joint)", EditorStyles.boldLabel);
            foreach (string n in new[] { "ARM_JOINT", "HIND_JOINT", "HUMP_JOINT", "HUMP_END", "KEEL_JOINT", "KEEL_END", "POUCH_JOINT", "POUCH_END" })
                Field(VesperTunables.Find(n), !VesperTunerModel.Same(model.Values[n], model.Baseline[n]));
            EditorGUILayout.Space();
        }

        string[] jointNames;
        string[] JointNames()
        {
            int n = model.JointCount;
            if (jointNames != null && jointNames.Length == n) return jointNames;
            jointNames = new string[n];
            for (int i = 0; i < n; i++)
                jointNames[i] = $"joint {i}" + (i <= 3 ? " (head)" : i <= 10 ? " (neck)" : i == 11 ? " (shoulders)" : i <= 15 ? " (trunk)" : i == 16 ? " (hips)" : " (tail)");
            return jointNames;
        }

        void Field(Tunable t, bool isChanged)
        {
            float[] v = model.Get(t.Name), nv = null;
            string label = (isChanged ? "● " : "") + t.Label;
            var content = new GUIContent(label, t.Name);
            EditorGUI.BeginChangeCheck();
            switch (t.Kind)
            {
                case TunableKind.Number:
                    nv = new[] { EditorGUILayout.Slider(content, v[0], t.Min, t.Max) };
                    break;
                case TunableKind.Joint:
                    nv = new[] { (float)EditorGUILayout.Popup(content, Mathf.RoundToInt(v[0]), JointNames()) };
                    break;
                case TunableKind.Vector:
                    Vector3 x = EditorGUILayout.Vector3Field(content, new Vector3(v[0], v[1], v[2]));
                    nv = new[] { x.x, x.y, x.z };
                    break;
                case TunableKind.List:
                    EditorGUILayout.LabelField(content);
                    nv = (float[])v.Clone();
                    EditorGUI.indentLevel++;
                    for (int i = 0; i < v.Length; i++) nv[i] = EditorGUILayout.Slider("[" + i + "]", v[i], t.Min, t.Max);
                    EditorGUI.indentLevel--;
                    break;
            }
            if (EditorGUI.EndChangeCheck() && nv != null && model.Set(t.Name, nv)) Changed();
        }

        void Settings()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Python (Save)", EditorStyles.boldLabel);
            string py = EditorGUILayout.TextField(new GUIContent("Python executable", "Blank: python, then py -3"), EditorPrefs.GetString(kPrefPython, ""));
            if (py != EditorPrefs.GetString(kPrefPython, "")) EditorPrefs.SetString(kPrefPython, py);
            string kit = EditorGUILayout.TextField(new GUIContent("CREATURE_KIT_SCRIPTS", "Blank: <project>/.claude/skills/creature-kit/scripts, else Vesper.py searches"), EditorPrefs.GetString(kPrefKit, ""));
            if (kit != EditorPrefs.GetString(kPrefKit, "")) EditorPrefs.SetString(kPrefKit, kit);
            if (GUILayout.Button("Test Python (Vesper.py --list-tunables)"))
            {
                VesperTunerPython.Result r;
                try
                {
                    EditorUtility.DisplayProgressBar("Vesper Tuner", "python Vesper.py --list-tunables ...", 0.5f);
                    r = VesperTunerPython.Run(EditorPrefs.GetString(kPrefPython, ""), KitScripts(), GeneratorPath(), "--list-tunables");
                }
                finally { EditorUtility.ClearProgressBar(); }
                status = r.Ok ? $"Python OK ({r.Exe}): Vesper.py declares {Count(r.Output, '"') / 2} tunables." : "Python failed: " + r;
                if (!r.Ok) Debug.LogError("[Vesper Tuner] " + r);
            }
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(new GUIContent("Reset to Vesper.py's defaults", "Delete Vesper.tuning.json and run Vesper.py")) &&
                    EditorUtility.DisplayDialog("Vesper Tuner", "Delete Vesper.tuning.json and regenerate Vesper.asset from Vesper.py's defaults?", "Reset", "Cancel"))
                    ResetToDefaults();
        }

        static int Count(string s, char c) { int n = 0; if (s != null) foreach (char x in s) if (x == c) n++; return n; }

        // ------------------------------------------------------------ Save

        static string TerrainGenDir => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(kAssetPath)), "..", ".."));
        static string GeneratorPath() => Path.Combine(TerrainGenDir, "Tools~", "SpeciesGen", "Vesper.py");
        static string TuningPath() => Path.Combine(TerrainGenDir, "Tools~", "SpeciesGen", VesperTuner.kTuningFile);
        static string KitScripts() => VesperTunerPython.KitScripts(EditorPrefs.GetString(kPrefKit, ""), Path.GetFullPath("."));

        void Save()
        {
            if (model == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (model.Error != null) { EditorUtility.DisplayDialog("Vesper Tuner", "The tuned copy does not compile:\n" + model.Error, "OK"); return; }
            string path = TuningPath();
            string earlierText = File.Exists(path) ? File.ReadAllText(path) : null;
            Dictionary<string, float[]> earlier = null;
            if (earlierText != null)
            {
                try { earlier = VesperTuner.ParseJson(earlierText); }
                catch (FormatException e) { Debug.LogError($"[Vesper Tuner] {path}: {e.Message} - not saved"); return; }
            }
            Dictionary<string, float[]> values = VesperTuner.Collect(model, earlier);
            if (values.Count == 0) { status = "Nothing tuned: Vesper.py's defaults are the asset."; return; }
            var before = new Dictionary<string, float[]>();
            foreach (var kv in model.Baseline) before[kv.Key] = kv.Value;

            File.WriteAllText(path, VesperTuner.ToJson(values), new UTF8Encoding(false));
            VesperTunerPython.Result r;
            try
            {
                EditorUtility.DisplayProgressBar("Vesper Tuner", "python Vesper.py ...", 0.5f);
                r = VesperTunerPython.Run(EditorPrefs.GetString(kPrefPython, ""), KitScripts(), GeneratorPath(), TerrainGenDir);
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (!r.Ok)
            {
                if (earlierText != null) File.WriteAllText(path, earlierText, new UTF8Encoding(false)); else File.Delete(path);
                status = "Save failed (Vesper.tuning.json put back): see the console.";
                Debug.LogError("[Vesper Tuner] Vesper.py failed - " + r);
                return;
            }
            Reimported(before, values, r);
        }

        void ResetToDefaults()
        {
            string path = TuningPath();
            string earlierText = File.Exists(path) ? File.ReadAllText(path) : null;
            var before = new Dictionary<string, float[]>();
            foreach (var kv in model.Baseline) before[kv.Key] = kv.Value;
            if (earlierText != null) File.Delete(path);
            VesperTunerPython.Result r;
            try
            {
                EditorUtility.DisplayProgressBar("Vesper Tuner", "python Vesper.py (defaults) ...", 0.5f);
                r = VesperTunerPython.Run(EditorPrefs.GetString(kPrefPython, ""), KitScripts(), GeneratorPath(), TerrainGenDir);
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (!r.Ok)
            {
                if (earlierText != null) File.WriteAllText(path, earlierText, new UTF8Encoding(false));
                Debug.LogError("[Vesper Tuner] Vesper.py failed - " + r);
                return;
            }
            Reimported(before, null, r);
        }

        void Reimported(Dictionary<string, float[]> before, Dictionary<string, float[]> wanted, VesperTunerPython.Result r)
        {
            AssetDatabase.ImportAsset(kAssetPath, ImportAssetOptions.ForceUpdate);
            var asset = AssetDatabase.LoadAssetAtPath<CreatureSpecies>(kAssetPath);
            Validate(asset);   // its compiled view dropped (and CreatureSpecies.Changed raised)
            Dictionary<string, float[]> after = VesperTunables.Read(asset.parts, asset.modules);
            List<string> diff = VesperTuner.Diff(before, after);
            var missed = new List<string>();
            if (wanted != null)
                foreach (var kv in wanted)
                    for (int i = 0; i < kv.Value.Length; i++)
                        if (Mathf.Abs(after[kv.Key][i] - kv.Value[i]) > 1e-6f) { missed.Add(kv.Key); break; }
            var sb = new StringBuilder();
            sb.Append(wanted != null ? $"[Vesper Tuner] Saved {wanted.Count} tuned value(s) to {VesperTuner.kTuningFile}; " : "[Vesper Tuner] Reset to Vesper.py's defaults; ");
            sb.Append($"Vesper.py ({r.Exe}) rewrote Vesper.asset: {diff.Count} change(s)");
            foreach (string l in diff) sb.Append("\n  ").Append(l);
            if (!string.IsNullOrWhiteSpace(r.Output)) sb.Append("\n").Append(r.Output.Trim());
            Debug.Log(sb.ToString());
            if (missed.Count > 0) Debug.LogWarning("[Vesper Tuner] these did not land in the asset as tuned: " + string.Join(", ", missed));
            store.Clear();
            model?.Dispose();
            model = new VesperTunerModel(asset);
            VesperTunerRig.DestroyAll();
            if (wantRig) EnsureRig(false);
            status = (wanted != null ? "Saved" : "Reset") + $": {diff.Count} change(s) in Vesper.asset (the console has the list). Commit Vesper.tuning.json and Vesper.asset.";
            Repaint();
        }
    }
}
