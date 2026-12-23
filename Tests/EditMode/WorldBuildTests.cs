using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WorldBuild;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // World Build in Unity. What it makes is tested outside: dotnet run -c Release --project Tools~/WorldBuildHarness
    public class WorldBuildTests
    {
        static Land Island()
        {
            var s = new Size(60, 40); var l = new Land { size = s, cell = 1000f, height = new float[s.N], rain = new float[s.N], temperature = new float[s.N], volcanism = new float[s.N], noiseHeat = new float[s.N], noiseRain = new float[s.N], noisePressure = new float[s.N] };
            for (int i = 0; i < s.N; i++) { float x = i % 60 - 30, z = i / 60 - 20; l.height[i] = 900f - 70f * Mathf.Sqrt(x * x * 0.5f + z * z) + 150f * Mathf.PerlinNoise(x * 0.2f + 50f, z * 0.2f + 50f); l.rain[i] = 0.5f; l.temperature[i] = 0.5f; }
            return l;
        }
        static WorldSettings Quick => new WorldSettings { cell = 300f, steps = new[] { 6, 3 } };

        [Test] public void BurstGivesTheNumbersOfPlainCode()
        {
            try
            {
                if (!FlowBurst.Wanted) Assert.Ignore("Burst is off."); Assert.IsTrue(FlowBurst.Prepare(), "Burst has not compiled the two methods"); var fast = WorldBuilder.Build(Island(), Quick, null, default); Flow.FastFlood = null; Flow.FastAccumulate = null; var plain = WorldBuilder.Build(Island(), Quick, null, default);
                CollectionAssert.AreEqual(plain.world.receiver, fast.world.receiver); CollectionAssert.AreEqual(plain.world.height, fast.world.height); CollectionAssert.AreEqual(plain.world.flow, fast.world.flow);
            }
            finally { Flow.FastFlood = null; Flow.FastAccumulate = null; }
        }

        [Test] public void ClosingTheWindowEndsTheBuild()
        {
            var w = ScriptableObject.CreateInstance<WorldBuildWindow>(); w.KeepIn = null; var s = ScriptableObject.CreateInstance<WorldBuildSettings>();
            try
            {
                s.world = Quick; s.world.steps = new[] { 500, 500 }; w.Settings = s; w.Build(Island()); Assert.IsTrue(w.Busy && w.Holds, "it builds"); var job = (WorldBuildJob)typeof(WorldBuildWindow).GetField("_job", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(w);
                var t = Stopwatch.StartNew(); Object.DestroyImmediate(w); Assert.Less(t.ElapsedMilliseconds, 2000); Assert.IsTrue(job.Wait(0), "the thread has ended"); Assert.IsTrue(job.Cancelled); Assert.IsFalse(w.Holds, "scripts can load again");
            }
            finally { if (w != null) Object.DestroyImmediate(w); Object.DestroyImmediate(s); }
        }

        [Test] public void ACancelledBuildLeavesTheLastOneAsItWas()
        {
            string keep = Path.GetTempFileName(); var w = ScriptableObject.CreateInstance<WorldBuildWindow>(); w.KeepIn = keep; var s = ScriptableObject.CreateInstance<WorldBuildSettings>(); var tick = typeof(WorldBuildWindow).GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Instance);
            void Finish() { var t = Stopwatch.StartNew(); while (w.Busy && t.ElapsedMilliseconds < 30000) { System.Threading.Thread.Sleep(5); tick.Invoke(w, null); } Assert.IsFalse(w.Busy || w.Holds, "it has ended"); }
            try
            {
                s.world = Quick; w.Settings = s; w.Build(Island()); Finish(); var made = w.Result; Assert.IsNotNull(made); string title = w.MadeWith, notes = w.Notes; Assert.AreEqual(title, WorldKeep.Title(keep), "kept for after a reload");
                s.world.seed = 7; s.world.steps = new[] { 500, 500 }; w.Build(Island()); ((WorldBuildJob)typeof(WorldBuildWindow).GetField("_job", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(w)).Cancel(); Finish();
                Assert.AreSame(made, w.Result); Assert.AreEqual(title, w.MadeWith); Assert.AreEqual(notes, w.Notes);
            }
            finally { Object.DestroyImmediate(w); Object.DestroyImmediate(s); File.Delete(keep); }
        }

        [Test] public void SettingsThatAreThereAreNeverReplaced()
        {
            const string path = "Assets/WorldBuildTest_tmp.asset"; Assert.IsFalse(File.Exists(path));
            try { var a = WorldBuildWindow.LoadOrMake(path, out _); a.world.seed = 4711; EditorUtility.SetDirty(a); AssetDatabase.SaveAssetIfDirty(a); Assert.AreEqual(4711, WorldBuildWindow.LoadOrMake(path, out var p).world.seed); Assert.IsNull(p); }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test] public void EverySettingHasARow()
        {
            var s = ScriptableObject.CreateInstance<WorldBuildSettings>(); try { var so = new SerializedObject(s); foreach (var r in WorldBuildWindow.Rows.Where(r => r.head == null)) Assert.IsNotNull(so.FindProperty(r.path), r.path); } finally { Object.DestroyImmediate(s); }
            var paths = new HashSet<string>(WorldBuildWindow.Rows.Select(r => r.path)) { "world.seed" }; foreach (var (name, type) in new[] { ("world", typeof(WorldSettings)), ("plates", typeof(PlateSettings)) }) foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) Assert.IsTrue(paths.Contains(name + "." + f.Name), name + "." + f.Name);
        }

        [Test] public void TheWindReadsASavedWorld()
        {
            string d = Path.Combine(Path.GetTempPath(), "world_build_" + Guid.NewGuid().ToString("N"));
            try
            {
                var l = Island(); Assert.IsTrue(WorldSave.Save(WorldBuilder.Build(l, Quick, null, default), l, 1234, "{}", d, DateTime.Now, out var p), p);
                var m = WindMapData.FromBytes(File.ReadAllBytes(Path.Combine(d, "Weather.bytes"))); Assert.IsNotNull(m); Assert.AreEqual(1234, m.settingsHash); Assert.AreEqual(60, m.width);
            }
            finally { if (Directory.Exists(d)) Directory.Delete(d, true); }
        }
    }
}
