using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// What a bottle looks like: the whole one, glass with liquid in it, and the cloth (the item's own mesh); and the look of its shards. All bottles share them. Main thread.
public static class BottleMeshes
{
    static Mesh s_cloth, s_rag, s_glass, s_shell, s_hull; static Material s_look; static MaterialPropertyBlock s_block;

    static Mesh Turned(string name, IList<Vector2> p, int sides, Color c)
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var k = new List<Color>(); var t = new List<int>();
        for (int i = 0; i < p.Count; i++)
        {
            Vector2 d = p[Mathf.Min(i + 1, p.Count - 1)] - p[Mathf.Max(i - 1, 0)]; var o = new Vector2(d.y, -d.x).normalized; if (p[i].x < 1e-5f) o = new Vector2(0f, i == 0 ? -1f : 1f);
            for (int s = 0; s <= sides; s++) { float a = s * 2f * Mathf.PI / sides; Vector3 r = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)); v.Add(r * p[i].x + Vector3.up * p[i].y); n.Add(r * o.x + Vector3.up * o.y); k.Add(c); }
        }
        for (int i = 0; i + 1 < p.Count; i++) for (int s = 0; s < sides; s++) { int a = i * (sides + 1) + s, b = a + sides + 1; t.Add(a); t.Add(b); t.Add(a + 1); t.Add(a + 1); t.Add(b); t.Add(b + 1); }
        var m = new Mesh { name = name }; m.SetVertices(v); m.SetNormals(n); m.SetColors(k); m.SetTriangles(t, 0); var rest = new List<Vector4>(); foreach (var q in v) rest.Add(q); m.SetUVs(0, rest); m.RecalculateBounds(); return m;      // BreakGlass: xyz where it was whole, w 0 (no broken edge)
    }
    public static Mesh Glass => s_glass != null ? s_glass : s_glass = Turned("Bottle glass", Bottle.Profile, 24, Color.white);
    // A twisted rag: from the liquid up through the neck, over the lip.
    public static Mesh Cloth => s_cloth != null ? s_cloth : s_cloth = Twisted("Bottle cloth", 0.02f, 13);              // what is left of it in a broken neck
    public static Mesh Rag => s_rag != null ? s_rag : s_rag = Twisted("Bottle rag", -0.078f, 22);                      // whole: it hangs down into the liquid
    static Mesh Twisted(string name, float from, int rows)
    {
        var v = new List<Vector3>(); var c = new List<Color>(); var t = new List<int>(); const int kS = 11;
        for (int i = 0; i < rows; i++)
        {
            float y = Mathf.Lerp(from, 0.178f, i / (rows - 1f)), f = (y - 0.02f) / 0.158f, over = Mathf.Clamp01((y - 0.128f) / 0.05f), deep = Mathf.Clamp01((0.055f - y) / 0.05f), low = Mathf.Clamp01(-f / 0.62f), r = Mathf.Lerp(0.0095f, 0.0215f, over) * (over > 0.9f ? 0.65f : 1f);
            Vector3 mid = new Vector3(0.016f * over * over, y, 0.004f * Mathf.Sin(9f * f)); if (rows > 13) { r *= 1f - 0.12f * (1f - over) + 0.25f * deep * (1f - low); mid += new Vector3(0.009f * low * low, 0f, 0.006f * low); }
            for (int s = 0; s <= kS; s++) { float a = 2f * Mathf.PI * s / kS, fold = 1f + (0.16f + 0.22f * over) * Mathf.Sin(3f * a + 7f * f) + 0.10f * Mathf.Sin(5f * a - 4f * f); v.Add(mid + new Vector3(Mathf.Cos(a), 0.25f * over * Mathf.Sin(2f * a + 1f), Mathf.Sin(a)) * (r * fold)); float k = 0.75f + 0.25f * fold; c.Add(new Color(0.42f * k, 0.36f * k, 0.27f * k, 1f)); }
        }
        for (int i = 0; i + 1 < rows; i++) for (int s = 0; s < kS; s++) { int a = i * (kS + 1) + s, b = a + kS + 1; t.Add(a); t.Add(b); t.Add(a + 1); t.Add(a + 1); t.Add(b); t.Add(b + 1); }
        int top = v.Count, last = (rows - 1) * (kS + 1); v.Add(new Vector3(0.017f, 0.183f, 0f)); c.Add(new Color(0.42f, 0.36f, 0.27f, 1f)); for (int s = 0; s < kS; s++) { t.Add(last + s); t.Add(top); t.Add(last + s + 1); }
        if (rows > 13) { Vector3 m = Vector3.zero; for (int s = 0; s < kS; s++) m += v[s] / kS; int end = v.Count; v.Add(m + Vector3.down * 0.004f); c.Add(new Color(0.34f, 0.29f, 0.22f, 1f)); for (int s = 0; s < kS; s++) { t.Add(s); t.Add(s + 1); t.Add(end); } }
        var o = new Mesh { name = name }; o.SetVertices(v); o.SetColors(c); o.SetTriangles(t, 0); o.RecalculateNormals(); o.RecalculateBounds(); return o;
    }
    // It stands on its bottom and rolls on its side.
    public static Mesh Hull => s_hull != null ? s_hull : s_hull = Turned("Bottle hull", new[] { new Vector2(0f, -0.130f), new Vector2(0.034f, -0.130f), new Vector2(0.037f, -0.121f), new Vector2(0.037f, 0.020f), new Vector2(0.016f, 0.072f), new Vector2(0.016f, 0.130f), new Vector2(0f, 0.130f) }, 14, Color.white);
    // The glass that breaks (BREAK), so that whole and broken look alike; without it plain see-through glass.
    public static Material Look
    {
        get
        {
            if (s_look != null) return s_look; var s = Shader.Find("MarchingCubes/BreakGlass"); if (s != null) { s_look = new Material(s) { name = "Bottle" }; s_look.SetColor("_Tint", Bottle.Glass); return s_look; }
            s_look = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Bottle", renderQueue = 3000 }; s_look.SetColor("_BaseColor", new Color(0.30f, 0.32f, 0.16f, 0.35f)); s_look.SetFloat("_Smoothness", 0.95f); s_look.SetFloat("_Surface", 1f); s_look.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); s_look.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); s_look.SetFloat("_ZWrite", 0f);
            s_look.SetOverrideTag("RenderType", "Transparent"); s_look.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); return s_look;
        }
    }
    // ---- the whole bottle (Shaders/Items/Bottle.shader) ------------------------------------------------------------------------------
    // One shell; its shader follows each ray through glass, liquid and glass by sums on Bottle.Profile and Bottle.Inside, so nothing inside has to be sorted. Two draws: what the bottle lets through
    // (multiplied) and what it sends out (added). The second is told to be 2 mm nearer to the eye, so that it always comes right after the first.
    static readonly Material[] s_whole = new Material[4]; static bool s_asked; static int s_frame = -1; static Vector3 s_eye; static bool s_seen;
    static readonly int kPlane = Shader.PropertyToID("_Plane"), kShake = Shader.PropertyToID("_Shake"), kShow = Shader.PropertyToID("_Show");
    // Outline points with their outward direction, as the shader takes them: x radius, y height, zw outward.
    public static void Outline(Vector2[] p, Vector4[] to, int from)
    {
        for (int i = 0; i < p.Length; i++) { Vector2 a = p[Mathf.Max(i - 1, 0)], b = p[Mathf.Min(i + 1, p.Length - 1)], d = (b - p[i]).normalized + (p[i] - a).normalized; var o = new Vector2(d.y, -d.x).normalized; if (p[i].x < 1e-5f) o = new Vector2(0f, i == 0 ? -1f : 1f); to[from + i] = new Vector4(p[i].x, p[i].y, o.x, o.y); }
    }
    static bool Ready()
    {
        if (s_whole[0] != null) return true; if (s_asked) return false; var m = Resources.Load<Material>("Items/Bottle"); var s = m != null ? m.shader : Shader.Find("MarchingCubes/Bottle"); if (s == null || !s.isSupported) { s_asked = true; return false; }
        var lines = new Vector4[32]; Outline(Bottle.Profile, lines, 0); lines[Bottle.Profile.Length] = new Vector4(0f, Bottle.Profile[Bottle.Profile.Length - 1].y, 0f, 1f); Outline(Bottle.Inside, lines, 16); lines[16 + Bottle.Inside.Length] = new Vector4(0f, Bottle.Inside[Bottle.Inside.Length - 1].y, 0f, 1f);
        var urp = GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset; var has = new Vector4(urp != null && urp.supportsCameraOpaqueTexture ? 1f : 0f, urp != null && urp.supportsCameraDepthTexture ? 1f : 0f, 0f, 0f);
        for (int i = 0; i < 4; i++)
        {
            bool shine = (i & 1) == 1, early = i > 1; var w = s_whole[i] = m != null ? new Material(m) : new Material(s); w.name = "Bottle " + i; w.hideFlags = HideFlags.DontSave; w.SetVectorArray("_Lathe", lines); w.SetVector("_Counts", new Vector4(Bottle.Profile.Length + 1, Bottle.Inside.Length + 1, 0f, 0f)); w.SetColor("_Tint", Bottle.Glass); w.SetVector("_Has", early ? new Vector4(0f, has.y, 0f, 0f) : has);
            w.SetFloat("_Shine", shine ? 1f : 0f); w.SetFloat("_Src", (float)(shine ? BlendMode.One : BlendMode.Zero)); w.SetFloat("_Dst", (float)(shine ? BlendMode.One : BlendMode.SrcColor)); w.SetShaderPassEnabled("UniversalForward", !early); w.SetShaderPassEnabled("BottleLayer", early);
        }
        return true;
    }
    static Mesh Shell => s_shell != null ? s_shell : s_shell = Turned("Bottle shell", Swollen(), 24, Color.white);
    // A little outside the true round, whose edge the shader finds itself.
    static Vector2[] Swollen() { var p = new Vector2[Bottle.Profile.Length + 1]; for (int i = 0; i < p.Length; i++) { var q = i < Bottle.Profile.Length ? Bottle.Profile[i] : new Vector2(0f, Bottle.Profile[i - 1].y); p[i] = new Vector2(q.x > 0f ? q.x / Mathf.Cos(Mathf.PI / 24f) + 0.0004f : 0f, q.y + (i < 2 ? -0.0003f : i > p.Length - 3 ? 0.0003f : 0f)); } return p; }
    // Draws both ways of a bottle once where nobody sees them (show 0), so that its shader is ready before the first one is looked at.
    public static void Warm(Transform eye)
    {
        if (!Ready()) return; BottleLayer.Show(); s_block ??= new MaterialPropertyBlock(); s_block.SetVector(kPlane, new Vector4(0f, 1f, 0f, 0f)); s_block.SetVector(kShake, Vector4.zero); s_block.SetVector(kShow, Vector4.zero); Vector3 at = eye.position + eye.forward;
        for (int k = 0; k < 4; k++) Graphics.RenderMesh(new RenderParams(s_whole[k]) { matProps = s_block, worldBounds = new Bounds(at, Vector3.one * 0.3f), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, Shell, 0, Matrix4x4.TRS(at, Quaternion.identity, Vector3.one));
    }
    // All but the cloth, which is the item's own mesh. show: 1, less for a ghost, whose liquid lies still. Call it once a frame for each bottle.
    public static void Draw(Item it, Vector3 at, Quaternion q, float show, bool fuel = true)
    {
        var l = it.liquid; if (!Ready()) { Graphics.RenderMesh(new RenderParams(Look) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, Glass, 0, Matrix4x4.TRS(at, q, Vector3.one)); return; }
        if (s_frame != Time.frameCount) { s_frame = Time.frameCount; var cam = Camera.main; s_seen = cam != null; if (s_seen) s_eye = cam.transform.position; }
        bool still = show < 1f; Vector4 plane = l.Plane(q, still, PlanetGravity.UpAt(at)); if (!fuel) plane.w = -1f; float before = s_seen ? BottleLayer.FlameBefore(s_eye, at) : 0f; bool early = before >= 1f; if (early) BottleLayer.Show();
        s_block ??= new MaterialPropertyBlock(); s_block.SetVector(kPlane, plane); s_block.SetVector(kShake, still ? Vector4.zero : new Vector4(l.Foam, l.Ripple, l.Age % 600f, it.seed % 97u)); s_block.SetVector(kShow, new Vector4(show, 1f - before, 0f, 0f));
        Vector3 to = s_seen ? (s_eye - at).normalized : Vector3.zero; var m = Matrix4x4.TRS(at, q, Vector3.one); int k = early ? 2 : 0; var box = new Bounds(at, Vector3.one * (Bottle.Height + 0.02f));
        Graphics.RenderMesh(new RenderParams(s_whole[k]) { matProps = s_block, worldBounds = box, shadowCastingMode = still ? ShadowCastingMode.Off : ShadowCastingMode.On, receiveShadows = true }, Shell, 0, m);
        box.center = at + 0.002f * to; Graphics.RenderMesh(new RenderParams(s_whole[k + 1]) { matProps = s_block, worldBounds = box, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, Shell, 0, m);
    }
}
