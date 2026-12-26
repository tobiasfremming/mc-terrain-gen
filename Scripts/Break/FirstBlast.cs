using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using UnityEngine;

// The first blast of a session must not cost a frame: Mono compiles a method when it is first called, and a blast calls some hundreds of new ones at once (200 to 300 ms of compiling in all, measured in Unity's own Mono).
// So all of them are compiled beforehand, a few ms a frame, beginning a second after the start; then every listener hears one tiny blast 5 km below, a frame each. Sets itself up; asleep when done, and does the same for who begins to listen later.
[DefaultExecutionOrder(-32000)]
public sealed class FirstBlast : MonoBehaviour
{
    public static bool On = true; public static bool Done { get; private set; } public static float Ms { get; private set; }       // Ms: compiled beforehand, in all
    const float kFrame = 3f; const string kName = "First blast"; static readonly HashSet<Type> s_had = new HashSet<Type>();
    // What the listeners call. By name: most belong to others, and one that is gone is left out. Those of a kind only where that kind listens.
    static readonly (string who, string[] also)[] kAlso =
    {
        ("", new[] { "FirstBlast", "Explosion", "Listeners", "Blast", "BlastWind", "WindField" }),
        ("BlastLink", new[] { "FireBlast", "FireGround", "FuelFilm", "FireWind", "FireHeat", "FireSmokeDraw", "FireSmoke", "SmokeColumn", "FireSparks", "SmokeTiles", "GroundSize", "GroundCrater" }),
        ("BreakWorld", new[] { "BreakThing", "BreakGraph", "BreakPart", "BreakPlate", "BreakBody", "BreakCuts", "BreakMath" }),
        ("WoodStage", new[] { "WoodWorld", "WoodTree", "WoodChips", "WoodDug" }), ("GroundBreak", new[] { "GroundStir", "GroundMoved", "GroundCracks", "GroundHeights", "GroundSpray", "GroundTell", "GroundMeshes", "GroundPatch", "GroundCrater", "GroundSize", "ChunkMesher" }), ("Dynamite", new[] { "Chain", "PowderKeg", "Powder" }), ("MetalWorld", new[] { "MetalThing" }),
    };
    // These warm their own steps up and would dig or burn for a blast that is none.
    static readonly HashSet<string> kNotTold = new HashSet<string> { "GroundBreak", "BlastLink" };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { On = true; Done = false; Ms = 0f; s_had.Clear(); Explosion.First = ""; Explosion.Timed = Timed; s_from = -1; s_n = 0; s_quiet = ""; s_slow.Clear(); s_frame = -1; s_ms = s_at = 0.0; s_looked = false; s_scanned.Clear(); s_generic.Clear(); Old(); }
    // Left over from an earlier Play by a version that hid them.
    [Conditional("UNITY_EDITOR")] static void Old() { foreach (var o in Resources.FindObjectsOfTypeAll<GameObject>()) if (o != null && o.name == kName && (o.hideFlags & HideFlags.DontSave) != 0) DestroyImmediate(o); }
    void OnDestroy() { Explosion.Timed = null; BlastClock.Stop(); }
    // The lengths of the frames round the first blast, for Explosion.First. Time.unscaledDeltaTime is that of the frame before.
    static int s_from = -1;
    // Only times and numbers are kept while the listeners are told; the words are made afterwards, so that they are in none of the times but their own.
    static readonly long[] s_in = new long[256], s_out = new long[256]; static readonly Action<ExplosionHit>[] s_who = new Action<ExplosionHit>[256]; static int s_n; static string s_quiet = "";
    static double Span(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency; static string Name(Action<ExplosionHit> l) => l.Method.DeclaringType?.Name + "." + l.Method.Name;
    static void Timed(ExplosionHit e, Action<ExplosionHit> all, long from, bool quiet)
    {
        bool first = !quiet && Explosion.First.Length == 0; if (first) Explosion.First = "(going off)"; int n0 = s_n, swept = GC.CollectionCount(GC.MaxGeneration); long heap = GC.GetTotalMemory(false), begin = Stopwatch.GetTimestamp();
        if (all != null) foreach (Action<ExplosionHit> l in all.GetInvocationList()) { int k = s_n < s_in.Length ? s_n++ : s_n - 1; s_who[k] = l; s_in[k] = Stopwatch.GetTimestamp(); try { l(e); } catch (Exception x) { Listeners.Log(x); } finally { s_out[k] = Stopwatch.GetTimestamp(); } }
        long end = Stopwatch.GetTimestamp(); swept = GC.CollectionCount(GC.MaxGeneration) - swept; heap = GC.GetTotalMemory(false) - heap; int n1 = s_n; if (n0 == 0) s_n = 0;
        double own = 0.0, gap = 0.0, worst = 0.0; string where = "", said = ""; long last = begin; for (int i = n0; i < n1; i++) { double g = Span(last, s_in[i]), ms = Span(s_in[i], s_out[i]); gap += g; if (g > worst) { worst = g; where = i == n0 ? "before the first" : "after " + Name(s_who[i - 1]); } own += ms; if (ms > 0.05) said += $", {Name(s_who[i])} {ms:0.0}"; last = Math.Max(last, s_out[i]); } double after = Span(last, end); Array.Clear(s_who, n0, n1 - n0);
        string text = $"Explosion.At {Span(from, end):0.0} ms: before the listeners {Span(from, begin):0.0}, {n1 - n0} listeners {own:0.0}, between them {gap:0.0}{(worst > 0.5 ? $" ({worst:0.0} of it {where})" : "")}, after them {after:0.0}{said}; memory swept {swept} times, {heap / 1024} kB more"; double words = Span(end, Stopwatch.GetTimestamp());
        if (quiet) { if (Span(from, end) + words > 5.0) s_quiet += $"; rehearsal: {text}, words {words:0.0}"; return; }
        text = $"Blast at {Time.time:0.00} s: {text}; words {words:0.0}; compiled beforehand {Ms:0} ms{(Done ? "" : ", not finished")}{s_quiet}"; if (Explosion.Tell) UnityEngine.Debug.Log(text);
        if (first) { s_from = Time.frameCount; BlastClock.On = true; Explosion.First = text + $"; frames: before it {s_ms:0}"; }
    }
    static void Nobody(ExplosionHit e) { }
    // The frames of the start (the first five seconds) that took over 50 ms, each with what ran in it.
    public static string Slow => s_slow.Count == 0 ? "none over 50 ms" : string.Join("\n", s_slow);
    static readonly List<string> s_slow = new List<string>(); static long s_turn; static int s_frame = -1; static double s_ms, s_at; static bool s_looked;
    // A new frame begins (this runs before all others, in FixedUpdate where there is one): what the one before took, and what was in it.
    void FixedUpdate() => Turn();
    void Turn()
    {
        int now = Time.frameCount; if (now == s_frame) return; long t = Stopwatch.GetTimestamp(); double ms = s_frame < 0 ? 0.0 : Span(s_turn, t); int of = s_frame; s_ms = ms; double at = s_at; s_turn = t; s_frame = now; s_at = Time.timeSinceLevelLoadAsDouble;
        if (BlastClock.On)
        {
            if (at < 5.0 && ms > 50.0 && s_slow.Count < 40) s_slow.Add($"{at:0.00} s: {ms:0} ms{BlastClock.Largest()}");
            if (s_from >= 0 && of >= s_from) { int n = of - s_from; Explosion.First += (n == 0 ? ", its own " : ", ") + ms.ToString("0") + (n <= 3 ? BlastClock.Largest() : ""); if (n >= 4) { Explosion.First += " ms"; s_from = -1; BlastClock.Stop(); } }
            else if (Time.timeSinceLevelLoad > 60f && s_from < 0) BlastClock.Stop();
            BlastClock.Zero(); if (!s_looked && BlastClock.On && at > 3.0) { s_looked = true; BlastClock.Watch(); }      // marks that were not there yet
        }
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)] static void Begin() { var go = new GameObject(kName); DontDestroyOnLoad(go); go.AddComponent<FirstBlast>(); BlastClock.Stop(); BlastClock.Watch(); }

