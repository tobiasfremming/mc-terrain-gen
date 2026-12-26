using System;
using UnityEngine;

// Which part of every segment belongs to which piece of a broken tree, so that each piece can be an instance of its own of the same build. A segment that broke shows below the break on the piece that kept the stub and above it on the one that came off; the torn zone between is WoodMeshes.Torn's.
public sealed class WoodParts
{
    public const int Standing = -1, None = -2;
    struct Part { public int over, under; public float from, lo, hi; }     // over shows from .. 1, under lo .. hi
    Part[] _part = Array.Empty<Part>(); float[] _along = Array.Empty<float>(); bool[] _low = Array.Empty<bool>(); int[] _stub = Array.Empty<int>(); int _stubs, _n; bool[] _snap = Array.Empty<bool>(); int[] _run = Array.Empty<int>(), _on = Array.Empty<int>();      // _on: the row its stub sits on, if not its parent's: the second half of a split trunk
    ShrubSegment[] _g; ShrubSegFrame[] _kept = Array.Empty<ShrubSegFrame>();

    // ShrubCut's word of a segment: from and to in 12 bits each (0..4094 are 4096ths, 4095 is 1), and in the upper 8 the run: 0 at the root of an axis, one more after every gap. Seen where from <= t <= to.
    public static uint Pack(float from, float to, int run = 0) => Step(from) | Step(to) << 12 | (uint)Mathf.Clamp(run, 0, 255) << 24;
    public static Vector2 Unpack(uint w) => new Vector2(Whole(w & 4095u), Whole(w >> 12 & 4095u));
    public static int Run(uint w) => (int)(w >> 24);
    public const uint Hidden = 0u, All = 0x00FFF000u;
    static uint Step(float f) => !(f > 0f) ? 0u : f >= 1f ? 4095u : Math.Min(4094u, (uint)Math.Round(f * 4096f, MidpointRounding.ToEven));
    static float Whole(uint q) => q >= 4095u ? 1f : q * (1f / 4096f);

    static int Owner(WoodTree t, int rod, int[] house) { if (rod < 0) return Standing; if (t.rods[rod].mass <= 0f) return None; int r = t.Root(rod); return r == 0 && t.rods[0].free == 0 ? Standing : house[r]; }

    // house: for every loose rod that begins a piece, its number, or Standing if it has no instance of its own.
    public void Read(WoodTree t, int[] house)
    {
        var sh = t.shape; var g = _g = sh.segments; _n = g.Length; if (_part.Length < _n) { _part = new Part[_n]; _along = new float[_n]; _low = new bool[_n]; _stub = new int[_n]; _run = new int[_n]; _on = new int[_n]; _snap = new bool[_n]; _kept = new ShrubSegFrame[_n]; } _stubs = 0;
        for (int j = 0; j < _n; j++) { _part[j] = new Part { over = Owner(t, sh.rodOf[j], house), under = None }; _along[j] = -1f; _on[j] = -1; _low[j] = _snap[j] = false; }
        for (int i = 0; i < sh.count; i++) foreach (var b in t.breaks)
        {
            if (b.rod != i || b.side != Vector2.zero) continue; int over = Owner(t, i, house), under = b.stubGone ? None : Owner(t, b.stub, house); if (b.Hole && b.rim == null) continue;   /* a real trunk is far wider than our round wood: cut for a wound it would be a thin post. It stays whole until its own outline is known */ bool parted = b.done && over != under; if (parted != b.parted) { b.parted = parted; b.version++; }
            if (b.pending && !parted) continue; float z0 = b.Below, z1 = b.cut + b.half, o = 0f; if (b.pending) z0 = z1 = b.cut;   // no torn end yet: the two meet in the cut
            if (b.stub >= sh.count) _on[sh.segmentOf[i]] = t.StubRow(b);
            for (int k = i; k >= 0 && o < z1; k = sh.next[k])
            {
                int j = sh.segmentOf[k]; float L = g[j].Length * t.scale, p0 = Mathf.Clamp01((z0 - o) / L), p1 = Mathf.Clamp01((z1 - o) / L); ref Part q = ref _part[j];
                if (parted) { q.under = under; q.lo = q.from; q.hi = p0; _along[j] = z0 - o; } q.from = Mathf.Max(q.from, p1); if (z0 < o + L) _snap[j] = true; o += L;
            }
        }
        for (int k = sh.count; k < t.count && !t.whole; k++) { ref Part q = ref _part[sh.segmentOf[t.twin[k]]]; q.over = q.under = None; }   // a split trunk is WoodMeshes.Half's
        if (t.count > sh.count && !t.whole) for (int j = 0; j < _n; j++) if (t.Rooted(j) is var at && at > 0f) { ref Part q = ref _part[j]; q.from = Mathf.Max(q.from, at); q.lo = Mathf.Max(q.lo, at); }
        for (int j = 0; j < _n; j++)
        {
            ref Part q = ref _part[j]; bool rod = sh.segmentOf[sh.rodOf[j]] == j; int p = g[j].parent;
            if (rod) { if (q.under != None && q.hi > q.lo) _stub[_stubs++] = j; continue; }
            if (_low[p] || _along[p] >= 0f && g[j].wind.w * g[p].Length * t.scale < _along[p]) { _low[j] = true; q.over = _low[p] ? _part[p].over : _part[p].under; _stub[_stubs++] = j; }   // a twig below the break stays with the stub
            if (t.start[j] > 1f && t.rods[sh.rodOf[j]].mass > 0f) q.over = q.under = None;   // the wind took it
        }
    }

