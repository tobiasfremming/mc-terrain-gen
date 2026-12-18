using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// The rock look scene's driver (Scenes/RockLab.unity, built by RockLabSceneBuilder). The world is a 4 x 2 grid
// of 400 m biome tiles (RockLabSetup): Desert, Desert Mountain, Canyon, Mountain, Dolomite, Grove, Frost, and a
// second Desert tile holding the gallery. The tiles' rocks are ordinary plant-scatter species on the lab's biome
// copies (Config/RockLab/<Name>Biome.asset), so they are exactly what the real world will show.
//
// Keys:
//   F1..F7  teleport to the centre of tile 1..7       F8  the gallery
//   [ / ]   previous / next size class in the gallery  R   re-roll the gallery (a lab-only seed offset; the
//                                                          world's own rocks never change)
//
// Gallery: every style (rows, labelled, 3 m apart for pebbles and stones, wider for the big classes) x the shown
// size class x 3 variants at the low, middle and high end of the class's size range, each grounded with
// TerrainQuery.TryFindGround and drawn with Graphics.RenderMeshInstanced and Rock.mat. With seed offset 0 the
// gallery shows variants 0..2 of each Config/Rocks/Sets set, i.e. the same meshes the world scatters.
public class RockLab : MonoBehaviour
{
    public Material rockMaterial;
    [Tooltip("Style-major: sets[s * 4 + class] is style RockStylePresets.Names[s] at that size class. A missing set falls back to a style asset in `styles` with a hashed seed.")]
    public RockPrototypeSet[] sets = new RockPrototypeSet[0];
    [Tooltip("RockStylePresets.Names order; used when a set is missing.")]
    public RockStyle[] styles = new RockStyle[0];

    [Header("Gallery")]
    public RockSizeClass galleryClass = RockSizeClass.Boulder;
    [Tooltip("Lab-only offset on the gallery's mesh seeds (R bumps it). 0 = the world's own variants.")]
    public int seedOffset = 0;
    public bool showRowLabels = true;

    [Header("Keys")]
    public KeyCode galleryKey = KeyCode.F8;
    public KeyCode prevClassKey = KeyCode.LeftBracket;
    public KeyCode nextClassKey = KeyCode.RightBracket;
    public KeyCode rerollKey = KeyCode.R;

    public const int GalleryVariants = 3;
    public const float GalleryRowSpacing = 3f;
    public const float GallerySink = 0.05f;   // as RockPrototypeSet.ConfigureSpecies: base sunk 5 % of the size
    static readonly float[] kVariantSizeT = { 0.15f, 0.5f, 0.9f };

    public struct GalleryItem
    {
        public int style, variant;
        public RockSizeClass sizeClass;
        public Vector3 position;     // the rock's pivot (base), sunk GallerySink * scale under the ground
        public Vector3 ground;       // the ground point under it
        public Quaternion rotation;
        public float scale;
        public bool grounded;
    }

    DensityField _field;
    readonly List<GalleryItem> _items = new List<GalleryItem>();
    readonly List<Mesh> _meshes = new List<Mesh>();   // parallel to _items
    readonly Matrix4x4[] _one = new Matrix4x4[1];
    bool _dirty = true;
    int _builtOffset = int.MinValue;
    RockSizeClass _builtClass;
    bool _warnedInstancing;

    IEnumerator Start()
    {
        for (int i = 0; i < 30 && FieldNow() == null; i++) yield return null;
        _field = FieldNow();
        if (_field == null) { Debug.LogWarning("[RockLab] No density field (MCChunkManager) in the scene."); yield break; }
        Debug.Log("[RockLab] F1-F7 biome tiles, F8 gallery, [ ] gallery size class, R re-roll the gallery.");
        _dirty = true;
    }

    void OnDestroy() => ClearMeshes();

    void Update()
    {
        if (_field == null) return;
        FreeRerollKey();
        for (int k = 0; k < 7; k++)
            if (Input.GetKeyDown(KeyCode.F1 + k)) GoToTile(k);
        if (Input.GetKeyDown(galleryKey)) GoToGallery();
        if (Input.GetKeyDown(prevClassKey)) { galleryClass = (RockSizeClass)(((int)galleryClass + 3) % 4); _dirty = true; }
        if (Input.GetKeyDown(nextClassKey)) { galleryClass = (RockSizeClass)(((int)galleryClass + 1) % 4); _dirty = true; }
        if (Input.GetKeyDown(rerollKey)) { seedOffset++; _dirty = true; }

        if (_dirty || _builtOffset != seedOffset || _builtClass != galleryClass) RebuildGallery();
        DrawGallery();
    }

