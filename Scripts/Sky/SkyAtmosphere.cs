using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// The air's lookup tables on the GPU (SkyAtmosphere.compute): what is left of light on its way through the air, light scattered more than once
// (both only when the air changes) and the sky seen from the camera (when the sun or the camera's altitude has moved).
public sealed class SkyAtmosphere : ISkyModule
{
    // the prototype's sizes at QUALITY 2
    const int kTW = 256, kTH = 96, kM = 32, kVW = 192, kVH = 128;
    public static readonly Vector4 LutSize = new Vector4(kTW, kTH, kM, kM), ViewSize = new Vector4(kVW, kVH, 0f, 0f);

    static readonly int kOut = Shader.PropertyToID("_SkyOut"), kT = Shader.PropertyToID("_SkyTransmittance"), kMs = Shader.PropertyToID("_SkyMultiScatter"),
        kView = Shader.PropertyToID("_SkyView"), kSun = Shader.PropertyToID("_SkySun"), kWorld = Shader.PropertyToID("_SkyWorld"), kAirA = Shader.PropertyToID("_SkyAirA"),
        kAirB = Shader.PropertyToID("_SkyAirB"), kLut = Shader.PropertyToID("_SkyLutSize"), kVS = Shader.PropertyToID("_SkyViewSize");

    readonly ComputeShader _cs;
    readonly int _kT, _kMs, _kView;
    RenderTexture _t, _ms, _view;
    Vector4 _airA, _airB;
    float _sunY = float.NaN, _km;

    public int AirBuilds { get; private set; }    // how often the tables were made (Stats of a lab)
    public int ViewBuilds { get; private set; }

    public SkyAtmosphere(ComputeShader compute)
    {
        _cs = compute;
        _kT = compute.FindKernel("CSTransmittance"); _kMs = compute.FindKernel("CSMultiScatter"); _kView = compute.FindKernel("CSSkyView");
    }

    public static Vector4 AirA(SkyAtmosphereSettings s) => new Vector4(s.haze, Mathf.Max(0.05f, s.hazeHeight), Mathf.Min(s.hazeForward, 0.99f), s.air);
    public static Vector4 AirB(SkyAtmosphereSettings s) => new Vector4(s.groundAlbedo.x, s.groundAlbedo.y, s.groundAlbedo.z, s.ozone);

    // Whether the sky looks different enough to be made again: half a percent at the steepest part of dusk, 1 % of the altitude.
    public static bool ViewStale(float sunY0, float km0, float sunY, float km) => !(Mathf.Abs(sunY - sunY0) < 5e-5f && Mathf.Abs(km - km0) < 0.0005f + 0.01f * km0);

    static bool Make(ref RenderTexture t, int w, int h, string name)
    {
        if (t != null && t.IsCreated()) return false;
        if (t == null) t = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { name = name, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        t.Create();
        return true;
    }

    public void Tick(in SkyFrame f, CommandBuffer cmd)
    {
        Vector4 a = AirA(f.settings.atmosphere), b = AirB(f.settings.atmosphere);
        bool air = Make(ref _t, kTW, kTH, "SkyTransmittance") | Make(ref _ms, kM, kM, "SkyMultiScatter") | a != _airA | b != _airB;
        bool view = Make(ref _view, 2 * kVW, 2 * kVH, "SkyView") | air | ViewStale(_sunY, _km, f.toSun.y, f.cameraKm);
        if (view)
        {
            cmd.BeginSample("Sky atmosphere");
            cmd.SetComputeVectorParam(_cs, kAirA, a); cmd.SetComputeVectorParam(_cs, kAirB, b);
            cmd.SetComputeVectorParam(_cs, kLut, LutSize); cmd.SetComputeVectorParam(_cs, kVS, ViewSize);
            if (air)
            {
                cmd.SetComputeTextureParam(_cs, _kT, kOut, _t);
                cmd.DispatchCompute(_cs, _kT, kTW / 8, kTH / 8, 1);
                cmd.SetComputeTextureParam(_cs, _kMs, kT, _t); cmd.SetComputeTextureParam(_cs, _kMs, kOut, _ms);
                cmd.DispatchCompute(_cs, _kMs, kM / 8, kM / 8, 1);
                _airA = a; _airB = b; AirBuilds++;
            }
            cmd.SetComputeVectorParam(_cs, kSun, new Vector4(f.toSun.x, f.toSun.y, f.toSun.z, 1f));
            cmd.SetComputeVectorParam(_cs, kWorld, new Vector4(0f, 0f, f.cameraKm, 0f));
            cmd.SetComputeTextureParam(_cs, _kView, kT, _t); cmd.SetComputeTextureParam(_cs, _kView, kMs, _ms); cmd.SetComputeTextureParam(_cs, _kView, kOut, _view);
            cmd.DispatchCompute(_cs, _kView, kVW / 8, 2 * kVH / 8, 1);
            _sunY = f.toSun.y; _km = f.cameraKm; ViewBuilds++;
            cmd.EndSample("Sky atmosphere");
        }
        cmd.SetGlobalTexture(kT, _t); cmd.SetGlobalTexture(kMs, _ms); cmd.SetGlobalTexture(kView, _view);
    }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f) { }

