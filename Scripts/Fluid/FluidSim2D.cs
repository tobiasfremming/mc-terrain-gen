using System;
using System.Collections.Generic;
using UnityEngine;

// A 2D fluid on the GPU, a tool for anything that needs moving air, smoke or stirred liquid in a plane. Faithful to Mark J. Harris, "Fast Fluid
// Dynamics Simulation on the GPU" (GPU Gems, chapter 38); see FLUID.md. Not a component: whoever needs one makes it, steps it and disposes it.
// Units: metres, m/s, seconds. Positions are metres from the grid's lower left corner.
public sealed class FluidSim2D : IDisposable
{
    [Serializable]
    public class Settings
    {
        [Tooltip("Thickness of the fluid, m^2/s. 0 skips the step (air, water); honey is thick.")]
        [Min(0f)] public float viscosity = 0f;
        [Tooltip("Jacobi iterations of the viscosity (chapter: 20 to 50).")]
        [Range(1, 100)] public int diffusionIterations = 20;
        [Tooltip("Jacobi iterations of the pressure (chapter: 40 to 80, not below 20). Too few and the fluid squashes.")]
        [Range(1, 200)] public int pressureIterations = 40;
        [Tooltip("Vorticity confinement: gives back the small swirls the grid wears down. 0 = off.")]
        [Min(0f)] public float vorticity = 0.3f;
        [Tooltip("Upward acceleration per degree warmer than the surroundings, m/s^2. 0 = off.")]
        public float buoyancy = 0f;
        [Tooltip("Downward acceleration per unit of dye (smoke has weight), m/s^2.")]
        public float weight = 0f;
        [Tooltip("Share of the speed / of the dye and heat lost per second.")]
        [Min(0f)] public float velocityLoss = 0f, dyeLoss = 0.05f;

        [Header("Added to the chapter")]
        [Tooltip("Air passes the edges instead of meeting walls; 'inflow' is what comes in.")]
        public bool openEdges = false;
        public Vector2 inflow = Vector2.zero;
        [Tooltip("Start the pressure from the last step's instead of 0: the same quality with fewer iterations.")]
        public bool warmStart = false;
        [Tooltip("The mask's alpha is drag (1/m): things the fluid passes through but is slowed by.")]
        public bool drag = false;
        [Tooltip("Carry the velocity with a sharper filter: small wakes last longer. A little slower.")]
        public bool sharp = false;
        [Tooltip("m/s: nothing in the fluid gets much faster. 0 = no limit.")]
        [Min(0f)] public float maxSpeed = 0f;
        [Tooltip("Off: no dye or heat, only velocity (cheaper).")]
        public bool carryDye = true;
    }

    public readonly int width, height;
    public readonly float cell;
    public readonly Settings settings;

    public RenderTexture Velocity => _vel[0];     // rg m/s
    public RenderTexture Dye => _dye[0];          // rgb dye, a degrees above the surroundings
    public RenderTexture Pressure => _p[0];       // m^2/s (the chapter's p: it already holds the time step)
    public RenderTexture Divergence => _div;      // 1/s, what the last step had to remove
    public RenderTexture Solid => _solid;
    public Vector2 Size => new Vector2(width * cell, height * cell);

    struct Splat { public Vector4 at, push, dye; }
    const int kMaxSplats = 16;

    readonly ComputeShader _cs;
    readonly RenderTexture[] _vel = new RenderTexture[2], _dye = new RenderTexture[2], _p = new RenderTexture[2];
    readonly RenderTexture _before, _div, _curl, _solid, _solidBack;
    readonly int _advV, _advD, _diffuse, _splatV, _splatD, _dragK, _curlK, _forces, _divK, _pressure, _project, _ghostV, _ghostD, _clear, _view;
    Texture _background;
    readonly List<Splat> _splats = new List<Splat>();
    readonly Vector4[] _at = new Vector4[kMaxSplats], _push = new Vector4[kMaxSplats], _dyeV = new Vector4[kMaxSplats];

