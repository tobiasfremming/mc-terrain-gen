// The Vesper Tuner's scene rig (rev 3 task 5): one GameObject per tunable point of the model (VesperTunerModel.Handles)
// under a root scaled by the species' scale, so a handle's local position is Vesper.py's metres at scale 1 on the rest
// pose (the head at the root, facing the root's +Z). Move a handle with the Move tool, scale a sphere with the Scale tool
// (spine keys: x = width, y = height; chain spheres: the radius). Each Editor tick the rig compares the handles with where
// it put them; a moved one goes to the model (MoveHandle), which rebuilds the rest pose, and every handle is put back on
// its value (a locked axis or a chain sphere's place snaps back). Undo works through the transforms.
// The rest-pose skeleton is drawn live in the Scene view (Handles, not a component): the spine and its joint rings, the
// limbs, and every part runtime's own lines (AttachedChain, DigitWing fingers, DrakeToes) through ICreatureDebugDraw - the
// F3 view's sources - on the rest pose ticked twice (the fingers and toes are posed by their first steps).
// The rig is editor-only scene clutter: HideFlags.DontSave (never saved in the scene), tag EditorOnly, no components of
// ours (zero runtime footprint).
using System.Collections.Generic;
using CreatureKit;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    public sealed class VesperTunerRig
    {
        public const string RootName = "Vesper Tuner Rig";
        const float kPointSize = 0.035f;   // a point handle's sphere, metres at scale 1

        readonly VesperTunerModel model;
        readonly Dictionary<string, Transform> objects = new Dictionary<string, Transform>();
        readonly Dictionary<string, (Vector3 p, Vector3 s)> placed = new Dictionary<string, (Vector3, Vector3)>();
        Transform root;
        CreatureSim drawn; int drawnRevision = -1;

        public Transform Root => root;
        public bool Alive => root != null;

        VesperTunerRig(VesperTunerModel model) { this.model = model; }

        // The rig in the open scene for this model: the existing one (re-bound after a domain reload or play mode) when
        // it has every handle, else a fresh one at `at` (the Scene view's pivot on the ground).
        public static VesperTunerRig Ensure(VesperTunerModel model, Vector3 at)
        {
            var rig = new VesperTunerRig(model);
            List<GameObject> roots = Roots();
            if (roots.Count == 1 && rig.Bind(roots[0].transform)) { rig.PlaceAll(); return rig; }
            DestroyAll();
            rig.Create(at);
            rig.PlaceAll();
            return rig;
        }

        // every rig root in the loaded scenes (DontSave objects included; one left over from play mode makes two)
        static List<GameObject> Roots()
        {
            var list = new List<GameObject>();
            foreach (GameObject go in Resources.FindObjectsOfTypeAll<GameObject>())
                if (go != null && go.name == RootName && go.transform.parent == null && go.scene.IsValid()) list.Add(go);
            return list;
        }

        public static GameObject Find() { List<GameObject> r = Roots(); return r.Count > 0 ? r[0] : null; }

        public static void DestroyAll() { foreach (GameObject go in Roots()) Object.DestroyImmediate(go); }

        bool Bind(Transform r)
        {
            root = r; objects.Clear();
            foreach (TunerHandle h in model.Handles)
            {
                Transform t = r.Find(h.Id);
                if (t == null) { root = null; objects.Clear(); return false; }
                objects[h.Id] = t;
            }
            root.localScale = Vector3.one * model.Asset.scale;
            return true;
        }

        void Create(Vector3 at)
        {
            var go = new GameObject(RootName) { hideFlags = HideFlags.DontSave, tag = "EditorOnly" };
            root = go.transform;
            root.position = at; root.rotation = Quaternion.identity; root.localScale = Vector3.one * model.Asset.scale;
            foreach (TunerHandle h in model.Handles)
            {
                GameObject s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.DestroyImmediate(s.GetComponent<Collider>());
                s.name = h.Id; s.hideFlags = HideFlags.DontSave; s.tag = "EditorOnly";
                s.transform.SetParent(root, false);
                var mr = s.GetComponent<MeshRenderer>();
                mr.sharedMaterial = Material(h.Kind);
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
                objects[h.Id] = s.transform;
            }
        }

        // Every handle on its value.
        public void PlaceAll()
        {
            if (root == null) return;
            foreach (TunerHandle h in model.Handles)
            {
                if (!objects.TryGetValue(h.Id, out Transform t) || t == null) continue;
                Vector3 s = h.Scalable ? h.Scale : Vector3.one * kPointSize;
                t.localPosition = h.Position; t.localRotation = Quaternion.identity; t.localScale = s;
                placed[h.Id] = (h.Position, s);
            }
        }

        // A handle the user moved / scaled -> the model (one per call: the one being dragged). Returns its id, or null.
        public string Sync()
        {
            if (root == null) return null;
            foreach (TunerHandle h in model.Handles)
            {
                if (!objects.TryGetValue(h.Id, out Transform t) || t == null || !placed.TryGetValue(h.Id, out var was)) continue;
                Vector3 p = t.localPosition, s = t.localScale;
                if ((p - was.p).sqrMagnitude < 1e-12f && (s - was.s).sqrMagnitude < 1e-12f) continue;
                Vector3 scale = h.Scalable ? s : h.Scale;
                if (h.Kind == HandleKind.ChainRadius && s != was.s) scale = Vector3.one * Biggest(s, was.s);
                model.MoveHandle(h.Id, p, scale);
                PlaceAll();
                return h.Id;
            }
            return null;
        }

        // a uniform scale from the axis the user changed most
        static float Biggest(Vector3 s, Vector3 was)
        {
            Vector3 d = s - was;
            return Mathf.Abs(d.x) >= Mathf.Abs(d.y) && Mathf.Abs(d.x) >= Mathf.Abs(d.z) ? s.x : Mathf.Abs(d.y) >= Mathf.Abs(d.z) ? s.y : s.z;
        }

        public string HandleOf(GameObject go)
        {
            if (go == null || root == null || go.transform.parent != root) return null;
            return objects.ContainsKey(go.name) ? go.name : null;
        }

        public GameObject ObjectOf(string id) => objects.TryGetValue(id, out Transform t) && t != null ? t.gameObject : null;

        // ------------------------------------------------------------ the skeleton gizmo

        static readonly Color kSpine = new Color(0.85f, 0.85f, 0.85f), kHead = new Color(1f, 0.7f, 0.28f);
        static readonly Color kRing = new Color(0.35f, 0.66f, 0.9f, 0.6f), kLimb = new Color(0.44f, 0.75f, 0.49f);

        sealed class Drawer : ICreatureDebugDraw
        {
            public void Line(Vector3 a, Vector3 b, Color c) { Handles.color = c; Handles.DrawLine(a, b); }
            public void Point(Vector3 p, float r, Color c)
            {
                Handles.color = c;
                Handles.DrawWireDisc(p, Vector3.up, r); Handles.DrawWireDisc(p, Vector3.right, r); Handles.DrawWireDisc(p, Vector3.forward, r);
            }
        }
        static readonly Drawer drawer = new Drawer();

        // ------------------------------------------------------------ the skin preview (skin task 4)
        // The tuned copy's skin (ImplicitSkin + thick membrane), skinned onto the posed preview (VesperTunerModel.BakeSkin)
        // and drawn under the skeleton. Rebaked on change once the values have settled for kSkinSettle s (a drag rebakes
        // when it pauses, not every frame); the skin mesh itself is cached by its inputs (SkinMesher). Shaded by a fixed
        // light baked into the vertex colours (an unlit Editor shader: the Scene view's pipeline does not matter).
        public static bool ShowSkin = true;
        public const double kSkinSettle = 0.35;
        int skinRevision = -1, seenRevision = -1;
        double revisionAt;
        Mesh skinMesh;
        Material skinMaterial;
        public double LastBakeMs { get; private set; }
        public int SkinVertices => skinMesh != null ? skinMesh.vertexCount : 0;
        public bool SkinPending => ShowSkin && root != null && skinRevision != model.Revision;

        void UpdateSkin()
        {
            double now = EditorApplication.timeSinceStartup;
            if (seenRevision != model.Revision) { seenRevision = model.Revision; revisionAt = now; }
            if (skinRevision == model.Revision || now - revisionAt < kSkinSettle) return;
            skinRevision = model.Revision;
            VesperTunerModel.SkinPreview p = model.BakeSkin();
            if (p == null) { if (skinMesh != null) skinMesh.Clear(); return; }
            LastBakeMs = p.BakeMs;
            if (skinMesh == null) skinMesh = new Mesh { name = "Vesper Tuner skin", hideFlags = HideFlags.DontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            skinMesh.Clear();
            var col = new Color[p.Pos.Length];
            Vector3 L = new Vector3(0.4f, 0.8f, 0.45f).normalized;
            for (int i = 0; i < col.Length; i++)
            {
                Color baseC = p.Layer[i] == PartMeshEmitter.PartMembrane ? new Color(0.45f, 0.38f, 0.52f) : new Color(0.62f, 0.55f, 0.46f);
                float d = Mathf.Max(0f, Vector3.Dot(p.Nrm[i], L));
                col[i] = baseC * (0.35f + 0.75f * d);
                col[i].a = 1f;
            }
            skinMesh.vertices = p.Pos; skinMesh.normals = p.Nrm; skinMesh.colors = col; skinMesh.triangles = p.Tris;
            skinMesh.RecalculateBounds();
            SceneView.RepaintAll();
        }

        void DrawSkin()
        {
            if (!ShowSkin || Event.current == null || Event.current.type != EventType.Repaint) return;
            UpdateSkin();
            if (skinMesh == null || skinMesh.vertexCount == 0) return;
            if (skinMaterial == null)
            {
                Shader sh = Shader.Find("Hidden/Internal-Colored");
                if (sh == null) return;
                skinMaterial = new Material(sh) { hideFlags = HideFlags.DontSave };
                skinMaterial.SetInt("_ZWrite", 1);
                skinMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                skinMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
            }
            skinMaterial.SetPass(0);
            Graphics.DrawMeshNow(skinMesh, root.localToWorldMatrix);
        }

        public void Dispose()
        {
            if (skinMesh != null) Object.DestroyImmediate(skinMesh);
            if (skinMaterial != null) Object.DestroyImmediate(skinMaterial);
            skinMesh = null; skinMaterial = null;
        }

        public void Draw()
        {
            if (root == null || model.Rest == null) return;
            DrawSkin();
            if (drawnRevision != model.Revision) { drawn = model.Posed ?? model.PosedPreview(); drawnRevision = model.Revision; }
            CreatureSim sim = drawn ?? model.Rest;
            Matrix4x4 was = Handles.matrix;
            Handles.matrix = root.localToWorldMatrix;
            Vector3[] j = sim.Joints;
            for (int i = 1; i < j.Length; i++) { Handles.color = i <= 3 ? kHead : kSpine; Handles.DrawLine(j[i - 1], j[i]); }
            CreatureSpecies sp = sim.Species;
            for (int i = 0; i < j.Length; i++)
            {
                Quaternion r = sim.Rotations[i];
                Vector3 right = r * Vector3.right, up = r * Vector3.up;
                float a = sp.joints[i].halfWidth, b = sp.joints[i].halfHeight;
                Handles.color = kRing;
                Vector3 prev = j[i] + right * a;
                for (int k = 1; k <= 24; k++)
                {
                    float t = k * 2f * Mathf.PI / 24f;
                    Vector3 p = j[i] + right * (a * Mathf.Cos(t)) + up * (b * Mathf.Sin(t));
                    Handles.DrawLine(prev, p); prev = p;
                }
            }
            Handles.color = kLimb;
            foreach (LegState l in sim.Legs) { Handles.DrawLine(l.shoulder, l.elbow); Handles.DrawLine(l.elbow, l.ankle); Handles.DrawLine(l.ankle, l.foot); }
            foreach (IPartRuntime pr in sim.PartRuntimes) pr.DrawDebug(drawer);
            Handles.matrix = was;
        }

        // ------------------------------------------------------------ materials

        static readonly Dictionary<HandleKind, Material> materials = new Dictionary<HandleKind, Material>();

        static Material Material(HandleKind k)
        {
            if (materials.TryGetValue(k, out Material m) && m != null) return m;
            Color c = k == HandleKind.ProfileKey ? new Color(1f, 0.6f, 0.2f, 0.35f)
                    : k == HandleKind.Socket ? new Color(0.3f, 1f, 0.4f, 0.9f)
                    : k == HandleKind.Rest ? new Color(1f, 1f, 1f, 0.9f)
                    : k == HandleKind.ChainPoint ? new Color(0.2f, 0.9f, 1f, 0.9f)
                    : k == HandleKind.Mass ? new Color(1f, 0.25f, 0.3f, 0.3f)
                    : new Color(0.8f, 0.4f, 1f, 0.3f);
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh != null)
            {
                m = new Material(sh) { hideFlags = HideFlags.DontSave, color = c };
                m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                m.renderQueue = 3000;
            }
            else
            {
                sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                m = new Material(sh) { hideFlags = HideFlags.DontSave, color = c };
            }
            materials[k] = m;
            return m;
        }
    }
}