    public void Dispose()
    {
        foreach (int id in new[] { kT, kMs, kView }) Shader.SetGlobalTexture(id, Texture2D.blackTexture);
        CoreUtils.Destroy(_t); CoreUtils.Destroy(_ms); CoreUtils.Destroy(_view);
        _t = _ms = _view = null;
    }
}

// A small copy of the same air on the CPU, for the light on the scene: the sun's colour, the ambient light and the fog's colour, without reading
// anything back. Building takes a few ms: Step() spreads it over frames. Radiance before exposure, like everything in SkyShared.hlsl.
public sealed class SkyAirTable
{
    public const float R = 6371f, Top = 100f, Power = 20f, SunRadius = 0.004675f;
    const int kTW = 64, kTH = 24, kLight = 32, kMW = 24, kMH = 8, kDirs = 16, kSteps = 12;
    static readonly Vector3 kR = new Vector3(0.005802f, 0.013558f, 0.033100f), kO = new Vector3(0.000650f, 0.001881f, 0.000085f);
    const float kMieS = 0.003996f, kMieE = 0.004440f;

    readonly float _haze, _hm, _air, _ozone, _g1, _g2;
    readonly Vector3 _albedo;
    readonly Vector3[] _t = new Vector3[kTW * kTH], _m = new Vector3[kMW * kMH];
    int _row;

    public bool Ready => _row >= kTH + kMH;

    public SkyAirTable(Vector4 airA, Vector4 airB)
    {
        _haze = airA.x; _hm = airA.y; _air = airA.w; _ozone = airB.w; _albedo = new Vector3(airB.x, airB.y, airB.z);
        float g = airA.z;
        _g1 = 3f * g * (4f + g * g) / (5f * (2f + g * g)); _g2 = _g1 * _g1;   // first moment of the prototype's haze phase; the second as if Henyey-Greenstein
    }

    public void Step(int rows)
    {
        for (; rows > 0 && !Ready; rows--, _row++) if (_row < kTH) RowT(_row); else RowM(_row - kTH);
    }
    public SkyAirTable Finish() { Step(int.MaxValue); return this; }

