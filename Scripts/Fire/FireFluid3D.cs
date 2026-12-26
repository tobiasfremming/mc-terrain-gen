using System;
using UnityEngine;
using UnityEngine.Rendering;

// A burning 3D fluid in a box, on the GPU: the 3D companion of FluidSim2D (GPU Gems 3, chapter 30; see FIRE.md). Not a component: whoever needs one makes it,
// steps it and disposes it. FireSite does that for the fires of a scene. Units: metres, m/s, seconds, world axes; shapes are given in world space
// and may change at every step.
public sealed class FireFluid3D : IDisposable
{
    [Serializable]
    public class Settings
    {
        [Header("Flame")]
        [Tooltip("How far up flames reach before the gas is burnt: 1 = the fire's own size.")]
        [Range(0.2f, 3f)] public float length = 1f;
        [Tooltip("Share of the fuel burnt a second at length 1. Higher: shorter, quicker flames.")]
        [Min(0.1f)] public float burnRate = 1.3f;
        [Tooltip("Heat from the fuel (1 = 1200 K above the air).")]
        [Min(0f)] public float heat = 1.5f;
        [Tooltip("Upward acceleration of the hottest gas, m/s^2.")]
        [Min(0f)] public float lift = 14f;
        [Tooltip("Heat lost by glowing (with the fourth power of the heat) and by mixing, per s.")]
        [Min(0f)] public float glowCooling = 3.2f, airCooling = 0.5f;
        [Tooltip("The burning gas swells, 1/s.")]
        [Min(0f)] public float swell = 2f;
        [Tooltip("Wind burns the gas away faster, per m/s.")]
        [Min(0f)] public float tear = 0.1f;

        [Header("Smoke")]
        [Min(0f)] public float smoke = 1f;
        [Tooltip("Thins out, per s.")]
        [Min(0f)] public float smokeLoss = 0.35f;
        public float smokeWeight = 0.6f;

        [Header("Motion")]
        [Tooltip("Gives back the small whirls the grid wears down.")]
        [Min(0f)] public float swirl = 10f;
        [Tooltip("Restlessness of hot air, m/s^2, and 1 / its size (1/m).")]
        [Min(0f)] public float turbulence = 8f, turbulenceFineness = 0.7f;
        [Min(1f)] public float maxSpeed = 7f;
        [Tooltip("The burning patches on the wood move on, patches a second.")]
        [Min(0f)] public float patchSpeed = 0.06f;
        [Tooltip("Over-relaxed red-black passes. The last step's pressure is where they start.")]
        [Range(2, 40)] public int pressurePasses = 8;

        [Header("Wind")]
        [Tooltip("Share of the scene's own wind (WindField), if it has one.")]
        [Range(0f, 2f)] public float sceneWind = 1f;
        [Tooltip("Gusts of the fire's own extra wind, and their size (m).")]
        [Range(0f, 1.5f)] public float gustiness = 0.5f;
        [Min(0.2f)] public float gustSize = 1.6f;
        [Tooltip("The wind grows with height by this power: slow at the ground.")]
        [Range(0f, 0.6f)] public float windProfile = 0.25f;
        [Tooltip("What wind does to flames; nothing of it in calm air. Stirring: whirls that break them up.")]
        [Range(0f, 1f)] public float stir = 0.22f;
        [Tooltip("How unevenly the gas burns away: gaps and torn tips instead of one straight end.")]
        [Range(0f, 4f)] public float uneven = 2.2f;
        [Tooltip("How much sooner stretched gas cools: thinner, redder, darker.")]
        [Range(0f, 10f)] public float stretchCooling = 3f;
        [Tooltip("Share of the burning patches that the wind blows off the wood when it is about to put the fire out. Any lighter wind fans it.")]
        [Range(0f, 0.9f)] public float blownOff = 0.5f;
    }

    // A capsule, a == b: a ball. Solid: the gas goes round it. burns > 0: that share of its skin feeds flames.
    [Serializable]
    public struct Shape
    {
        public Vector3 a, b; public float radius;
        public bool solid;
        [Range(0f, 1f)] public float burns;
        [Tooltip("Depth of the burning skin (m); size of the burning patches (m); speed of the gas that leaves it (m/s).")]
        public float skin, patch, speed;
        [Tooltip("1: only its upper side burns, 0: all round.")]
        [Range(0f, 1f)] public float upperSide;
        public static Shape Wood(Vector3 a, Vector3 b, float radius, float burns) => new Shape { a = a, b = b, radius = radius, solid = true, burns = burns, skin = 0.035f, patch = 0.16f, speed = 0.5f, upperSide = 0.6f };
        public static Shape Solid(Vector3 a, Vector3 b, float radius) => new Shape { a = a, b = b, radius = radius, solid = true };
    }

