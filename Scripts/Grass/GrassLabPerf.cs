using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;

// GrassLab's GPU measurement (shrub GPU system plan, Task 1): numbers the user reads on the HUD before and after each
// change. Lab only, plain C#: GrassLab owns one, calls Tick() once per frame and prints HudLines().
//
//   GPU / CPU main / render thread   FrameTimingManager.CaptureFrameTimings + GetLatestTimings(1) (results lag ~4
//                                    frames). n/a when the feature is off (Player > Frame Timing Stats, or a Development
//                                    build) or it reports a GPU time of 0 (the Editor may not report one).
//   samplers                         Recorder.gpuElapsedNanoseconds of our own compute (GrassSystem.CullSamplerName,
//                                    ShrubRenderer.WindSamplerName / CullSamplerName: issued from CommandBuffers between
//                                    BeginSample / EndSample) and of URP's pass samplers (pass totals). n/a when the
//                                    device has no GPU recorder or the sampler does not exist (yet).
// Every number is the median of the last 2 s of frames (unscaled time): one hitch never moves it. Draw cost cannot be
// timed on its own (URP executes our draws inside its passes): read it as A/B deltas of the GPU total.
public sealed class GrassLabPerf
{
    public const float Window = 2f;   // s
    const int Ring = 2048;            // frames: 2 s up to 1000 fps
    const float RefreshEvery = 0.25f; // s between median refreshes (the HUD's own rate)

    // URP 17's pass samplers (Render Graph passes keep the ProfilingSampler names): the opaque forward pass
    // (URPProfileId.DrawOpaqueObjects), the main light shadow map (MainLightShadowCasterPass) and the depth-normals
    // prepass (URPProfileId.DrawDepthNormalPrepass). Names read from the URP 17 source; a name the Profiler does not have
    // prints n/a. In a non-Development player URP creates no enum samplers (n/a).
    public readonly string[] UrpPassSamplers = { "DrawOpaqueObjects", "Draw Main Light Shadowmap", "DrawDepthNormalPrepass" };
    readonly string[] _ownSamplers = { GrassSystem.CullSamplerName, ShrubRenderer.WindSamplerName, ShrubRenderer.CullSamplerName };

    public bool GpuAvailable { get; private set; }
    public float GpuMs { get; private set; } = float.NaN;
    public float CpuMainMs { get; private set; } = float.NaN;
    public float RenderThreadMs { get; private set; } = float.NaN;

    readonly FrameTiming[] _timing = new FrameTiming[1];
    readonly float[] _t = new float[Ring];
    readonly float[] _gpu = new float[Ring], _main = new float[Ring], _rt = new float[Ring], _frame = new float[Ring];
    readonly string[] _names;
    readonly Recorder[] _rec;
    readonly float[][] _recMs;
    readonly float[] _recMedian;
    readonly float[] _scratch = new float[Ring];
    int _cursor, _filled;
    float _refreshAt = -10f, _rebindAt = -10f;

    public GrassLabPerf()
    {
        _names = new string[_ownSamplers.Length + UrpPassSamplers.Length];
        _ownSamplers.CopyTo(_names, 0);
        UrpPassSamplers.CopyTo(_names, _ownSamplers.Length);
        _rec = new Recorder[_names.Length];
        _recMs = new float[_names.Length][];
        _recMedian = new float[_names.Length];
        for (int i = 0; i < _names.Length; i++)
        {
            _recMs[i] = new float[Ring];
            _recMedian[i] = float.NaN;
        }
        BindRecorders();
    }

    // Recorder.Get before the sampler exists gives an invalid recorder: retry the missing ones (once a second). A valid
    // one disabled elsewhere (a ProfilingSampler ctor, a URP renderer rebuild) is re-enabled.
    void BindRecorders()
    {
        if (!SystemInfo.supportsGpuRecorder) return;
        for (int i = 0; i < _names.Length; i++)
        {
            if (_rec[i] != null && _rec[i].isValid) { _rec[i].enabled = true; continue; }
            var r = Recorder.Get(_names[i]);
            if (r != null && r.isValid) r.enabled = true;
            _rec[i] = r;
        }
    }

