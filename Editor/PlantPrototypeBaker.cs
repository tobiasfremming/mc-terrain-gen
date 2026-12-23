using System.IO;
using LSystems;
using UnityEditor;
using UnityEngine;

// Runs the grammar N times, sweeps each result into meshes at every LOD, and
// writes the lot as one asset.
//
// Everything lives as SUB-ASSETS of the set: a species is one file on disk
// rather than 48 loose meshes, and deleting the set cannot orphan them.
//
// The meshes PlantMeshBuilder hands back are marked DontSaveInEditor, because
// its usual caller is a live preview that must never bloat a scene. A baked
// mesh is the exact opposite -- it exists to be saved -- so the flag is cleared
// here. Missing that produces an asset file containing nothing, silently.
public static class PlantPrototypeBaker
{
    // Rough ceiling for something you intend to scatter thousands of. Not
    // enforced -- a hero tree can exceed it deliberately -- but it must be said
    // out loud, because nothing else in the pipeline notices.
    public const int kTriangleBudget = 20000;

    // Impostor atlas defaults. 12 frames is where two-frame blending stops
    // ghosting on a tree; 128 px per frame is 4x what a 10 m tree needs at
    // the distance it switches to the card.
    public const int kImpostorFrames = 12;
    public const int kImpostorFrameSize = 128;

    public static PlantPrototypeSet Bake(PlantProfile profile, int variantCount, int lodCount, string assetPath,
                                         bool impostors = true)
    {
        if (profile == null || profile.grammar == null || !profile.grammar.IsValid) return null;
        variantCount = Mathf.Clamp(variantCount, 1, 64);
        lodCount = Mathf.Clamp(lodCount, 1, 3);

        LSystemGrammar g = profile.grammar.Grammar;
        if (g == null) return null;

        PlantPrototypeSet set = AssetDatabase.LoadAssetAtPath<PlantPrototypeSet>(assetPath);
        bool fresh = set == null;
        if (fresh) set = ScriptableObject.CreateInstance<PlantPrototypeSet>();
        else foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            if (sub != set && sub != null) Object.DestroyImmediate(sub, true); // drop the previous bake's meshes

        set.source = profile;
        set.variants = new PlantVariant[variantCount];
        set.lodTriangles = new int[lodCount];

        var rewriter = new LSystemRewriter { MaxModules = Mathf.Max(1000, profile.maxModules) };
        LSkeleton skel = null;
        int iters = profile.iterations >= 0 ? profile.iterations : profile.grammar.EffectiveIterations;
        float maxHeight = 0f;

        try
        {
            for (int v = 0; v < variantCount; v++)
            {
                EditorUtility.DisplayProgressBar("Baking " + profile.name,
                    "variant " + (v + 1) + " / " + variantCount, v / (float)variantCount);

                // One derivation per variant, reused across LODs -- the LODs
                // must be the SAME plant with less detail, not different plants.
                uint seed = profile.seed + (uint)v * 7919u;
                LModuleString word = rewriter.Rewrite(g, iters, seed);
                skel = TurtleInterpreter.Build(word, profile.turtle, skel);

                var variant = new PlantVariant { seed = seed, lods = new Mesh[lodCount] };
                for (int l = 0; l < lodCount; l++)
                {
                    PlantMeshLod lod = l == 0 ? PlantMeshLod.Lod0 : (l == 1 ? PlantMeshLod.Lod1 : PlantMeshLod.Lod2);
                    Mesh m = PlantMeshBuilder.Build(skel, profile, lod);   // fresh mesh, never the reuse buffer
                    m.hideFlags = HideFlags.None;                          // baked meshes are saved, unlike previews
                    m.name = profile.name + "_v" + v + "_LOD" + l;
                    m.Optimize();                                          // reorder for the vertex cache
                    variant.lods[l] = m;
                    set.lodTriangles[l] += (int)((m.GetIndexCount(0) + m.GetIndexCount(1)) / 3);
                }
                variant.bounds = variant.lods[0].bounds;
                maxHeight = Mathf.Max(maxHeight, variant.bounds.max.y);
                set.variants[v] = variant;
            }
        }
        finally { EditorUtility.ClearProgressBar(); }

        set.maxHeight = maxHeight;
        set.bakedAt = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        set.lod0TrianglesPerVariant = set.lodTriangles.Length > 0 ? set.lodTriangles[0] / Mathf.Max(1, variantCount) : 0;

        Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
        if (fresh) AssetDatabase.CreateAsset(set, assetPath);

        set.barkMaterial = EnsureMaterial(set, set.barkMaterial, "Bark", profile.stemColor);
        set.leafMaterial = EnsureMaterial(set, set.leafMaterial, "Leaf", LeafColor(profile));

        foreach (var variant in set.variants)
            foreach (var m in variant.lods)
                AssetDatabase.AddObjectToAsset(m, set);

        if (impostors) BakeImpostors(set, profile, assetPath);
        else
        {
            set.impostorAtlas = null;
            set.impostorMaterial = null;
            set.impostorFrames = 0;
        }

        EditorUtility.SetDirty(set);
        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(assetPath);

        // Size is not a detail here. This project serializes assets as TEXT
        // (EditorSettings m_SerializationMode: 2), so a mesh is written as
        // YAML and a heavy prototype set runs to hundreds of megabytes -- which
        // then goes into git. Baking the fractal test grammars produced a
        // 241 MB asset before this check existed.
        var info = new FileInfo(assetPath);
        set.assetBytes = info.Exists ? info.Length : 0;
        EditorUtility.SetDirty(set);

        if (set.lod0TrianglesPerVariant > kTriangleBudget)
            Debug.LogWarning("[PlantPrototypeBaker] '" + profile.name + "' bakes to "
                + set.lod0TrianglesPerVariant.ToString("N0") + " triangles per variant at LOD0 ("
                + (set.assetBytes / 1048576f).ToString("F0") + " MB on disk). World vegetation wants roughly "
                + kTriangleBudget.ToString("N0") + " or fewer -- lower the grammar's iterations, or treat this as a "
                + "hero asset rather than something to scatter.", set);
        return set;
    }