    // PlayerBootstrap gives the player a TerrainDigger that digs on R; in this lab R re-rolls the gallery, so the
    // digger moves to T (only when it is still on the re-roll key).
    bool _keyFreed;
    void FreeRerollKey()
    {
        if (_keyFreed) return;
        var digger = FindFirstObjectByType<TerrainDigger>();
        if (digger == null) return;
        _keyFreed = true;
        if (digger.digKey != rerollKey) return;
        digger.digKey = KeyCode.T;
        Debug.Log("[RockLab] " + rerollKey + " re-rolls the gallery here; digging moved to T.");
    }

    // ---- gallery ---------------------------------------------------------------------------------------

    void RebuildGallery()
    {
        _dirty = false;
        _builtOffset = seedOffset;
        _builtClass = galleryClass;
        ClearMeshes();
        Vector2 c = RockLabSetup.TileCentre(RockLabSetup.GalleryTile);
        GalleryLayout(_field, c, galleryClass, RockStylePresets.Names.Length, _items);
        foreach (var it in _items)
        {
            RockStyle style = StyleOf(it.style, it.sizeClass, out uint baseSeed);
            Mesh m = null;
            if (style != null && it.grounded)
            {
                m = RockMeshBuilder.BuildMesh(style, GallerySeed(baseSeed, it.variant, seedOffset), 0, it.sizeClass);
                m.hideFlags = HideFlags.DontSave;
            }
            _meshes.Add(m);
        }
    }

    void DrawGallery()
    {
        if (rockMaterial == null) return;
        if (!rockMaterial.enableInstancing)
        {
            if (!_warnedInstancing) Debug.LogWarning("[RockLab] Rock.mat has GPU instancing off; the gallery is not drawn.");
            _warnedInstancing = true;
            return;
        }
        for (int i = 0; i < _items.Count && i < _meshes.Count; i++)
        {
            Mesh m = _meshes[i];
            if (m == null) continue;
            var it = _items[i];
            _one[0] = Matrix4x4.TRS(it.position, it.rotation, Vector3.one * it.scale);
            var rp = new RenderParams(rockMaterial)
            {
                worldBounds = new Bounds(it.position, Vector3.one * (4f * it.scale + 1f)),
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On,
                receiveShadows = true,
            };
            Graphics.RenderMeshInstanced(rp, m, 0, _one);
        }
    }

    void ClearMeshes()
    {
        foreach (var m in _meshes) if (m != null) Destroy(m);
        _meshes.Clear();
    }

    RockStyle StyleOf(int s, RockSizeClass c, out uint baseSeed)
    {
        int idx = s * 4 + (int)c;
        RockPrototypeSet set = sets != null && idx < sets.Length ? sets[idx] : null;
        if (set != null && set.style != null) { baseSeed = set.seed; return set.style; }
        baseSeed = FallbackSeed(s, c);
        return styles != null && s < styles.Length ? styles[s] : null;
    }

    static uint FallbackSeed(int style, RockSizeClass c) => unchecked((uint)(style * 0x2545F491) ^ (uint)((int)c * 7919 + 1));

    // Offset 0 gives exactly variant `v` of a set with seed `baseSeed`.
    public static uint GallerySeed(uint baseSeed, int variant, int offset) =>
        RockPrototypeSet.VariantSeed(unchecked(baseSeed + (uint)offset * 0x9E3779B1u), variant);

    // Row spacing: 3 m, widened for classes whose rocks are bigger than that (unit mesh radius 1 x scale).
    public static float RowSpacing(RockSizeClass c) => Mathf.Max(GalleryRowSpacing, 2.5f * RockSizeClassInfo.ScaleRange(c).y);

    // The gallery for one size class: `styleCount` rows along +z (row s = style s), GalleryVariants rocks per
    // row along +x, centred on `centre`. Pure: field in, items out (the tests call it).
    public static List<GalleryItem> GalleryLayout(DensityField field, Vector2 centre, RockSizeClass c, int styleCount,
                                                  List<GalleryItem> into = null)
    {
        into = into ?? new List<GalleryItem>();
        into.Clear();
        float spacing = RowSpacing(c);
        Vector2 size = RockSizeClassInfo.ScaleRange(c);   // scale = radius = half the (diameter) size
        for (int s = 0; s < styleCount; s++)
        {
            float z = centre.y + (s - 0.5f * (styleCount - 1)) * spacing;
            for (int v = 0; v < GalleryVariants; v++)
            {
                float x = centre.x + (v - 0.5f * (GalleryVariants - 1)) * spacing;
                float scale = Mathf.Lerp(size.x, size.y, kVariantSizeT[v % kVariantSizeT.Length]);
                var it = new GalleryItem
                {
                    style = s, variant = v, sizeClass = c, scale = scale,
                    rotation = Quaternion.Euler(0f, (s * 97 + v * 41 + (int)c * 13) % 360, 0f),
                };
                it.grounded = GroundAt(field, x, z, out Vector3 g);
                it.ground = it.grounded ? g : new Vector3(x, 0f, z);
                it.position = it.ground - Vector3.up * (GallerySink * scale);
                into.Add(it);
            }
        }
        return into;
    }

