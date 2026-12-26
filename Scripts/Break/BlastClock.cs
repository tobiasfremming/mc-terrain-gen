using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

// Who takes the time in a frame, for FirstBlast: the start of a session and the frames of its first blast. One line at the top of a method on the main thread is enough:
//     using var clocked = BlastClock.Of("WoodStage.Update");
// Costs next to nothing and makes no garbage; off when nobody watches. What the engine does is read from its own profiler marks, which are there without the Profiler window.
public static class BlastClock
{
    public static bool On; const int kMost = 96; static readonly string[] s_name = new string[kMost]; static readonly long[] s_ticks = new long[kMost]; static int s_n;
    public readonly struct Part : IDisposable { readonly string _name; readonly long _from; public Part(string name) { _name = name; _from = Stopwatch.GetTimestamp(); } public void Dispose() { if (_name != null) Add(_name, Stopwatch.GetTimestamp() - _from); } }
    public static Part Of(string name) => On ? new Part(name) : default;
    public static void Add(string name, long ticks) { for (int i = 0; i < s_n; i++) if (ReferenceEquals(s_name[i], name)) { s_ticks[i] += ticks; return; } if (s_n < kMost) { s_name[s_n] = name; s_ticks[s_n++] = ticks; } }
    public static void Zero() => s_n = 0;

    // The three that took longest since Zero, and the engine's three of the frame before. A part may be inside another one.
    public static string Largest(float least = 2f)
    {
        var l = new List<(double ms, string name)>(); for (int i = 0; i < s_n; i++) l.Add((s_ticks[i] * 1000.0 / Stopwatch.Frequency, s_name[i])); string a = Three(l, 3); l.Clear(); foreach (var (name, r) in s_marks) if (r.Valid) l.Add((r.LastValue * 1e-6, name)); string b = Three(l, 5); return a.Length == 0 && b.Length == 0 ? "" : " (" + a + (b.Length > 0 ? (a.Length > 0 ? "; " : "") + "engine: " + b : "") + ")";
        string Three(List<(double ms, string name)> of, int most) { of.Sort((x, y) => y.ms.CompareTo(x.ms)); string s = ""; for (int i = 0; i < of.Count && i < most && of[i].ms >= least; i++) s += (i > 0 ? ", " : "") + of[i].name + " " + of[i].ms.ToString("0"); return s; }
    }

    static readonly List<(string name, ProfilerRecorder r)> s_marks = new List<(string, ProfilerRecorder)>(); static readonly HashSet<string> s_has = new HashSet<string>(); public static int Marks => s_marks.Count;
    // Those that hold everything else in them say nothing
    static readonly string[] kBegins = { "Mono.JIT", "GC.", "Physics.", "PhysicsFixed", "Shader.", "CreateGpuProgram", "Compute", "Gfx.", "GfxDevice", "Loading.", "GroundBreak", "BehaviourUpdate", "LateBehaviourUpdate", "FixedBehaviourUpdate", "CoroutinesDelayedCalls", "EditorLoop", "Camera.Render", "RenderPipelineManager", "Mesh.", "ParticleSystem.", "Destroy", "Instantiate", "WaitForJob", "JobHandle", "Semaphore", "AsyncGPU", "AsyncReadback", "GUI.Repaint", "Application.Integrate" };
    public static void Watch()
    {
        On = true; var all = new List<ProfilerRecorderHandle>(); ProfilerRecorderHandle.GetAvailable(all); const ProfilerRecorderOptions sum = ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.WrapAroundWhenCapacityReached;
        foreach (var h in all)
        {
            if (s_marks.Count >= 250) return; var d = ProfilerRecorderHandle.GetDescription(h); if (d.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) continue; string n = d.Name; bool may = n.EndsWith("Update()", StringComparison.Ordinal); for (int i = 0; i < kBegins.Length && !may; i++) may = n.StartsWith(kBegins[i], StringComparison.Ordinal); if (!may || !s_has.Add(n)) continue;
            Take(n, sum | ProfilerRecorderOptions.CollectOnlyOnCurrentThread); if (n == "Mono.JIT" || n == "GC.Collect") Take(n, sum);
            void Take(string name, ProfilerRecorderOptions o) { try { var r = new ProfilerRecorder(h, 1, o); r.Start(); s_marks.Add((o == sum ? name + " on all threads" : name, r)); } catch (Exception) { } }
        }
    }
    public static void Stop() { On = false; s_n = 0; foreach (var (_, r) in s_marks) r.Dispose(); s_marks.Clear(); s_has.Clear(); }
}
