using System;
using UnityEngine;

// The broken face of a rock wall as two pictures that repeat, baked once on the graphics card: 24 m for near by, 192 m for walls far off; and one of 12 m with fallen stones from above. WorldGround.shader bends the light by them, so rock has clefts and
// faces far finer than the terrain's grid. Shaders/Compute/RockRelief.compute
public sealed class RockRelief : IDisposable
{
    public const int Size = 1024; public const float Near = 24f, Great = 192f, Scree = 12f; readonly RenderTexture _near, _great, _scree; static readonly int kNear = Shader.PropertyToID("_RockReliefNear"), kGreat = Shader.PropertyToID("_RockReliefGreat"), kScree = Shader.PropertyToID("_RockReliefScree"), kOn = Shader.PropertyToID("_RockReliefOn");
    public RockRelief(ComputeShader bake) { _near = Bake(bake, Near, 0); _great = Bake(bake, Great, 1); _scree = Bake(bake, Scree, 2); Shader.SetGlobalTexture(kScree, _scree); Shader.SetGlobalTexture(kNear, _near); Shader.SetGlobalTexture(kGreat, _great); Shader.SetGlobalVector(kOn, new Vector4(1f / Near, 1f / Great, 1f, 1f / Scree)); }

    static RenderTexture Bake(ComputeShader c, float side, int kind)
    {
        var stand = new RenderTexture(Size, Size, 0, RenderTextureFormat.RFloat) { enableRandomWrite = true, hideFlags = HideFlags.HideAndDontSave }; stand.Create();
        var o = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Rock relief " + side + " m", enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave }; o.Create();
        c.SetInt("_Size", Size); c.SetFloat("_Side", side); c.SetFloat("_Great", kind); int a = c.FindKernel("CSStand"), b = c.FindKernel("CSLean"); c.SetTexture(a, "_Stand", stand); c.Dispatch(a, Size / 8, Size / 8, 1); c.SetTexture(b, "_Stood", stand); c.SetTexture(b, "_Lean", o); c.Dispatch(b, Size / 8, Size / 8, 1);
        o.GenerateMips(); stand.Release(); UnityEngine.Object.Destroy(stand); return o;
    }
    public void Dispose() { Shader.SetGlobalVector(kOn, Vector4.zero); foreach (var t in new[] { _near, _great, _scree }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } }
}
