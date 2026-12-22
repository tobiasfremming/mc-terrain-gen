// World Domain preview: Marching Cubes / World Domain.
// Edit the WorldDomainSettings asset on the left; the map re-simulates from frame 0 on every change and settles live
// (like the Shadertoy), showing any of the 19 view modes. Hover the map for every channel's value at that point.
// No reset-all: Undo (Ctrl+Z) works on every edit, and "Revert to when opened" restores the settings as they were
// when this window first showed the asset in this session.
using System.Text;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    public sealed class WorldDomainWindow : EditorWindow
    {
        public const string kSettingsPath = "Assets/TerrainGen/Config/WorldDomain.asset";
        public const string kComputePath = "Assets/TerrainGen/Shaders/Compute/WorldDomain/WorldDomain.compute";
        const string kPrefMode = "MarchingCubes.WorldDomain.ViewMode";
        const string kPrefSteps = "MarchingCubes.WorldDomain.StepsPerUpdate";
        const string kPrefFlip = "MarchingCubes.WorldDomain.FlipY";
        const float kPanelWidth = 360f;
        const double kDebounce = 0.12;

        [SerializeField] WorldDomainSettings settings;
        [SerializeField] string openedJson;      // settings when first shown this session (Revert)
        [SerializeField] int openedFor;          // instance id the snapshot belongs to
        WorldDomainSimulator sim;
        WorldDomainMaps maps;
        UnityEditor.Editor settingsEditor;
        Vector2 scroll;
        int viewMode, stepsPerUpdate;
        bool flipY, gammaFix, paused;
        bool restartPending;
        double restartAt;
        Rect mapRect;
        Vector2? hoverUV;
        string status = "";

        [MenuItem("Marching Cubes/World Domain")]
        public static void Open()
        {
            var w = GetWindow<WorldDomainWindow>("World Domain");
            w.minSize = new Vector2(820, 420);
            w.Show();
        }

        void OnEnable()
        {
            viewMode = EditorPrefs.GetInt(kPrefMode, 0);
            stepsPerUpdate = EditorPrefs.GetInt(kPrefSteps, 20);
            flipY = EditorPrefs.GetBool(kPrefFlip, false);
            gammaFix = PlayerSettings.colorSpace == ColorSpace.Linear;
            if (settings == null) settings = AssetDatabase.LoadAssetAtPath<WorldDomainSettings>(kSettingsPath);
            EditorApplication.update += Tick;
            Undo.undoRedoPerformed += OnUndoRedo;
            Restart();
        }

        void OnDisable()
        {
            EditorApplication.update -= Tick;
            Undo.undoRedoPerformed -= OnUndoRedo;
            sim?.Dispose();
            sim = null;
            if (settingsEditor != null) DestroyImmediate(settingsEditor);
        }

        void OnUndoRedo() { ScheduleRestart(); Repaint(); }

        void ScheduleRestart()
        {
            restartPending = true;
            restartAt = EditorApplication.timeSinceStartup + kDebounce;
        }

        void Restart()
        {
            restartPending = false;
            maps = null;
            if (settings == null) { status = "No settings asset."; return; }
            if (settings.compute == null)
            {
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
                if (cs != null)
                {
                    Undo.RecordObject(settings, "Assign World Domain compute");
                    settings.compute = cs;
                    EditorUtility.SetDirty(settings);
                }
            }
            if (sim == null || sim.Settings != settings)
            {
                sim?.Dispose();
                sim = new WorldDomainSimulator(settings.compute);
            }
            if (!sim.IsValid) { status = "Compute shader missing or not compiled: " + kComputePath; return; }
            if (openedFor != settings.GetInstanceID())
            {
                openedFor = settings.GetInstanceID();
                openedJson = EditorJsonUtility.ToJson(settings);
            }
            sim.Begin(settings);
            sim.RenderView(viewMode, gammaFix);
            paused = false;
            Repaint();
        }

        void Tick()
        {
            if (restartPending && EditorApplication.timeSinceStartup >= restartAt) Restart();
            if (sim == null || !sim.IsValid || settings == null || paused || maps != null) return;
            int target = Mathf.Max(1, settings.frames);
            if (sim.Frame < target)
            {
                sim.Step(Mathf.Min(Mathf.Max(1, stepsPerUpdate), target - sim.Frame));
                sim.RenderView(viewMode, gammaFix);
                Repaint();
            }
            if (sim.Frame >= target && maps == null)
            {
                maps = sim.ReadBack();
                Repaint();
            }
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(kPanelWidth)))
                {
                    scroll = EditorGUILayout.BeginScrollView(scroll);
                    DrawControls();
                    EditorGUILayout.EndScrollView();
                }
                using (new EditorGUILayout.VerticalScope())
                    DrawMap();
            }
        }

        void DrawControls()
        {
            EditorGUI.BeginChangeCheck();
            var s = (WorldDomainSettings)EditorGUILayout.ObjectField("Settings", settings, typeof(WorldDomainSettings), false);
            if (EditorGUI.EndChangeCheck()) { settings = s; openedFor = 0; Restart(); }

            if (settings == null)
            {
                EditorGUILayout.HelpBox("No WorldDomainSettings asset. Create one at " + kSettingsPath +
                                        " (Shadertoy defaults).", MessageType.Info);
                if (GUILayout.Button("Create settings asset")) CreateSettings();
                return;
            }

            EditorGUI.BeginChangeCheck();
            int mode = EditorGUILayout.Popup("View", viewMode, WorldDomainSimulator.ViewModeNames);
            if (EditorGUI.EndChangeCheck())
            {
                viewMode = mode;
                EditorPrefs.SetInt(kPrefMode, mode);
                sim?.RenderView(viewMode, gammaFix);
            }

            EditorGUI.BeginChangeCheck();
            stepsPerUpdate = EditorGUILayout.IntSlider(new GUIContent("Frames per update",
                "How fast the map settles in the preview. The result does not depend on it."), stepsPerUpdate, 1, 500);
            flipY = EditorGUILayout.Toggle(new GUIContent("Flip Y", "Only if north (top of the Shadertoy) shows at the bottom."), flipY);
            bool gf = EditorGUILayout.Toggle(new GUIContent("Gamma fix", "Decode the Shadertoy colours for a linear-space Editor. " +
                                                                     "Turn off if the colours look darker than in Shadertoy."), gammaFix);
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetInt(kPrefSteps, stepsPerUpdate);
                EditorPrefs.SetBool(kPrefFlip, flipY);
                if (gf != gammaFix) { gammaFix = gf; sim?.RenderView(viewMode, gammaFix); }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Re-run")) Restart();
                if (GUILayout.Button(paused ? "Resume" : "Pause")) paused = !paused;
                if (GUILayout.Button(new GUIContent("Save PNG", "The current view, as the Shadertoy shows it."))) SavePng();
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(openedJson)))
                if (GUILayout.Button(new GUIContent("Revert to when opened",
                        "Settings as they were when this window first showed them this session (undoable).")))
                {
                    Undo.RecordObject(settings, "Revert World Domain settings");
                    EditorJsonUtility.FromJsonOverwrite(openedJson, settings);
                    EditorUtility.SetDirty(settings);
                    ScheduleRestart();
                }

            EditorGUILayout.Space();
            UnityEditor.Editor.CreateCachedEditor(settings, null, ref settingsEditor);
            EditorGUI.BeginChangeCheck();
            settingsEditor.OnInspectorGUI();
            if (EditorGUI.EndChangeCheck()) ScheduleRestart();
        }

        void DrawMap()
        {
            int target = settings != null ? Mathf.Max(1, settings.frames) : 0;
            string frameText = sim != null && sim.IsValid
                ? "frame " + sim.Frame + " / " + target + (maps != null ? "  (settled, values readable)" : paused ? "  (paused)" : "")
                : status;
            if (sim != null && sim.IsValid)
                frameText += "   map " + sim.Resolution.x + "x" + sim.Resolution.y + ", hydrology " + sim.HydroSize.x + "x" + sim.HydroSize.y;
            EditorGUILayout.LabelField(frameText, EditorStyles.miniLabel);

            Rect area = GUILayoutUtility.GetRect(10, 10, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (sim == null || !sim.IsValid || sim.View == null) return;

            float aspect = (float)sim.Resolution.x / sim.Resolution.y;
            float w = area.width, h = w / aspect;
            if (h > area.height) { h = area.height; w = h * aspect; }
            mapRect = new Rect(area.x + (area.width - w) * 0.5f, area.y, w, h);
            if (Event.current.type == EventType.Repaint)
            {
                var coords = flipY ? new Rect(0, 1, 1, -1) : new Rect(0, 0, 1, 1);
                GUI.DrawTextureWithTexCoords(mapRect, sim.View, coords, false);
            }

            var e = Event.current;
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag)
            {
                hoverUV = mapRect.Contains(e.mousePosition)
                    ? new Vector2((e.mousePosition.x - mapRect.x) / mapRect.width,
                                  flipY ? (e.mousePosition.y - mapRect.y) / mapRect.height
                                        : 1f - (e.mousePosition.y - mapRect.y) / mapRect.height)
                    : (Vector2?)null;
                Repaint();
            }
            wantsMouseMove = true;

            if (hoverUV.HasValue)
                EditorGUILayout.HelpBox(maps != null ? Describe(maps.Sample(hoverUV.Value), hoverUV.Value)
                                                     : "Values are readable once the map has settled.", MessageType.None);
        }

        static string Describe(WorldDomainSample s, Vector2 uv)
        {
            var b = new StringBuilder();
            b.AppendFormat("uv {0:F3}, {1:F3}   lat {2:F2}   {3}\n", uv.x, uv.y, uv.y * 2f - 1f, s.isOcean ? "OCEAN" : "land");
            b.AppendFormat("height {0:F4}  volcanism {1:F3}  slope {2:F3}  relief {3:F3}  coast {4:F3}\n",
                s.height, s.volcanism, s.slope, s.relief, s.coastDistance);
            b.AppendFormat("temperature {0:F3}  precipitation {1:F3}  moisture avail. {2:F3}  vapour {3:F3}  rain diff {4:+0.000;-0.000}\n",
                s.temperature, s.precipitation, s.moistureAvailability, s.vapor, s.precipitationDifference);
            b.AppendFormat("pressure {0:F3} (raw {1:F3})  wind ({2:F3}, {3:F3}) |{4:F3}|\n",
                s.pressure, s.rawPressure, s.wind.x, s.wind.y, s.wind.magnitude);
            b.AppendFormat("flow {0:E2}  fill {1:F4}  dir {2}  sediment {3:E2}  deposition {4:E2}  lake {5:F4}",
                s.flow, s.filledElevation, s.downstreamDir, s.sediment, s.deposition, s.lakeDepth);
            return b.ToString();
        }

        void CreateSettings()
        {
            var s = CreateInstance<WorldDomainSettings>();
            s.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            AssetDatabase.CreateAsset(s, kSettingsPath);
            AssetDatabase.SaveAssets();
            settings = s;
            openedFor = 0;
            Restart();
        }

        void SavePng()
        {
            if (sim == null || !sim.IsValid) return;
            string path = EditorUtility.SaveFilePanel("Save World Domain view", "", "worlddomain_view" + viewMode + ".png", "png");
            if (string.IsNullOrEmpty(path)) return;
            sim.RenderView(viewMode, false);   // raw Shadertoy colours
            var prev = RenderTexture.active;
            RenderTexture.active = sim.View;
            var tex = new Texture2D(sim.Resolution.x, sim.Resolution.y, TextureFormat.RGBA32, false, true);
            tex.ReadPixels(new Rect(0, 0, sim.Resolution.x, sim.Resolution.y), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            DestroyImmediate(tex);
            sim.RenderView(viewMode, gammaFix);
        }
    }
}