    readonly Queue<Type> _types = new Queue<Type>(); IEnumerator<MethodBase> _now; readonly Queue<Action<ExplosionHit>> _tell = new Queue<Action<ExplosionHit>>(); Action<ExplosionHit> _heard; float _look = 1f; readonly Stopwatch _clock = new Stopwatch();
    void Update()
    {
        Turn(); if (!On) return; if (_now == null && _types.Count == 0 && s_generic.Count == 0 && _tell.Count == 0) { Done |= _heard != null; if (Time.unscaledTime < _look || Time.timeSinceLevelLoad < 1f) return; _look = Time.unscaledTime + 0.25f; if (ReferenceEquals(_heard, Explosion.All)) return; Ask(_heard = Explosion.All); }
        _clock.Restart(); if (Ms > 3000f) s_generic.Clear();      // enough is enough
        while (_now != null || _types.Count > 0 || s_generic.Count > 0)
        {
            long t0 = Stopwatch.GetTimestamp(); MethodBase did = null; if (_now == null && _types.Count == 0) Ready(did = s_generic.Dequeue()); else { if (_now == null) _now = Compile(_types.Dequeue()); if (_now.MoveNext()) did = _now.Current; else _now = null; }
            long took = Stopwatch.GetTimestamp() - t0; if (did != null && took * 1000.0 / Stopwatch.Frequency > 8.0) BlastClock.Add("compiling " + did.DeclaringType?.Name + "." + did.Name, took); if (_clock.Elapsed.TotalMilliseconds > kFrame) { Ms += (float)_clock.Elapsed.TotalMilliseconds; return; }
        }
        Ms += (float)_clock.Elapsed.TotalMilliseconds; if (_tell.Count == 0) return; var one = _tell.Dequeue(); if (one.Target is UnityEngine.Object o && o == null) return;
        // the very way of a real one, words and all: calling the listener by itself left the way there and the clock out
        Explosion.Go(new ExplosionHit { point = new Vector3(0f, -5000f, 0f), energy = 1f, radius = Explosion.Reach(1f) }, one, Stopwatch.GetTimestamp(), true);
    }
    void Ask(Action<ExplosionHit> all)
    {
        if (s_had.Count == 0) { _tell.Enqueue(Nobody); _tell.Enqueue(Nobody); } Take(""); if (all == null) return; foreach (Action<ExplosionHit> one in all.GetInvocationList()) { var t = one.Method.DeclaringType; if (t == null || !s_had.Add(t)) continue; _types.Enqueue(t); Take(t.Name); if (!kNotTold.Contains(t.Name)) _tell.Enqueue(one); }
        void Take(string who) { foreach (var (w, also) in kAlso) if (w == who) foreach (var n in also) { var t = typeof(FirstBlast).Assembly.GetType(n); if (t != null && s_had.Add(t)) _types.Enqueue(t); } }
    }

