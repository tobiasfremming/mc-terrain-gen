using System;
using System.Collections.Generic;
using UnityEngine;

// How the water under GpuFloraLab's sea moves its plants (SeaFlow, SeaPush and SeaLake in WaterPlantCommon.hlsl). The rhythm
// is water, not wind: one long swell with a fixed period whose phase runs evenly, and the three longest waves of GemsWater's
// own surface, read back from its material. The wind only says how strong: the wind field (Scripts/Wind) over the water,
// averaged over metres and followed over seconds, so a gust front comes through as a stretch of stronger surge. Bodies
// (GrassBender) push the plants aside through the grass's spring, whose wind lean is taken out again. And a map of the height of
// the water round the camera, under which the plants stay. Three small maps, only stepped while water plants are in sight; every value is also kept from the last frame (motion vectors).
public sealed class SeaSurge : IDisposable
{
    const int kWind = 64, kPush = 128, kSurf = 192, kWaves = 12;      // kWaves = SEA_WAVES
    const float kWindCell = 2.5f, kPushCell = 0.25f, kSurfCell = 0.375f;

    static int Id(string n) => Shader.PropertyToID(n);
    static readonly string[] kSets = { "Wave", "Lake" };
    static readonly int[] ID_From = { Id("_GemsWaveA"), Id("_GemsWaveB"), Id("_GemsWaveD"), Id("_GemsLakeA"), Id("_GemsLakeB"), Id("_GemsLakeD") }, ID_Now = Ids(""), ID_Was = Ids("Prev");
    static readonly int ID_GemsBlow = Id("_GemsBlow"), ID_Blow = Id("_SeaBlow"), ID_BlowPrev = Id("_SeaBlowPrev"), ID_Surge = Id("_SeaSurge"), ID_Dir = Id("_SeaSurgeDir"), ID_Move = Id("_SeaMove"), ID_Move2 = Id("_SeaMove2"),
        ID_Body = Id("_SeaBody"), ID_BodyPrev = Id("_SeaBodyPrev"), ID_WindMap = Id("_SeaWindMap"), ID_WindMapPrev = Id("_SeaWindMapPrev"), ID_PushMap = Id("_SeaPushMap"), ID_PushMapPrev = Id("_SeaPushMapPrev"),
        ID_WindRect = Id("_SeaWindRect"), ID_PushRect = Id("_SeaPushRect"), ID_PushRectPrev = Id("_SeaPushRectPrev"),
        ID_In = Id("_MapIn"), ID_Out = Id("_MapOut"), ID_Rect = Id("_MapRect"), ID_Shift = Id("_MapShift"), ID_Blend = Id("_MapBlend"),
        ID_WindTex = Id("_WindTex"), ID_Interact = Id("_WindInteract");
    static readonly int[] ID_WindVectors = { Id("_WindOrigin"), Id("_WindInteractOrigin"), Id("_WindGlobal"), Id("_WindGrass") };

    // what CSSurface reads of GemsWater, from the sea's own material
    static readonly int[] ID_WaterMaps = { Id("_GemsGround"), Id("_GemsLevels"), Id("_GemsFlow"), Id("_GemsShore"), Id("_GemsStir") },
        ID_WaterVectors = { Id("_GemsGroundRect"), Id("_GemsDepths"), Id("_GemsSurf"), Id("_GemsStirRect"), Id("_GemsNear"), Id("_GemsBlow") };
    static readonly int ID_Sea = Id("_GemsSea"), ID_SurfOut = Id("_SurfOut"), ID_Surf = Id("_SeaSurf"), ID_SurfPrev = Id("_SeaSurfPrev"), ID_SurfRect = Id("_SeaSurfRect"), ID_SurfRectPrev = Id("_SeaSurfRectPrev");

    static int[] Ids(string end)
    {
        var r = new int[6];
        for (int i = 0; i < 6; i++) r[i] = Id("_Sea" + kSets[i / 3] + "ABD"[i % 3] + end);
        return r;
    }

