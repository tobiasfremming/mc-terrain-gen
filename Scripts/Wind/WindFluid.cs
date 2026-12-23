using System;
using System.Collections.Generic;
using UnityEngine;

public enum WindMode
{
    [Tooltip("Noise, gusts and vorticles only: things do not stand in the way.")] Cheap,
    [Tooltip("The same wind, and a fluid that takes it round trees, rocks, banks and bodies.")] Fluid,
}

[Serializable]
public class WindFluidSettings
{
    [Tooltip("Fluid cells per wind texel, each way. 2: 0.6 m cells over 160 m.")]
    [Range(1, 4)] public int cellsPerTexel = 2;
    [Tooltip("Seconds until the wake behind something has died down. Longer: longer wakes.")]
    [Range(0.5f, 20f)] public float wakeSeconds = 6f;
    [Tooltip("FluidLab's swirls (vorticity confinement): strengthens the swirls there are, behind things and in eddies.")]
    [Range(0f, 3f)] public float swirl = 0.7f;
    [Header("Eddies that drift with the wind")]
    [Tooltip("New ones per second over the whole square. 0: none.")]
    [Range(0f, 30f)] public float eddies = 7f;
    [Tooltip("m, smallest and largest. Most are small.")]
    public Vector2 eddyRadius = new Vector2(2.5f, 11f);
    [Tooltip("How fast they spin, x the wind speed.")]
    [Range(0f, 3f)] public float eddySpin = 1.1f;
    [Tooltip("Pressure steps per frame. Fewer: air squeezes through things instead of going round.")]
    [Range(5, 80)] public int pressureIterations = 24;
    [Header("How much things hold the air back (1/m)")]
    [Range(0f, 2f)] public float treeDrag = 0.3f;
    [Range(0f, 8f)] public float bodyDrag = 3f;
    [Tooltip("Banks the wind runs into, and the lee behind rises.")]
    [Range(0f, 2f)] public float slopeDrag = 0.2f;
    [Tooltip("Rise per metre from which a bank is a wall.")]
    [Range(0.5f, 4f)] public float wallSlope = 1.4f;
    [Tooltip("m/s blown outward by a wingbeat close to the ground.")]
    [Range(0f, 20f)] public float wingbeat = 7f;
}

// Fluid mode of WindField: what trees, rocks, banks and bodies do to the wind round the viewer. The fluid is only the difference from today's
// wind, so gust fronts (air piling up, which a fluid step would remove) pass through untouched and open ground is exactly as in Cheap mode.
// Owned by WindField, on the same square as its wind texture.
public sealed class WindFluid : IDisposable
{
    const int kHeights = 80; const float kHeightCell = 2.5f, kStep = 1f / 60f;

    readonly ComputeShader _cs;
    readonly int _shapes, _compose, _picture;
    readonly FluidSim2D _sim;
    readonly FluidSim2D.Settings _s;
    readonly GraphicsBuffer _buffer;
    readonly List<WindShape> _list = new List<WindShape>();
    readonly Texture2D _heights;
    float[] _h = new float[kHeights * kHeights], _hOld = new float[kHeights * kHeights];
    Vector2Int _hCell; bool _hasHeights; Func<float, float, float> _hFrom; int _hRevision;
    struct Eddy { public Vector2 at; public float radius, speed, left, up; }
    const float kSpinUp = 2f;   // s: they are spun up, not switched on
    const int kMostEddies = 48;   // being spun up at a time: three splat batches
    double _run; readonly int[] _nearest = new int[12]; readonly float[] _nearestAt = new float[12];
    StormAt _storm; WindStormSettings _stormSet; float _wild;   // 0 as WindFluidSettings has it .. 1 a full sandstorm
    readonly List<Eddy> _eddies = new List<Eddy>(); readonly System.Random _rng = new System.Random(5); float _eddyDue;
    Vector4 _grid; float _late; RenderTexture _drive;

    public FluidSim2D Sim => _sim;
    public int ShapeCount => _list.Count;
    public IReadOnlyList<WindShape> InTheAir => _list;   // as of the last step
    // Height of the ground at world x / z, m. Null: the WindSystem's ground when there is one, else flat.
    public Func<float, float, float> ground;

    public WindFluid(ComputeShader windFluid, ComputeShader fluid2D, int cells, float extent)
    {
        _cs = UnityEngine.Object.Instantiate(windFluid);
        _shapes = _cs.FindKernel("CSShapes"); _compose = _cs.FindKernel("CSCompose"); _picture = _cs.FindKernel("CSPicture");
        _s = new FluidSim2D.Settings { openEdges = true, warmStart = true, drag = true, sharp = true, carryDye = false };
        _sim = new FluidSim2D(fluid2D, cells, cells, extent / cells, _s);
        _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, WindShapes.Max, 32);
        _heights = new Texture2D(kHeights, kHeights, TextureFormat.RFloat, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
    }

