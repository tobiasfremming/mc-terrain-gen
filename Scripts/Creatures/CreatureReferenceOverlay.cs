using System;
using System.Collections.Generic;
using UnityEngine;

// Draws the measured reference of a rigged model (Wingwalker.reference.json: the model's own bones, joints, joint
// frames, half-outline sections, limbs) over the model instance, so the lab shows how well the generated skeleton
// agrees with the mesh. The JSON is in the raw model frame; on enable it is fitted to the instance by a similarity
// transform (rotation + uniform scale + translation, a mirror allowed: an FBX import flips handedness) between the
// JSON's bone heads and the same-named Transforms - no axis convention is assumed. The fit is held in the model's
// local space, so the overlay follows the model. R toggles the overlay, C flips CreatureKit.FingerWing.PreviewThumbRaise.
// Lines are drawn with GL in OnRenderObject from arrays built once on enable: no per-frame allocation.
public sealed class CreatureReferenceOverlay : MonoBehaviour
{
    public GameObject model;
    public TextAsset reference;
    public KeyCode toggleKey = KeyCode.R;
    public KeyCode thumbKey = KeyCode.C;
    public bool show = true;

    [Serializable]
    sealed class Data
    {
        public float modelScale;
        public int angleCount;
        public string[] boneNames;
        public float[] boneHeads, joints, frames, sectionCentreY, sectionRadii;
        public float[] hindL, hindR, armL, armR, foldedL, foldedR;
    }

    static readonly Color32 kSection = new Color32(0x40, 0xE0, 0xFF, 0xD0);
    static readonly Color32 kChain = new Color32(0xFF, 0xE0, 0x40, 0xFF);
    static readonly Color32 kHind = new Color32(0x60, 0xFF, 0x70, 0xFF);
    static readonly Color32 kArm = new Color32(0xFF, 0x80, 0x40, 0xFF);
    static readonly Color32 kFolded = new Color32(0xE0, 0x5A, 0xD0, 0xFF);

    Material material;
    Vector3[] verts = new Vector3[0];   // model-local, after the fit
    Color32[] colors = new Color32[0];
    int count;
    Matrix4x4 fit = Matrix4x4.identity;
    bool fitted;

    public float FitRms { get; private set; }
    internal int VertexCount => count;

