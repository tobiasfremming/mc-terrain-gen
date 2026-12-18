using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// Builds the terrain layer table and its two texture arrays (terrain material
// stack plan, Task 2): Config/TerrainLayers/TerrainLayerTable.asset,
// TerrainAlbedoArray.asset (BC7 sRGB, rgb albedo + a height) and
// TerrainNormalArray.asset (BC5 linear, tangent-space normal xy), one slice
// per TerrainLayerId in enum order.
//
// Never wipes edits (user rule): an existing table keeps every tuning value;
// the builder only adds missing rows, orders rows by id (row i = slice i) and
// refreshes each row's source record. The arrays are written into the
// existing assets with CopySerialized, so their GUIDs (and every reference to
// them) survive a rebuild. Idempotent: the same sources give the same bytes.
//
// Sources per layer, first that exists:
//   1. an imported CC0 set (Task 3): Textures/TerrainLayers/Sources/<Layer>/
//      albedo.png + normal.png (+ height.png, else albedo luminance), fetched
//      by Tools~/terrain_textures/fetch_cc0.py from Textures/TerrainLayers/
//      sources.json, whose entry supplies the row's provider/assetId/url/
//      license; DirectX-convention normals are flipped on G;
//   2. project textures (Sandstone: Textures/Rock*, Scree: Textures/Pebble* -- NOT seamless,
//      superseded by the CC0 Gravel022 import since 2026-12-18 T4),
//      height = albedo luminance;
//   3. TerrainLayerProcedural (pure, deterministic, seamless).
// A row whose imported files disappear goes back to 2/3 on the next build
// (source fields only; tuning is kept).
public static class TerrainLayerBuilder
{
    public const string Folder = "Assets/TerrainGen/Config/TerrainLayers";
    public const string TablePath = Folder + "/TerrainLayerTable.asset";
    public const string AlbedoPath = Folder + "/TerrainAlbedoArray.asset";
    public const string NormalPath = Folder + "/TerrainNormalArray.asset";
    public const int Resolution = 1024;
    public const int Seed = 7331;

    public const string ManifestPath = "Assets/TerrainGen/Textures/TerrainLayers/sources.json";
    public const string SourcesFolder = "Assets/TerrainGen/Textures/TerrainLayers/Sources";

    public const string ProviderProcedural = "procedural";
    public const string ProviderProject = "project";
    const string kLicenceProcedural = "generated (project)";
    const string kLicenceProject = "pre-existing project texture, provenance unrecorded";

    [MenuItem("Marching Cubes/Build/Terrain Layers")]
    public static void BuildFromMenu()
    {
        var t = Build();
        Debug.Log($"[TerrainLayerBuilder] {t.layers.Length} layers -> {AlbedoPath}, {NormalPath}");
        Selection.activeObject = t;
    }

    // ---- defaults (written only for rows that do not exist yet) ----

    static TerrainLayerTable.Layer DefaultRow(TerrainLayerId id)
    {
        //                                   tile  rough spec  nrm  band  warm
        switch (id)
        {
            case TerrainLayerId.Granite:   return Row(id, "Granite",   5f,   0.75f, 0.15f, 1.0f, 0.20f, 0f);
            case TerrainLayerId.Limestone: return Row(id, "Limestone", 6f,   0.80f, 0.12f, 1.0f, 0.20f, 0f);
            case TerrainLayerId.Sandstone: return Row(id, "Sandstone", 6f,   0.85f, 0.08f, 1.0f, 0.20f, 1f);
            case TerrainLayerId.Scree:     return Row(id, "Scree",     2.5f, 0.85f, 0.10f, 1.0f, 0.25f, 0f);
            case TerrainLayerId.Turf:      return Row(id, "Turf",      2.5f, 0.90f, 0.05f, 0.6f, 0.15f, 0f);
            case TerrainLayerId.Snow:      return Row(id, "Snow",      4f,   0.60f, 0.40f, 0.5f, 0.30f, 0f);
            default:                       return Row(id, "Soil",      3f,   0.95f, 0.03f, 0.8f, 0.20f, 0.5f);
        }
    }