    // drive: today's wind over 'grid' (xy min corner, z cell, w extent). shift: cells the square has moved since the last call. Writes the sum.
    // storm: at the viewer. share: how much of the fluid is let into the wind, 0..1.
    public void Run(RenderTexture drive, Vector4 grid, Vector2Int shift, bool fresh, float dt, WindFluidSettings w, WindField field, RenderTexture target, in StormAt storm, WindStormSettings stormSet, float share)
    {
        _grid = grid; _drive = drive; _storm = storm; _stormSet = stormSet; _wild = storm.share * Mathf.Lerp(0.4f, 1f, storm.sand);
        if (fresh) { _eddies.Clear(); _sim.Clear(); _late = kStep; } else _sim.Shift(shift.x, shift.y);
        _late += dt;
        if (_late >= kStep)
        {
            float step = Mathf.Min(_late, 0.1f); _late = 0f;
            _s.velocityLoss = 1f / w.wakeSeconds; _s.vorticity = w.swirl; _s.pressureIterations = w.pressureIterations;
            _s.maxSpeed = _wild > 0f ? Mathf.Lerp(60f, stormSet.most, Mathf.Clamp01(3f * _wild)) : 0f;
            if (_wild > 0f) _s.vorticity = Mathf.Lerp(w.swirl, Mathf.Max(w.swirl, stormSet.swirl), _wild);
            Shapes(step, w, field);
            _sim.SetBackground(drive);
            _sim.SolidChanged();
            Eddies(step, w, field); if (_wild > 0.05f) Shed(step, field);
            _sim.Step(step);
        }
        Common();
        _cs.SetTexture(_compose, "_Drive", drive); _cs.SetTexture(_compose, "_Flow", _sim.Velocity); _cs.SetTexture(_compose, "_Shapes2D", _sim.Solid);
        _cs.SetTexture(_compose, "_WindOut", target);
        _cs.SetVector("_FluidStorm", new Vector4(storm.most, storm.share, share, 0f)); _cs.SetVector("_WindStorm", WindStorm.Now); _cs.SetVectorArray("_WindDevils", WindStorm.Devils);
        Dispatch(_compose, _sim.width);
    }

    void Eddies(float dt, WindFluidSettings w, WindField field)
    {
        float R() => (float)_rng.NextDouble();
        Vector2 wind = field.GlobalVector; float speed = Mathf.Max(wind.magnitude, 0.8f);
        float many = _wild > 0f ? Mathf.Lerp(w.eddies, Mathf.Max(w.eddies, _stormSet.eddies), _wild) : w.eddies, spin = w.eddySpin * speed; if (_wild > 0f) spin = Mathf.Lerp(spin, _stormSet.eddySpeed, _wild);
        _eddyDue += many * dt;
        for (; _eddyDue >= 1f; _eddyDue -= 1f)
        {
            float u = R(), radius = Mathf.Lerp(w.eddyRadius.x, w.eddyRadius.y * (1f + 0.4f * _wild), u * u); if (_wild > 0f && _eddies.Count >= kMostEddies) continue;
            _eddies.Add(new Eddy
            {
                at = new Vector2(_grid.x + R() * _grid.w, _grid.y + R() * _grid.w), radius = radius, left = kSpinUp, up = kSpinUp,
                speed = (R() < 0.5f ? -1f : 1f) * spin * Mathf.Lerp(0.6f, 1.2f, R()),
            });
        }
        for (int i = _eddies.Count - 1; i >= 0; i--)
        {
            var e = _eddies[i];
            Vector2 p = e.at - new Vector2(_grid.x, _grid.y);
            float room = Mathf.Min(Mathf.Min(p.x, p.y), _grid.w - Mathf.Max(p.x, p.y));
            _sim.AddSwirl(p, e.radius, e.speed * Mathf.Min(dt, e.left) / e.up * Mathf.Clamp01(room / 15f));
            e.left -= dt; e.at += wind * dt;
            if (e.left > 0f) _eddies[i] = e; else _eddies.RemoveAt(i);
        }
    }

