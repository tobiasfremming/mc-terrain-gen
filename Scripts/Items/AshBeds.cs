using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// What a fire leaves on the ground: first scorched earth, then grey ash with crumbs of coal and a few embers in it. It lies where wood has burnt away (AshTile), on the shape of the ground (Shaders/Items/Ash.shader).
public sealed class AshBeds
{
    const int kMost = 12, kAll = AshTile.N * AshTile.N;
    sealed class Bed { public readonly AshTile t = new AshTile(); public readonly Vector3[] at = new Vector3[kAll]; public Mesh mesh; }
    readonly List<Bed> _beds = new List<Bed>(); Material _look; bool _own; float _wait; int _bed, _point;
    static readonly RaycastHit[] s_hits = new RaycastHit[8]; static readonly Vector3[] s_uv = new Vector3[kAll]; static int[] s_faces;

    // lost: kg of wood that burnt just now, at p, so hot; ash: the part of it that was char already. wind: m/s, carries some of the ash along.
    public void Add(Vector3 p, float lost, float ash, float heat, Vector3 wind)
    {
        if (lost <= 0f || !Ground(p + Vector3.up * 0.05f, 1.5f, out var g)) return; float high = p.y - g.y, v = Mathf.Min(new Vector2(wind.x, wind.z).magnitude, 8f); if (v > 0.1f) { p.x += wind.x * 0.02f; p.z += wind.z * 0.02f; ash *= 1f - 0.07f * v; } const float r = AshTile.Reach;
        int x0 = AshTile.Square(p.x - r), x1 = AshTile.Square(p.x + r), z0 = AshTile.Square(p.z - r), z1 = AshTile.Square(p.z + r); for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) At(x, z, g.y).t.Add(p.x, p.z, lost, high, ash, heat);
    }
    Bed At(int x, int z, float y)
    {
        foreach (var o in _beds) if (o.t.x == x && o.t.z == z && Mathf.Abs(o.t.y - y) < 1f) return o;
        if (_beds.Count == 0) { GroundMoved.Settled -= Moved; GroundMoved.Settled += Moved; } Bed b; if (_beds.Count >= kMost) { b = _beds[0]; _beds.RemoveAt(0); } else b = new Bed { mesh = new Mesh { name = "Ash" } };
        _beds.Add(b); b.t.Clear(x, z, y); for (int i = 0; i < kAll; i++) { b.at[i] = new Vector3(b.t.X(i) - x * AshTile.Size, 0f, b.t.Z(i) - z * AshTile.Size); Feel(b, i); }
        b.mesh.Clear(); b.mesh.vertices = b.at; b.mesh.triangles = s_faces ??= Faces(); return b;
    }
    // Lays point i on the ground. Where that has been dug away since, the ash is gone too.
    static void Feel(Bed b, int i)
    {
        var t = b.t; bool hit = Ground(new Vector3(t.X(i), t.y + 0.7f, t.Z(i)), 1.6f, out var g); float y = hit ? g.y - t.y : b.at[i].y, off = Mathf.Abs(y - b.at[i].y); if (hit && off < 0.004f) return;
        if (!hit || off > 0.03f) t.kg[i] = t.shown[i] = t.burnt[i] = t.black[i] = 0f; b.at[i].y = y; t.moved = true;
    }
    public void Moved(Bounds b) { b.Expand(0.2f); foreach (var o in _beds) if (b.Intersects(o.mesh.bounds.size == Vector3.zero ? default : new Bounds(o.mesh.bounds.center + new Vector3(o.t.x * AshTile.Size, o.t.y, o.t.z * AshTile.Size), o.mesh.bounds.size))) for (int i = 0; i < kAll; i++) Feel(o, i); }
    static bool Ground(Vector3 from, float far, out Vector3 at)
    {
        int n = Physics.RaycastNonAlloc(from, Vector3.down, s_hits, far, ~0, QueryTriggerInteraction.Ignore), g = -1; for (int i = 0; i < n; i++) if (s_hits[i].rigidbody == null && !(s_hits[i].collider is CharacterController) && (g < 0 || s_hits[i].distance < s_hits[g].distance)) g = i; at = g < 0 ? default : s_hits[g].point; return g >= 0;
    }
    public void Draw(float dt)
    {
        if (_beds.Count == 0) return; if (_look == null) { _look = Resources.Load<Material>("Items/Ash"); if (_look == null) { var s = Shader.Find("MarchingCubes/Ash"); if (s == null) return; _look = new Material(s); _own = true; } }
        GroundLayer.Show(); for (int k = 0; k < 2; k++) { if (++_point >= kAll) { _point = 0; _bed++; } Feel(_beds[_bed % _beds.Count], _point); }      // has somebody dug here?
        _wait += dt; bool step = _wait > 0.1f; float t = _wait; if (step) _wait = 0f;
        foreach (var b in _beds)
        {
            if (step) { b.t.Step(t); if (b.t.moved) { b.t.moved = false; for (int i = 0; i < kAll; i++) s_uv[i] = new Vector3(b.t.shown[i], b.t.heat[i], b.t.black[i]); b.mesh.vertices = b.at; b.mesh.SetUVs(0, s_uv); b.mesh.RecalculateNormals(); b.mesh.RecalculateBounds(); } }
            Graphics.RenderMesh(new RenderParams(_look) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, b.mesh, 0, Matrix4x4.Translate(new Vector3(b.t.x * AshTile.Size, b.t.y, b.t.z * AshTile.Size)));
        }
    }
    public void Close() { GroundMoved.Settled -= Moved; foreach (var b in _beds) if (b.mesh != null) Object.Destroy(b.mesh); _beds.Clear(); if (_own && _look != null) Object.Destroy(_look); _look = null; _own = false; }
    static int[] Faces()
    {
        const int n = AshTile.N; var t = new int[6 * (n - 1) * (n - 1)]; int k = 0; for (int z = 0; z < n - 1; z++) for (int x = 0; x < n - 1; x++) { int a = z * n + x; t[k++] = a; t[k++] = a + n; t[k++] = a + 1; t[k++] = a + 1; t[k++] = a + n; t[k++] = a + n + 1; } return t;
    }
}
