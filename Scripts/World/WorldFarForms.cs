using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The islands, sea cliffs and arches beyond the terrain's chunks, each as its own mesh (FarForm.cs): the far land leaves them out of its heights. Finer the nearer you are, worked out one at a time on threads
public sealed class WorldFarForms : IDisposable
{
    const float kSee = 9500f, kForget = 12000f; public static float Cell(float away) => away < 1000f ? 2f : away < 3000f ? 4f : 8f;
    sealed class One { public RockForm form; public Mesh mesh; public float cell; public Vector3 at; } sealed class Done { public One of; public float cell; public FarForm.Shape shape; }
    readonly WorldGround _ground; readonly Material _mat; readonly List<One> _all = new List<One>(); readonly MaterialPropertyBlock _block = new MaterialPropertyBlock(); volatile Done _done; volatile bool _over; volatile string _wrong; Thread _work; static readonly int kFiner = Shader.PropertyToID("_Finer"), kSink = Shader.PropertyToID("_Sink"), kFinerUp = Shader.PropertyToID("_FinerUp");
    public string Wrong => _wrong; public int Made { get { int n = 0; foreach (var o in _all) if (o.mesh != null) n++; return n; } }

    public WorldFarForms(WorldGround ground, Material mat) { _ground = ground; _mat = mat; if (ground.forms != null) foreach (var f in ground.forms.all) if (FarForm.Apart(f.kind)) _all.Add(new One { form = f, at = new Vector3((float)(f.x - ground.x), 0f, (float)(f.z - ground.z)) }); }

    // land: draws only what that has left out of its heights
    public void Draw(Vector3 you, Vector4 chunks, Vector2 up, bool there, WorldFarLand land)
    {
        var d = _done; if (d != null) { _done = null; _work = null; Put(d); }
        One next = null; float first = float.MaxValue, cell = 0f; _block.SetVector(kFiner, chunks); _block.SetVector(kFinerUp, new Vector4(up.x, up.y, 0f, 0f)); _block.SetVector(kSink, new Vector4(0f, there ? 1f : 0f, 1f, 1f));
        foreach (var o in _all)
        {
            float away = Mathf.Max(0f, new Vector2(o.at.x - you.x, o.at.z - you.z).magnitude - o.form.reach); if (away > kForget && o.mesh != null) { UnityEngine.Object.Destroy(o.mesh); o.mesh = null; o.cell = 0f; } if (away > kSee) continue;
            float want = Cell(away); bool none = o.mesh == null; if (none) want = Mathf.Max(want, 4f); else if (want > o.cell && Cell(away / 1.25f) <= o.cell) want = o.cell; if (none || want != o.cell) { float turn = away + (none ? 0f : 20000f); if (turn < first) { first = turn; next = o; cell = want; } }
            if (o.mesh != null && land.LeavesOut(o.at)) Graphics.RenderMesh(new RenderParams(_mat) { matProps = _block, worldBounds = new Bounds(o.at + new Vector3(0f, o.form.level + 0.5f * o.form.high, 0f), new Vector3(2f * o.form.reach, o.form.high + 80f, 2f * o.form.reach)), receiveShadows = true, shadowCastingMode = ShadowCastingMode.Off }, o.mesh, 0, Matrix4x4.Translate(o.at));
        }
        if (_work != null || next == null || _wrong != null) return; var one = next; float c = cell; _work = new Thread(() =>
        {
            try
            {
                var f = one.form; var s = FarForm.Make(f, c, (x, z) => _ground.Land(one.at.x + x, one.at.z + z, 16f) - f.Level(x, z), () => _over); if (_over || s == null) return; for (int i = 0; i < s.points.Length; i++) s.points[i].at.y += f.Level(s.points[i].at.x, s.points[i].at.z); _done = new Done { of = one, cell = c, shape = s };
            }
            catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); }
        }) { IsBackground = true, Name = "World far form", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start();
    }
    void Put(Done d)
    {
        var o = d.of; if (o.mesh == null) o.mesh = new Mesh { name = "Far " + o.form.kind, hideFlags = HideFlags.HideAndDontSave }; else o.mesh.Clear(); o.cell = d.cell; const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices; int n = d.shape.points.Length, t = d.shape.triangles.Length;
        o.mesh.SetVertexBufferParams(n, new VertexAttributeDescriptor(VertexAttribute.Position), new VertexAttributeDescriptor(VertexAttribute.Normal), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2)); o.mesh.SetVertexBufferData(d.shape.points, 0, 0, n, 0, quiet); o.mesh.SetIndexBufferParams(t, IndexFormat.UInt32); o.mesh.SetIndexBufferData(d.shape.triangles, 0, 0, t, quiet);
        o.mesh.subMeshCount = 1; o.mesh.SetSubMesh(0, new SubMeshDescriptor(0, t), quiet); o.mesh.bounds = new Bounds(new Vector3(0f, o.form.level + 0.5f * o.form.high, 0f), new Vector3(2f * o.form.reach, o.form.high + 80f, 2f * o.form.reach));
    }
    public void Dispose() { _over = true; foreach (var o in _all) if (o.mesh != null) UnityEngine.Object.Destroy(o.mesh); _all.Clear(); }
}