    // ---- impostors -----------------------------------------------------------
    //
    // Every variant's LOD0 mesh rendered from kImpostorFrames angles around
    // its up axis into one atlas: a row per variant, a column per frame. At
    // runtime a plant past impostorDistance is a single quad showing the
    // frame nearest the view angle (see PlantImpostor.shader), which is what
    // lets a species stay visible to the horizon for two triangles each.
    //
    // Rendered through a CommandBuffer rather than a temporary Camera: a
    // camera renders the open scene too, and hiding a planet from it is more
    // work than drawing two meshes by hand. The atlas is written as a PNG next
    // to the set rather than as a sub-asset, because this project serializes
    // assets as text and a 2048x1024 texture as YAML hex is 16 MB.
    //
    // atlasOnly re-renders the PNG in place and leaves the set alone: the
    // cards and the material depend only on the meshes' bounds, which a
    // shader change does not move, so there is no reason to rewrite a
    // multi-megabyte text asset (see RebakeImpostorAtlas).
    static void BakeImpostors(PlantPrototypeSet set, PlantProfile profile, string assetPath, bool atlasOnly = false)
    {
        Shader bakeShader = Shader.Find("Hidden/MarchingCubes/Plant Impostor Bake");
        Shader cardShader = Shader.Find("MarchingCubes/Plant Impostor");
        if (bakeShader == null || cardShader == null)
        {
            Debug.LogWarning("[PlantPrototypeBaker] impostor shaders not found (Shaders/PlantImpostor*.shader) -- skipping impostors", set);
            return;
        }

        int frames = kImpostorFrames, fs = kImpostorFrameSize;
        int variants = set.variants.Length;
        int atlasW = frames * fs, atlasH = variants * fs;

        // The bake shader multiplies _Color by the mesh's vertex colour, which is
        // where per-part colour lives now; white lets it through untouched.
        Color bark = Color.white;
        Color leaf = Color.white;

        var bakeMat = new Material(bakeShader) { hideFlags = HideFlags.HideAndDontSave };
        var barkProps = new MaterialPropertyBlock(); barkProps.SetColor("_Color", bark);
        var leafProps = new MaterialPropertyBlock(); leafProps.SetColor("_Color", leaf);

        var rt = new RenderTexture(atlasW, atlasH, 24, RenderTextureFormat.ARGB32) { name = "ImpostorBake" };
        rt.Create();
        // the same frames at half size: how much of each texel carries snow. Linear, premultiplied by the cover.
        var snowRt = new RenderTexture(atlasW / 2, atlasH / 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "ImpostorBakeSnow", antiAliasing = 8 };
        snowRt.Create();
        var snowCmd = new UnityEngine.Rendering.CommandBuffer { name = "PlantImpostorSnow" };
        snowCmd.SetRenderTarget(snowRt); snowCmd.ClearRenderTarget(true, true, Color.clear);
        int snowPass = bakeMat.FindPass("Snow");
        var snowProps = new MaterialPropertyBlock();

        // Background: the leaf colour at alpha 0. Bilinear filtering and
        // mipmaps blend edge texels with their neighbours, and blending toward
        // black paints a dark halo round every card; toward the plant's own
        // colour it is invisible.
        var cmd = new UnityEngine.Rendering.CommandBuffer { name = "PlantImpostorBake" };
        cmd.SetRenderTarget(rt);
        Color bg = Color.white;
        foreach (var part in profile.parts)
            if (part != null && part.enabled && part.shape != PlantPartShape.None) { bg = part.color; break; }
        // The clear colour is written as given, not converted like a material
        // colour, and the target is sRGB in a Linear project: decode it here
        // the way PlantColor.hlsl decodes the vertex colours, or the halo is
        // brighter than the leaves it borders.
        if (QualitySettings.activeColorSpace == ColorSpace.Linear) bg = bg.linear;
        cmd.ClearRenderTarget(true, true, new Color(bg.r, bg.g, bg.b, 0f));

        var cards = new Mesh[variants];
        for (int v = 0; v < variants; v++)
        {
            PlantVariant variant = set.variants[v];
            Mesh mesh = variant.lods[0];
            Bounds b = variant.bounds;

            // The card is centred on the plant's axis (its root is the origin)
            // and spans its full height. Horizontal reach is the farthest
            // bounds corner from the axis, so no view angle clips a branch.
            float r = 0f;
            for (int c = 0; c < 4; c++)
            {
                float x = (c & 1) == 0 ? b.min.x : b.max.x;
                float z = (c & 2) == 0 ? b.min.z : b.max.z;
                r = Mathf.Max(r, Mathf.Sqrt(x * x + z * z));
            }
            float h = Mathf.Max(b.size.y, 1e-3f);
            r = Mathf.Max(r, 1e-3f) * 1.04f;
            float yMin = b.min.y - h * 0.02f, yMax = b.max.y + h * 0.02f;
            float yMid = 0.5f * (yMin + yMax);
            float halfH = 0.5f * (yMax - yMin);
            float dist = 2f * r + halfH + 1f;

            for (int i = 0; i < frames; i++)
            {
                // Same angle convention the shader decodes: frame i looks at
                // the plant from atan2(x, z) = 2*pi*i/N.
                float a = i * (2f * Mathf.PI / frames);
                Vector3 dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                Vector3 camPos = new Vector3(0f, yMid, 0f) + dir * dist;
                Quaternion camRot = Quaternion.LookRotation(-dir, Vector3.up);
                // Unity's view matrix: inverse camera transform with Z flipped.
                Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(camPos, camRot, Vector3.one).inverse;
                // Rendering into a texture through a raw command buffer on a
                // UV-starts-at-top API (D3D, Metal, Vulkan) lands each frame
                // upside down in the readback while the viewport rows stay in
                // order -- measured, not assumed: a tip-up triangle came back
                // tip-down in row 0. Flipping the projection's vertical axis
                // corrects the content without touching the rows.
                float flip = SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;
                Matrix4x4 proj = Matrix4x4.Ortho(-r, r, -halfH * flip, halfH * flip, 0.01f, 2f * dist + 1f);

                cmd.SetViewport(new Rect(i * fs, v * fs, fs, fs));
                cmd.SetViewProjectionMatrices(view, GL.GetGPUProjectionMatrix(proj, true));
                cmd.DrawMesh(mesh, Matrix4x4.identity, bakeMat, 0, 0, barkProps);
                if (mesh.subMeshCount > 1) cmd.DrawMesh(mesh, Matrix4x4.identity, bakeMat, 1, 0, leafProps);

                snowProps.SetVector("_ViewDir", dir);
                snowCmd.SetViewport(new Rect(i * fs / 2, v * fs / 2, fs / 2, fs / 2));
                snowCmd.SetViewProjectionMatrices(view, GL.GetGPUProjectionMatrix(proj, true));
                for (int sub = 0; sub < mesh.subMeshCount; sub++) snowCmd.DrawMesh(mesh, Matrix4x4.identity, bakeMat, sub, snowPass, snowProps);
            }

            cards[v] = BuildCard(r, yMin, yMax, frames, v, variants);
            cards[v].name = profile.name + "_v" + v + "_Impostor";
        }

        Graphics.ExecuteCommandBuffer(cmd);
        cmd.Release();
        Graphics.ExecuteCommandBuffer(snowCmd);
        snowCmd.Release();
        var snowFlat = RenderTexture.GetTemporary(atlasW / 2, atlasH / 2, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        Graphics.Blit(snowRt, snowFlat);     // resolves the samples

        Texture2D tex = new Texture2D(atlasW, atlasH, TextureFormat.RGBA32, false), snowTex = new Texture2D(atlasW / 2, atlasH / 2, TextureFormat.RGBA32, false, true);
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;
        tex.ReadPixels(new Rect(0, 0, atlasW, atlasH), 0, 0);
        RenderTexture.active = snowFlat;
        snowTex.ReadPixels(new Rect(0, 0, atlasW / 2, atlasH / 2), 0, 0);
        RenderTexture.active = prev;
        var whole = WithSnow(tex.GetPixels32(), snowTex.GetPixels32(), atlasW, atlasH);
        Object.DestroyImmediate(tex); Object.DestroyImmediate(snowTex);
        tex = new Texture2D(atlasW, atlasH * 3 / 2, TextureFormat.RGBA32, false);
        tex.SetPixels32(whole);
        RenderTexture.ReleaseTemporary(snowFlat);
        rt.Release(); snowRt.Release();
        Object.DestroyImmediate(rt); Object.DestroyImmediate(snowRt);
        Object.DestroyImmediate(bakeMat);

        string pngPath = Path.ChangeExtension(assetPath, null) + "_Impostor.png";
        File.WriteAllBytes(pngPath, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceSynchronousImport);

        if (AssetImporter.GetAtPath(pngPath) is TextureImporter ti)
        {
            ti.textureType = TextureImporterType.Default;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;      // it would paint over the snow part, whose alpha is 0; Spread does the same for the colour
            ti.sRGBTexture = true;
            ti.mipmapEnabled = true;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.filterMode = FilterMode.Trilinear;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.maxTextureSize = 4096;
            ti.SaveAndReimport();
        }
        Texture2D atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(pngPath);

        if (atlasOnly)
        {
            foreach (var c in cards) Object.DestroyImmediate(c);
            return;
        }

        Material card = set.impostorMaterial;
        if (card == null)
        {
            card = new Material(cardShader) { name = set.name + " Impostor" };
            AssetDatabase.AddObjectToAsset(card, set);
        }
        card.shader = cardShader;
        card.enableInstancing = true;
        card.SetTexture("_MainTex", atlas);
        card.SetFloat("_Frames", frames);
        // Cards read brighter than the meshes they replace: a mesh trunk is
        // mostly sky-lit, a card is lit as one up-facing surface. 0.3 matched
        // best against URP Lit at a low sun; raise it if cards go dark at noon.
        card.SetFloat("_Ambient", 0.3f);
        EditorUtility.SetDirty(card);

        for (int v = 0; v < variants; v++)
        {
            set.variants[v].impostor = cards[v];
            AssetDatabase.AddObjectToAsset(cards[v], set);
        }
        set.impostorAtlas = atlas;
        set.impostorMaterial = card;
        set.impostorFrames = frames;
    }

    // Colour below, snow above on the left (PlantImpostor.shader). Tools~/PlantSnow/atlas.py does the same without the Editor.
    static Color32[] WithSnow(Color32[] colour, Color32[] snow, int w, int h)
    {
        int w2 = w / 2, h2 = h / 2; double sum = 0, cover = 0;
        foreach (var c in snow) { sum += c.g; cover += c.a; }
        float mean = cover > 0 ? (float)(sum / cover) : 0f;
        byte Encode(float x) => (byte)Mathf.RoundToInt(255f * Mathf.LinearToGammaSpace(Mathf.Clamp01(x)));
        var has = new bool[snow.Length];
        for (int i = 0; i < snow.Length; i++) { has[i] = snow[i].a > 0; byte g = Encode(has[i] ? snow[i].g / (float)snow[i].a : mean); snow[i] = new Color32(g, g, g, 0); }
        Spread(snow, has, w2, h2, 3);
        var full = new bool[colour.Length];
        for (int i = 0; i < full.Length; i++) full[i] = colour[i].a > 0;
        Spread(colour, full, w, h, 3);
        var o = new Color32[w * (h + h2)]; colour.CopyTo(o, 0);
        byte rest = Encode(mean); for (int i = w * h; i < o.Length; i++) o[i] = new Color32(rest, rest, rest, 0);
        for (int y = 0; y < h2; y++) System.Array.Copy(snow, y * w2, o, (h + y) * w, w2);
        return o;
    }

    // Empty texels take the mean colour of their full neighbours, ring by ring, so the smaller mips do not mix in the background.
    static void Spread(Color32[] px, bool[] has, int w, int h, int rings)
    {
        for (int k = 0; k < rings; k++)
        {
            var before = (bool[])has.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, n = 0, r = 0, g = 0, b = 0;
                    if (before[i]) continue;
                    for (int v = Mathf.Max(0, y - 1); v <= Mathf.Min(h - 1, y + 1); v++)
                        for (int u = Mathf.Max(0, x - 1); u <= Mathf.Min(w - 1, x + 1); u++)
                        {
                            int j = v * w + u; if (!before[j]) continue;
                            n++; r += px[j].r; g += px[j].g; b += px[j].b;
                        }
                    if (n == 0) continue;
                    px[i] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), px[i].a); has[i] = true;
                }
        }
    }

    // Re-renders an existing set's impostor atlas from its baked LOD0 meshes,
    // without re-deriving the grammar or touching the .asset. For changes to
    // how the bake SHADES (PlantImpostorBake.shader / PlantColor.hlsl); a
    // change to the plant's shape needs a full Bake.
    public static bool RebakeImpostorAtlas(PlantPrototypeSet set)
    {
        if (set == null || set.source == null || !set.HasImpostor || set.variants == null || set.variants.Length == 0) return false;
        foreach (var v in set.variants) if (v == null || v.lods == null || v.lods.Length == 0 || v.lods[0] == null) return false;
        BakeImpostors(set, set.source, AssetDatabase.GetAssetPath(set), atlasOnly: true);
        return true;
    }

    [MenuItem("Marching Cubes/Rebake Plant Impostor Atlases")]
    static void RebakeAllImpostorAtlases()
    {
        int done = 0, skipped = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:PlantPrototypeSet"))
        {
            var set = AssetDatabase.LoadAssetAtPath<PlantPrototypeSet>(AssetDatabase.GUIDToAssetPath(guid));
            if (RebakeImpostorAtlas(set)) done++; else skipped++;
            EditorUtility.UnloadUnusedAssetsImmediate();   // a set's meshes run to tens of MB
        }
        Debug.Log("[PlantPrototypeBaker] re-rendered " + done + " impostor atlases, skipped " + skipped + " sets without impostors");
    }

    // The quad the impostor shader turns toward the camera. x is the card's
    // horizontal axis (the shader rotates it about the plant's Y), y is
    // height in the plant's own metres. uv.x covers one frame; the shader
    // adds the frame offset. uv.y is this variant's row.
    static Mesh BuildCard(float r, float yMin, float yMax, int frames, int row, int rows)
    {
        float u1 = 1f / frames;
        float v0 = row / (float)rows, v1 = (row + 1) / (float)rows;
        var m = new Mesh { name = "Impostor" };
        m.SetVertices(new[]
        {
            new Vector3(-r, yMin, 0f), new Vector3(r, yMin, 0f), new Vector3(r, yMax, 0f), new Vector3(-r, yMax, 0f),
        });
        m.SetUVs(0, new[] { new Vector2(0f, v0), new Vector2(u1, v0), new Vector2(u1, v1), new Vector2(0f, v1) });
        m.SetNormals(new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
        m.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
        // The card can face any way, so its bounds are the cylinder it sweeps.
        m.bounds = new Bounds(new Vector3(0f, 0.5f * (yMin + yMax), 0f), new Vector3(2f * r, yMax - yMin, 2f * r));
        return m;
    }

    static Color MaterialColor(Material m, Color fallback)
    {
        if (m == null) return fallback;
        if (m.HasProperty("_BaseColor")) return m.GetColor("_BaseColor");
        if (m.HasProperty("_Color")) return m.GetColor("_Color");
        return fallback;
    }

    // Placeholder materials so a freshly baked species renders immediately.
    // Step 5 replaces these with the real bark/leaf-atlas art; keeping them as
    // sub-assets means swapping them is a field change, not a rebake.
    static Material EnsureMaterial(PlantPrototypeSet set, Material existing, string name, Color color)
    {
        Material m = existing;
        // A reused material's colour, read before any shader switch below.
        bool hadOld = m != null && (m.HasProperty("_BaseColor") || m.HasProperty("_Color"));
        Color old = !hadOld ? Color.white : m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.GetColor("_Color");
        if (m == null)
        {
            Shader sh = Shader.Find("MarchingCubes/Plant");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            m = new Material(sh) { name = set.name + " " + name };
            AssetDatabase.AddObjectToAsset(m, set);
        }
        // Sets baked while MarchingCubes/Plant was missing kept the URP Lit fallback,
        // and a rebake reuses the material: move them onto the plant shader (it has
        // the GPU-driven procedural path; Lit does not).
        else if (!m.HasProperty(kFloraIndirect))
        {
            Shader plant = Shader.Find("MarchingCubes/Plant");
            if (plant != null) m.shader = plant;
        }
        // Without this Graphics.RenderMeshInstanced throws outright:
        // "Material needs to enable instancing". Every prototype material
        // exists to be instanced, so it is never not wanted.
        m.enableInstancing = true;
        // The plant shader reads colour from the vertices; its _BaseColor is a
        // tint, white unless set by hand. Fallback shaders get the flat colour.
        // Same rule as Upgrade Plant Materials: a reused material's colour that is
        // neither white nor this placeholder was set by hand and is kept (never
        // wiped by a rebake), and logged.
        bool handSet = hadOld && !ColorsClose(old, Color.white) && !ColorsClose(old, color);
        Color tint = handSet ? old : m.shader.name == "MarchingCubes/Plant" ? Color.white : color;
        if (handSet) Debug.Log($"[PlantPrototypeBaker] {m.name}: kept the hand-set colour {old} as the tint.", m);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
        if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
        EditorUtility.SetDirty(m);
        return m;
    }

    const string kFloraIndirect = "_FloraIndirect";   // the GPU-driven path's marker (FloraIndirect.hlsl)

    // The flat colour the baker gives a fallback-shader leaf material.
    static Color LeafColor(PlantProfile profile)
    {
        Color leaf = profile.stemColor;
        foreach (var p in profile.parts)
            if (p != null && p.enabled && p.shape != PlantPartShape.None) { leaf = p.color; break; }
        return leaf;
    }

    // One material the upgrade menu would change.
    struct UpgradeItem
    {
        public PlantPrototypeSet set;
        public Material material;
        public Shader target;
        public bool hasOld;          // the old material had a _BaseColor/_Color
        public Color oldColor;
        public bool keepAsTint;      // the old colour is not the baker's placeholder: carry it over as the plant shader's tint
        public string slot;
    }

    // Moves plant prototype set materials whose shader lacks the GPU-driven path
    // (no _FloraIndirect marker; e.g. URP Lit from an early bake) onto
    // MarchingCubes/Plant (bark, leaf) or MarchingCubes/Plant Impostor (cards),
    // without a rebake. Lists everything first and asks; one undo step reverts it.
    // Colour: the plant shader takes its albedo from the mesh's vertex colours and
    // reads _BaseColor as a tint. The baker gave fallback materials a flat
    // placeholder colour (the profile's stem / first part colour); that becomes
    // white. Any other colour was set by hand and is kept as the tint (logged).
    // A deliberate look change for the affected species.
    [MenuItem("Marching Cubes/Flora/Upgrade Plant Materials")]
    static void UpgradePlantMaterialsMenu() => UpgradePlantMaterials(true);

    // interactive = false (scripted / MCP use): no modal dialog; the same list is
    // logged before the change, with the same undo group and colour handling.
    public static void UpgradePlantMaterials(bool interactive)
    {
        Shader plant = Shader.Find("MarchingCubes/Plant"), card = Shader.Find("MarchingCubes/Plant Impostor");
        if (plant == null || card == null) { Debug.LogError("[PlantPrototypeBaker] MarchingCubes/Plant or Plant Impostor shader not found."); return; }

        var items = new System.Collections.Generic.List<UpgradeItem>();
        foreach (string guid in AssetDatabase.FindAssets("t:PlantPrototypeSet"))
        {
            var set = AssetDatabase.LoadAssetAtPath<PlantPrototypeSet>(AssetDatabase.GUIDToAssetPath(guid));
            if (set == null || set is RockPrototypeSet) continue;
            Color stem = set.source != null ? set.source.stemColor : Color.clear;
            Color leaf = set.source != null ? LeafColor(set.source) : Color.clear;
            Collect(items, set, set.barkMaterial, plant, "bark", set.source != null, stem);
            Collect(items, set, set.leafMaterial, plant, "leaf", set.source != null, leaf);
            Collect(items, set, set.impostorMaterial, card, "card", false, Color.clear);
        }
        if (items.Count == 0) { Debug.Log("[PlantPrototypeBaker] Upgrade Plant Materials: every plant material already has the GPU-driven path."); return; }

        var list = new System.Text.StringBuilder();
        foreach (UpgradeItem it in items)
        {
            list.Append(it.set.name).Append(" ").Append(it.slot).Append(": '").Append(it.material.name).Append("' ")
                .Append(it.material.shader != null ? it.material.shader.name : "(none)").Append(" -> ").Append(it.target.name);
            if (it.keepAsTint) list.Append(" (keeps its colour as a tint)");
            list.Append('\n');
        }
        if (!interactive)
            Debug.Log($"[PlantPrototypeBaker] Upgrade Plant Materials (non-interactive) will change {items.Count} material(s):\n{list}");
        else if (!EditorUtility.DisplayDialog("Upgrade Plant Materials",
                "These materials move onto the GPU-driven plant shaders. The species will look different: the plant shader colours from the mesh's vertex colours, like every other baked species. Undo reverts it.\n\n" + list,
                "Upgrade", "Cancel"))
            return;

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Upgrade Plant Materials");
        foreach (UpgradeItem it in items)
        {
            Material m = it.material;
            Undo.RecordObject(m, "Upgrade Plant Materials");
            m.shader = it.target;
            m.enableInstancing = true;
            if (m.HasProperty("_BaseColor"))
            {
                if (it.keepAsTint)
                {
                    m.SetColor("_BaseColor", it.oldColor);
                    Debug.Log($"[PlantPrototypeBaker] {it.set.name} {it.slot}: kept the hand-set colour {it.oldColor} as the plant shader's tint.", m);
                }
                else if (it.target == plant) m.SetColor("_BaseColor", Color.white);   // vertex colour carries the albedo
            }
            EditorUtility.SetDirty(m);
        }
        Undo.CollapseUndoOperations(group);
        AssetDatabase.SaveAssets();   // after the group: Undo still reverts it (and re-dirties the assets)
        Debug.Log($"[PlantPrototypeBaker] Upgraded {items.Count} material(s):\n{list}");
    }

    static void Collect(System.Collections.Generic.List<UpgradeItem> items, PlantPrototypeSet set, Material m, Shader target, string slot,
        bool knowsPlaceholder, Color placeholder)
    {
        if (m == null || m.HasProperty(kFloraIndirect)) return;
        var it = new UpgradeItem { set = set, material = m, target = target, slot = slot };
        if (m.HasProperty("_BaseColor")) { it.hasOld = true; it.oldColor = m.GetColor("_BaseColor"); }
        else if (m.HasProperty("_Color")) { it.hasOld = true; it.oldColor = m.GetColor("_Color"); }
        // A hand-set colour (not the baker's placeholder, and not white) survives as a tint.
        // Without the profile the placeholder is unknown: keep the colour, it is logged.
        if (it.hasOld && target.name == "MarchingCubes/Plant")
        {
            bool white = ColorsClose(it.oldColor, Color.white);
            bool placeholder2 = knowsPlaceholder && ColorsClose(it.oldColor, placeholder);
            it.keepAsTint = !white && !placeholder2;
        }
        items.Add(it);
    }

    static bool ColorsClose(Color a, Color b) =>
        Mathf.Abs(a.r - b.r) < 0.01f && Mathf.Abs(a.g - b.g) < 0.01f && Mathf.Abs(a.b - b.b) < 0.01f;
}