    static TerrainLayerTable.Layer Row(TerrainLayerId id, string name, float tile, float rough, float spec, float nrm, float band, float warm)
        => new TerrainLayerTable.Layer
        {
            id = id, displayName = name, tileMetres = tile, roughness = rough, specular = spec,
            normalStrength = nrm, heightBlendDepth = band, warm = warm, tint = Color.white,
        };

    public static TerrainLayerId[] Ids => (TerrainLayerId[])Enum.GetValues(typeof(TerrainLayerId));

    // ---- build ----

    public static TerrainLayerTable Build()
    {
        EnsureFolder(Folder);
        TerrainLayerTable table = LoadOrCreateTable();
        EnsureRows(table);

        TerrainLayerId[] ids = Ids;
        int n = ids.Length, res = Resolution;
        Manifest manifest = ReadManifest();
        var albedo = new Color32[n][];
        var normal = new Color32[n][];
        for (int i = 0; i < n; i++)
        {
            LayerSource src = SourceFor(ids[i], res, manifest);
            albedo[i] = src.albedoHeight;
            normal[i] = src.normal;
            var row = table.layers[i];
            row.provider = src.provider;
            row.assetId = src.assetId;
            row.url = src.url;
            row.license = src.license;
        }

        table.albedoArray = SaveArray(MakeArray(albedo, res, TextureFormat.BC7, false, "TerrainAlbedoArray"), AlbedoPath);
        table.normalArray = SaveArray(MakeArray(normal, res, TextureFormat.BC5, true, "TerrainNormalArray"), NormalPath);
        EditorUtility.SetDirty(table);
        AssignToWorlds(table);
        AssetDatabase.SaveAssets();
        return table;
    }

