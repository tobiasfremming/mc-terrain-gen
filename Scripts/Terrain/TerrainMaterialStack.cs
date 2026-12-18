using UnityEngine;

// Publishes the terrain material stack's shader globals (plan
// docs/superpowers/plans/2026-12-17-terrain-material-stack.md, Task 4):
// the layer texture arrays and table, each biome slot's layer set and
// climate, the world climate settings and the UV origin. Globals, not
// material properties, so SandTerrain and Rock (and anything else that
// compiles the style modules) read the same values without new properties.
// Called from MCChunkManager.PublishBiomeShadingGlobals; the HLSL mirror is
// Shaders/Biomes/TerrainLayers.hlsl and TerrainClimate.hlsl (Task 5 / 9).
public static class TerrainMaterialStack
{
    public const float UVOriginSnap = 8192f;
    public const int MaxBiomes = 8;

    static Texture2DArray s_fallbackAlbedo, s_fallbackNormal;
    static bool s_warned;
    static Vector3 s_origin = new Vector3(float.NaN, float.NaN, float.NaN);
    static readonly float[] s_invS = DefaultInvS();   // per layer 1 / tileMetres, from the last Publish
    static float s_far = 6f;                            // far tile multiplier, from the last Publish
    static float s_sandInvS = 1f / 3.5f;                // 1 / the terrain material's _TexScale

    static float[] DefaultInvS()
    {
        var a = new float[TerrainLayerTable.MaxLayers];
        for (int i = 0; i < a.Length; i++) a[i] = 0.25f;
        return a;
    }

    // The detile transform of BiomeCommon.hlsl (DetileUV): rotation by
    // (DETILE_ROT_C, DETILE_ROT_S), scale 1.37, offset (7.31, 3.17).
    public const double DetileC = 0.7986, DetileS = 0.6018, DetileScale = 1.37, DetileOffX = 7.31, DetileOffY = 3.17;

    public static void Publish(BiomeDensityField world, PlanetField planet)
    {
        TerrainLayerTable table = world != null ? world.layerTable : null;
        bool valid = table != null && table.albedoArray != null && table.normalArray != null
                     && table.layers != null && table.layers.Length > 0
                     && table.albedoArray.depth >= table.layers.Length && table.normalArray.depth >= table.layers.Length;
        int layerCount = valid ? Mathf.Min(table.layers.Length, TerrainLayerTable.MaxLayers) : 1;

        if (valid)
        {
            Shader.SetGlobalTexture("_TerrainAlbedoArray", table.albedoArray);
            Shader.SetGlobalTexture("_TerrainNormalArray", table.normalArray);
        }
        else
        {
            if (!s_warned)
            {
                s_warned = true;
                Debug.LogWarning("[TerrainMaterialStack] no built terrain layer table on the biome world " +
                                 "(run Marching Cubes/Build/Terrain Layers); binding a flat grey fallback layer.");
            }
            EnsureFallback();
            Shader.SetGlobalTexture("_TerrainAlbedoArray", s_fallbackAlbedo);
            Shader.SetGlobalTexture("_TerrainNormalArray", s_fallbackNormal);
        }

        int max = TerrainLayerTable.MaxLayers;
        var a = new Vector4[max]; var b = new Vector4[max]; var tint = new Vector4[max];
        for (int i = 0; i < max; i++)
        {
            TerrainLayerTable.Layer l = valid && i < layerCount ? table.layers[i] : null;
            if (l == null)
            {
                s_invS[i] = 0.25f;
                a[i] = new Vector4(0.25f, 0.8f, 0.1f, 1f);
                b[i] = new Vector4(0.2f, 0f, 0f, 0f);
                tint[i] = Vector4.one;
                continue;
            }
            a[i] = new Vector4(1f / Mathf.Max(0.1f, l.tileMetres), l.roughness, l.specular, l.normalStrength);
            s_invS[i] = a[i].x;
            b[i] = new Vector4(l.heightBlendDepth, l.warm, 0f, 0f);
            tint[i] = MCChunkManager.ShadingColor(l.tint);
        }
        Shader.SetGlobalVectorArray("_TerrainLayerA", a);
        Shader.SetGlobalVectorArray("_TerrainLayerB", b);
        Shader.SetGlobalVectorArray("_TerrainLayerTint", tint);

        float far = valid ? Mathf.Max(1f, table.farMultiplier) : 6f;
        s_far = far;
        Material terrainMat = world != null ? world.terrainMaterial : null;
        s_sandInvS = terrainMat != null && terrainMat.HasProperty("_TexScale") ? 1f / Mathf.Max(0.01f, terrainMat.GetFloat("_TexScale")) : 1f / 3.5f;
        Vector2 farBlend = valid ? table.farBlend : new Vector2(40f, 150f);
        Vector2 macro = valid ? table.macroScales : new Vector2(80f, 400f);
        float macroStrength = valid ? table.macroStrength : 0f;
        Shader.SetGlobalVector("_TerrainLayerFar", new Vector4(far, farBlend.x, Mathf.Max(farBlend.y, farBlend.x + 1e-3f), macroStrength));
        int snow = valid ? IndexOf(table, TerrainLayerId.Snow, layerCount) : 0;
        Shader.SetGlobalVector("_TerrainLayerMacro", new Vector4(1f / Mathf.Max(1f, macro.x), 1f / Mathf.Max(1f, macro.y), layerCount, snow));

        // per biome slot
        int n = world != null ? world.BiomeCount : 0;
        var layers = new Vector4[MaxBiomes];
        var climate = new Vector4[MaxBiomes];
        for (int i = 0; i < MaxBiomes; i++)
        {
            Biome bi = world != null && i < n ? world.biomes[i] : null;
            BiomeLayerSet set = bi != null ? bi.layers : null;
            layers[i] = valid && set != null
                ? new Vector4(IndexOf(table, set.rock, layerCount), IndexOf(table, set.scree, layerCount), IndexOf(table, set.ground, layerCount), 0f)
                : Vector4.zero;
            BiomeClimate c = bi != null && bi.climate != null ? bi.climate : new BiomeClimate();
            climate[i] = new Vector4(Finite(c.temperature, 15f), Mathf.Clamp01(Finite(c.humidity, 0.5f)), 0f, 0f);
        }
        Shader.SetGlobalVectorArray("_BiomeShadeLayers", layers);
        Shader.SetGlobalVectorArray("_BiomeShadeClimate", climate);

        TerrainClimateSettings s = world != null && world.climate != null ? world.climate : new TerrainClimateSettings();
        float sea = (planet != null ? planet.radius : 0f) + (world != null ? world.edgeHeight : 0f);
        Shader.SetGlobalVector("_TerrainClimate", new Vector4(sea, Finite(s.lapseRate, 0.04f), Finite(s.latitudeRange, 0f), Mathf.Max(0.01f, Finite(s.snowSoftness, 1.5f))));
        Shader.SetGlobalVector("_TerrainClimateAxis", new Vector4(0f, 1f, 0f, 0f));
        Shader.SetGlobalVector("_TerrainMossColor", MCChunkManager.ShadingColor(s.mossColor));
        SetOrigin(float.IsNaN(s_origin.x) ? Vector3.zero : s_origin); // tile sizes may have changed
    }

