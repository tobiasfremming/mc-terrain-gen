using System;
using System.Collections.Generic;
using UnityEngine;

// Per-chunk terrain materials (plan 2026-12-19-per-chunk-biome-materials,
// Task 4). One runtime material per SHIPPED style mask: a copy of the world's
// runtime terrain material whose MC_STYLE_* keywords are exactly the mask's,
// so a chunk that can only shade Sand and Canyon runs a SandTerrain variant
// that compiles just those two modules (fewer registers, no dead branches).
//
// Keys go through BiomeStyleMask.ShippedMask: a chunk mask of 0, of more than
// MaxShippedStyles styles, or outside the union all map to the union, so the
// cache never holds more than ShippedMasks(union).Count materials (22 for the
// six-style BiomeWorld) and every one of them is a build carrier (Task 3).
//
// Keywords (the Task 3 contract, TerrainStyleVariantCarriers.CarrierKeywords):
// a cached material is `new Material(source)`, then all nine StyleKeywords are
// disabled and the shipped mask's enabled, with the MATERIAL keyword methods.
// Every other keyword is left as the source has it, so the set equals
// CarrierKeywords(mask, BaseKeywords(world)) -- the source is the manager's
// runtime copy of world.terrainMaterial, whose only own edits are the style
// keywords and property values. Depth and shadow passes declare no style
// keyword, so they stay one variant whatever the mask.
//
// Main thread only (it creates Unity objects). Nothing is compiled here:
// creating a material and setting keywords compiles no variant until it draws.
public sealed class TerrainStyleMaterials : IDisposable
{
    readonly Material _source;
    readonly uint _union;
    readonly Dictionary<uint, Material> _byMask = new();
    readonly List<uint> _scratch = new();

    public TerrainStyleMaterials(Material source, uint unionMask)
    {
        _source = source;
        _union = unionMask;
    }

    public Material Source => _source;
    public uint UnionMask => _union;
    public int Count => _byMask.Count;

    // The material for a chunk of this style mask (created on first use).
    // Null only without a source.
    public Material Get(uint chunkMask)
    {
        if (_source == null) return null;
        uint shipped = BiomeStyleMask.ShippedMask(chunkMask, _union);
        if (_byMask.TryGetValue(shipped, out var m) && m != null) return m;
        m = new Material(_source)
        {
            name = _source.name + " [" + MaskName(shipped) + "]",
            hideFlags = HideFlags.DontSave, // never serialized into the scene, like the runtime copy
        };
        ApplyStyleKeywords(m, shipped);
        _byMask[shipped] = m;
        return m;
    }

    // Copies the source's current property values (textures, planet setup,
    // anything WriteBiomeMaterialProps wrote) into every cached material and
    // puts each one's own style keywords back. CopyPropertiesFromMaterial
    // also copies keywords, which is what keeps the non-style keywords equal
    // to the source's.
    public void SyncFromSource()
    {
        if (_source == null) return;
        _scratch.Clear();
        foreach (var kv in _byMask)
        {
            var m = kv.Value;
            if (m == null) { _scratch.Add(kv.Key); continue; } // destroyed underneath us: rebuilt by the next Get
            if (m.shader != _source.shader) m.shader = _source.shader;
            m.CopyPropertiesFromMaterial(_source);
            ApplyStyleKeywords(m, kv.Key);
        }
        foreach (var k in _scratch) _byMask.Remove(k);
    }

    public void Dispose()
    {
        foreach (var m in _byMask.Values)
        {
            if (m == null) continue;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEngine.Object.DestroyImmediate(m);
            else UnityEngine.Object.Destroy(m);
#else
            UnityEngine.Object.Destroy(m);
#endif
        }
        _byMask.Clear();
    }

    // Every style a world's slots shade: the runtime union material's keywords
    // (MCChunkManager.ApplyStyleKeywords) and the build carriers' union
    // (TerrainStyleVariantCarriers.ExpectedMasks), one definition. An empty
    // slot is Sand (BiomeStyleMaskParams.ShadedStyle). 0 without a world.
    public static uint WorldUnion(BiomeDensityField world) =>
        world != null && world.biomes != null ? BiomeStyleMask.UnionMask(BiomeStyleMaskParams.From(world, null)) : 0u;

    // True when a chunk's recorded mask may pick its own material: it was
    // computed (non-zero) under the CURRENT style params. Mask 0 (empty chunk,
    // no params, the GPU kernel did not run) or a mask from older params
    // means the union material. Pure, for the offline tests.
    public static bool MaskIsCurrent(uint chunkMask, int maskVersion, int currentVersion) =>
        chunkMask != 0u && maskVersion == currentVersion;

    static void ApplyStyleKeywords(Material m, uint mask) =>
        SetStyleKeywords(mask, (kw, on) => { if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw); });

    // Every StyleKeywords entry, once, in order: off unless its bit is in the
    // mask. `set(keyword, enabled)`. Pure, for the offline tests.
    public static void SetStyleKeywords(uint mask, Action<string, bool> set)
    {
        var kws = BiomeStyleMask.StyleKeywords;
        for (int s = 0; s < kws.Length; s++) set(kws[s], (mask & (1u << s)) != 0u);
    }

    // "SAND+CANYON" (keywords without the MC_STYLE_ prefix), "NONE" for 0.
    public static string MaskName(uint mask)
    {
        if (mask == 0u) return "NONE";
        var parts = new List<string>();
        foreach (var kw in BiomeStyleMask.Keywords(mask))
            parts.Add(kw.StartsWith("MC_STYLE_", StringComparison.Ordinal) ? kw.Substring(9) : kw);
        return string.Join("+", parts);
    }
}