    // Whirls let go behind trees and stones, one side after the other, one per 10 radii of wind that has gone by: the fluid's cells are too coarse to do it for a thin one.
    void Shed(float dt, WindField field)
    {
        int most = Mathf.Min(_stormSet.shedding, _nearest.Length), n = 0; Vector2 wind = field.GlobalVector, middle = new Vector2(_grid.x + 0.5f * _grid.w, _grid.y + 0.5f * _grid.w); float speed = wind.magnitude;
        double before = _run; _run += speed * dt; if (most == 0 || speed < 5f) return;
        for (int i = 0; i < _list.Count; i++)
        {
            var s = _list[i]; if (s.radius < 0.4f || s.high > 0f || s.velocity != Vector2.zero) continue;
            float d = (s.at - middle).sqrMagnitude; if (d > 60f * 60f || n == most && d >= _nearestAt[n - 1]) continue;
            int k = n < most ? n++ : n - 1; for (; k > 0 && _nearestAt[k - 1] > d; k--) { _nearestAt[k] = _nearestAt[k - 1]; _nearest[k] = _nearest[k - 1]; }
            _nearestAt[k] = d; _nearest[k] = i;
        }
        Vector2 way = wind / speed, side = new Vector2(-way.y, way.x);
        for (int k = 0; k < n && _eddies.Count < kMostEddies; k++)
        {
            var s = _list[_nearest[k]]; float r = Mathf.Min(s.radius, 5f); double length = Mathf.Max(14f, 10f * r), own = Mathf.Repeat(s.at.x * 0.137f + s.at.y * 0.311f, 1f);
            long now = (long)Math.Floor(_run / length + own); if (now == (long)Math.Floor(before / length + own)) continue;
            float hand = (now & 1) == 0 ? 1f : -1f;
            // to the left of the way (hand 1) it runs fast outside and stands still behind the thing: that turns it clockwise, seen from above
            _eddies.Add(new Eddy { at = s.at + way * (0.9f * r + 0.5f) + side * (hand * 0.8f * r), radius = Mathf.Max(1.6f, 1.2f * r), speed = -hand * Mathf.Min(0.55f * speed, _stormSet.eddySpeed) * _wild, left = 0.35f, up = 0.35f });
        }
    }

    void Shapes(float dt, WindFluidSettings w, WindField field)
    {
        var centre = new Vector2(_grid.x + 0.5f * _grid.w, _grid.y + 0.5f * _grid.w);
        WindShapes.Gather(_list, centre, 0.5f * _grid.w, dt, w, field);
        if (_list.Count > 0) _buffer.SetData(_list, 0, 0, _list.Count);
        Vector4 hg = Heights(centre);
        Common();
        _cs.SetInt("_ShapeCount", _list.Count); _cs.SetBuffer(_shapes, "_Shapes", _buffer);
        _cs.SetVector("_HeightGrid", hg); _cs.SetVector("_Slope", new Vector4(w.slopeDrag, w.wallSlope, 0f, 0f));
        _cs.SetTexture(_shapes, "_Heights", _heights); _cs.SetTexture(_shapes, "_Drive", _drive); _cs.SetTexture(_shapes, "_SolidOut", _sim.Solid);
        Dispatch(_shapes, _sim.width);
    }

    // The ground on a coarse grid that moves with the viewer; only the rows that come in are asked for.
    Vector4 Heights(Vector2 centre)
    {
        var system = WindSystem.Active;
        var from = ground ?? (system != null && system.Model != null ? system.Ground : (Func<float, float, float>)null);
        if (from == null) { _hasHeights = false; return Vector4.zero; }
        int revision = system != null ? system.PlacementVersion : 0;
        var cell = new Vector2Int(Mathf.FloorToInt(centre.x / kHeightCell) - kHeights / 2, Mathf.FloorToInt(centre.y / kHeightCell) - kHeights / 2);
        if (!_hasHeights || from != _hFrom || revision != _hRevision || cell != _hCell)
        {
            bool keep = _hasHeights && from == _hFrom && revision == _hRevision;
            Vector2Int d = cell - _hCell;
            (_h, _hOld) = (_hOld, _h);
            for (int j = 0; j < kHeights; j++)
                for (int i = 0; i < kHeights; i++)
                {
                    int a = i + d.x, b = j + d.y;
                    _h[j * kHeights + i] = keep && a >= 0 && b >= 0 && a < kHeights && b < kHeights ? _hOld[b * kHeights + a]
                        : from((cell.x + i + 0.5f) * kHeightCell, (cell.y + j + 0.5f) * kHeightCell);
                }
            _heights.SetPixelData(_h, 0); _heights.Apply(false);
            _hasHeights = true; _hFrom = from; _hRevision = revision; _hCell = cell;
        }
        return new Vector4(cell.x * kHeightCell, cell.y * kHeightCell, 1f / (kHeights * kHeightCell), 1f);
    }

    // The wind from above (north up) into 'target' (needs enableRandomWrite).
    public void Draw(RenderTexture target, RenderTexture wind)
    {
        Common();
        _cs.SetInt("_PictureSize", target.width); _cs.SetFloat("_PictureTime", Time.unscaledTime * 1.2f % 1f);
        _cs.SetTexture(_picture, "_Wind", wind); _cs.SetTexture(_picture, "_Shapes2D", _sim.Solid); _cs.SetTexture(_picture, "_PictureOut", target);
        Dispatch(_picture, target.width);
    }

    void Common() { _cs.SetInt("_Cells", _sim.width); _cs.SetVector("_Grid", _grid); }
    void Dispatch(int kernel, int n) => _cs.Dispatch(kernel, (n + 7) / 8, (n + 7) / 8, 1);

    public void Dispose()
    {
        _sim.Dispose(); _buffer.Dispose();
        UnityEngine.Object.DestroyImmediate(_heights); UnityEngine.Object.DestroyImmediate(_cs);
    }
}