    static float Finite(float v, float fallback) => float.IsNaN(v) || float.IsInfinity(v) ? fallback : v;

    // Index of the row holding `id` (rows are in id order, so normally (int)id),
    // clamped into [0, count - 1]; 0 when the table lacks it.
    static int IndexOf(TerrainLayerTable t, TerrainLayerId id, int count)
    {
        for (int i = 0; i < count; i++)
            if (t.layers[i] != null && t.layers[i].id == id) return i;
        return 0;
    }

    static void EnsureFallback()
    {
        if (s_fallbackAlbedo != null && s_fallbackNormal != null) return;
        s_fallbackAlbedo = Solid(new Color32(128, 128, 128, 128), false, "TerrainAlbedoFallback");
        s_fallbackNormal = Solid(new Color32(128, 128, 255, 255), true, "TerrainNormalFallback");
    }

    static Texture2DArray Solid(Color32 c, bool linear, string name)
    {
        var arr = new Texture2DArray(4, 4, 1, TextureFormat.RGBA32, false, linear)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
        };
        var px = new Color32[16];
        for (int i = 0; i < 16; i++) px[i] = c;
        arr.SetPixels32(px, 0);
        arr.Apply(false, false);
        return arr;
    }

    // ---- UV origin (globe precision) ----
    //
    // Texture coordinates are computed relative to a snapped origin near the
    // viewer, so they stay small (precise) however far the player walks on a
    // planet. The snap step is a multiple of every tile and detile period the
    // shader uses only modulo whole tiles; MC_OriginUV adds frac(origin * scale)
    // back so the pattern does not move when the origin jumps.

    public static Vector3 SnapOrigin(Vector3 viewer)
        => new Vector3(Snap(viewer.x), Snap(viewer.y), Snap(viewer.z));

    static float Snap(float v)
    {
        float s = Mathf.Round(v / UVOriginSnap) * UVOriginSnap;
        return s == 0f ? 0f : s; // no -0
    }

    // Sets _TerrainUVOrigin only when the snapped value changes.
    public static void UpdateUVOrigin(Vector3 viewer)
    {
        Vector3 o = SnapOrigin(viewer);
        if (o == s_origin && !float.IsNaN(s_origin.x)) return;
        SetOrigin(o);
    }

    // Sets the origin now (tests, the shade harness) whatever the last value.
    public static void SetUVOriginNow(Vector3 o) => SetOrigin(o);

    // Also publishes the origin's uv offsets, computed in DOUBLE (in float,
    // origin * invS at a 100 km origin is off by ~2e-3 tiles, two texels); the
    // shader only adds the small origin-relative part to these:
    //   _TerrainLayerOriginUV[layer * 3 + projection] = (frac(o * invS) near,
    //       frac(o * invS / farMultiplier) far), projections 0: zy, 1: xz, 2: xy;
    //   _TerrainLayerHexCell[layer * 3 + projection] = (HexCell near, HexCell far),
    //       the origin's whole tiles in hex-lattice cells (MC_SampleLayer's hex-tiling);
    //   _TerrainSandOriginUV[projection] = (frac(o * sandInvS), frac(DetileUV(o * sandInvS))).
    static void SetOrigin(Vector3 o)
    {
        s_origin = o;
        Shader.SetGlobalVector("_TerrainUVOrigin", new Vector4(o.x, o.y, o.z, 0f));
        // near (xy) and far (zw); and, in its own array (a global array's
        // length is fixed at its first set), the hex-tiling lattice offsets
        int n = TerrainLayerTable.MaxLayers * 3;
        var uv = new Vector4[n];
        var hex = new Vector4[n];
        for (int l = 0; l < TerrainLayerTable.MaxLayers; l++)
            for (int p = 0; p < 3; p++)
            {
                Vector2 O = Projection(o, p);
                Vector2 near = OriginOffset(O, s_invS[l], false), far = OriginOffset(O, s_invS[l] / s_far, false);
                Vector2 hn = HexCell(O, s_invS[l]), hf = HexCell(O, s_invS[l] / s_far);
                uv[l * 3 + p] = new Vector4(near.x, near.y, far.x, far.y);
                hex[l * 3 + p] = new Vector4(hn.x, hn.y, hf.x, hf.y);
            }
        Shader.SetGlobalVectorArray("_TerrainLayerOriginUV", uv);
        Shader.SetGlobalVectorArray("_TerrainLayerHexCell", hex);
        var sand = new Vector4[3];
        for (int p = 0; p < 3; p++)
        {
            Vector2 O = Projection(o, p);
            Vector2 plain = OriginOffset(O, s_sandInvS, false), det = OriginOffset(O, s_sandInvS, true);
            sand[p] = new Vector4(plain.x, plain.y, det.x, det.y);
        }
        Shader.SetGlobalVectorArray("_TerrainSandOriginUV", sand);
    }

    // Triplanar plane of a 3D point: 0 = (z, y), 1 = (x, z), 2 = (x, y), as the shader.
    public static Vector2 Projection(Vector3 v, int p)
        => p == 0 ? new Vector2(v.z, v.y) : p == 1 ? new Vector2(v.x, v.z) : new Vector2(v.x, v.y);

    // frac(o * invS) (plain) or frac(DetileUV(o * invS)) (detile), in double.
    public static Vector2 OriginOffset(Vector2 o, float invS, bool detile)
    {
        double x = o.x * (double)invS, y = o.y * (double)invS;
        if (detile)
        {
            double rx = (DetileC * x - DetileS * y) * DetileScale + DetileOffX;
            double ry = (DetileS * x + DetileC * y) * DetileScale + DetileOffY;
            x = rx; y = ry;
        }
        return new Vector2((float)(x - System.Math.Floor(x)), (float)(y - System.Math.Floor(y)));
    }

    // The origin's whole tiles floor(o * invS) (double) in the shader's hex
    // lattice cells, MC_HexSkew = (3u - 2v, 4v): integer, so exact in float
    // up to 2^24 cells (a 100 km origin at 2.5 m tiles is 1.6e5).
    public static Vector2 HexCell(Vector2 o, float invS)
    {
        double ix = System.Math.Floor(o.x * (double)invS), iy = System.Math.Floor(o.y * (double)invS);
        return new Vector2((float)(3.0 * ix - 2.0 * iy), (float)(4.0 * iy));
    }

    // CPU mirror of MC_OriginUV (TerrainLayers.hlsl): the uv of plane point p
    // (2D) relative to origin o, float math as in the shader:
    // (p - o) * invS (rotated and scaled for detile) + OriginOffset(o) -- equal
    // to the absolute uv modulo whole tiles, and precise far from 0.
    public static Vector2 OriginUV(Vector2 p, Vector2 o, float invS, bool detile)
    {
        Vector2 rel = (p - o) * invS;
        if (detile)
            rel = new Vector2((float)DetileC * rel.x - (float)DetileS * rel.y, (float)DetileS * rel.x + (float)DetileC * rel.y) * (float)DetileScale;
        return rel + OriginOffset(o, invS, detile);
    }
}