    // Every BiomeDensityField asset under Config whose layerTable is EMPTY
    // gets this table (a reference set by hand is never replaced): the
    // table's GUID only exists once it is built, so assets cannot carry it
    // from the start.
    static void AssignToWorlds(TerrainLayerTable table)
    {
        foreach (string guid in AssetDatabase.FindAssets("t:BiomeDensityField", new[] { "Assets/TerrainGen/Config" }))
        {
            var w = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(AssetDatabase.GUIDToAssetPath(guid));
            if (w == null || w.layerTable != null) continue;
            w.layerTable = table;
            EditorUtility.SetDirty(w);
        }
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static TerrainLayerTable LoadOrCreateTable()
    {
        var t = AssetDatabase.LoadAssetAtPath<TerrainLayerTable>(TablePath);
        if (t != null) return t;
        t = ScriptableObject.CreateInstance<TerrainLayerTable>();
        t.layers = new TerrainLayerTable.Layer[0];
        AssetDatabase.CreateAsset(t, TablePath);
        return t;
    }

    // Rows in id order, one per id: existing rows (with all their tuning) are
    // kept, missing ones get the defaults. Rows of unknown ids are dropped
    // (there are none: the enum is the only source of ids).
    static void EnsureRows(TerrainLayerTable t)
    {
        var rows = new List<TerrainLayerTable.Layer>();
        foreach (TerrainLayerId id in Ids)
        {
            TerrainLayerTable.Layer row = t.Get(id) ?? DefaultRow(id);
            if (string.IsNullOrEmpty(row.displayName)) row.displayName = id.ToString();
            rows.Add(row);
        }
        t.layers = rows.ToArray();
    }

    // ---- sources ----

    public struct LayerSource
    {
        public Color32[] albedoHeight, normal;
        public string provider, assetId, url, license;
    }

    static readonly Dictionary<(TerrainLayerId, int), LayerSource> s_procedural = new Dictionary<(TerrainLayerId, int), LayerSource>();

    // The source the builder would use for `id` now (tests: every source must tile seamlessly).
    public static LayerSource SourceFor(TerrainLayerId id, int res) => SourceFor(id, res, ReadManifest());

    static LayerSource SourceFor(TerrainLayerId id, int res, Manifest manifest)
    {
        if (TryImported(id, res, manifest, out LayerSource c)) return c;
        if (TryProject(id, res, out LayerSource p)) return p;
        return Procedural(id, res);
    }

    // ---- manifest (Textures/TerrainLayers/sources.json) ----

    [Serializable] public class ManifestFiles { public string albedo, normal, normalConvention, height; }
    [Serializable] public class ManifestEntry
    {
        public string layer, provider, assetId, url, download, license;
        public ManifestFiles files;
    }
    [Serializable] public class Manifest { public ManifestEntry[] layers = new ManifestEntry[0]; }

    // The manifest, or an empty one when the file is missing.
    public static Manifest ReadManifest()
    {
        string full = Path.GetFullPath(ManifestPath);
        if (!File.Exists(full)) return new Manifest();
        var m = JsonUtility.FromJson<Manifest>(File.ReadAllText(full));
        if (m == null) return new Manifest();
        if (m.layers == null) m.layers = new ManifestEntry[0];
        return m;
    }

    static ManifestEntry EntryFor(Manifest m, TerrainLayerId id)
    {
        foreach (var e in m.layers)
            if (e != null && string.Equals(e.layer, id.ToString(), StringComparison.Ordinal)) return e;
        return null;
    }

    static bool TryImported(TerrainLayerId id, int res, Manifest manifest, out LayerSource src)
    {
        src = default;
        string dir = SourcesFolder + "/" + id;
        if (!TryReadPng(dir + "/albedo.png", res, out Color32[] alb) || !TryReadPng(dir + "/normal.png", res, out Color32[] nrm))
            return false;
        ManifestEntry e = EntryFor(manifest, id);
        if (TryReadPng(dir + "/height.png", res, out Color32[] hgt))
            for (int i = 0; i < alb.Length; i++) { Color32 c = alb[i]; c.a = hgt[i].r; alb[i] = c; }
        else
            SetHeightFromLuminance(alb);
        if (e != null && e.files != null && string.Equals(e.files.normalConvention, "DirectX", StringComparison.OrdinalIgnoreCase))
            for (int i = 0; i < nrm.Length; i++) { Color32 c = nrm[i]; c.g = (byte)(255 - c.g); nrm[i] = c; }
        // Files without a manifest entry are imported but recorded as such,
        // with no licence: TerrainLayerBuilderTests.EveryImportedLayer_RecordsLicence
        // then fails, which is the point.
        src = new LayerSource
        {
            albedoHeight = alb, normal = nrm,
            provider = e != null ? e.provider : "imported (no manifest entry)",
            assetId = e != null ? e.assetId : "",
            url = e != null ? e.url : "",
            license = e != null ? e.license : "",
        };
        return true;
    }

    // Generated once per editor session per (layer, resolution); the
    // generator is pure, so the cache cannot go stale within a domain.
    public static LayerSource Procedural(TerrainLayerId id, int res)
    {
        if (s_procedural.TryGetValue((id, res), out LayerSource cached)) return cached;
        var a = new Color32[res * res];
        var nm = new Color32[res * res];
        TerrainLayerProcedural.Generate(id, res, Seed + (int)id * 101, a, nm);
        var src = new LayerSource { albedoHeight = a, normal = nm, provider = ProviderProcedural, assetId = "", url = "", license = kLicenceProcedural };
        s_procedural[(id, res)] = src;
        return src;
    }

    static bool TryProject(TerrainLayerId id, int res, out LayerSource src)
    {
        src = default;
        string a, nm;
        if (id == TerrainLayerId.Sandstone) { a = "Assets/TerrainGen/Textures/RockAlbedo.png"; nm = "Assets/TerrainGen/Textures/RockNormal.png"; }
        else if (id == TerrainLayerId.Scree) { a = "Assets/TerrainGen/Textures/PebbleAlbedo.png"; nm = "Assets/TerrainGen/Textures/PebbleNormal.png"; }
        else return false;
        if (!TryReadPng(a, res, out Color32[] alb) || !TryReadPng(nm, res, out Color32[] nrm)) return false;
        SetHeightFromLuminance(alb);
        src = new LayerSource { albedoHeight = alb, normal = nrm, provider = ProviderProject, assetId = Path.GetFileName(a), url = "", license = kLicenceProject };
        return true;
    }

    // The PNG's own bytes (LoadImage), never the importer's processed copy:
    // nothing about the source asset's import settings is touched. Resampled
    // (bilinear, wrapping) when it is not res x res.
    public static bool TryReadPng(string assetPath, int res, out Color32[] px)
    {
        px = null;
        string full = Path.GetFullPath(assetPath);
        if (!File.Exists(full)) return false;
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        try
        {
            if (!tex.LoadImage(File.ReadAllBytes(full), false)) return false;
            Color32[] raw = tex.GetPixels32();
            px = tex.width == res && tex.height == res ? raw : Resample(raw, tex.width, tex.height, res);
            return true;
        }
        finally { UnityEngine.Object.DestroyImmediate(tex); }
    }

    static Color32[] Resample(Color32[] src, int w, int h, int res)
    {
        var dst = new Color32[res * res];
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                float fx = (x + 0.5f) * w / res - 0.5f, fy = (y + 0.5f) * h / res - 0.5f;
                int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
                float tx = fx - x0, ty = fy - y0;
                Color c00 = src[Wrap(y0, h) * w + Wrap(x0, w)], c10 = src[Wrap(y0, h) * w + Wrap(x0 + 1, w)];
                Color c01 = src[Wrap(y0 + 1, h) * w + Wrap(x0, w)], c11 = src[Wrap(y0 + 1, h) * w + Wrap(x0 + 1, w)];
                dst[y * res + x] = Color.Lerp(Color.Lerp(c00, c10, tx), Color.Lerp(c01, c11, tx), ty);
            }
        return dst;
    }