    public FluidSim2D(ComputeShader fluid2D, int width, int height, float cell, Settings settings)
    {
        if (fluid2D == null) throw new ArgumentNullException(nameof(fluid2D));
        // its own copy: two fluids must not share uniforms
        _cs = UnityEngine.Object.Instantiate(fluid2D);
        this.width = Mathf.Clamp(width, 8, 4096); this.height = Mathf.Clamp(height, 8, 4096); this.cell = Mathf.Max(1e-4f, cell); this.settings = settings ?? new Settings();
        for (int i = 0; i < 2; i++)
        {
            _vel[i] = Make("FluidVelocity", RenderTextureFormat.RGFloat);
            _dye[i] = Make("FluidDye", RenderTextureFormat.ARGBHalf);
            _p[i] = Make("FluidPressure", RenderTextureFormat.RFloat);
        }
        _before = Make("FluidBefore", RenderTextureFormat.RGFloat);
        _div = Make("FluidDivergence", RenderTextureFormat.RFloat);
        _curl = Make("FluidCurl", RenderTextureFormat.RFloat);
        _solid = Make("FluidSolid", RenderTextureFormat.ARGBHalf);
        _solidBack = Make("FluidSolidBack", RenderTextureFormat.ARGBHalf);
        _advV = _cs.FindKernel("CSAdvectVelocity"); _advD = _cs.FindKernel("CSAdvectDye"); _diffuse = _cs.FindKernel("CSDiffuse");
        _splatV = _cs.FindKernel("CSSplatVelocity"); _splatD = _cs.FindKernel("CSSplatDye"); _dragK = _cs.FindKernel("CSDrag"); _curlK = _cs.FindKernel("CSCurl"); _forces = _cs.FindKernel("CSForces");
        _divK = _cs.FindKernel("CSDivergence"); _pressure = _cs.FindKernel("CSPressure"); _project = _cs.FindKernel("CSProject");
        _ghostV = _cs.FindKernel("CSGhostVelocity"); _ghostD = _cs.FindKernel("CSGhostDye"); _clear = _cs.FindKernel("CSClear"); _view = _cs.FindKernel("CSView");
    }

    // ---- stirring (takes effect at the next Step) -----------------------------------------------------------------------

    // A soft round push: 'velocity' m/s at its centre, 'dye' (and 'heat' degrees) let in with it.
    public void Add(Vector2 at, float radius, Vector2 velocity, Color dye = default, float heat = 0f)
    {
        float r = Mathf.Max(radius / cell, 0.5f);
        _splats.Add(new Splat { at = new Vector4(at.x / cell, at.y / cell, 1f / (r * r), 0f), push = velocity, dye = new Vector4(dye.r, dye.g, dye.b, heat) });
    }

    // Sets a round patch spinning: 'speed' m/s where it is fastest (0.7 radius from the middle), + = counter-clockwise.
    public void AddSwirl(Vector2 at, float radius, float speed)
    {
        float r = Mathf.Max(radius / cell, 1.5f);
        _splats.Add(new Splat { at = new Vector4(at.x / cell, at.y / cell, 1f / (r * r), speed / (0.4289f * r)) });
    }

    // Obstacles: r > 0.5 is solid, gb its own velocity (m/s). Any size; null = none. At least two cells thick, or the fluid sees through them.
    public void SetSolid(Texture mask)
    {
        var active = RenderTexture.active;   // Blit leaves its target active
        if (mask != null) Graphics.Blit(mask, _solid); else Fill(_solid);
        RenderTexture.active = active;
        Ghosts();
    }

    // For whoever writes Solid with a compute shader of its own: call after writing.
    public void SolidChanged() => Ghosts();

    // The fluid becomes the difference from this wind (rg m/s, stretched over the grid; null: none): the wind carries it too, and walls and drag
    // act on the sum. Read at every Step.
    public void SetBackground(Texture wind) => _background = wind;

    // Moves the grid by whole cells under the fluid, which stays where it is; what comes in is empty.
    public void Shift(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        if (Mathf.Abs(dx) >= width || Mathf.Abs(dy) >= height) { Clear(); Fill(_solid); return; }
        Move(_vel); Move(_dye); Move(_p);
        Graphics.CopyTexture(_solid, _solidBack); Fill(_solid); Copy(_solidBack, _solid);
        void Move(RenderTexture[] pair) { Fill(pair[1]); Copy(pair[0], pair[1]); (pair[0], pair[1]) = (pair[1], pair[0]); }
        void Copy(RenderTexture from, RenderTexture to) => Graphics.CopyTexture(from, 0, 0, Mathf.Max(0, dx), Mathf.Max(0, dy), width - Mathf.Abs(dx), height - Mathf.Abs(dy),
            to, 0, 0, Mathf.Max(0, -dx), Mathf.Max(0, -dy));
    }