    void OnEnable()
    {
        fitted = false; count = 0;
        if (model == null || reference == null) { Debug.LogWarning("[CreatureReferenceOverlay] model or reference not set."); return; }
        Data d = JsonUtility.FromJson<Data>(reference.text);
        if (d == null || d.boneNames == null) { Debug.LogError("[CreatureReferenceOverlay] reference JSON unreadable."); return; }

        // A skinned bone's head is taken from the BIND pose (bindposes[i].inverse through the mesh renderer's transform),
        // restricted to the renderers' own bones lists - a node's current pose may differ, and the FBX repeats names
        // ('Head', 'LeftEye') on mesh nodes. A name not skinned falls back to its Transform if the name is unique.
        Transform mt = model.transform;
        var bind = new Dictionary<string, Vector3>();
        foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            Transform[] bones = smr.bones; Mesh mesh = smr.sharedMesh;
            if (mesh == null) continue;
            Matrix4x4[] bp = mesh.bindposes;
            for (int i = 0; i < bones.Length && i < bp.Length; i++)
            {
                if (bones[i] == null) continue;
                Vector3 local = mt.InverseTransformPoint(smr.transform.TransformPoint(bp[i].inverse.MultiplyPoint3x4(Vector3.zero)));
                string n = bones[i].name;
                if (!bind.ContainsKey(n)) bind.Add(n, local);
                int colon = n.LastIndexOf(':');
                if (colon >= 0 && !bind.ContainsKey(n.Substring(colon + 1))) bind.Add(n.Substring(colon + 1), local);
            }
        }
        var counts = new Dictionary<string, int>(); var nodes = new Dictionary<string, Transform>();
        foreach (var t in model.GetComponentsInChildren<Transform>(true))
        {
            counts.TryGetValue(t.name, out int c); counts[t.name] = c + 1; nodes[t.name] = t;
        }
        foreach (var an in model.GetComponentsInChildren<Animator>(true)) an.enabled = false;   // nothing poses the instance
        var from = new List<Vector3>(); var to = new List<Vector3>(); var used = new List<string>();
        int skinned = 0;
        for (int i = 0; i < d.boneNames.Length; i++)
        {
            string n = d.boneNames[i];
            Vector3 p;
            if (bind.TryGetValue(n, out p)) skinned++;
            else if (counts.TryGetValue(n, out int c) && c == 1) p = mt.InverseTransformPoint(nodes[n].position);
            else continue;
            from.Add(V(d.boneHeads, i)); to.Add(p); used.Add(n);
        }
        if (from.Count < 4) { Debug.LogError($"[CreatureReferenceOverlay] only {from.Count} of {d.boneNames.Length} bones matched on '{model.name}'."); return; }
        fit = FitSimilarity(from.ToArray(), to.ToArray(), out float rms);
        FitRms = rms; fitted = true;
        Debug.Log($"[CreatureReferenceOverlay] fitted {from.Count}/{d.boneNames.Length} bones ({skinned} from bind poses) of '{model.name}': RMS {rms:F4} m (model space), scale {fit.lossyScale.x:F3}, {(fit.determinant < 0f ? "mirrored" : "proper")}.");
        LogWorstResiduals(from, to, used);
        Build(d);
    }

    // The worst five per-bone distances after the fit (model space), once on enable.
    void LogWorstResiduals(List<Vector3> from, List<Vector3> to, List<string> names)
    {
        var res = new List<KeyValuePair<float, string>>();
        for (int i = 0; i < from.Count; i++) res.Add(new KeyValuePair<float, string>((fit.MultiplyPoint3x4(from[i]) - to[i]).magnitude, names[i]));
        res.Sort((x, y) => y.Key.CompareTo(x.Key));
        var sb = new System.Text.StringBuilder("[CreatureReferenceOverlay] worst residuals (m, model space):");
        for (int i = 0; i < Mathf.Min(5, res.Count); i++) sb.Append($" {res[i].Value} {res[i].Key:F3};");
        Debug.Log(sb.ToString());
    }

    void OnDisable() { CreatureKit.FingerWing.PreviewThumbRaise = -1f; }

    void Update()
    {
        if (Input.GetKeyDown(toggleKey)) show = !show;
        if (Input.GetKeyDown(thumbKey)) CreatureKit.FingerWing.PreviewThumbRaise = CreatureKit.FingerWing.PreviewThumbRaise < 0f ? 1f : -1f;
    }

    static Vector3 V(float[] a, int i) => new Vector3(a[3 * i], a[3 * i + 1], a[3 * i + 2]);

    void Build(Data d)
    {
        int n = d.joints.Length / 3, A = Mathf.Max(2, d.angleCount);
        int need = n * 2 * (A - 1) * 2 + n * 2 + 2 * 3 * 2 * 2 + 2 * 2 + 64 * 2;
        need += n * 2 * 2;   // a ventral/dorsal tie per joint, slack
        var vs = new List<Vector3>(need); var cs = new List<Color32>(need);
        void Line(Vector3 a, Vector3 b, Color32 c) { vs.Add(fit.MultiplyPoint3x4(a)); cs.Add(c); vs.Add(fit.MultiplyPoint3x4(b)); cs.Add(c); }
        void Cross(Vector3 p, float r, Color32 c)
        {
            Line(p - Vector3.right * r, p + Vector3.right * r, c);
            Line(p - Vector3.up * r, p + Vector3.up * r, c);
            Line(p - Vector3.forward * r, p + Vector3.forward * r, c);
        }

        // sections: both half outlines in each joint's frame (rows right, up, forward)
        for (int j = 0; j < n; j++)
        {
            Vector3 o = V(d.joints, j);
            Vector3 right = new Vector3(d.frames[9 * j], d.frames[9 * j + 1], d.frames[9 * j + 2]);
            Vector3 up = new Vector3(d.frames[9 * j + 3], d.frames[9 * j + 4], d.frames[9 * j + 5]);
            float cy = d.sectionCentreY[j];
            Vector3 prevR = default, prevL = default;
            for (int i = 0; i < A; i++)
            {
                float th = Mathf.PI * i / (A - 1);
                float r = d.sectionRadii[j * A + i];
                float x = r * Mathf.Sin(th), y = cy + r * Mathf.Cos(th);
                Vector3 pr = o + right * x + up * y, pl = o - right * x + up * y;
                if (i > 0) { Line(prevR, pr, kSection); Line(prevL, pl, kSection); }
                prevR = pr; prevL = pl;
            }
        }
        // the chain
        for (int j = 1; j < n; j++) Line(V(d.joints, j - 1), V(d.joints, j), kChain);
        for (int j = 0; j < n; j++) Cross(V(d.joints, j), 0.02f, kChain);
        Limb(d.hindL, kHind); Limb(d.hindR, kHind); Limb(d.armL, kArm); Limb(d.armR, kArm);
        Limb(d.foldedL, kFolded); Limb(d.foldedR, kFolded);

        void Limb(float[] p, Color32 c)
        {
            if (p == null) return;
            int m = p.Length / 3;
            for (int k = 0; k < m; k++)
            {
                if (k > 0) Line(V(p, k - 1), V(p, k), c);
                Cross(V(p, k), 0.03f, c);
            }
        }

        // keep the points in model-local space (the fit is applied above); draw with the model's matrix
        verts = vs.ToArray(); colors = cs.ToArray(); count = verts.Length;
    }

    void OnRenderObject()
    {
        if (!show || !fitted || count == 0 || model == null || !EnsureMaterial()) return;
        material.SetPass(0);
        GL.PushMatrix();
        GL.MultMatrix(model.transform.localToWorldMatrix);
        GL.Begin(GL.LINES);
        for (int i = 0; i < count; i++) { GL.Color(colors[i]); GL.Vertex(verts[i]); }
        GL.End();
        GL.PopMatrix();
    }

    bool EnsureMaterial()
    {
        if (material != null) return true;
        Shader sh = Shader.Find("Hidden/Internal-Colored");
        if (sh == null) return false;
        material = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
        material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        material.SetInt("_ZWrite", 0);
        material.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        return true;
    }

    // ---- the fit -----------------------------------------------------------------------------------------------

    // The similarity transform (rotation, uniform scale, translation; Horn's quaternion method) taking `from` onto `to`
    // with least squares error; a mirrored fit (determinant < 0) is also tried and kept when it is the better one.
    public static Matrix4x4 FitSimilarity(Vector3[] from, Vector3[] to, out float rms)
    {
        Matrix4x4 proper = Horn(from, to, out float rmsP);
        var mir = new Vector3[from.Length];
        for (int i = 0; i < from.Length; i++) mir[i] = new Vector3(-from[i].x, from[i].y, from[i].z);
        Matrix4x4 m = Horn(mir, to, out float rmsM) * Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
        if (rmsM < rmsP * 0.999f) { rms = rmsM; return m; }
        rms = rmsP; return proper;
    }

    static Matrix4x4 Horn(Vector3[] a, Vector3[] b, out float rms)
    {
        int n = a.Length;
        Vector3 ca = Vector3.zero, cb = Vector3.zero;
        for (int i = 0; i < n; i++) { ca += a[i]; cb += b[i]; }
        ca /= n; cb /= n;
        double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0, va = 0;
        for (int i = 0; i < n; i++)
        {
            Vector3 p = a[i] - ca, q = b[i] - cb;
            sxx += p.x * q.x; sxy += p.x * q.y; sxz += p.x * q.z;
            syx += p.y * q.x; syy += p.y * q.y; syz += p.y * q.z;
            szx += p.z * q.x; szy += p.z * q.y; szz += p.z * q.z;
            va += p.sqrMagnitude;
        }
        var N = new double[4, 4]
        {
            { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
            { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
            { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
            { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz },
        };
        double[] q4 = TopEigenvector(N);   // w, x, y, z
        var rot = new Quaternion((float)q4[1], (float)q4[2], (float)q4[3], (float)q4[0]);
        rot = Quaternion.Normalize(rot);
        double num = 0;
        for (int i = 0; i < n; i++) num += Vector3.Dot(b[i] - cb, rot * (a[i] - ca));
        float s = va > 1e-12 ? (float)(num / va) : 1f;
        Vector3 t = cb - s * (rot * ca);
        Matrix4x4 m = Matrix4x4.TRS(t, rot, new Vector3(s, s, s));
        double err = 0;
        for (int i = 0; i < n; i++) err += (m.MultiplyPoint3x4(a[i]) - b[i]).sqrMagnitude;
        rms = (float)Math.Sqrt(err / n);
        return m;
    }

    // Jacobi eigen-decomposition of a symmetric 4x4; the eigenvector of the largest eigenvalue.
    static double[] TopEigenvector(double[,] M)
    {
        var A = (double[,])M.Clone();
        var V = new double[4, 4];
        for (int i = 0; i < 4; i++) V[i, i] = 1;
        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = 0;
            for (int p = 0; p < 3; p++) for (int q = p + 1; q < 4; q++) off += A[p, q] * A[p, q];
            if (off < 1e-30) break;
            for (int p = 0; p < 3; p++)
                for (int q = p + 1; q < 4; q++)
                {
                    if (Math.Abs(A[p, q]) < 1e-300) continue;
                    double theta = (A[q, q] - A[p, p]) / (2 * A[p, q]);
                    double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 4; k++)
                    {
                        double akp = A[k, p], akq = A[k, q];
                        A[k, p] = c * akp - s * akq; A[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        double apk = A[p, k], aqk = A[q, k];
                        A[p, k] = c * apk - s * aqk; A[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        double vkp = V[k, p], vkq = V[k, q];
                        V[k, p] = c * vkp - s * vkq; V[k, q] = s * vkp + c * vkq;
                    }
                }
        }
        int best = 0;
        for (int i = 1; i < 4; i++) if (A[i, i] > A[best, best]) best = i;
        return new[] { V[0, best], V[1, best], V[2, best], V[3, best] };
    }
}