    public const int MaxSolids = 48, MaxEmitters = 48, MeasureHead = 16, MeasureWords = MeasureHead + 5 * MaxEmitters;

    public readonly Vector3Int cells; public readonly int fine; public readonly Vector3 cell, size;
    public readonly Settings settings;
    public Vector3 Corner { get; private set; }             // the box's lower corner, world
    public bool tiles = true;                               // compute the gas only where there is some: the same result
    public bool floor = true; public float ground;          // a wall below the box; the ground's height, world
    public Vector3 wind, moving, push;                      // besides the scene's, m/s; how fast the flame itself is carried; a gust that takes hold of all the air in the box at once (the wave of a blast)
    public Vector4 shelter = Vector4.one;                   // share of the wind left by what stands to windward outside the box, 0.15, 0.5, 1 and 1.8 m above the ground
    public float Time { get; private set; }
    public int Emitters => _emitters;
    public float quick = 1f;    // a single stick gives little gas, burnt sooner than a heap's: a shorter flame, in wind thinner and torn
    public float smokes = 1f;   // how much the fire smokes: dry and hot little, wet or half-lit much
    public float stress;        // the wind at the fire against what puts it out, 0..1: from 0.8 on the flames are blown off the wood

    public RenderTexture Gas => _gas[0]; public RenderTexture Velocity => _vel[0]; public RenderTexture Rest0 => _rest0[0]; public RenderTexture Rest1 => _rest1[0]; public RenderTexture Noise => _noise; public RenderTexture Seen => _seen;
    public Vector3 NextCorner => Corner + Vector3.Scale(_shift, cell);      // where the next step will have it
    // uints. x 4096: red light, red x box uvw, [5] green, [6] blue. x 256: [4] the wind outside at the fire, from [8] on the wind that reaches each emitter, in the order they were added
    public GraphicsBuffer Measured => _measure;
    // Weights of the two sets of detail places: each fades out before it begins anew.
    public Vector2 DetailWeights { get { float a = 1f - Mathf.Abs(2f * _phase.x - 1f), b = 1f - Mathf.Abs(2f * _phase.y - 1f), n = 1f / Mathf.Max(0.1f, Mathf.Sqrt(a * a + b * b)); return new Vector2(a * n, b * n); } }
    public long Bytes { get { long c = (long)cells.x * cells.y * cells.z; return c * (8 * 7 + 4 * 3 + 2) + c * fine * fine * fine * 8 * 3 + c * fine * fine * fine / 64 * 16 + 64 * 64 * 64 * 4; } }

    const float kPhase = 0.8f;      // s a set of detail places lives

    readonly ComputeShader _cs;
    readonly int kNoise, kSolids, kStart, kShift, kShiftP, kAdvect, kCurl, kForces, kDiv, kPressure, kProject, kRest, kPredict, kCorrect, kClear, kMeasure, kPredictT, kCorrectT, kTilesClear, kTiles, kSeen, kLiveAll;
    readonly RenderTexture[] _vel = new RenderTexture[2], _gas = new RenderTexture[2], _rest0 = new RenderTexture[2], _rest1 = new RenderTexture[2], _p = new RenderTexture[2];
    readonly RenderTexture _new, _curl, _div, _solid, _noise, _flags, _live, _seen;
    readonly GraphicsBuffer _measure, _list, _count, _args; readonly Vector3Int _tiles; bool _whole = true;       // _whole: the last step was of the whole box, or the box has moved
    readonly Vector4[] _sa = new Vector4[MaxSolids], _sb = new Vector4[MaxSolids], _ea = new Vector4[MaxEmitters], _eb = new Vector4[MaxEmitters], _ec = new Vector4[MaxEmitters];
    readonly Vector4[] _la = new Vector4[MaxSolids], _lb = new Vector4[MaxSolids], _lea = new Vector4[MaxEmitters], _leb = new Vector4[MaxEmitters]; Texture _windTex;      // from the box's corner
    int _solids, _emitters; bool _shapesNew = true, _fresh = true; Vector2 _phase = new Vector2(0f, 0.5f); Vector3Int _shift; Vector3 _went, _blown; Vector4 _blow;

    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int s_shelter = Id("_Shelter"), s_shelterScene = Id("_ShelterScene"), s_n = Id("_N"), s_fine = Id("_Fine"), s_cell = Id("_Cell"), s_box = Id("_Box"), s_dt = Id("_Dt"), s_time = Id("_FireTime"), s_floor = Id("_Floor"), s_at = Id("_BoxAt"), s_own = Id("_WindOwn"), s_went = Id("_WindWent"), s_blow = Id("_Blow"), s_blown = Id("_Blown"), s_tear = Id("_Tear"), s_flags = Id("_Flags"), s_flagsOut = Id("_FlagsOut"), s_live = Id("_LiveOut"), s_list = Id("_TileList"), s_listOut = Id("_TileListOut"), s_count = Id("_TileCount"), s_fromSize = Id("_FromSize"), s_wshape = Id("_WindShape"),
        s_lift = Id("_Lift"), s_push = Id("_Push"), s_burn = Id("_Burn"), s_burn2 = Id("_Burn2"), s_turb = Id("_Turb"), s_over = Id("_Over"), s_espeed = Id("_EmitSpeed"), s_colour = Id("_Colour"), s_shiftBy = Id("_ShiftBy"), s_fill = Id("_ShiftFill"), s_add = Id("_ShiftAdd"), s_ssize = Id("_ShiftSize"),
        s_sc = Id("_SolidCount"), s_ec = Id("_EmitterCount"), s_sa = Id("_SolidA"), s_sb = Id("_SolidB"), s_ea = Id("_EmitA"), s_eb = Id("_EmitB"), s_ecv = Id("_EmitC"),
        s_vel = Id("_Vel"), s_gas = Id("_Gas"), s_gasNew = Id("_GasNew"), s_curl = Id("_Curl"), s_rest = Id("_Rest"), s_from = Id("_From"), s_pressure = Id("_Pressure"), s_div = Id("_Divergence"), s_solid = Id("_Solid"), s_noise = Id("_Noise"),
        s_out4 = Id("_Out4"), s_out1 = Id("_Out1"), s_out2 = Id("_Out2"), s_measure = Id("_Measure"), s_windTex = Id("_WindTex"), s_windOrigin = Id("_WindOrigin"), s_windGlobal = Id("_WindGlobal");