// The bake controls live on the profile, because that is the asset you are
// already looking at when you decide a plant is finished.
[CustomEditor(typeof(PlantProfile))]
public class PlantProfileEditor : Editor
{
    int _variants = 8;
    int _lods = 3;
    bool _impostors = true;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var profile = (PlantProfile)target;

        EditorGUILayout.Space(8);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.LabelField("Bake prototypes", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "Freezes this profile into meshes the world can instance. Runtime never derives the grammar again.",
                EditorStyles.wordWrappedMiniLabel);

            _variants = EditorGUILayout.IntSlider("Variants", _variants, 1, 32);
            _lods = EditorGUILayout.IntSlider("LOD levels", _lods, 1, 3);
            _impostors = EditorGUILayout.Toggle(new GUIContent("Bake impostors",
                "Also render every variant from " + PlantPrototypeBaker.kImpostorFrames + " angles into an atlas, so the "
                + "species can be drawn as a single card beyond PlantWorld's impostorDistance."), _impostors);

            string dir = Path.GetDirectoryName(AssetDatabase.GetAssetPath(profile)).Replace('\\', '/') + "/Prototypes";
            string path = dir + "/" + profile.name + "_Prototypes.asset";
            EditorGUILayout.LabelField("output", path, EditorStyles.miniLabel);