    // Topmost ground at (x, z): scans down through the field's height bounds (or -100..300 m without bounds).
    public static bool GroundAt(DensityField field, float x, float z, out Vector3 ground)
    {
        ground = default;
        if (field == null) return false;
        float lo = -100f, hi = 300f;
        if (field.TryGetHeightBounds(out float minH, out float maxH))
        {
            lo = Mathf.Max(minH - 2f, -600f);
            hi = Mathf.Min(maxH + 2f, 600f);
        }
        return TerrainQuery.TryFindGround(field, new Vector3(x, hi, z), Vector3.up, 0f, hi - lo, out ground, out _);
    }

    // ---- moving the player -----------------------------------------------------------------------------

    void GoToTile(int k)
    {
        Vector2 c = RockLabSetup.TileCentre(k);
        Teleport(new Vector3(c.x, 0f, c.y), Vector3.forward);
    }

    void GoToGallery()
    {
        Vector2 c = RockLabSetup.TileCentre(RockLabSetup.GalleryTile);
        float spacing = RowSpacing(galleryClass);
        float back = (0.5f * RockStylePresets.Names.Length + 1.5f) * spacing;
        Teleport(new Vector3(c.x, 0f, c.y - back), Vector3.forward);
    }

    void Teleport(Vector3 spotXZ, Vector3 facing)
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null || _field == null) return;
        float y = GroundAt(_field, spotXZ.x, spotXZ.z, out Vector3 g) ? g.y : 100f;
        var t = ctrl.transform;
        var cc = t.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;   // a CharacterController ignores direct transform writes while enabled
        t.SetPositionAndRotation(new Vector3(spotXZ.x, y + 2f, spotXZ.z), Quaternion.LookRotation(facing, Vector3.up));
        var aligner = t.GetComponent<GravityAligner>();
        if (aligner != null) aligner.ResetOrientation();
        if (cc != null) cc.enabled = true;
    }

    // ---- labels ----------------------------------------------------------------------------------------

    GUIStyle _box, _row;
    SimplePlayerController _ctrl;

    void OnGUI()
    {
        _box ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, richText = true };
        _row ??= new GUIStyle(GUI.skin.label) { fontSize = 13, normal = { textColor = Color.white } };

        if (_ctrl == null) _ctrl = FindFirstObjectByType<SimplePlayerController>();
        var ctrl = _ctrl;
        Vector3 p = ctrl != null ? ctrl.transform.position : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);
        int tile = RockLabSetup.TileAt(p.x, p.z);
        string text = "<b>RockLab</b>  tile: " + RockLabSetup.TileName(tile);
        if (tile == RockLabSetup.GalleryTile)
        {
            string row = NearestRowName(p.z);
            text += "\nGallery: " + galleryClass + "  row: " + row + "  seed offset " + seedOffset;
        }
        text += "\nF1-F7 tiles   F8 gallery   [ ] class   R re-roll";
        GUI.Box(new Rect(10f, 10f, 430f, tile == RockLabSetup.GalleryTile ? 66f : 48f), text, _box);

        if (!showRowLabels || _items.Count == 0) return;
        var cam = Camera.main;
        if (cam == null) return;
        for (int i = 0; i < _items.Count; i += GalleryVariants)
        {
            var it = _items[i];
            Vector3 at = it.ground + Vector3.left * (0.7f * RowSpacing(it.sizeClass)) + Vector3.up * 0.3f;
            Vector3 sp = cam.WorldToScreenPoint(at);
            if (sp.z <= 0f || sp.z > 120f) continue;
            GUI.Label(new Rect(sp.x - 120f, Screen.height - sp.y - 10f, 120f, 20f), RockStylePresets.Names[it.style], _row);
        }
    }

    string NearestRowName(float z)
    {
        string best = "-";
        float bestD = float.MaxValue;
        for (int i = 0; i < _items.Count; i += GalleryVariants)
        {
            float d = Mathf.Abs(_items[i].ground.z - z);
            if (d < bestD) { bestD = d; best = RockStylePresets.Names[_items[i].style] + " (" + (_items[i].style + 1) + "/" + RockStylePresets.Names.Length + ")"; }
        }
        return best;
    }

    static DensityField FieldNow()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null ? m.PhysicsField : null;
    }
}