    static Vector3 Mul(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
    static float Shell(float h) => h * (2f * R + h);
    public static float Horizon(float h) => -Mathf.Sqrt(Shell(Mathf.Max(h, 0f))) / (R + h);
    static float Exit(float h, float mu) { float b = (R + h) * mu; return Mathf.Sqrt(Mathf.Max(0f, b * b + (Top - h) * (2f * R + Top + h))) - b; }
    static float Ground(float h, float mu) { float b = -(R + h) * mu, q = Shell(h); return q / Mathf.Max(1e-9f, b + Mathf.Sqrt(Mathf.Max(0f, b * b - q))); }
    static float Along(float h, float mu, float t) { float q = Shell(h) + t * (2f * (R + h) * mu + t); return Mathf.Max(0f, q / (Mathf.Sqrt(Mathf.Max(0f, R * R + q)) + R)); }

    Vector3 Density(float h) => new Vector3(_air * Mathf.Exp(-h / 8f), _haze * Mathf.Exp(-h / _hm), _ozone * Mathf.Max(0f, 1f - Mathf.Abs(h - 25f) / 15f));
    static Vector3 Transmission(Vector3 d) => new Vector3(Mathf.Exp(-kR.x * d.x - kMieE * d.y - kO.x * d.z), Mathf.Exp(-kR.y * d.x - kMieE * d.y - kO.y * d.z), Mathf.Exp(-kR.z * d.x - kMieE * d.y - kO.z * d.z));

    Vector3 Through(float h, float mu, int steps)
    {
        float L = Exit(h, mu); Vector3 d = Vector3.zero;
        for (int i = 0; i < steps; i++)
        {
            float a = i / (float)steps, b = (i + 1) / (float)steps;
            d += Density(Along(h, mu, 0.5f * L * (a * a + b * b))) * (L * (b * b - a * a));
        }
        return Transmission(d);
    }

    void RowT(int j)
    {
        float v = j / (kTH - 1f), h = Top * v * v, m = Horizon(h);
        for (int i = 0; i < kTW; i++) { float u = i / (kTW - 1f); _t[j * kTW + i] = Through(h, Mathf.Lerp(m, 1f, u * u), kLight); }
    }

    static Vector3 Read(Vector3[] a, int w, int hgt, float u, float v)
    {
        float x = Mathf.Clamp01(u) * (w - 1), y = Mathf.Clamp01(v) * (hgt - 1);
        int i = Math.Min((int)x, w - 2), j = Math.Min((int)y, hgt - 2), c = j * w + i; x -= i; y -= j;
        return (a[c] * (1f - x) + a[c + 1] * x) * (1f - y) + (a[c + w] * (1f - x) + a[c + w + 1] * x) * y;
    }

    Vector3 LightT(float h, float mu)
    {
        float m = Horizon(h);
        return mu < m ? Vector3.zero : Read(_t, kTW, kTH, Mathf.Sqrt(Mathf.Max(0f, (mu - m) / (1f - m))), Mathf.Sqrt(Mathf.Clamp01(h / Top)));
    }
    Vector3 Indirect(float h, float sy) => Read(_m, kMW, kMH, 0.5f + 0.5f * Mathf.Sign(sy) * Mathf.Sqrt(Mathf.Abs(sy)), Mathf.Sqrt(Mathf.Clamp01(h / Top)));

    static float Edge(float h, ref float mu)
    {
        float m = Horizon(h), edge = mu - m;
        if (Mathf.Abs(edge) >= SunRadius) return 1f;
        mu = Mathf.Max(mu, m + 0.00001f);
        return SkyCelestial.Smooth(-SunRadius, SunRadius, edge);
    }
    Vector3 SunAt(float h, float mu) { float k = Edge(h, ref mu); return LightT(h, mu) * k; }

    // Sunlight left at altitude h, exact (not from the table); goes to 0 while the disc sets.
    public Vector3 SunT(float h, float mu)
    {
        float k = Edge(h, ref mu);
        return mu < Horizon(h) ? Vector3.zero : Through(h, mu, 48) * k;
    }

    void RowM(int j)
    {
        float v = j / (kMH - 1f), h = Top * v * v, hor = Horizon(h);
        for (int i = 0; i < kMW; i++)
        {
            float x = 2f * i / (kMW - 1f) - 1f, sy = x * Mathf.Abs(x);
            Vector3 source = Vector3.zero, feedback = Vector3.zero;
            for (int k = 0; k < kDirs; k++)
            {
                float mu = 2f * (k + 0.5f) / kDirs - 1f, angle = mu * sy + Mathf.Sqrt(Mathf.Max(0f, (1f - mu * mu) * (1f - sy * sy))) * Mathf.Cos(2.39996323f * k);
                bool hit = mu < hor;
                float L = hit ? Ground(h, mu) : Exit(h, mu), t0 = 0f;
                Vector3 T = Vector3.one;
                for (int n = 1; n <= kSteps; n++)
                {
                    float c = n / (float)kSteps, t1 = hit ? L * (2f * c - c * c) : L * c * c, t = 0.5f * (t0 + t1), z = Along(h, mu, t);
                    Vector3 w = Scatter(Density(z) * (t1 - t0), ref T);
                    source += Mul(w, LightT(z, ((R + h) * sy + t * angle) / (R + z))) / (4f * Mathf.PI);
                    feedback += w; t0 = t1;
                }
                if (!hit) continue;
                float sun = ((R + h) * sy + L * angle) / R;
                source += Mul(Mul(T, _albedo), LightT(0f, sun)) * (Mathf.Max(sun, 0f) / Mathf.PI);
                feedback += Mul(T, _albedo);
            }
            _m[j * kMW + i] = new Vector3(source.x / Mathf.Max(0.01f, kDirs - feedback.x), source.y / Mathf.Max(0.01f, kDirs - feedback.y), source.z / Mathf.Max(0.01f, kDirs - feedback.z));
        }
    }

    static Vector3 Scatter(Vector3 d, ref Vector3 T)
    {
        Vector3 w = default;
        for (int c = 0; c < 3; c++)
        {
            float tau = kR[c] * d.x + kMieE * d.y + kO[c] * d.z, tr = Mathf.Exp(-tau);
            w[c] = T[c] * (kR[c] * d.x + kMieS * d.y) * (1f - tr) / Mathf.Max(tau, 1e-8f);
            T[c] *= tr;
        }
        return w;
    }

    // The sky (or the lit ground) from altitude h along a ray of height mu, cosAz of its azimuth to the sun's. The haze's bright peak round the sun is
    // left as its first two moments: right for light summed over directions, not a picture.
    public Vector3 Radiance(float h, float mu, float cosAz, float sy, int steps = 14)
    {
        bool hit = mu < Horizon(h);
        float L = hit ? Ground(h, mu) : Exit(h, mu), nu = mu * sy + Mathf.Sqrt(Mathf.Max(0f, (1f - mu * mu) * (1f - sy * sy))) * cosAz, t0 = 0f;
        float pr = 3f / (16f * Mathf.PI) * (1f + nu * nu), pm = (1f + 3f * _g1 * nu + 5f * _g2 * (1.5f * nu * nu - 0.5f)) / (4f * Mathf.PI);
        Vector3 depth = Vector3.zero, sum = Vector3.zero;
        for (int i = 1; i <= steps; i++)
        {
            float b = i / (float)steps, t1 = hit ? L * (2f * b - b * b) : L * b * b, t = 0.5f * (t0 + t1), z = Along(h, mu, t);
            Vector3 seg = Density(z) * (t1 - t0);
            float sun = ((R + h) * sy + t * nu) / (R + z), mie = seg.y * kMieS;
            Vector3 T = Transmission(depth + 0.5f * seg), direct = SunAt(z, sun), more = Indirect(z, sun), ray = kR * seg.x;
            sum += Mul(T, Mul(direct, ray * pr + Vector3.one * (mie * pm)) + Mul(more, ray + Vector3.one * mie));
            depth += seg; t0 = t1;
        }
        if (hit)
        {
            float sun = ((R + h) * sy + L * nu) / R;
            sum += Mul(Mul(Transmission(depth), _albedo), SunAt(0f, sun) * (Mathf.Max(sun, 0f) / Mathf.PI) + Indirect(0f, sun));
        }
        return sum * Power;
    }

    // ---- ambient light: the sky summed over all directions as spherical harmonics (Unity's order and scaling: Eval gives light / pi) ----
    const int kAz = 4;                                     // over half a turn, the other half mirrors it
    static readonly float[] kMu = { 0.0694318f, 0.3300095f, 0.6699905f, 0.9305682f }, kW = { 0.1739274f, 0.3260726f, 0.3260726f, 0.1739274f };   // Gauss
    static readonly float[] kDown = { -0.2113249f, -0.7886751f };

    public const int Rings = 6;                            // 4 above the horizon, 2 below

    // One ring of directions of the whole, 9 colours; the ambient light is the sum of all rings. With the night sky and the moon's glow in the air, as
    // SkyRadiance has them; without the stars.
    public void Ambient(int ring, float h, Vector3 toSun, Vector3 toMoon, float moonLit, Vector3[] sh)
    {
        Array.Clear(sh, 0, 9);
        float flat = Mathf.Sqrt(toSun.x * toSun.x + toSun.z * toSun.z), cx = flat > 1e-6f ? toSun.x / flat : 1f, cz = flat > 1e-6f ? toSun.z / flat : 0f;
        float dark = 1f - SkyCelestial.Smooth(-0.19f, -0.055f, toSun.y), hor = Horizon(h);
        Vector3 lunar = new Vector3(0.00085f, 0.0012f, 0.0019f) * (Mathf.Max(0f, toMoon.y) * moonLit);
        bool up = ring < kMu.Length;
        float mu = up ? Mathf.Lerp(hor, 1f, kMu[ring]) : hor + kDown[ring - kMu.Length] * (1f + hor), side = Mathf.Sqrt(Mathf.Max(0f, 1f - mu * mu));
        float weight = (up ? kW[ring] * (1f - hor) : 0.5f * (1f + hor)) * Mathf.PI / kAz;
        for (int k = 0; k < kAz; k++)
        {
            float az = Mathf.PI * (k + 0.5f) / kAz, ca = Mathf.Cos(az), sa = Mathf.Sin(az);
            Vector3 air = Radiance(h, mu, ca, toSun.y);
            for (int m = 0; m < 2; m++, sa = -sa)
            {
                var d = new Vector3((cx * ca - cz * sa) * side, mu, (cz * ca + cx * sa) * side);
                Vector3 l = air;
                if (up) l += new Vector3(0.00017f, 0.00034f, 0.00052f) * ((1.4f - mu) * dark) + lunar * ((0.35f + 0.65f * (1f - mu)) / (1.1f - 0.78f * Vector3.Dot(d, toMoon)));
                else l += Mul(lunar, _albedo);
                Add(sh, d, l * weight);
            }
        }
    }

    // All of it.
    public void Ambient(float h, Vector3 toSun, Vector3 toMoon, float moonLit, Vector3[] sh)
    {
        var part = new Vector3[9]; Array.Clear(sh, 0, 9);
        for (int r = 0; r < Rings; r++) { Ambient(r, h, toSun, toMoon, moonLit, part); for (int i = 0; i < 9; i++) sh[i] += part[i]; }
    }

    // What makes the prototype's exposure give the sun its strength noonSun at a clear noon (the prototype's default air, sun 60 degrees up).
    public static float NoonScale(SkyAtmosphereSettings a)
    {
        if (s_noon <= 0f)
        {
            var clear = new SkyAtmosphereSettings();
            Vector3 t = new SkyAirTable(SkyAtmosphere.AirA(clear), SkyAtmosphere.AirB(clear)).SunT(0.002f, 0.8660254f);
            s_noon = (0.2126f * t.x + 0.7152f * t.y + 0.0722f * t.z) * Power / Mathf.PI;
        }
        return a.noonSun / (s_noon * Mathf.Max(1e-3f, a.gain.x));
    }
    static float s_noon;

    // One bit of sky: radiance x solid angle.
    public static void Add(Vector3[] sh, Vector3 d, Vector3 l)
    {
        const float p = Mathf.PI;
        sh[0] += l / (4f * p);
        sh[1] += l * (d.y / (2f * p)); sh[2] += l * (d.z / (2f * p)); sh[3] += l * (d.x / (2f * p));
        sh[4] += l * (15f / (16f * p) * d.x * d.y); sh[5] += l * (15f / (16f * p) * d.y * d.z);
        sh[6] += l * (5f / (64f * p) * (3f * d.z * d.z - 1f));
        sh[7] += l * (15f / (16f * p) * d.x * d.z); sh[8] += l * (15f / (64f * p) * (d.x * d.x - d.y * d.y));
    }

    // What a surface facing n gets, / pi: as Unity's shaders evaluate a SphericalHarmonicsL2.
    public static Vector3 Eval(Vector3[] sh, Vector3 n) =>
        sh[0] - sh[6] + sh[3] * n.x + sh[1] * n.y + sh[2] * n.z + sh[4] * (n.x * n.y) + sh[5] * (n.y * n.z) + sh[6] * (3f * n.z * n.z) + sh[7] * (n.x * n.z) + sh[8] * (n.x * n.x - n.y * n.y);

    public static void Write(Vector3[] sh, float gain, ref SphericalHarmonicsL2 o)
    {
        for (int i = 0; i < 9; i++) for (int c = 0; c < 3; c++) o[c, i] = sh[i][c] * gain;
    }

    // Mean colour of the sky just above the horizon.
    public Vector3 HorizonColor(float h, float sy)
    {
        float mu = Horizon(h) + 0.02f;
        return 0.5f * (Radiance(h, mu, 0.7071f, sy) + Radiance(h, mu, -0.7071f, sy));
    }
}
