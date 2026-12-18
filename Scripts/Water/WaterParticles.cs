using UnityEngine;

// Shared bits of the water's particle effects (waterfall mist, geysers).
public static class WaterParticles
{
    static Texture2D _soft, _fallAtlas, _flowAtlas;

    // The baked stream atlas (Tools~/water/flow_atlas.py -> Resources/Water/WaterFlowAtlas.bytes): R streaks, G foam
    // lines, B riffles, A edge noise; linear, repeating, mipmapped. Null when missing.
    public static Texture2D FlowAtlas
    {
        get
        {
            if (_flowAtlas != null) return _flowAtlas;
            var bytes = Resources.Load<TextAsset>("Water/WaterFlowAtlas");
            if (bytes == null) { Debug.LogWarning("[WaterParticles] Resources/Water/WaterFlowAtlas missing (run Tools~/water/flow_atlas.py)."); return null; }
            _flowAtlas = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "Water flow atlas", filterMode = FilterMode.Trilinear, anisoLevel = 8, hideFlags = HideFlags.DontSave };
            _flowAtlas.LoadImage(bytes.bytes, false);
            _flowAtlas.wrapMode = TextureWrapMode.Repeat;
            return _flowAtlas;
        }
    }

    // The baked waterfall atlas (Tools~/water/fall_atlas.py -> Resources/Water/WaterFallAtlas.bytes, a PNG): R strand
    // streaks, G clumps, B crests; loaded as a LINEAR, repeating, mipmapped texture. Null when missing.
    public static Texture2D FallAtlas
    {
        get
        {
            if (_fallAtlas != null) return _fallAtlas;
            var bytes = Resources.Load<TextAsset>("Water/WaterFallAtlas");
            if (bytes == null) { Debug.LogWarning("[WaterParticles] Resources/Water/WaterFallAtlas missing (run Tools~/water/fall_atlas.py)."); return null; }
            _fallAtlas = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "Water fall atlas", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.DontSave };
            _fallAtlas.LoadImage(bytes.bytes, false);
            _fallAtlas.wrapMode = TextureWrapMode.Repeat;
            return _fallAtlas;
        }
    }

    // A soft round puff (alpha falls off as a smoothstep from the centre), made once.
    public static Texture2D SoftDisc
    {
        get
        {
            if (_soft != null) return _soft;
            const int n = 64;
            _soft = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "Water soft disc", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    a = a * a * (3f - 2f * a);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            _soft.SetPixels32(px);
            _soft.Apply(true);
            return _soft;
        }
    }

    // A LIT alpha-blended soft particle material (URP Particles/Simple Lit: the main and additional lights - a lantern
    // underground, no glow in the dark), soft against the geometry it meets (fades over 1.5 m). Falls back to
    // SoftMaterial when the lit shader is missing. `lit` tells which one came back.
    public static Material LitSoftMaterial(string name, out bool lit) => LitSoftMaterial(name, false, out lit);

    // The water's own lit mist shader (MarchingCubes/WaterMist: the disc from the UV, soft, the sun only above ground,
    // point lights always) when present; else URP Simple Lit; else unlit.
    public static Material LitSoftMaterial(string name, bool cave, out bool lit)
    {
        var mist = Shader.Find("MarchingCubes/WaterMist");
        if (mist != null)
        {
            lit = true;
            var mm = new Material(mist) { name = name, hideFlags = HideFlags.DontSave, renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent };
            mm.SetFloat("_CaveDark", cave ? 1f : 0f);
            return mm;
        }
        var sh = Shader.Find("Universal Render Pipeline/Particles/Simple Lit");
        lit = sh != null;
        if (!lit) return SoftMaterial(name);
        var m = new Material(sh) { name = name, hideFlags = HideFlags.DontSave };
        m.SetTexture("_BaseMap", SoftDisc);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetFloat("_SoftParticlesEnabled", 1f);
        m.SetFloat("_SoftParticlesNearFadeDistance", 0f);
        m.SetFloat("_SoftParticlesFarFadeDistance", 1.5f);
        m.SetVector("_SoftParticleFadeParams", new Vector4(0f, 1f / 1.5f, 0f, 0f));
        m.EnableKeyword("_SOFTPARTICLES_ON");
        m.SetFloat("_Smoothness", 0.1f);
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        return m;
    }

    // An alpha-blended, vertex-coloured particle material with the soft disc: URP's Particles/Unlit set up as
    // transparent (alpha blend, no depth write, queue 3000), else Sprites/Default. Null (with a warning) when neither
    // shader is in the build.
    public static Material SoftMaterial(string name)
    {
        var urp = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (urp != null)
        {
            var m = new Material(urp) { name = name, hideFlags = HideFlags.DontSave };
            m.SetTexture("_BaseMap", SoftDisc);
            m.SetFloat("_Surface", 1f);   // transparent
            m.SetFloat("_Blend", 0f);     // alpha
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            return m;
        }
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) { Debug.LogWarning("[WaterParticles] No particle shader (URP Particles/Unlit, Sprites/Default): no " + name + "."); return null; }
        return new Material(sh) { name = name, mainTexture = SoftDisc, hideFlags = HideFlags.DontSave };
    }
}