    readonly ComputeShader _cs;
    readonly int _kWind, _kPush, _kSurf;
    readonly RenderTexture[] _wind = new RenderTexture[2], _push = new RenderTexture[2], _surf = new RenderTexture[2];
    readonly Vector4[][] _now = new Vector4[6][], _was = new Vector4[6][];
    readonly List<Vector4> _read = new(kWaves);
    readonly Vector2 _windCorner;
    Vector2 _pushCorner, _pushCornerWas, _surfCorner, _surfCornerWas;
    bool _surfThere;
    Vector4 _blow, _blowWas;
    Vector3 _body, _bodyWas;
    double _phase, _phaseWas;
    bool _fresh = true;      // nothing kept yet, or a pause: last frame's values = this one's

    public SeaSurge(ComputeShader compute, Vector2 middle)
    {
        _cs = UnityEngine.Object.Instantiate(compute);
        _kWind = _cs.FindKernel("CSWind"); _kPush = _cs.FindKernel("CSPush"); _kSurf = _cs.FindKernel("CSSurface");
        for (int i = 0; i < 2; i++) { _wind[i] = Map(kWind); _push[i] = Map(kPush); _surf[i] = Map(kSurf, RenderTextureFormat.RFloat); }
        for (int i = 0; i < 6; i++) { _now[i] = new Vector4[kWaves]; _was[i] = new Vector4[kWaves]; }
        _windCorner = middle - Vector2.one * (0.5f * kWind * kWindCell);
    }

