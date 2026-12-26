using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Many small things that stay where they are, kept on the graphics card, which chooses each frame which of them are drawn and how (WorldPick.compute): not what is out of the view, not what last frame's depth says is behind something else.
// Things lie in blocks of 64 and are sent once, when they come (Put) and never again until they go (Drop). A frame: Begin, Ask for blocks and make Room in the groups they can end in, Pick; then one indirect draw a group: Args, and Out from First(group) on.
// Who asks for the same as last frame leaves out Begin, Ask and Make: then hardly anything is sent.
// Without a pyramid of last frame (another scene, the first frame) nothing is hidden. Shadows are never chosen by what is hidden
public sealed class WorldPick<T> : IDisposable where T : struct
{
    public const int Block = 64;
    readonly ComputeShader _c; readonly int _kernel, _stride, _groups; T[] _all; Vector4[] _box; readonly Stack<int> _free = new Stack<int>(); GraphicsBuffer _in, _boxes, _asked, _first, _counts, _args, _out; readonly CommandBuffer _cmd; readonly Vector4[] _planes = new Vector4[6];
    Vector2Int[] _ask = new Vector2Int[1024]; readonly int[] _room, _from; readonly uint[] _start; Action<AsyncGPUReadbackRequest> _back; uint[] _got; bool _reading, _gone, _same; int _n, _sent, _total; readonly int _things, _chosen; public int Most = 65535;
    // Of the last count that came back from the card, a few frames old: things in a group, hidden, outside the view
    public int Got(int group) => _got == null ? 0 : (int)_got[5 * group + 1]; public int Hidden => _got == null ? 0 : (int)_got[5 * _groups]; public int Outside => _got == null ? 0 : (int)_got[5 * _groups + 1];
    public int Blocks => _box.Length / 2 - _free.Count; public int Sent { get; private set; }        // blocks in use; bytes sent for the last Pick
    public GraphicsBuffer Args => _args; public GraphicsBuffer Out => _out; public int First(int group) => _from[group]; public int Room(int group) => _room[group];

    static class Id { public static readonly int Asked = Shader.PropertyToID("_Asked"), Boxes = Shader.PropertyToID("_Boxes"), First = Shader.PropertyToID("_Starts"), Counts = Shader.PropertyToID("_Counts"), Groups = Shader.PropertyToID("_Groups"), Eye = Shader.PropertyToID("_Eye"), Planes = Shader.PropertyToID("_Planes"), HiZ = Shader.PropertyToID("_HiZ"), ViewProj = Shader.PropertyToID("_HiZViewProj"), Size = Shader.PropertyToID("_HiZSize"), Mips = Shader.PropertyToID("_HiZMips"), How = Shader.PropertyToID("_HiZHow"), Fwd = Shader.PropertyToID("_HiZFwd"), Pad = Shader.PropertyToID("_HiZPad"), Near = Shader.PropertyToID("_Near"); }