            bool ok = profile.grammar != null && profile.grammar.IsValid;
            using (new EditorGUI.DisabledScope(!ok))
                if (GUILayout.Button(ok ? "Bake " + _variants + " variants x " + _lods + " LODs" : "Grammar does not parse"))
                {
                    var set = PlantPrototypeBaker.Bake(profile, _variants, _lods, path, _impostors);
                    if (set != null) { Selection.activeObject = set; EditorGUIUtility.PingObject(set); }
                }

            var existing = AssetDatabase.LoadAssetAtPath<PlantPrototypeSet>(path);
            if (existing != null)
            {
                var sb = new System.Text.StringBuilder("Baked " + existing.bakedAt + " — "
                    + existing.variants.Length + " variants, height " + existing.maxHeight.ToString("F1") + " m\ntriangles: ");
                for (int i = 0; i < existing.lodTriangles.Length; i++)
                    sb.Append("LOD" + i + " " + existing.lodTriangles[i].ToString("N0") + "   ");
                sb.Append(existing.HasImpostor
                    ? "\nimpostors: " + existing.impostorFrames + " frames, " + (existing.impostorAtlas != null
                        ? existing.impostorAtlas.width + "x" + existing.impostorAtlas.height + " atlas" : "atlas MISSING -- rebake")
                    : "\nimpostors: none -- this species stops at cullDistance instead of switching to a card");
                EditorGUILayout.HelpBox(sb.ToString(), MessageType.Info);
            }
        }
    }
}