    static int Wrap(int i, int p) => ((i % p) + p) % p;

    public static void SetHeightFromLuminance(Color32[] px)
    {
        for (int i = 0; i < px.Length; i++)
        {
            Color32 c = px[i];
            c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(0.299f * c.r + 0.587f * c.g + 0.114f * c.b), 0, 255);
            px[i] = c;
        }
    }

    // ---- arrays ----

    static Texture2DArray MakeArray(Color32[][] slices, int res, TextureFormat fmt, bool linear, string name)
    {
        var arr = new Texture2DArray(res, res, slices.Length, fmt, true, linear)
        {
            name = name,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 8,
        };
        for (int s = 0; s < slices.Length; s++)
        {
            var t = new Texture2D(res, res, TextureFormat.RGBA32, true, linear);
            try
            {
                t.SetPixels32(slices[s]);
                t.Apply(true, false);                                   // box-filtered mip chain
                EditorUtility.CompressTexture(t, fmt, TextureCompressionQuality.Normal);
                for (int m = 0; m < t.mipmapCount; m++)
                    arr.SetPixelData(t.GetPixelData<byte>(m), m, s);
            }
            finally { UnityEngine.Object.DestroyImmediate(t); }
        }
        arr.Apply(false, false);
        return arr;
    }

    static Texture2DArray SaveArray(Texture2DArray arr, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Texture2DArray>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(arr, path);
            return arr;
        }
        EditorUtility.CopySerialized(arr, existing);   // keep the GUID: the table and materials keep their reference
        existing.name = Path.GetFileNameWithoutExtension(path);
        UnityEngine.Object.DestroyImmediate(arr);
        EditorUtility.SetDirty(existing);
        return existing;
    }
}