    public static bool Can(ComputeShader c, string kernel) => c != null && SystemInfo.supportsComputeShaders && SystemInfo.supportsIndirectArgumentsBuffer && c.HasKernel(kernel) && c.IsSupported(c.FindKernel(kernel));
    // stride: bytes of a T; groups: how many different draws there can be; kind: what the kernel calls its things, _Things<kind> and _Out<kind>
    public WorldPick(ComputeShader c, string kernel, int stride, int groups, string kind = "")
    {
        _things = Shader.PropertyToID("_Things" + kind); _chosen = Shader.PropertyToID("_Out" + kind);         WorldPick.Users++; _c = c; _kernel = c.FindKernel(kernel); _stride = stride; _groups = groups; _room = new int[groups]; _from = new int[groups]; _start = new uint[5 * groups + 5]; _cmd = new CommandBuffer { name = kernel }; _all = new T[0]; _box = new Vector4[0]; Grow(512);
        _first = new GraphicsBuffer(GraphicsBuffer.Target.Structured, groups, 4); _counts = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, _start.Length, 4); _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, _start.Length, 4); _args.SetData(_start);       // D3D11 cannot write arguments from a shader: counted in one, copied to the other
    }
    void Grow(int blocks)
    {
        int had = _box.Length / 2; Array.Resize(ref _all, blocks * Block); Array.Resize(ref _box, 2 * blocks); var left = _free.ToArray(); _free.Clear(); for (int b = blocks - 1; b >= had; b--) _free.Push(b); for (int i = left.Length - 1; i >= 0; i--) _free.Push(left[i]);
        _in?.Dispose(); _boxes?.Dispose(); _in = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _all.Length, _stride); _boxes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _box.Length, 16); if (had == 0) return; _in.SetData(_all, 0, 0, had * Block); _boxes.SetData(_box, 0, 0, 2 * had); _sent += had * (Block * _stride + 32);
    }
    // Sends things; ball: middle and how far it reaches. Null: too many
    public int[] Put(T[] of, int from, int n, Func<T, Vector4> ball)
    {
        int need = (n + Block - 1) / Block, have = _box.Length / 2; if (Blocks + need > Most) return null; if (_free.Count < need) Grow(Mathf.Min(Most, Mathf.Max(2 * have, have + need))); var o = new int[need]; for (int b = 0; b < need; b++) o[b] = _free.Pop(); Array.Sort(o);
        for (int b = 0; b < need; b++)
        {
            int at = from + b * Block, k = Mathf.Min(Block, from + n - at); Array.Copy(of, at, _all, o[b] * Block, k); Vector3 low = Vector3.one * 1e9f, high = -low; for (int i = at; i < at + k; i++) { var q = ball(of[i]); var r = Vector3.one * q.w; low = Vector3.Min(low, (Vector3)q - r); high = Vector3.Max(high, (Vector3)q + r); }
            Vector3 c = 0.5f * (low + high), e = 0.5f * (high - low); _box[2 * o[b]] = new Vector4(c.x, c.y, c.z, k); _box[2 * o[b] + 1] = e;
        }
        for (int b = 0; b < need;) { int e = b + 1; while (e < need && o[e] == o[e - 1] + 1) e++; int a = o[b], m = e - b; _in.SetData(_all, a * Block, a * Block, m * Block); _boxes.SetData(_box, 2 * a, 2 * a, 2 * m); _sent += m * (Block * _stride + 32); b = e; } return o;
    }
    public void Drop(int[] blocks) { if (blocks != null) for (int i = blocks.Length - 1; i >= 0; i--) _free.Push(blocks[i]); }

    // Another in the place of thing i of those
    public void Change(int[] blocks, int i, T now) { int at = blocks[i / Block] * Block + i % Block; _all[at] = now; _in.SetData(_all, at, at, 1); _sent += _stride; }

    // ---- a frame
    public void Begin() { _n = 0; _same = false; Array.Clear(_room, 0, _groups); }
    public void Ask(int[] blocks, uint how) { if (_n + blocks.Length > 65535) return; if (_n + blocks.Length > _ask.Length) Array.Resize(ref _ask, Mathf.Max(2 * _ask.Length, _n + blocks.Length)); foreach (int b in blocks) _ask[_n++] = new Vector2Int(b, (int)how); }
    public bool Full(int[] blocks) => _n + blocks.Length > 65535;
    // At most n more things can end in this group
    public void Make(int group, int n) => _room[group] += n;

    // indices: how many a thing of a group has. close: nearer than this, m, nothing counts as hidden. set: what else the kernel needs. False: nothing asked for
    public bool Pick(Camera cam, Vector3 eye, Plane[] view, bool hide, float close, Func<int, int> indices, Action<CommandBuffer, ComputeShader, int> set)
    {
        Sent = 0; if (_n == 0) return false; if (!_same) { int at = 0; for (int g = 0; g < _groups; g++) { _from[g] = at; at += _room[g]; _start[5 * g] = _room[g] > 0 ? (uint)indices(g) : 0u; } _total = at; } if (_total == 0) return false;
        if (_out == null || _out.count < _total) { _out?.Dispose(); _out = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _total + _total / 4 + 1024, _stride); } if (_asked == null || _asked.count < _n) { _asked?.Dispose(); _asked = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _ask.Length, 8); }
        if (!_same) { _asked.SetData(_ask, 0, 0, _n); _first.SetData(_from); _sent += 8 * _n + 4 * _groups; } _same = true; _counts.SetData(_start); Sent = _sent + 4 * _start.Length; _sent = 0; for (int i = 0; i < 6; i++) { var m = view[i].normal; _planes[i] = new Vector4(m.x, m.y, m.z, view[i].distance); }
        var c = _c; int k = _kernel; _cmd.Clear(); GrassHiZFeature.Pyramid p = null; bool deep = hide && cam != null && GrassHiZFeature.TryGet(cam, out p); _cmd.SetComputeTextureParam(c, k, Id.HiZ, deep ? (Texture)p.atlas : Texture2D.whiteTexture); _cmd.SetComputeVectorParam(c, Id.Size, deep ? new Vector4(p.depthWidth * 0.5f, p.depthHeight * 0.5f, p.mipCount, 1f) : Vector4.zero);
        if (deep) { var last = p.viewProj * new Vector4(eye.x, eye.y, eye.z, 1f); bool moved = Mathf.Abs(last.x) + Mathf.Abs(last.y) + Mathf.Abs(last.w) > 0.0005f; _cmd.SetComputeMatrixParam(c, Id.ViewProj, p.viewProj); _cmd.SetComputeVectorArrayParam(c, Id.Mips, p.mips); _cmd.SetComputeVectorParam(c, Id.How, new Vector4(p.reversedZ ? 1f : 0f, WorldPick.Behind, p.flipY ? 1f : 0f, WorldPick.Gap)); _cmd.SetComputeVectorParam(c, Id.Fwd, p.camForward); _cmd.SetComputeVectorParam(c, Id.Pad, new Vector4(2f * WorldPick.Pad / p.depthWidth, 2f * WorldPick.Pad / p.depthHeight, moved ? 1f : 0f, 0f)); if (moved) WorldPick.Near(_cmd, c, p); }
        _cmd.SetComputeVectorParam(c, Id.Eye, new Vector4(eye.x, eye.y, eye.z, close)); _cmd.SetComputeVectorArrayParam(c, Id.Planes, _planes); _cmd.SetComputeIntParam(c, Id.Groups, _groups); _cmd.SetComputeBufferParam(c, k, Id.Asked, _asked); _cmd.SetComputeBufferParam(c, k, Id.Boxes, _boxes); _cmd.SetComputeBufferParam(c, k, Id.First, _first); _cmd.SetComputeBufferParam(c, k, Id.Counts, _counts); _cmd.SetComputeBufferParam(c, k, _chosen, _out); _cmd.SetComputeBufferParam(c, k, _things, _in); _cmd.SetComputeBufferParam(c, k, Id.Near, WorldPick.NearOf(1)); set(_cmd, c, k);
        _cmd.DispatchCompute(c, k, _n, 1, 1); _cmd.CopyBuffer(_counts, _args); Graphics.ExecuteCommandBuffer(_cmd);
        if (!_reading) { _reading = true; AsyncGPUReadback.Request(_counts, _back ??= r => { _reading = false; if (_gone || r.hasError) return; _got ??= new uint[_start.Length]; r.GetData<uint>().CopyTo(_got); }); } return true;
    }
    public void Dispose() { if (_gone) return; _gone = true; WorldPick.Left(); foreach (var b in new[] { _in, _boxes, _asked, _first, _counts, _args, _out }) b?.Dispose(); _cmd.Dispose(); }
}