    static RenderTexture Map(int n, RenderTextureFormat format = RenderTextureFormat.ARGBHalf)
    {
        var t = new RenderTexture(n, n, 0, format, RenderTextureReadWrite.Linear) { enableRandomWrite = true, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        t.Create();
        var had = RenderTexture.active;
        RenderTexture.active = t; GL.Clear(false, true, Color.clear); RenderTexture.active = had;
        return t;
    }

    // The swell's phase after dt more seconds: it runs evenly, whatever the wind does.
    public static double Turn(double phase, float dt, float period) => (phase + 2.0 * Math.PI * dt / Mathf.Max(0.1f, period)) % (2.0 * Math.PI);

    // No plants in sight: only the clock goes on.
    public void Rest(WaterPlantSettings.Movement m, float dt) { _phase = Turn(_phase, dt, m.period); _fresh = true; }

    // sea: the material of GemsWater's sea, which holds its waves. body: the middle of the swimmer. heading: where the waves go (degrees from +x to +z).
    public void Step(WaterPlantSettings.Movement m, Material sea, Vector3 body, float heading, float dt)
    {
        _phaseWas = _phase;
        _phase = Turn(_phase, dt, m.period);
        for (int i = 0; i < 6; i++)
        {
            (_now[i], _was[i]) = (_was[i], _now[i]);
            _read.Clear();
            if (sea != null) sea.GetVectorArray(ID_From[i], _read);
            for (int k = 0; k < kWaves; k++) _now[i][k] = k < _read.Count ? _read[k] : Vector4.zero;
        }
        _blowWas = _blow; _blow = sea != null ? sea.GetVector(ID_GemsBlow) : Vector4.zero;
        _bodyWas = _body; _body = body;
        Maps(m, body, dt);
        Surface(sea, body);
        if (_fresh)
        {
            _fresh = false;
            _phaseWas = _phase; _blowWas = _blow; _bodyWas = _body;
            for (int i = 0; i < 6; i++) Array.Copy(_now[i], _was[i], kWaves);
        }
        Publish(m, heading);
    }

    void Maps(WaterPlantSettings.Movement m, Vector3 at, float dt)
    {
        (_wind[0], _wind[1]) = (_wind[1], _wind[0]);
        (_push[0], _push[1]) = (_push[1], _push[0]);
        _pushCornerWas = _pushCorner;
        _pushCorner = new Vector2(Mathf.Round(at.x / kPushCell), Mathf.Round(at.z / kPushCell)) * kPushCell - Vector2.one * (0.5f * kPush * kPushCell);
        Texture wind = Shader.GetGlobalTexture(ID_WindTex), spring = Shader.GetGlobalTexture(ID_Interact);
        bool blows = wind != null && spring != null;
        foreach (int v in ID_WindVectors) _cs.SetVector(v, blows ? Shader.GetGlobalVector(v) : Vector4.zero);
        for (int i = 0; i < 2; i++)
        {
            int k = i == 0 ? _kWind : _kPush;
            _cs.SetTexture(k, ID_WindTex, blows ? wind : Texture2D.blackTexture);
            _cs.SetTexture(k, ID_Interact, blows ? spring : Texture2D.blackTexture);
        }
        _cs.SetVector(ID_Rect, new Vector4(_windCorner.x, _windCorner.y, kWindCell, 0f));
        _cs.SetVector(ID_Blend, new Vector4(_fresh ? 1f : 1f - Mathf.Exp(-dt / Mathf.Max(0.1f, m.inertia)), 0f, 0f, 0f));
        _cs.SetTexture(_kWind, ID_In, _wind[1]); _cs.SetTexture(_kWind, ID_Out, _wind[0]);
        _cs.Dispatch(_kWind, kWind / 8, kWind / 8, 1);

        Vector2 moved = (_pushCorner - _pushCornerWas) / kPushCell;
        int far = _fresh ? 3 * kPush : 0;      // nothing to take over
        _cs.SetVector(ID_Rect, new Vector4(_pushCorner.x, _pushCorner.y, kPushCell, 0f));
        _cs.SetInts(ID_Shift, Mathf.RoundToInt(Mathf.Clamp(moved.x, -kPush, kPush)) + far, Mathf.RoundToInt(Mathf.Clamp(moved.y, -kPush, kPush)) + far, kPush, 0);
        _cs.SetVector(ID_Blend, new Vector4(1f - Mathf.Exp(-dt / 0.3f), 1f - Mathf.Exp(-dt / 0.9f), 0f, 0f));
        _cs.SetTexture(_kPush, ID_In, _push[1]); _cs.SetTexture(_kPush, ID_Out, _push[0]);
        _cs.Dispatch(_kPush, kPush / 8, kPush / 8, 1);
        if (_fresh) { Graphics.CopyTexture(_wind[0], _wind[1]); Graphics.CopyTexture(_push[0], _push[1]); _pushCornerWas = _pushCorner; }
    }

    void Surface(Material sea, Vector3 at)
    {
        (_surf[0], _surf[1]) = (_surf[1], _surf[0]);
        _surfCornerWas = _surfCorner;
        _surfThere = sea != null;
        if (!_surfThere) return;
        _surfCorner = new Vector2(Mathf.Round(at.x / kSurfCell), Mathf.Round(at.z / kSurfCell)) * kSurfCell - Vector2.one * (0.5f * kSurf * kSurfCell);
        foreach (int t in ID_WaterMaps) { var map = sea.GetTexture(t); _cs.SetTexture(_kSurf, t, map != null ? map : Texture2D.blackTexture); }
        foreach (int v in ID_WaterVectors) _cs.SetVector(v, sea.GetVector(v));
        _cs.SetFloat(ID_Sea, sea.GetFloat(ID_Sea));
        for (int i = 0; i < 6; i++) _cs.SetVectorArray(ID_From[i], _now[i]);
        _cs.SetVector(ID_Rect, new Vector4(_surfCorner.x, _surfCorner.y, kSurfCell, 0f));
        _cs.SetTexture(_kSurf, ID_SurfOut, _surf[0]);
        _cs.Dispatch(_kSurf, kSurf / 8, kSurf / 8, 1);
        if (_fresh) { Graphics.CopyTexture(_surf[0], _surf[1]); _surfCornerWas = _surfCorner; }
    }

    static readonly int[] ID_All = { ID_Surge, ID_Dir, ID_Move, ID_Move2, ID_Body, ID_BodyPrev, ID_Blow, ID_BlowPrev, ID_SurfRect, ID_SurfRectPrev, ID_WindRect, ID_PushRect, ID_PushRectPrev, Id("_SeaLevels") };

    // All of this step for a compute of the plants (CSPose), by hand: a kernel does not run with a map missing. sea: as in Step.
    public void Bind(UnityEngine.Rendering.CommandBuffer cmd, ComputeShader cs, int kernel, Material sea)
    {
        foreach (int id in ID_All) cmd.SetComputeVectorParam(cs, id, Shader.GetGlobalVector(id));
        for (int i = 0; i < 6; i++) { cmd.SetComputeVectorArrayParam(cs, ID_Now[i], _now[i]); cmd.SetComputeVectorArrayParam(cs, ID_Was[i], _was[i]); }
        cmd.SetComputeTextureParam(cs, kernel, ID_WindMap, _wind[0]); cmd.SetComputeTextureParam(cs, kernel, ID_WindMapPrev, _wind[1]);
        cmd.SetComputeTextureParam(cs, kernel, ID_PushMap, _push[0]); cmd.SetComputeTextureParam(cs, kernel, ID_PushMapPrev, _push[1]);
        cmd.SetComputeTextureParam(cs, kernel, ID_Surf, _surf[0]); cmd.SetComputeTextureParam(cs, kernel, ID_SurfPrev, _surf[1]);
        foreach (int t in ID_WaterMaps) { var map = sea != null ? sea.GetTexture(t) : null; cmd.SetComputeTextureParam(cs, kernel, t, map != null ? map : Texture2D.blackTexture); }
        foreach (int v in ID_WaterVectors) cmd.SetComputeVectorParam(cs, v, sea != null ? sea.GetVector(v) : Vector4.zero);
    }

    void Publish(WaterPlantSettings.Movement m, float heading)
    {
        for (int i = 0; i < 6; i++) { Shader.SetGlobalVectorArray(ID_Now[i], _now[i]); Shader.SetGlobalVectorArray(ID_Was[i], _was[i]); }
        Shader.SetGlobalVector(ID_Blow, _blow); Shader.SetGlobalVector(ID_BlowPrev, _blowWas);
        float a = heading * Mathf.Deg2Rad, tau = 2f * Mathf.PI;
        Vector2 mid = _windCorner + Vector2.one * (0.5f * kWind * kWindCell);
        Shader.SetGlobalVector(ID_Surge, new Vector4((float)_phase, (float)_phaseWas, tau / Mathf.Max(1f, m.waveLength), tau / Mathf.Max(0.1f, m.period)));
        Shader.SetGlobalVector(ID_Dir, new Vector4(Mathf.Cos(a), Mathf.Sin(a), mid.x, mid.y));
        Shader.SetGlobalVector(ID_Move, new Vector4(m.amplitude, m.surfaceWaves, m.drift, m.depthFade));
        Shader.SetGlobalVector(ID_Move2, new Vector4(m.deepest, 1f / Mathf.Max(1f, m.fullWind), m.bodies, m.pond));
        Shader.SetGlobalVector(ID_Body, _body); Shader.SetGlobalVector(ID_BodyPrev, _bodyWas);
        Shader.SetGlobalTexture(ID_WindMap, _wind[0]); Shader.SetGlobalTexture(ID_WindMapPrev, _wind[1]);
        Shader.SetGlobalTexture(ID_PushMap, _push[0]); Shader.SetGlobalTexture(ID_PushMapPrev, _push[1]);
        Shader.SetGlobalTexture(ID_Surf, _surf[0]); Shader.SetGlobalTexture(ID_SurfPrev, _surf[1]);
        float surf = 1f / (kSurf * kSurfCell), there = _surfThere ? 1f : 0f;
        Shader.SetGlobalVector(ID_SurfRect, new Vector4(_surfCorner.x, _surfCorner.y, surf, there)); Shader.SetGlobalVector(ID_SurfRectPrev, new Vector4(_surfCornerWas.x, _surfCornerWas.y, surf, there));
        Shader.SetGlobalVector(ID_WindRect, new Vector4(_windCorner.x, _windCorner.y, 1f / (kWind * kWindCell), 0f));
        Shader.SetGlobalVector(ID_PushRect, new Vector4(_pushCorner.x, _pushCorner.y, 1f / (kPush * kPushCell), 0f));
        Shader.SetGlobalVector(ID_PushRectPrev, new Vector4(_pushCornerWas.x, _pushCornerWas.y, 1f / (kPush * kPushCell), 0f));
    }

    public void Dispose()
    {
        foreach (int id in new[] { ID_WindMap, ID_WindMapPrev, ID_PushMap, ID_PushMapPrev, ID_Surf, ID_SurfPrev }) Shader.SetGlobalTexture(id, Texture2D.blackTexture);
        Shader.SetGlobalVector(ID_Move, Vector4.zero); Shader.SetGlobalVector(ID_Move2, Vector4.zero);
        foreach (var t in new[] { _wind[0], _wind[1], _push[0], _push[1], _surf[0], _surf[1] }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); }
        if (_cs != null) UnityEngine.Object.Destroy(_cs);
    }
}