    // True when the shader has compiled for this card and can run.
    public static bool Ready(ComputeShader cs) => cs != null && SystemInfo.supportsComputeShaders && cs.HasKernel("CSMeasure") && cs.HasKernel("CSGasCorrect") && cs.IsSupported(cs.FindKernel("CSGasCorrect"));

    // cells: velocity grid, rounded up to whole groups of 4; the gas has 'fine' times as many each way.
    public FireFluid3D(ComputeShader shader, Vector3 corner, Vector3Int cells, Vector3 cell, int fine, Settings settings)
    {
        _cs = shader != null ? shader : throw new ArgumentNullException(nameof(shader));
        int Whole(int v) => Mathf.Clamp((v + 3) / 4 * 4, 8, 256);
        this.cells = new Vector3Int(Whole(cells.x), Whole(cells.y), Whole(cells.z)); this.cell = Vector3.Max(cell, Vector3.one * 1e-3f); this.fine = Mathf.Clamp(fine, 1, 4); this.settings = settings ?? new Settings();
        size = Vector3.Scale(this.cells, this.cell); Corner = corner; ground = corner.y;
        kNoise = _cs.FindKernel("CSNoise"); kSolids = _cs.FindKernel("CSSolids"); kStart = _cs.FindKernel("CSStart"); kShift = _cs.FindKernel("CSShift"); kShiftP = _cs.FindKernel("CSShiftPressure");
        kAdvect = _cs.FindKernel("CSAdvectVelocity"); kCurl = _cs.FindKernel("CSCurl"); kForces = _cs.FindKernel("CSForces"); kDiv = _cs.FindKernel("CSDivergence"); kPressure = _cs.FindKernel("CSPressure"); kProject = _cs.FindKernel("CSProject");
        kRest = _cs.FindKernel("CSRest"); kPredict = _cs.FindKernel("CSGasPredict"); kCorrect = _cs.FindKernel("CSGasCorrect"); kClear = _cs.FindKernel("CSMeasureClear"); kMeasure = _cs.FindKernel("CSMeasure");
        kPredictT = _cs.FindKernel("CSGasPredictTiles"); kCorrectT = _cs.FindKernel("CSGasCorrectTiles"); kTilesClear = _cs.FindKernel("CSTilesClear"); kTiles = _cs.FindKernel("CSTiles"); kSeen = _cs.FindKernel("CSSeen"); kLiveAll = _cs.FindKernel("CSLiveAll");
        var c = this.cells; var g = c * this.fine;
        for (int i = 0; i < 2; i++)
        {
            _vel[i] = Make("Fire velocity", c, RenderTextureFormat.ARGBHalf); _gas[i] = Make("Fire gas", g, RenderTextureFormat.ARGBHalf); _p[i] = Make("Fire pressure", c, RenderTextureFormat.RFloat);
            _rest0[i] = Make("Fire detail places", c, RenderTextureFormat.ARGBHalf); _rest1[i] = Make("Fire detail places", c, RenderTextureFormat.ARGBHalf);
        }
        _new = Make("Fire gas, carried", g, RenderTextureFormat.ARGBHalf); _curl = Make("Fire curl", c, RenderTextureFormat.ARGBHalf); _div = Make("Fire divergence", c, RenderTextureFormat.RFloat); _solid = Make("Fire solids", c, RenderTextureFormat.RHalf);
        _noise = Make("Fire noise", Vector3Int.one * 64, RenderTextureFormat.RGHalf); _noise.wrapMode = TextureWrapMode.Repeat;
        _tiles = new Vector3Int(g.x / 4, g.y / 4, g.z / 4); _flags = Make("Fire tiles with gas", _tiles, RenderTextureFormat.RFloat); _live = Make("Fire tiles kept", _tiles, RenderTextureFormat.RFloat); _seen = Make("Fire tiles seen", _tiles, RenderTextureFormat.RFloat);
        _list = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _tiles.x * _tiles.y * _tiles.z, 4); _count = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, 3, 4); _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, 3, 4);
        _measure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MeasureWords, 4);
    }

    static RenderTexture Make(string name, Vector3Int n, RenderTextureFormat format)
    {
        var t = new RenderTexture(n.x, n.y, 0, format, RenderTextureReadWrite.Linear)
        {
            name = name, dimension = TextureDimension.Tex3D, volumeDepth = n.z, enableRandomWrite = true, useMipMap = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
        };
        t.Create(); return t;
    }

    // The card dropped the textures (sleep, driver reset): make a new fluid.
    public bool Lost => !_gas[0].IsCreated() || !_gas[1].IsCreated() || !_vel[0].IsCreated() || !_vel[1].IsCreated() || !_noise.IsCreated();

    // ---- what is in the box (world space); cheap to call every frame ------------------------------------------------------

    public void ClearShapes() { _solids = _emitters = 0; _shapesNew = true; }
    // Returns its number among the emitters, -1 when it does not burn.
    public int Add(in Shape s, float flame = 1f)
    {
        _shapesNew = true;
        if (s.solid && _solids < MaxSolids) { _sa[_solids] = V(s.a, s.radius); _sb[_solids++] = V(s.b, 0f); }
        if (!(s.burns * flame > 0f) || _emitters >= MaxEmitters) return -1;
        _ea[_emitters] = V(s.a, s.radius); _eb[_emitters] = V(s.b, Mathf.Clamp01(s.burns * flame)); _ec[_emitters] = new Vector4(Mathf.Max(0.005f, s.skin), 1f / Mathf.Max(0.01f, s.patch), s.speed, s.upperSide);
        return _emitters++;
    }
    static Vector4 V(Vector3 p, float w) => new Vector4(p.x, p.y, p.z, w);

    // Moves the box by whole cells; the gas stays where it is in the world. Takes effect at the next step.
    public void MoveBy(Vector3Int by) => _shift += by;

    public void Restart() => _fresh = true;

    // ---- a step -------------------------------------------------------------------------------------------------------------

    public void Step(CommandBuffer cmd, float dt) { StepAir(cmd, dt); StepGas(cmd, dt); }

    // The two halves of a step, about as dear: they may fall in two pictures. Always air, then gas, with the same dt.
    public void StepAir(CommandBuffer cmd, float dt)
    {
        if (!(dt > 0f)) return;
        Blow(dt); _went += wind * dt; float round = 5f * Mathf.Max(0.1f, settings.gustSize); for (int i = 0; i < 3; i++) _went[i] = Mathf.Repeat(_went[i], round);      // the gusts' noise repeats after this
        if (_fresh) { Corner += Vector3.Scale(_shift, cell); _shift = Vector3Int.zero; }
        Common(cmd, dt);
        if (_fresh)
        {
            cmd.SetComputeTextureParam(_cs, kNoise, s_out2, _noise); Do(cmd, kNoise, 16, 16, 16);
            Fill(cmd, _vel[0], 1, cells); Fill(cmd, _gas[0], 0, cells * fine); Fill(cmd, _rest0[0], 2, cells); Fill(cmd, _rest1[0], 2, cells); _phase = new Vector2(0f, 0.5f);
            // shifted by the whole box, the pressure is empty
            Ints(cmd, s_shiftBy, cells); Ints(cmd, s_fromSize, cells); cmd.SetComputeTextureParam(_cs, kShiftP, s_pressure, _p[1]); cmd.SetComputeTextureParam(_cs, kShiftP, s_out1, _p[0]); Run(cmd, kShiftP, cells);
            _fresh = false; _shapesNew = true; _whole = true;
        }
        if (_shift != Vector3Int.zero) Shift(cmd, dt);
        if (_shapesNew) { cmd.SetComputeTextureParam(_cs, kSolids, s_out1, _solid); Run(cmd, kSolids, cells); _shapesNew = false; }

        Grid(cmd, kAdvect, _vel); Wind(cmd, kAdvect); Run(cmd, kAdvect, cells); Swap(_vel);
        cmd.SetComputeTextureParam(_cs, kCurl, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kCurl, s_solid, _solid); cmd.SetComputeTextureParam(_cs, kCurl, s_out4, _curl); Run(cmd, kCurl, cells);
        Grid(cmd, kForces, _vel); Wind(cmd, kForces); cmd.SetComputeTextureParam(_cs, kForces, s_curl, _curl); cmd.SetComputeTextureParam(_cs, kForces, s_gas, _gas[0]); Run(cmd, kForces, cells); Swap(_vel);

        cmd.SetComputeTextureParam(_cs, kDiv, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kDiv, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, kDiv, s_solid, _solid); cmd.SetComputeTextureParam(_cs, kDiv, s_out1, _div); Run(cmd, kDiv, cells);
        cmd.SetComputeTextureParam(_cs, kPressure, s_div, _div); cmd.SetComputeTextureParam(_cs, kPressure, s_solid, _solid); cmd.SetComputeTextureParam(_cs, kPressure, s_out1, _p[0]);
        for (int i = 0; i < 2 * settings.pressurePasses; i++) { cmd.SetComputeIntParam(_cs, s_colour, i & 1); Do(cmd, kPressure, (cells.x / 2 + 3) / 4, cells.y / 4, cells.z / 4); }
        Grid(cmd, kProject, _vel); cmd.SetComputeTextureParam(_cs, kProject, s_pressure, _p[0]); cmd.SetComputeTextureParam(_cs, kProject, s_curl, _curl); Run(cmd, kProject, cells); Swap(_vel);

    }
    public void StepGas(CommandBuffer cmd, float dt)
    {
        if (!(dt > 0f) || _fresh) return;
        Common(cmd, dt);
        Places(cmd, _rest0, ref _phase.x, dt); Places(cmd, _rest1, ref _phase.y, dt);

        bool some = tiles && !_whole;
        if (tiles && _whole) { cmd.SetComputeTextureParam(_cs, kLiveAll, s_live, _live); Run(cmd, kLiveAll, _tiles); }
        if (some)
        {
            cmd.SetComputeBufferParam(_cs, kTilesClear, s_count, _count); Do(cmd, kTilesClear, 1, 1, 1);
            cmd.SetComputeTextureParam(_cs, kTiles, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kTiles, s_flags, _flags); cmd.SetComputeTextureParam(_cs, kTiles, s_live, _live); cmd.SetComputeBufferParam(_cs, kTiles, s_listOut, _list); cmd.SetComputeBufferParam(_cs, kTiles, s_count, _count); Run(cmd, kTiles, _tiles);
            cmd.CopyBuffer(_count, _args); cmd.SetComputeBufferParam(_cs, kPredictT, s_list, _list); cmd.SetComputeBufferParam(_cs, kCorrectT, s_list, _list);
        }
        int kPredict = some ? kPredictT : this.kPredict, kCorrect = some ? kCorrectT : this.kCorrect;
        cmd.SetComputeTextureParam(_cs, kPredict, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kPredict, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, kPredict, s_out4, _new); Go(cmd, kPredict, some);
        cmd.SetComputeTextureParam(_cs, kCorrect, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kCorrect, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, kCorrect, s_gasNew, _new); cmd.SetComputeTextureParam(_cs, kCorrect, s_solid, _solid);
        cmd.SetComputeTextureParam(_cs, kCorrect, s_noise, _noise); cmd.SetComputeTextureParam(_cs, kCorrect, s_out4, _gas[1]); cmd.SetComputeTextureParam(_cs, kCorrect, s_flagsOut, _flags); Go(cmd, kCorrect, some); Swap(_gas);
        _whole = !tiles;
        // where the march must look until the next gas: up to two steps on
        cmd.SetComputeFloatParam(_cs, s_dt, 2f * dt); cmd.SetComputeTextureParam(_cs, kSeen, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kSeen, s_flags, _flags); cmd.SetComputeTextureParam(_cs, kSeen, s_out1, _seen); Run(cmd, kSeen, _tiles);
        Time += dt; if (Time > 4096f) Time -= 4096f;
    }

    // Sums up the light, the smoke that leaves the box and the wind at the emitters into Measured.
    public void Measure(CommandBuffer cmd, FireLook look = null)
    {
        look ??= s_look; cmd.SetComputeVectorParam(_cs, s_lookId, look.Light(1f)); cmd.SetComputeVectorParam(_cs, s_colours, look.Colours);      // the same band of light as in the picture
        Common(cmd, 1f / 60f); Wind(cmd, kClear); cmd.SetComputeTextureParam(_cs, kClear, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kClear, s_gas, _gas[0]); cmd.SetComputeBufferParam(_cs, kClear, s_measure, _measure); Do(cmd, kClear, 1, 1, 1);
        cmd.SetComputeTextureParam(_cs, kMeasure, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, kMeasure, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kMeasure, s_noise, _noise); cmd.SetComputeBufferParam(_cs, kMeasure, s_measure, _measure); Do(cmd, kMeasure, (cells.x + 3) / 4, (cells.y + 3) / 4, (cells.z + 3) / 4);
    }
    static readonly FireLook s_look = new FireLook(); static readonly int s_lookId = Id("_Look"), s_colours = Id("_Colours");

    // The grid, for whoever reads the textures.
    public void SetGrid(CommandBuffer cmd, ComputeShader cs) { Ints(cmd, cs, s_n, cells); cmd.SetComputeIntParam(cs, s_fine, fine); cmd.SetComputeVectorParam(cs, s_cell, cell); cmd.SetComputeVectorParam(cs, s_box, size); }

    // ---- inside ---------------------------------------------------------------------------------------------------------------

    int _only = -1; void Do(CommandBuffer cmd, int k, int x, int y, int z) { if (_only < 0 || _only == k) cmd.DispatchCompute(_cs, k, x, y, z); }
    // Two whole steps with everything set, but only one of the kernels runs, on the few cells of this box: the driver makes a kernel ready when it first runs. which: 0 .. Kernels - 1.
    internal const int Kernels = 22;
    internal void Warm(CommandBuffer cmd, int which)
    {
        _count.SetData(new uint[] { 1, 1, 1 }); _list.SetData(new uint[_list.count]); _args.SetData(new uint[] { 1, 1, 1 });
        _only = new[] { kNoise, kSolids, kStart, kShift, kShiftP, kAdvect, kCurl, kForces, kDiv, kPressure, kProject, kRest, kPredict, kCorrect, kClear, kMeasure, kPredictT, kCorrectT, kTilesClear, kTiles, kSeen, kLiveAll }[which];
        _fresh = true; const float dt = 1f / 30f; StepAir(cmd, dt); StepGas(cmd, dt); MoveBy(Vector3Int.right); StepAir(cmd, dt); StepGas(cmd, dt); StepAir(cmd, dt); StepGas(cmd, dt); Measure(cmd); _only = -1;
    }

    void Go(CommandBuffer cmd, int k, bool some) { if (some) { if (_only < 0 || _only == k) cmd.DispatchCompute(_cs, k, _args, 0); } else Run(cmd, k, cells * fine); }

    // The wind at the flames, and how far the gas has gone with it.
    void Blow(float dt)
    {
        var field = WindField.Instance; Vector2 g = field != null ? field.GlobalVector : Vector2.zero; float high = 0.3f;
        if (_emitters > 0) { high = 0f; for (int i = 0; i < _emitters; i++) high += 0.5f * (_ea[i].y + _eb[i].y); high = high / _emitters - ground; }
        Vector3 w = (wind + new Vector3(g.x, 0f, g.y) * settings.sceneWind) * Mathf.Pow(Mathf.Clamp01((high + 0.03f) * 0.5f), settings.windProfile) * FireShelter.At(shelter, high); _blow = V(w, (w - moving).magnitude);
        // the noise repeats after 10 of its sizes; far enough apart that nobody sees the patches on the wood jump
        float round = 1000f / Mathf.Max(0.05f, settings.turbulenceFineness); _blown += w * (0.7f * dt); for (int i = 0; i < 3; i++) if (Mathf.Abs(_blown[i]) > round) _blown[i] -= Mathf.Sign(_blown[i]) * round;
    }

    void Common(CommandBuffer cmd, float dt)
    {
        var s = settings; var at = Corner;
        SetGrid(cmd, _cs);
        cmd.SetComputeFloatParam(_cs, s_dt, dt); cmd.SetComputeFloatParam(_cs, s_time, Time); cmd.SetComputeFloatParam(_cs, s_floor, floor ? 1f : 0f); cmd.SetComputeVectorParam(_cs, s_at, V(at, 0f));
        cmd.SetComputeVectorParam(_cs, s_own, V(wind, ground - at.y)); cmd.SetComputeVectorParam(_cs, s_went, _went); cmd.SetComputeVectorParam(_cs, s_blow, _blow); cmd.SetComputeVectorParam(_cs, s_blown, _blown); cmd.SetComputeVectorParam(_cs, s_tear, new Vector4(s.stir, s.uneven, s.stretchCooling, s.blownOff * Mathf.SmoothStep(0f, 1f, (stress - 0.8f) / 0.3f)));
        cmd.SetComputeVectorParam(_cs, s_wshape, new Vector4(s.sceneWind, s.gustiness, 1f / Mathf.Max(0.1f, s.gustSize), s.windProfile));
        cmd.SetComputeVectorParam(_cs, s_shelter, shelter); cmd.SetComputeFloatParam(_cs, s_shelterScene, WindField.Instance != null && WindField.Instance.Fluid != null ? 0f : 1f);       // the fluid wind goes round things by itself
        cmd.SetComputeVectorParam(_cs, s_lift, new Vector4(s.lift, s.swirl, s.maxSpeed + 0.5f * push.magnitude, s.smokeWeight)); cmd.SetComputeVectorParam(_cs, s_push, V(push, push.magnitude));
        cmd.SetComputeVectorParam(_cs, s_burn, new Vector4(s.burnRate * quick / Mathf.Max(0.05f, s.length), s.heat, s.glowCooling, s.airCooling));
        cmd.SetComputeVectorParam(_cs, s_burn2, new Vector4(s.smoke * smokes, s.smokeLoss, s.swell, s.tear)); cmd.SetComputeVectorParam(_cs, s_turb, new Vector4(s.turbulence, s.turbulenceFineness, 0f, 0f));
        cmd.SetComputeFloatParam(_cs, s_over, 1.7f); cmd.SetComputeFloatParam(_cs, s_espeed, s.patchSpeed);
        for (int i = 0; i < _solids; i++) { _la[i] = Local(_sa[i], at); _lb[i] = Local(_sb[i], at); }
        for (int i = 0; i < _emitters; i++) { _lea[i] = Local(_ea[i], at); _leb[i] = Local(_eb[i], at); }
        cmd.SetComputeIntParam(_cs, s_sc, _solids); cmd.SetComputeIntParam(_cs, s_ec, _emitters); cmd.SetComputeVectorArrayParam(_cs, s_sa, _la); cmd.SetComputeVectorArrayParam(_cs, s_sb, _lb);
        cmd.SetComputeVectorArrayParam(_cs, s_ea, _lea); cmd.SetComputeVectorArrayParam(_cs, s_eb, _leb); cmd.SetComputeVectorArrayParam(_cs, s_ecv, _ec);
        // without a WindField there is no wind texture: its size 0 says so
        var field = WindField.Instance; bool blows = field != null && field.WindTexture != null && field.WindTexture.IsCreated();
        _windTex = blows ? field.WindTexture : (Texture)Texture2D.blackTexture; cmd.SetComputeVectorParam(_cs, s_windOrigin, blows ? field.Origin : Vector4.zero);
        Vector2 g = blows ? field.GlobalVector : Vector2.zero; cmd.SetComputeVectorParam(_cs, s_windGlobal, new Vector4(g.x, g.y, 0f, 0f));
    }
    static Vector4 Local(Vector4 p, Vector3 at) => new Vector4(p.x - at.x, p.y - at.y, p.z - at.z, p.w);

    // For the smoke's own fluid above (FireRise), whose kernels are in the same shader: this box as it is now.
    internal void Lend(CommandBuffer cmd, float dt) => Common(cmd, dt);
    internal void LendWind(CommandBuffer cmd, int k) => Wind(cmd, k);

    void Wind(CommandBuffer cmd, int k) { cmd.SetComputeTextureParam(_cs, k, s_windTex, _windTex); cmd.SetComputeTextureParam(_cs, k, s_noise, _noise); }
    void Grid(CommandBuffer cmd, int k, RenderTexture[] pair) { cmd.SetComputeTextureParam(_cs, k, s_vel, pair[0]); cmd.SetComputeTextureParam(_cs, k, s_solid, _solid); cmd.SetComputeTextureParam(_cs, k, s_out4, pair[1]); }
    void Run(CommandBuffer cmd, int k, Vector3Int n) => Do(cmd, k, (n.x + 3) / 4, (n.y + 3) / 4, (n.z + 3) / 4);
    static void Swap(RenderTexture[] p) => (p[0], p[1]) = (p[1], p[0]);
    static readonly int[] s_three = new int[3];
    internal static void Ints(CommandBuffer cmd, ComputeShader cs, int id, Vector3Int v) { s_three[0] = v.x; s_three[1] = v.y; s_three[2] = v.z; cmd.SetComputeIntParams(cs, id, s_three); }
    void Ints(CommandBuffer cmd, int id, Vector3Int v) => Ints(cmd, _cs, id, v);

    void Fill(CommandBuffer cmd, RenderTexture t, int how, Vector3Int n)
    {
        Wind(cmd, kStart); cmd.SetComputeIntParam(_cs, s_fill, how); Ints(cmd, s_ssize, n); cmd.SetComputeTextureParam(_cs, kStart, s_out4, t); Run(cmd, kStart, n);
    }

    void Places(CommandBuffer cmd, RenderTexture[] pair, ref float phase, float dt)
    {
        phase += dt / kPhase;
        if (phase >= 1f) { phase -= 1f; Fill(cmd, pair[0], 2, cells); return; }
        cmd.SetComputeTextureParam(_cs, kRest, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, kRest, s_rest, pair[0]); cmd.SetComputeTextureParam(_cs, kRest, s_out4, pair[1]); Run(cmd, kRest, cells); Swap(pair);
    }

    void Shift(CommandBuffer cmd, float dt)
    {
        var by = _shift; _shift = Vector3Int.zero; Vector3 move = Vector3.Scale(by, cell); Corner += move;
        Common(cmd, dt);
        ShiftOne(cmd, _vel, 1, cells, by, Vector3.zero); ShiftOne(cmd, _gas, 0, cells * fine, by * fine, Vector3.zero); ShiftOne(cmd, _rest0, 2, cells, by, -move); ShiftOne(cmd, _rest1, 2, cells, by, -move);
        Ints(cmd, s_shiftBy, by); Ints(cmd, s_fromSize, cells); cmd.SetComputeTextureParam(_cs, kShiftP, s_pressure, _p[0]); cmd.SetComputeTextureParam(_cs, kShiftP, s_out1, _p[1]); Run(cmd, kShiftP, cells); Swap(_p);
        _shapesNew = true; _whole = true;
    }

    // Goes on where a box of another size left off; both must have the same cells. Then the other one can go. False: they do not fit, start anew.
    public bool TakeOver(CommandBuffer cmd, FireFluid3D old)
    {
        if (old == null || old._fresh || old.fine != fine || (old.cell - cell).sqrMagnitude > 1e-10f) return false;
        Vector3 off = Corner - old.Corner; var by = Vector3Int.RoundToInt(new Vector3(off.x / cell.x, off.y / cell.y, off.z / cell.z)); Vector3 move = Vector3.Scale(by, cell); if ((move - off).magnitude > 0.1f * cell.x) return false;
        Corner = old.Corner + move; Time = old.Time; _phase = old._phase; _went = old._went; _blown = old._blown; _blow = old._blow; Common(cmd, 1f / 60f);
        cmd.SetComputeTextureParam(_cs, kNoise, s_out2, _noise); Do(cmd, kNoise, 16, 16, 16);
        CopyOne(cmd, old._vel[0], _vel[0], 1, cells, old.cells, by, Vector3.zero); CopyOne(cmd, old._gas[0], _gas[0], 0, cells * fine, old.cells * fine, by * fine, Vector3.zero);
        CopyOne(cmd, old._rest0[0], _rest0[0], 2, cells, old.cells, by, -move); CopyOne(cmd, old._rest1[0], _rest1[0], 2, cells, old.cells, by, -move);
        Ints(cmd, s_fromSize, old.cells); Ints(cmd, s_shiftBy, by); cmd.SetComputeTextureParam(_cs, kShiftP, s_pressure, old._p[0]); cmd.SetComputeTextureParam(_cs, kShiftP, s_out1, _p[0]); Run(cmd, kShiftP, cells);
        // until the first step the march looks everywhere
        cmd.SetComputeTextureParam(_cs, kLiveAll, s_live, _seen); Run(cmd, kLiveAll, _tiles);
        _fresh = false; _whole = true; _shapesNew = true; return true;
    }
    void CopyOne(CommandBuffer cmd, RenderTexture from, RenderTexture to, int fill, Vector3Int n, Vector3Int nFrom, Vector3Int by, Vector3 add)
    {
        Wind(cmd, kShift); cmd.SetComputeIntParam(_cs, s_fill, fill); Ints(cmd, s_ssize, n); Ints(cmd, s_fromSize, nFrom); Ints(cmd, s_shiftBy, by); cmd.SetComputeVectorParam(_cs, s_add, add);
        cmd.SetComputeTextureParam(_cs, kShift, s_from, from); cmd.SetComputeTextureParam(_cs, kShift, s_out4, to); Run(cmd, kShift, n);
    }
    void ShiftOne(CommandBuffer cmd, RenderTexture[] pair, int fill, Vector3Int n, Vector3Int by, Vector3 add)
    {
        Ints(cmd, s_fromSize, n); Wind(cmd, kShift); cmd.SetComputeIntParam(_cs, s_fill, fill); Ints(cmd, s_ssize, n); Ints(cmd, s_shiftBy, by); cmd.SetComputeVectorParam(_cs, s_add, add);
        cmd.SetComputeTextureParam(_cs, kShift, s_from, pair[0]); cmd.SetComputeTextureParam(_cs, kShift, s_out4, pair[1]); Run(cmd, kShift, n); Swap(pair);
    }

    public void Dispose()
    {
        _measure?.Release(); _list?.Release(); _count?.Release(); _args?.Release(); Kill(_flags); Kill(_live); Kill(_seen);
        for (int i = 0; i < 2; i++) { Kill(_vel[i]); Kill(_gas[i]); Kill(_rest0[i]); Kill(_rest1[i]); Kill(_p[i]); }
        Kill(_new); Kill(_curl); Kill(_div); Kill(_solid); Kill(_noise);
        static void Kill(RenderTexture t) { if (t == null) return; t.Release(); CoreUtils.Destroy(t); }
    }
}