public static class WorldPick
{
    // For all who hide things: m a thing has to be behind what hides it; pixels it has to be covered further than its own size (leaves in the wind, animals that walk off); pixels a gap may open between two things that hide it together when you take a step
    public static float Behind = 0.05f, Pad = 6f, Gap = 3f;
    // The nearest depths of last frame's picture (WorldPick.compute, NearFirst): once a frame for all who ask
    static GraphicsBuffer s_near; static GrassHiZFeature.Pyramid s_of; static int s_frame = -1, s_first, s_next; internal static int Users; static readonly int[] s_ints = new int[56], s_one = new int[4], s_two = new int[4];
    static class Id { public static readonly int Out = Shader.PropertyToID("_NearOut"), From = Shader.PropertyToID("_NearFrom"), To = Shader.PropertyToID("_NearTo"), Levels = Shader.PropertyToID("_NearLevels"), HiZ = Shader.PropertyToID("_HiZ"); }
    // Where each level starts, how wide and high it is; the first tells how many there are. wide, high: the finest level of the pyramid. Returns how many numbers all have
    public static int Levels(int wide, int high, int[] to) { int w = (wide + 3) / 4, h = (high + 3) / 4, at = 0, n = 0; while (true) { to[4 * n] = at; to[4 * n + 1] = w; to[4 * n + 2] = h; to[4 * n + 3] = 0; at += w * h; n++; if (w == 1 && h == 1 || n == to.Length / 4) break; w = (w + 1) / 2; h = (h + 1) / 2; } to[3] = n; return at; }
    internal static GraphicsBuffer NearOf(int n) { if (s_near == null || s_near.count < n) { s_near?.Dispose(); s_near = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 4); s_frame = -1; } return s_near; }
    internal static void Near(CommandBuffer cmd, ComputeShader c, GrassHiZFeature.Pyramid p)
    {
        int all = Levels((int)p.mips[0].z, (int)p.mips[0].w, s_ints); NearOf(all); cmd.SetComputeIntParams(c, Id.Levels, s_ints); if (s_frame == Time.frameCount && s_of == p) return; s_frame = Time.frameCount; s_of = p; s_first = c.FindKernel("NearFirst"); s_next = c.FindKernel("NearNext"); for (int l = 0; l < s_ints[3]; l++)
        {
            int k = l == 0 ? s_first : s_next; Array.Copy(s_ints, 4 * l, s_two, 0, 4); cmd.SetComputeIntParams(c, Id.To, s_two); if (l == 0) cmd.SetComputeTextureParam(c, k, Id.HiZ, p.atlas); else { Array.Copy(s_ints, 4 * (l - 1), s_one, 0, 4); cmd.SetComputeIntParams(c, Id.From, s_one); } cmd.SetComputeBufferParam(c, k, Id.Out, s_near); cmd.DispatchCompute(c, k, (s_two[1] + 7) / 8, (s_two[2] + 7) / 8, 1);
        }
    }
    internal static void Left() { if (--Users > 0) return; Users = 0; s_near?.Dispose(); s_near = null; s_of = null; s_frame = -1; }
}