    // Once per frame (GrassLab.Update's end).
    public void Tick()
    {
        float now = Time.unscaledTime;
        if (now - _rebindAt > 1f) { _rebindAt = now; BindRecorders(); }

        float gpu = float.NaN, main = float.NaN, rt = float.NaN;
        if (FrameTimingManager.IsFeatureEnabled())
        {
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, _timing) > 0)
            {
                var f = _timing[0];
                if (f.gpuFrameTime > 0.0) gpu = (float)f.gpuFrameTime;
                if (f.cpuMainThreadFrameTime > 0.0) main = (float)f.cpuMainThreadFrameTime;
                if (f.cpuRenderThreadFrameTime > 0.0) rt = (float)f.cpuRenderThreadFrameTime;
            }
        }

        int c = _cursor;
        _t[c] = now;
        _gpu[c] = gpu; _main[c] = main; _rt[c] = rt;
        _frame[c] = Time.unscaledDeltaTime * 1000f;
        for (int i = 0; i < _names.Length; i++)
        {
            var r = _rec[i];
            _recMs[i][c] = r != null && r.isValid && r.enabled ? r.gpuElapsedNanoseconds * 1e-6f : float.NaN;
        }
        _cursor = (c + 1) % Ring;
        if (_filled < Ring) _filled++;

        TickSweep(now);
        if (now - _refreshAt < RefreshEvery) return;
        _refreshAt = now;
        GpuMs = WindowMedian(_gpu, now);
        CpuMainMs = WindowMedian(_main, now);
        RenderThreadMs = WindowMedian(_rt, now);
        GpuAvailable = FrameTimingManager.IsFeatureEnabled() && !float.IsNaN(GpuMs);
        for (int i = 0; i < _names.Length; i++) _recMedian[i] = WindowMedian(_recMs[i], now);
    }

    // The 2 s median of a sampler's GPU time (ms); NaN when the device has no GPU recorder or the name is unknown.
    public float SamplerMs(string name)
    {
        if (!SystemInfo.supportsGpuRecorder) return float.NaN;
        for (int i = 0; i < _names.Length; i++) if (_names[i] == name) return _recMedian[i];
        return float.NaN;
    }

    public string HudLines()
    {
        var sb = new StringBuilder(256);
        if (GpuAvailable) sb.Append("GPU ").Append(GpuMs.ToString("F2")).Append(" ms (FrameTimingManager)");
        else sb.Append("GPU n/a (turn on Player > Frame Timing Stats, use a Development build, or read the Profiler GPU module)");
        sb.Append("   CPU main ").Append(Ms(CpuMainMs)).Append("   render thread ").Append(Ms(RenderThreadMs));
        sb.Append("   (2 s medians: close the Scene view, maximise the Game view)\n");
        if (!SystemInfo.supportsGpuRecorder)
        {
            sb.Append("GPU samplers n/a (no GPU recorder on this device)");
            return sb.ToString();
        }
        sb.Append("GPU compute ");
        for (int i = 0; i < _ownSamplers.Length; i++) sb.Append(i > 0 ? "   " : "").Append(_names[i]).Append(' ').Append(Ms(_recMedian[i]));
        sb.Append("\nURP passes ");
        for (int i = _ownSamplers.Length; i < _names.Length; i++) sb.Append(i > _ownSamplers.Length ? "   " : "").Append(_names[i]).Append(' ').Append(Ms(_recMedian[i]));
        return sb.ToString();
    }

    static string Ms(float v) => float.IsNaN(v) ? "n/a" : v.ToString("F2") + " ms";

    // ---- F4 A/B sweep (shrub GPU system plan, Task 2) ----
    // Each config is applied, left to settle, then measured as the median of the next `window` seconds of frames; the
    // configs run round robin `repeats` times (drift and thermal changes spread over every row instead of landing on the
    // last one). A row reports the median of its repeats (GPU also min-max) and its GPU delta against row 0. When the
    // sweep ends (or is cancelled) `restore` puts the toggles back as they were when it started.
    public struct SweepConfig
    {
        public string name;
        public System.Action apply;
    }

    public const float NoiseBand = 0.05f;   // ms: deltas within this print "~"
    // metric columns: GPU, CPU main, frame, Grass.Cull, Shrub.Wind, Shrub.Cull
    const int MGpu = 0, MMain = 1, MFrame = 2, MGrassCull = 3, MShrubWind = 4, MShrubCull = 5, MetricCount = 6;

    SweepConfig[] _sweep;
    System.Action _restore;
    int[] _order;
    int _step = -1;
    float _stepAt, _settle, _window;
    float[][][] _results;   // [config][repeat][metric]
    int[] _repeatsDone;

    public bool Sweeping => _sweep != null;
    // The last finished sweep's table (null until one finishes); while sweeping, the progress line.
    public string SweepTable { get; private set; }

    public void StartSweep(IReadOnlyList<SweepConfig> configs, System.Action restore, int repeats = 3, float settle = 1f, float window = 2f)
    {
        CancelSweep();
        if (configs == null || configs.Count == 0) return;
        _sweep = new SweepConfig[configs.Count];
        for (int i = 0; i < configs.Count; i++) _sweep[i] = configs[i];
        _restore = restore;
        repeats = Mathf.Max(1, repeats);
        _order = SweepOrder(_sweep.Length, repeats);
        _settle = Mathf.Max(0f, settle);
        _window = Mathf.Clamp(window, 0.1f, Window);   // the ring holds 2 s at up to 1000 fps
        _results = new float[_sweep.Length][][];
        _repeatsDone = new int[_sweep.Length];
        for (int i = 0; i < _sweep.Length; i++)
        {
            _results[i] = new float[repeats][];
            for (int r = 0; r < repeats; r++) _results[i][r] = Nan(MetricCount);
        }
        _step = -1;
        NextStep(Time.unscaledTime);
    }

    // Stops a running sweep and restores the toggles (no table).
    public void CancelSweep()
    {
        if (_sweep == null) return;
        var restore = _restore;
        _sweep = null; _restore = null; _order = null; _results = null; _repeatsDone = null; _step = -1;
        SweepTable = "sweep cancelled (F4 starts a new one)";
        restore?.Invoke();
    }

    void NextStep(float now)
    {
        _step++;
        if (_step >= _order.Length) { FinishSweep(); return; }
        _stepAt = now;
        _sweep[_order[_step]].apply?.Invoke();
        SweepTable = $"sweeping (F4 cancels): step {_step + 1}/{_order.Length}, config '{_sweep[_order[_step]].name}'";
    }

    void TickSweep(float now)
    {
        if (_sweep == null) return;
        float t = now - _stepAt;
        if (t < _settle + _window) return;
        int ci = _order[_step];
        var m = _results[ci][_repeatsDone[ci]++];
        m[MGpu] = WindowMedian(_gpu, now, _window);
        m[MMain] = WindowMedian(_main, now, _window);
        m[MFrame] = WindowMedian(_frame, now, _window);
        m[MGrassCull] = WindowMedian(_recMs[0], now, _window);   // _ownSamplers order: Grass.Cull, Shrub.Wind, Shrub.Cull
        m[MShrubWind] = WindowMedian(_recMs[1], now, _window);
        m[MShrubCull] = WindowMedian(_recMs[2], now, _window);
        NextStep(now);
    }

    void FinishSweep()
    {
        var names = new string[_sweep.Length];
        for (int i = 0; i < names.Length; i++) names[i] = _sweep[i].name;
        var table = BuildSweepTable(names, _results);
        var restore = _restore;
        _sweep = null; _restore = null; _order = null; _results = null; _repeatsDone = null; _step = -1;
        SweepTable = table;
        restore?.Invoke();
        Debug.Log("GrassLab F4 sweep (GPU ms = median of the repeats [min-max]; delta vs row 0, ~ = within +-" + NoiseBand.ToString("F2", Inv) + " ms):\n" + table);
    }

    static string BuildSweepTable(string[] names, float[][][] results)
    {
        var sb = new StringBuilder(1024);
        int w = 10;
        foreach (var n in names) w = Mathf.Max(w, (n ?? "").Length + 1);
        sb.Append("config".PadRight(w)).Append("GPU ms [min-max]".PadRight(22)).Append("delta".PadRight(8))
          .Append("CPU main".PadRight(10)).Append("Grass.Cull".PadRight(12)).Append("Shrub.Wind".PadRight(12))
          .Append("Shrub.Cull".PadRight(12)).Append("frame");
        float baseGpu = float.NaN;
        var col = new float[64];
        for (int i = 0; i < names.Length; i++)
        {
            var reps = results[i];
            float Med(int metric)
            {
                if (col.Length < reps.Length) col = new float[reps.Length];
                for (int r = 0; r < reps.Length; r++) col[r] = reps[r][metric];
                return Median(col, reps.Length);
            }
            float gpu = Med(MGpu), lo = float.NaN, hi = float.NaN;
            foreach (var r in reps)
            {
                float v = r[MGpu];
                if (float.IsNaN(v)) continue;
                lo = float.IsNaN(lo) ? v : Mathf.Min(lo, v);
                hi = float.IsNaN(hi) ? v : Mathf.Max(hi, v);
            }
            if (i == 0) baseGpu = gpu;
            string gpuCell = float.IsNaN(gpu) ? "n/a" : $"{F(gpu)} [{F(lo)}-{F(hi)}]";
            sb.Append('\n').Append((names[i] ?? "").PadRight(w)).Append(gpuCell.PadRight(22))
              .Append((i == 0 ? "base" : DeltaCell(gpu, baseGpu)).PadRight(8))
              .Append(Cell(Med(MMain)).PadRight(10)).Append(Cell(Med(MGrassCull)).PadRight(12))
              .Append(Cell(Med(MShrubWind)).PadRight(12)).Append(Cell(Med(MShrubCull)).PadRight(12)).Append(Cell(Med(MFrame)));
        }
        return sb.ToString();
    }

    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    static string F(float v) => float.IsNaN(v) ? "n/a" : v.ToString("F2", Inv);
    static string Cell(float v) => float.IsNaN(v) ? "n/a" : v.ToString("F2", Inv);

    static float[] Nan(int n)
    {
        var a = new float[n];
        for (int i = 0; i < n; i++) a[i] = float.NaN;
        return a;
    }

    // Round robin: config 0..configs-1, `repeats` times over.
    public static int[] SweepOrder(int configs, int repeats)
    {
        configs = Mathf.Max(0, configs);
        repeats = Mathf.Max(0, repeats);
        var o = new int[configs * repeats];
        for (int r = 0, k = 0; r < repeats; r++)
            for (int c = 0; c < configs; c++) o[k++] = c;
        return o;
    }

    // A row's GPU delta against the base row: "~" within the +-0.05 ms noise band, else signed with two decimals
    // ("+0.12", "-0.10"); "n/a" when either is unknown.
    public static string DeltaCell(float ms, float baseMs)
    {
        if (float.IsNaN(ms) || float.IsNaN(baseMs)) return "n/a";
        float d = ms - baseMs;
        if (Mathf.Abs(d) <= NoiseBand + 1e-5f) return "~";
        return (d > 0f ? "+" : "") + d.ToString("F2", Inv);
    }

    // Stops the recorders (GrassLab.OnDisable); a running sweep is cancelled (toggles restored).
    public void Dispose()
    {
        CancelSweep();
        for (int i = 0; i < _rec.Length; i++)
        {
            if (_rec[i] != null && _rec[i].isValid) _rec[i].enabled = false;
            _rec[i] = null;
        }
    }

    float WindowMedian(float[] series, float now, float window = Window)
    {
        int n = 0;
        for (int k = 0; k < _filled; k++)
        {
            int idx = (_cursor - 1 - k + Ring) % Ring;   // newest first: stop at the first frame older than the window
            if (now - _t[idx] > window) break;
            _scratch[n++] = series[idx];
        }
        return Median(_scratch, n);
    }

    static float[] s_median = new float[64];

    // Median of the first `count` values, NaN skipped (an even count averages the middle pair); NaN when none is left.
    // Does not reorder `v`.
    public static float Median(float[] v, int count)
    {
        if (v == null) return float.NaN;
        count = Mathf.Min(count, v.Length);
        if (s_median.Length < count) s_median = new float[Mathf.NextPowerOfTwo(count)];
        int n = 0;
        for (int i = 0; i < count; i++) if (!float.IsNaN(v[i])) s_median[n++] = v[i];
        if (n == 0) return float.NaN;
        System.Array.Sort(s_median, 0, n);
        return (n & 1) == 1 ? s_median[n / 2] : 0.5f * (s_median[n / 2 - 1] + s_median[n / 2]);
    }
}