    // One method a step, those of the types inside too. RuntimeHelpers.PrepareMethod does nothing in Unity's Mono; asking for the address compiles.
    // On the main thread: with a type's first method its static fields are made, and they may ask Unity for something.
    public static IEnumerator<MethodBase> Compile(Type type)
    {
#if !ENABLE_IL2CPP
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly; if (type.ContainsGenericParameters) yield break;
        foreach (var m in type.GetMethods(all)) if (Ready(m)) yield return m; foreach (var m in type.GetConstructors(all)) if (!m.IsStatic && Ready(m)) yield return m;
        foreach (var t in type.GetNestedTypes(all)) { var inner = Compile(t); while (inner.MoveNext()) yield return inner.Current; }
#else
        yield break;
#endif
    }
    static bool Ready(MethodBase m)
    {
        if (m.IsAbstract || m.ContainsGenericParameters || (m.Attributes & MethodAttributes.PinvokeImpl) != 0 || (m.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0) return false;
        try { m.MethodHandle.GetFunctionPointer(); } catch (Exception) { }        // it will say so itself when it is called
        try { Generics(m); } catch (Exception) { } return true;
    }

    // Generic code is made for each set of types it is used with, a List of our own struct for instance: no list of a type's methods has it, only the calls to it do. So the calls in every method are read, and in what they call.
    static readonly HashSet<MethodBase> s_scanned = new HashSet<MethodBase>(); static readonly Queue<MethodBase> s_generic = new Queue<MethodBase>(); const int kGeneric = 4000; static byte[] s_size;
    static void Generics(MethodBase m)
    {
        var il = m.GetMethodBody()?.GetILAsByteArray(); if (il == null) return; var sizes = s_size ??= Sizes(); Type[] ofType = m.DeclaringType != null && m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null, own = m.IsGenericMethod ? m.GetGenericArguments() : null;
        for (int i = 0; i < il.Length;)
        {
            int op = il[i++]; if (op == 0xFE) op = 256 + il[i++]; int at = i, size = sizes[op]; if (size == 255) { i += 4 + 4 * BitConverter.ToInt32(il, at); continue; } i += size; if (op != 0x28 && op != 0x6F && op != 0x73 && op != 256 + 0x06) continue;      // call, callvirt, newobj, ldftn
            int token = BitConverter.ToInt32(il, at), table = token >> 24; if (table != 0x0A && table != 0x2B && !(table == 0x06 && ofType != null)) continue; MethodBase to; try { to = m.Module.ResolveMethod(token, ofType, own); } catch (Exception) { continue; }
            if (to == null || !(to.IsGenericMethod || to.DeclaringType != null && to.DeclaringType.IsGenericType) || to.ContainsGenericParameters || s_scanned.Count >= kGeneric || !s_scanned.Add(to)) continue; s_generic.Enqueue(to);
        }
    }
    static byte[] Sizes()
    {
        var s = new byte[512]; foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var o = (System.Reflection.Emit.OpCode)f.GetValue(null); int k = o.Size == 1 ? o.Value & 255 : 256 + (o.Value & 255); switch (o.OperandType) { case System.Reflection.Emit.OperandType.InlineNone: s[k] = 0; break; case System.Reflection.Emit.OperandType.ShortInlineBrTarget: case System.Reflection.Emit.OperandType.ShortInlineI: case System.Reflection.Emit.OperandType.ShortInlineVar: s[k] = 1; break; case System.Reflection.Emit.OperandType.InlineVar: s[k] = 2; break; case System.Reflection.Emit.OperandType.InlineI8: case System.Reflection.Emit.OperandType.InlineR: s[k] = 8; break; case System.Reflection.Emit.OperandType.InlineSwitch: s[k] = 255; break; default: s[k] = 4; break; }
        }
        return s;
    }
}
