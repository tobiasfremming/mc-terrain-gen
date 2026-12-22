// Runs the World Domain compute port (Shaders/Compute/WorldDomain/WorldDomain.compute) frame by frame, like the Shadertoy:
//   Begin(settings)  allocates, runs the static passes (A terrain, B analysis, wind) and frame 0 (reset)
//   Step(n)          n more frames of hydrology + climate (the feedback buffers, ping-pong)
//   RenderView(mode) one of the 19 Shadertoy view modes into View
//   ReadBack()       CPU copy of every map (WorldDomainMaps) for terrain/biome code
// The maps are fixed once settled; nothing here runs per chunk.
using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class WorldDomainSimulator : IDisposable
{
    public static readonly string[] ViewModeNames =
    {
        "0  Elevation", "1  Temperature", "2  Final precipitation", "3  Volcanic activity", "4  Slope",
        "5  Biomes (reserved)", "6  Ruggedness", "7  Coastal proximity", "8  Precipitation difference",
        "9  Atmospheric pressure", "10 Wind directions", "11 Wind speed", "12 Atmospheric moisture",
        "13 Baseline precipitation", "14 Moisture availability", "15 Elevation (flat sea)",
        "16 Rivers, lakes, deposits", "17 Flow accumulation", "18 Lake depth",
    };

    readonly ComputeShader cs;
    readonly int kTerrain, kAnalysis, kWind, kHydro, kClimate, kView;
    RenderTexture world, terrain, wind, view;
    readonly RenderTexture[] hydroA = new RenderTexture[3], hydroB = new RenderTexture[3];
    RenderTexture climateA, climateB;
    bool flip;   // false: A holds the latest frame

    public Vector2Int Resolution { get; private set; }
    public Vector2Int HydroSize { get; private set; }
    /// Frames simulated, frame 0 included (Shadertoy iFrame + 1).
    public int Frame { get; private set; }
    public WorldDomainSettings Settings { get; private set; }

    public RenderTexture World => world;        // height, volcanism, raw pressure, 1
    public RenderTexture Terrain => terrain;    // slope, relief, coast distance, smoothed pressure
    public RenderTexture Wind => wind;          // velocity -1..1
    public RenderTexture Climate => flip ? climateB : climateA;   // temperature, precipitation, vapour, difference*0.5+0.5
    public RenderTexture Hydro(int tile) => (flip ? hydroB : hydroA)[tile];
    public RenderTexture View => view;

    public bool IsValid => cs != null && kView >= 0;

    public WorldDomainSimulator(ComputeShader compute)
    {
        cs = compute;
        kTerrain = kAnalysis = kWind = kHydro = kClimate = kView = -1;
        if (cs == null || !cs.HasKernel("WorldView")) return;
        kTerrain = cs.FindKernel("WorldTerrain");
        kAnalysis = cs.FindKernel("WorldAnalysis");
        kWind = cs.FindKernel("WorldWind");
        kHydro = cs.FindKernel("WorldHydrology");
        kClimate = cs.FindKernel("WorldClimate");
        kView = cs.FindKernel("WorldView");
    }

    static RenderTexture Make(Vector2Int size, RenderTextureFormat fmt, string name)
    {
        var rt = new RenderTexture(size.x, size.y, 0, fmt, RenderTextureReadWrite.Linear)
        {
            enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            useMipMap = false, autoGenerateMips = false, name = name, hideFlags = HideFlags.HideAndDontSave,
        };
        rt.Create();
        return rt;
    }

    static void Free(ref RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        if (Application.isPlaying) UnityEngine.Object.Destroy(rt); else UnityEngine.Object.DestroyImmediate(rt);
        rt = null;
    }

    void Allocate(Vector2Int res, Vector2Int hydro)
    {
        if (world != null && res == Resolution && hydro == HydroSize) return;
        Release();
        Resolution = res;
        HydroSize = hydro;
        world = Make(res, RenderTextureFormat.ARGBFloat, "WorldDomain.World");
        terrain = Make(res, RenderTextureFormat.ARGBFloat, "WorldDomain.Terrain");
        wind = Make(res, RenderTextureFormat.RGFloat, "WorldDomain.Wind");
        climateA = Make(res, RenderTextureFormat.ARGBFloat, "WorldDomain.ClimateA");
        climateB = Make(res, RenderTextureFormat.ARGBFloat, "WorldDomain.ClimateB");
        view = Make(res, RenderTextureFormat.ARGB32, "WorldDomain.View");
        for (int i = 0; i < 3; i++)
        {
            hydroA[i] = Make(hydro, RenderTextureFormat.RGFloat, "WorldDomain.HydroA" + i);
            hydroB[i] = Make(hydro, RenderTextureFormat.RGFloat, "WorldDomain.HydroB" + i);
        }
    }

    void SetParams(WorldDomainSettings s)
    {
        cs.SetVector("_WD_Resolution", new Vector4(Resolution.x, Resolution.y, 0, 0));
        cs.SetInts("_WD_HydroSize", HydroSize.x, HydroSize.y);
        cs.SetFloat("_WD_SeaLevel", s.seaLevel);
        cs.SetFloat("_WD_WorldScale", Mathf.Max(0.01f, s.worldScale));
        cs.SetVector("_WD_TerrainOffset", s.terrainOffset);
        cs.SetFloat("_WD_VolcanicRegionScale", s.volcanicRegionScale);
        cs.SetFloat("_WD_VolcanicRegionMin", s.volcanicRegionMin);
        cs.SetFloat("_WD_VolcanicRegionMax", s.volcanicRegionMax);
        cs.SetFloat("_WD_SlopeRadius", s.slopeRadius);
        cs.SetFloat("_WD_ReliefRadius", s.reliefRadius);
        cs.SetFloat("_WD_MaxCoastDistance", s.maxCoastDistance);
        cs.SetFloat("_WD_PressureRadius", s.pressureRadius);
        cs.SetFloat("_WD_GradientRadius", s.gradientRadius);
        cs.SetFloat("_WD_CoriolisStrength", s.coriolisStrength);
        cs.SetFloat("_WD_PressureForce", s.pressureForce);
        cs.SetFloat("_WD_HydroEps", s.hydroEps);
        cs.SetFloat("_WD_TransportStep", s.transportStep);
        cs.SetFloat("_WD_TransportBlend", s.transportBlend);
        cs.SetFloat("_WD_UpliftStrength", s.upliftStrength);
        cs.SetFloat("_WD_RainVisualScale", s.rainVisualScale);
        cs.SetFloat("_WD_MajorRiverFlow", s.majorRiverFlow);
        cs.SetFloat("_WD_LakeMinDepth", s.lakeMinDepth);
        cs.SetFloat("_WD_DepositThreshold", s.depositThreshold);
    }

    void Dispatch(int kernel, Vector2Int size)
    {
        cs.Dispatch(kernel, (size.x + 7) / 8, (size.y + 7) / 8, 1);
    }

    /// Restart from frame 0 with these settings (also picks up edited settings).
    public void Begin(WorldDomainSettings s)
    {
        if (!IsValid || s == null) return;
        Settings = s;
        Allocate(s.ClampedResolution, s.HydroSize);
        SetParams(s);

        cs.SetTexture(kTerrain, "_WorldOut", world);
        Dispatch(kTerrain, Resolution);

        cs.SetTexture(kAnalysis, "_World", world);
        cs.SetTexture(kAnalysis, "_TerrainOut", terrain);
        Dispatch(kAnalysis, Resolution);

        cs.SetTexture(kWind, "_Terrain", terrain);
        cs.SetTexture(kWind, "_WindOut", wind);
        Dispatch(kWind, Resolution);

        Frame = 0;
        flip = false;
        SimulateFrame(true);
    }

    /// Re-upload the parameters (call after editing settings without restarting; only the feedback passes see it).
    public void RefreshParams() { if (IsValid && Settings != null) SetParams(Settings); }

    public void Step(int frames)
    {
        if (!IsValid || world == null) return;
        for (int i = 0; i < frames; i++) SimulateFrame(false);
    }

    void SimulateFrame(bool reset)
    {
        var prevH = flip ? hydroB : hydroA;
        var nextH = flip ? hydroA : hydroB;
        var prevC = flip ? climateB : climateA;
        var nextC = flip ? climateA : climateB;
        cs.SetInt("_WD_Reset", reset ? 1 : 0);

        // Buffer C (hydrology): reads its own previous frame and D's previous frame
        cs.SetTexture(kHydro, "_World", world);
        cs.SetTexture(kHydro, "_Terrain", terrain);
        cs.SetTexture(kHydro, "_Climate", prevC);
        for (int i = 0; i < 3; i++)
        {
            cs.SetTexture(kHydro, "_Hydro" + i, prevH[i]);
            cs.SetTexture(kHydro, "_Hydro" + i + "Out", nextH[i]);
        }
        Dispatch(kHydro, HydroSize);

        // Buffer D (climate): reads this frame's wind and its own previous frame
        cs.SetTexture(kClimate, "_World", world);
        cs.SetTexture(kClimate, "_Terrain", terrain);
        cs.SetTexture(kClimate, "_Wind", wind);
        cs.SetTexture(kClimate, "_Climate", prevC);
        cs.SetTexture(kClimate, "_ClimateOut", nextC);
        Dispatch(kClimate, Resolution);

        flip = !flip;
        Frame++;
    }

    /// linearOutput: write sRGB-decoded colours, for display through a linear-colour-space Editor GUI.
    public void RenderView(int mode, bool linearOutput)
    {
        if (!IsValid || world == null) return;
        cs.SetInt("_WD_ViewMode", mode);
        cs.SetInt("_WD_LinearOutput", linearOutput ? 1 : 0);
        cs.SetTexture(kView, "_World", world);
        cs.SetTexture(kView, "_Terrain", terrain);
        cs.SetTexture(kView, "_Wind", wind);
        cs.SetTexture(kView, "_Climate", Climate);
        for (int i = 0; i < 3; i++) cs.SetTexture(kView, "_Hydro" + i, Hydro(i));
        cs.SetTexture(kView, "_ViewOut", view);
        Dispatch(kView, Resolution);
    }

    static T[] Read<T>(RenderTexture rt) where T : struct
    {
        var req = AsyncGPUReadback.Request(rt);
        req.WaitForCompletion();
        if (req.hasError) throw new InvalidOperationException("WorldDomain readback failed: " + rt.name);
        return req.GetData<T>().ToArray();
    }

    /// Blocking CPU copy of every map (a few MB at 800x450). Call once the map has settled.
    public WorldDomainMaps ReadBack()
    {
        if (!IsValid || world == null) return null;
        return new WorldDomainMaps
        {
            width = Resolution.x, height = Resolution.y, hydroWidth = HydroSize.x, hydroHeight = HydroSize.y,
            frames = Frame, seaLevel = Settings != null ? Settings.seaLevel : 0.67f,
            world = Read<Vector4>(world), terrain = Read<Vector4>(terrain), climate = Read<Vector4>(Climate),
            wind = Read<Vector2>(wind), hydro0 = Read<Vector2>(Hydro(0)), hydro1 = Read<Vector2>(Hydro(1)),
            hydro2 = Read<Vector2>(Hydro(2)),
        };
    }

    /// Run a whole map synchronously: Begin + Step to settings.frames + ReadBack.
    public static WorldDomainMaps Generate(WorldDomainSettings s)
    {
        using var sim = new WorldDomainSimulator(s != null ? s.compute : null);
        if (!sim.IsValid) return null;
        sim.Begin(s);
        sim.Step(Mathf.Max(0, s.frames - 1));
        return sim.ReadBack();
    }

    void Release()
    {
        Free(ref world); Free(ref terrain); Free(ref wind); Free(ref view);
        Free(ref climateA); Free(ref climateB);
        for (int i = 0; i < 3; i++) { Free(ref hydroA[i]); Free(ref hydroB[i]); }
    }

    public void Dispose() => Release();
}