    // Empty; the fluid moves at 'start' m/s everywhere.
    public void Clear(Vector2 start = default)
    {
        for (int i = 0; i < 2; i++) { Fill(_vel[i]); Fill(_dye[i]); Fill(_p[i]); }
        Fill(_div); Fill(_curl);
        _splats.Clear();
        if (start != Vector2.zero) { Fill(_vel[0], new Color(start.x, start.y, 0f, 0f)); Ghosts(); }
    }

    // ---- one step, in the chapter's order: advect, diffuse, add forces, project ------------------------------------------

    public void Step(float dt)
    {
        if (!(dt > 0f)) return;
        var s = settings;
        Common(dt);

        _cs.SetVector("_Keep", new Vector2(Mathf.Exp(-s.velocityLoss * dt), Mathf.Exp(-s.dyeLoss * dt)));
        if (s.carryDye) { _cs.SetTexture(_advD, "_Velocity", _vel[0]); _cs.SetTexture(_advD, "_Dye", _dye[0]); Run(_advD, "_DyeOut", _dye); }
        _cs.SetTexture(_advV, "_Velocity", _vel[0]); Run(_advV, "_VelocityOut", _vel);

        if (s.viscosity > 0f)
        {
            float alpha = cell * cell / (s.viscosity * dt);
            _cs.SetFloat("_Alpha", alpha); _cs.SetFloat("_RBeta", 1f / (4f + alpha));
            Graphics.CopyTexture(_vel[0], _before);
            _cs.SetTexture(_diffuse, "_Before", _before);
            for (int i = 0; i < s.diffusionIterations; i++) { _cs.SetTexture(_diffuse, "_Velocity", _vel[0]); Run(_diffuse, "_VelocityOut", _vel); }
        }

        for (int from = 0; from < _splats.Count; from += kMaxSplats)
        {
            int n = Mathf.Min(kMaxSplats, _splats.Count - from);
            for (int i = 0; i < n; i++) { var p = _splats[from + i]; _at[i] = p.at; _push[i] = p.push; _dyeV[i] = p.dye; }
            _cs.SetInt("_SplatCount", n);
            _cs.SetVectorArray("_SplatAt", _at); _cs.SetVectorArray("_SplatPush", _push); _cs.SetVectorArray("_SplatDye", _dyeV);
            _cs.SetTexture(_splatV, "_Velocity", _vel[0]); Run(_splatV, "_VelocityOut", _vel);
            if (s.carryDye) { _cs.SetTexture(_splatD, "_Dye", _dye[0]); Run(_splatD, "_DyeOut", _dye); }
        }
        _splats.Clear();

        if (s.drag) { _cs.SetTexture(_dragK, "_Velocity", _vel[0]); Run(_dragK, "_VelocityOut", _vel); }

        if (s.vorticity > 0f || s.buoyancy != 0f || s.weight != 0f || s.maxSpeed > 0f)
        {
            Curl();
            _cs.SetFloat("_Vorticity", s.vorticity); _cs.SetFloat("_MaxSpeed", s.maxSpeed); _cs.SetVector("_Buoyancy", new Vector4(s.buoyancy, s.weight, 0f, 0f));
            _cs.SetTexture(_forces, "_Curl", _curl); _cs.SetTexture(_forces, "_Dye", _dye[0]);
            _cs.SetTexture(_forces, "_Velocity", _vel[0]); Run(_forces, "_VelocityOut", _vel);
        }

        MeasureDivergence();
        if (!s.warmStart) { _cs.SetTexture(_clear, "_ScalarOut", _p[0]); Dispatch(_clear, width, height); }
        _cs.SetFloat("_Alpha", -cell * cell); _cs.SetFloat("_RBeta", 0.25f);
        _cs.SetTexture(_pressure, "_Divergence", _div);
        for (int i = 0; i < s.pressureIterations; i++) { _cs.SetTexture(_pressure, "_Pressure", _p[0]); Run(_pressure, "_ScalarOut", _p); }
        _cs.SetTexture(_project, "_Pressure", _p[0]); _cs.SetTexture(_project, "_Velocity", _vel[0]); Run(_project, "_VelocityOut", _vel);
        Ghosts();
    }