    // Two pieces of one axis in one instance (a limb that hangs on its fibres, the first and the third of three) never have the same run, so nothing is drawn from one to the other.
    public void Ranges(int owner, uint[] into)
    {
        for (int j = 0; j < _n; j++)
        {
            ref Part q = ref _part[j]; uint w = owner == q.over ? q.from < 1f ? Pack(q.from, 1f) : Hidden : owner == q.under && q.hi > q.lo ? Pack(q.lo, q.hi) : Hidden; uint a = w & 4095u, b = w >> 12 & 4095u; if (a >= b) w = Hidden;
            int p = _g[j].parent, run = 0; if (p >= 0 && _g[j].axisStart == _g[p].axisStart) { run = _run[p]; if (w != Hidden && (a > 0u || _snap[j] || (into[p] >> 12 & 4095u) != 4095u)) run++; }
            _run[j] = run; into[j] = w == Hidden ? Hidden : w | (uint)Mathf.Min(run, 255) << 24;
        }
    }

    // The pose is written for the wood above each break. For the piece that kept the stubs, those sit on their parents as they grew; Restore puts the pose back.
    public bool Stubs(int owner, WoodTree t, ShrubSegFrame[] poses)
    {
        var g = t.shape.segments; bool any = false;
        for (int k = 0; k < _stubs; k++)
        {
            int j = _stub[k], p = g[j].parent; _kept[k] = poses[j]; if ((_low[j] ? _part[j].over : _part[j].under) != owner) continue; any = true; var f = new ShrubSegFrame();
            if (p < 0) { f.q0 = new Vector4(0f, 0f, 0f, 1f); f.pivot = g[j].Pivot + (Vector3)t.Foot.pivot; }
            else { float w = g[j].wind.w; ref var o = ref poses[_on[j] >= 0 ? _on[j] : p]; Quaternion q = WoodMath.Nlerp(new Quaternion(o.q0.x, o.q0.y, o.q0.z, o.q0.w), new Quaternion(o.q1.x, o.q1.y, o.q1.z, o.q1.w), w); f.q0 = new Vector4(q.x, q.y, q.z, q.w); f.pivot = WoodTree.On(o, g[p], w); }
            f.q1 = f.q0Prev = f.q1Prev = f.q0; f.pivotPrev = f.pivot; poses[j] = f;
        }
        return any;
    }
    public void Restore(ShrubSegFrame[] poses) { for (int k = 0; k < _stubs; k++) poses[_stub[k]] = _kept[k]; }
}