    // What is still piling up or thinning out now, 1/s (into Divergence).
    public void MeasureDivergence()
    {
        Common(0f);
        Background(_divK);
        _cs.SetTexture(_divK, "_Velocity", _vel[0]); _cs.SetTexture(_divK, "_ScalarOut", _div); _cs.SetTexture(_divK, "_Solid", _solid);
        Dispatch(_divK, width, height);
    }

    public enum View { Dye, Velocity, Pressure, Swirl }

    // Draws the state into 'target' (needs enableRandomWrite). scale: brightness.
    public void Draw(RenderTexture target, View view, float scale)
    {
        Common(0f);
        if (view == View.Swirl) Curl();
        _cs.SetInts("_ViewSize", target.width, target.height); _cs.SetInt("_ViewMode", (int)view); _cs.SetFloat("_ViewScale", scale);
        _cs.SetTexture(_view, "_Velocity", _vel[0]); _cs.SetTexture(_view, "_Dye", _dye[0]); _cs.SetTexture(_view, "_Pressure", _p[0]);
        _cs.SetTexture(_view, "_Curl", _curl); _cs.SetTexture(_view, "_Solid", _solid); _cs.SetTexture(_view, "_ViewOut", target);
        Dispatch(_view, target.width, target.height);
    }

    // ---- inside -----------------------------------------------------------------------------------------------------------

    void Common(float dt)
    {
        _cs.SetInts("_Size", width, height); _cs.SetFloat("_Dx", cell);
        if (dt > 0f) _cs.SetFloat("_Dt", dt);
        _cs.SetInt("_Open", settings.openEdges ? 1 : 0); _cs.SetVector("_Inflow", settings.inflow);
        _cs.SetInt("_HasBackground", _background != null ? 1 : 0); _cs.SetInt("_Sharp", settings.sharp ? 1 : 0);
    }

    void Curl()
    {
        Background(_curlK);
        _cs.SetTexture(_curlK, "_Velocity", _vel[0]); _cs.SetTexture(_curlK, "_Solid", _solid); _cs.SetTexture(_curlK, "_ScalarOut", _curl);
        Dispatch(_curlK, width, height);
    }

    void Ghosts()
    {
        Common(0f);
        _cs.SetTexture(_ghostV, "_Velocity", _vel[0]); Run(_ghostV, "_VelocityOut", _vel);
        if (settings.carryDye) { _cs.SetTexture(_ghostD, "_Dye", _dye[0]); Run(_ghostD, "_DyeOut", _dye); }
    }

    void Background(int kernel) => _cs.SetTexture(kernel, "_Background", _background != null ? _background : Texture2D.blackTexture);

    // Writes the back texture and brings it to the front.
    void Run(int kernel, string output, RenderTexture[] pair)
    {
        _cs.SetTexture(kernel, "_Solid", _solid); Background(kernel);
        _cs.SetTexture(kernel, output, pair[1]);
        Dispatch(kernel, width, height);
        (pair[0], pair[1]) = (pair[1], pair[0]);
    }

    void Dispatch(int kernel, int w, int h) => _cs.Dispatch(kernel, (w + 7) / 8, (h + 7) / 8, 1);

    RenderTexture Make(string name, RenderTextureFormat format)
    {
        var rt = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
        {
            name = name, enableRandomWrite = true, useMipMap = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
        };
        rt.Create();
        Fill(rt);
        return rt;
    }

    static void Fill(RenderTexture rt, Color c = default)
    {
        var active = RenderTexture.active;
        RenderTexture.active = rt; GL.Clear(false, true, c); RenderTexture.active = active;
    }

    public void Dispose()
    {
        foreach (var rt in new[] { _vel[0], _vel[1], _dye[0], _dye[1], _p[0], _p[1], _before, _div, _curl, _solid, _solidBack }) if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
        if (_cs != null) UnityEngine.Object.DestroyImmediate(_cs);
    }
}
