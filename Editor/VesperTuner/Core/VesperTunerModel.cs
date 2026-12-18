// The Vesper Tuner's model (rev 3 task 5): the tunables' current values (VesperTunables), the species they build (a COPY
// of the asset's parts and modules with the values applied - the asset is never edited), its rest pose, and the handles:
// one per tunable point, placed on that rest pose. The rest pose is CreatureRestPose's (a fresh, unticked CreatureSim on
// flat ground at y = 0, the head at the origin facing +Z, sizeScale 1 - so a handle's position is in Vesper.py's metres);
// it is rebuilt after every change, and every handle re-placed from the values.
//   a moved handle -> its tunable(s), solved in the frames of the rest pose it was placed on:
//     PROFILE_i            a spine profile key: height = y; the sphere's scale x / y = 2 x halfWidth / halfHeight
//     ARM_SOCKET, HIND_SOCKET    a limb's socket (the right one, side +1): the offset in its joint's frame
//     ARM_REST, HIND_REST  the planted knuckles' / foot's rest on the ground: restOffset x, z (its y kept)
//     <C>_START, <C>_END_OFFSET  an AttachedChain's ends (C = HUMP, KEEL, POUCH): the offset in the end's joint frame
//     <C>_RADII_k          an AttachedChain joint's radius: the sphere's scale x / 2 (its place follows the chain)
//     MASS_<M>             a skin muscle mass (skin task 4): position = its bone + offset (the bone's frame on the posed
//                          preview as the renderer writes it - the limbs untwisted by SkinHelpers), scale = 2 x the radii;
//                          a mirrored part's mass on its right side, a mirror pair on its authored (+x) side
// The skin preview (BakeSkin): the renderer's mesh of the tuned copy (ImplicitSkin + membrane, KitRender; the skin mesh is
// cached by its inputs in SkinMesher, a few entries, evicted when full) skinned on the CPU onto the posed preview.
//   values are snapped to 0.1 mm; a move that changes a value by less than that changes nothing.
// Pure: no UnityEditor (the offline harness compiles this folder).
using System;
using System.Collections.Generic;
using CreatureKit;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    public enum HandleKind { ProfileKey, Socket, Rest, ChainPoint, ChainRadius, Mass }

    public sealed class TunerHandle
    {
        public readonly string Id, Label;
        public readonly HandleKind Kind;
        public Vector3 Position { get; internal set; }
        public Vector3 Scale { get; internal set; } = Vector3.one;
        // a sphere the user scales (a radius); else a point handle whose scale means nothing
        public bool Scalable => Kind == HandleKind.ProfileKey || Kind == HandleKind.ChainRadius || Kind == HandleKind.Mass;
        public bool Movable => Kind != HandleKind.ChainRadius;
        internal readonly int index;          // the profile key, the chain joint
        internal readonly string chain;       // hump / keel / pouch

        internal TunerHandle(string id, string label, HandleKind kind, int index = 0, string chain = null)
        {
            Id = id; Label = label; Kind = kind; this.index = index; this.chain = chain;
        }

        public override string ToString() => Id;
    }

    public sealed class VesperTunerModel
    {
        public const float Snap = 1e-4f;   // m, deg: a handle-made value is rounded to this

        public readonly CreatureSpecies Asset;
        readonly Dictionary<string, float[]> baseline;              // the asset's values (what Vesper.py last wrote)
        readonly Dictionary<string, float[]> values = new Dictionary<string, float[]>();
        readonly List<TunerHandle> handles = new List<TunerHandle>();
        readonly Dictionary<string, TunerHandle> handleById = new Dictionary<string, TunerHandle>();
        CreatureSpecies preview;   // the tuned copy (one instance, recompiled on every change)

        public IReadOnlyDictionary<string, float[]> Values => values;
        public IReadOnlyDictionary<string, float[]> Baseline => baseline;
        public IReadOnlyList<TunerHandle> Handles => handles;
        public CreatureSim Rest { get; private set; }               // the tuned copy's rest pose (null: it does not compile)
        public CreatureSim Posed { get; private set; }              // that rest pose ticked twice (PosedPreview): what is drawn
        public Matrix4x4[] SkinBones { get; private set; }          // Posed's bones as the renderer writes them (helpers, untwist)
        public CreatureSpecies Preview => preview;
        public string Error { get; private set; }                   // the copy's compile error, else null
        public int Revision { get; private set; }                   // + 1 per rebuild (views redraw on change)
        public int JointCount { get; private set; }

        public VesperTunerModel(CreatureSpecies asset)
        {
            Asset = asset ?? throw new ArgumentNullException(nameof(asset));
            baseline = VesperTunables.Read(asset.parts, asset.modules);
            foreach (var kv in baseline) values[kv.Key] = (float[])kv.Value.Clone();
            for (int i = 0; i < VesperTunables.ProfileKeys; i++) AddHandle(new TunerHandle("PROFILE_" + i, "spine key " + i, HandleKind.ProfileKey, i));
            AddHandle(new TunerHandle("ARM_SOCKET", "wing arm socket", HandleKind.Socket));
            AddHandle(new TunerHandle("ARM_REST", "knuckles' rest", HandleKind.Rest));
            AddHandle(new TunerHandle("HIND_SOCKET", "hip socket", HandleKind.Socket));
            AddHandle(new TunerHandle("HIND_REST", "foot's rest", HandleKind.Rest));
            foreach (string c in VesperTunables.Chains)
            {
                string C = c.ToUpperInvariant();
                AddHandle(new TunerHandle(C + "_START", c + " start", HandleKind.ChainPoint, 0, c));
                AddHandle(new TunerHandle(C + "_END_OFFSET", c + " end", HandleKind.ChainPoint, 1, c));
                int n = values[C + "_RADII"].Length;
                for (int k = 0; k < n; k++) AddHandle(new TunerHandle(C + "_RADII_" + k, c + " radius " + k, HandleKind.ChainRadius, k, c));
            }
            for (int k = 0; k < VesperTunables.Masses.Length; k++)
                AddHandle(new TunerHandle("MASS_" + VesperTunables.Masses[k].ToUpperInvariant(), "muscle mass: " + VesperTunables.Masses[k].Replace('_', ' '), HandleKind.Mass, k));
            Rebuild();
        }

        // Destroys the preview species (an Editor object); the model is unusable afterwards.
        public void Dispose()
        {
            if (preview != null) UnityEngine.Object.DestroyImmediate(preview);
            preview = null; Rest = null;
        }

        void AddHandle(TunerHandle h) { handles.Add(h); handleById[h.Id] = h; }

        public TunerHandle Handle(string id) => handleById.TryGetValue(id, out TunerHandle h) ? h : throw new KeyException(id);
        sealed class KeyException : KeyNotFoundException { public KeyException(string id) : base("no tuner handle " + id) { } }

        public float[] Get(string name) => values.TryGetValue(name, out float[] v) ? (float[])v.Clone() : null;

        // A slider / dropdown: the whole value (clamped to the tunable's range; a joint rounded). Returns whether it changed.
        public bool Set(string name, float[] v, bool rebuild = true)
        {
            Tunable t = VesperTunables.Find(name) ?? throw new ArgumentException("no tunable " + name);
            if (v == null || v.Length != t.Length) throw new ArgumentException($"{name}: {v?.Length ?? 0} values, wants {t.Length}");
            float[] cur = values[name], nv = new float[v.Length];
            bool changed = false;
            for (int i = 0; i < v.Length; i++)
            {
                float x = Mathf.Clamp(v[i], t.Min, t.Max);
                if (t.Kind == TunableKind.Joint) x = Mathf.Clamp(Mathf.Round(x), 0f, JointCount - 1);
                nv[i] = x;
                if (x != cur[i]) changed = true;
            }
            if (!changed) return false;
            values[name] = nv;
            if (rebuild) Rebuild();
            return true;
        }

        // Every value to these (any subset; unknown names skipped): the store's restore, a revert.
        public void SetAll(IDictionary<string, float[]> d)
        {
            foreach (var kv in d)
                if (VesperTunables.Find(kv.Key) is Tunable t && kv.Value != null && kv.Value.Length == t.Length) Set(kv.Key, kv.Value, false);
            Rebuild();
        }

        public void RevertToAsset() => SetAll(baseline);

        // The values that differ from the asset's.
        public Dictionary<string, float[]> Changed()
        {
            var d = new Dictionary<string, float[]>();
            foreach (Tunable t in VesperTunables.All)
                if (!Same(values[t.Name], baseline[t.Name])) d[t.Name] = (float[])values[t.Name].Clone();
            return d;
        }

        internal static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // ------------------------------------------------------------ the species

        // A new species from the asset's data with the current values (the caller owns it; the asset is untouched).
        public CreatureSpecies BuildSpecies()
        {
            var sp = ScriptableObject.CreateInstance<CreatureSpecies>();
            sp.hideFlags = HideFlags.DontSave;
            Fill(sp);
            return sp;
        }

        void Fill(CreatureSpecies sp)
        {
            var parts = new List<CreaturePart>(); var modules = new List<CreatureModule>();
            VesperTunables.CopyInto(Asset, parts, modules);
            VesperTunables.Apply(parts, modules, values);
            sp.name = Asset.name + " (tuned)"; sp.scale = Asset.scale; sp.kitVersion = 1;
            sp.parts = parts; sp.modules = modules;
            sp.InvalidateCompiled();
        }

        // The parts and modules with the current values: what play mode puts on the live asset.
        public void BuildInto(List<CreaturePart> parts, List<CreatureModule> modules)
        {
            VesperTunables.CopyInto(Asset, parts, modules);
            VesperTunables.Apply(parts, modules, values);
        }

        // The rest pose (CreatureRestPose.Sim's construction: a fresh, unticked sim on flat ground, the head at the origin
        // facing +Z, sizeScale 1).
        public static CreatureSim RestSim(CreatureSpecies sp) =>
            new CreatureSim(sp, new FlatGroundProbe(), _ => Vector3.up, Vector3.zero, Vector3.forward);

        // The rest pose ticked a few frames standing, for drawing: the wings' fingers and the thumb claw are posed by
        // their first steps and the bone write (DigitWingRuntime.WriteBones, as the skeleton-only renderer does each frame;
        // an unticked, unwritten sim has none). Null when the copy does not compile.
        public CreatureSim PosedPreview(int frames = 2)
        {
            if (Rest == null) return null;
            CreatureSim sim = RestSim(preview);
            for (int i = 0; i < frames; i++) sim.Tick(1f / 60f, sim.Joints[0]);
            sim.WriteBoneWorld(new Matrix4x4[sim.Species.BoneCount], 0);
            return sim;
        }

        public void Rebuild()
        {
            if (preview == null) { preview = ScriptableObject.CreateInstance<CreatureSpecies>(); preview.hideFlags = HideFlags.DontSave; }
            Fill(preview);
            CompiledSpecies c = preview.Compiled;
            Error = c.Error;
            Rest = Error == null ? RestSim(preview) : null;
            Posed = Rest != null ? PosedPreview() : null;
            SkinBones = Posed != null ? RendererBones(Posed) : null;
            JointCount = Rest != null ? Rest.Joints.Length : VesperTunables.JointMax + 1;
            if (Rest != null) foreach (TunerHandle h in handles) Place(h);
            Revision++;
        }

        public int LegIndex(string id)
        {
            List<LimbPart> limbs = preview.Compiled.Limbs;
            for (int i = 0; i < limbs.Count; i++) if (limbs[i].id == id) return i;
            return -1;
        }

        public AttachedChainRuntime Chain(string id)
        {
            if (Rest == null) return null;
            foreach (IPartRuntime r in Rest.PartRuntimes) if (r is AttachedChainRuntime a && a.Part.id == id) return a;
            return null;
        }

        // ------------------------------------------------------------ handles

        Vector3 Vec(string name) { float[] v = values[name]; return new Vector3(v[0], v[1], v[2]); }
        int JointOf(string name) => Mathf.Clamp(Mathf.RoundToInt(values[name][0]), 0, Rest.Joints.Length - 1);
        Vector3 OnJoint(int j, Vector3 offset) => Rest.Joints[j] + Rest.Rotations[j] * offset;
        Vector3 ToJoint(int j, Vector3 world) => Quaternion.Inverse(Rest.Rotations[j]) * (world - Rest.Joints[j]);

        static float Comp(Vector3 v, int i) => i == 0 ? v.x : i == 1 ? v.y : v.z;
        static string Socket(TunerHandle h) => h.Id == "ARM_SOCKET" ? "arm" : "hind";

        void Place(TunerHandle h)
        {
            switch (h.Kind)
            {
                case HandleKind.ProfileKey:
                {
                    int k = h.index;
                    float j = KeyJoint(k);
                    int a = Mathf.Clamp(Mathf.FloorToInt(j), 0, Rest.Joints.Length - 1), b = Mathf.Min(a + 1, Rest.Joints.Length - 1);
                    Vector3 p = Vector3.Lerp(Rest.Joints[a], Rest.Joints[b], j - a);
                    p.y = values[string.Format("PROFILE_{0}_HEIGHT", k)][0];
                    h.Position = p;
                    float hw = values[string.Format("PROFILE_{0}_HALF_WIDTH", k)][0], hh = values[string.Format("PROFILE_{0}_HALF_HEIGHT", k)][0];
                    h.Scale = new Vector3(2f * hw, 2f * hh, 2f * hw);
                    break;
                }
                case HandleKind.Socket:
                    h.Position = Rest.Legs[LegIndex(Socket(h) + ".R")].shoulder;
                    break;
                case HandleKind.Rest:
                    h.Position = Rest.LegRestPoint(LegIndex((h.Id == "ARM_REST" ? "arm" : "hind") + ".R"));
                    break;
                case HandleKind.ChainPoint:
                {
                    string C = h.chain.ToUpperInvariant();
                    h.Position = h.index == 0 ? OnJoint(JointOf(C + "_JOINT"), Vec(C + "_START")) : OnJoint(JointOf(C + "_END"), Vec(C + "_END_OFFSET"));
                    break;
                }
                case HandleKind.ChainRadius:
                {
                    AttachedChainRuntime a = Chain(h.chain);
                    h.Position = a.X[Mathf.Min(h.index, a.JointCount - 1)];
                    h.Scale = Vector3.one * (2f * values[h.chain.ToUpperInvariant() + "_RADII"][h.index]);
                    break;
                }
                case HandleKind.Mass:
                {
                    string M = "MASS_" + VesperTunables.Masses[h.index].ToUpperInvariant();
                    h.Position = SkinBones[MassBone(h.index)].MultiplyPoint3x4(Vec(M + "_OFFSET"));
                    h.Scale = 2f * Vec(M + "_RADII");
                    break;
                }
            }
        }

        // The species bone a muscle mass rides (its part's right side, or the authored side of a mirror pair).
        public int MassBone(int k)
        {
            MuscleMass q = default;
            foreach (CreaturePart p in preview.parts) if (p is ImplicitSkin s && s.masses != null && k < s.masses.Length) q = s.masses[k];
            if (string.IsNullOrEmpty(q.part)) return q.bone;
            CreatureSpecies rt = preview.Compiled.Runtime;
            IReadOnlyList<CreaturePart> ps = KitView.Parts(rt);
            for (int i = 0; i < ps.Count; i++) if (ImplicitSkin.Names(q.part, ps[i].id) && ps[i].at.side >= 0) return rt.Layout.Start(i) + q.bone;
            return q.bone;
        }

        // A sim's bones as the renderer writes them: the species' bones, then an ImplicitSkin's helpers (the limbs untwisted).
        public static Matrix4x4[] RendererBones(CreatureSim sim)
        {
            CreatureSpecies sp = sim.Species;
            SkinHelpers h = SkinHelpers.For(sp);
            var b = new Matrix4x4[h != null ? h.TotalBones : sp.BoneCount];
            sim.WriteBoneWorld(b, 0);
            h?.Write(b, 0);
            return b;
        }

        // ------------------------------------------------------------ the skin preview

        public sealed class SkinPreview
        {
            public Vector3[] Pos, Nrm;      // rig space (the posed preview, metres at scale 1)
            public int[] Tris;
            public int[] Layer;             // uv1.x: the material layer (PartMeshEmitter.PartMembrane: the membrane)
            public ulong Hash;              // FNV-1a over the posed positions and the triangles
            public double BakeMs;           // the whole bake: field + mesh (unless cached) + weights + membrane + CPU skin
        }

        // The tuned copy's drawn mesh skinned on the CPU onto the posed preview (null: no skin, or it does not compile).
        // Rebakes on every call; the skin mesh itself comes from SkinMesher's cache when its inputs did not change.
        public SkinPreview BakeSkin()
        {
            if (Posed == null || ImplicitSkin.Of(preview.Compiled.Runtime) == null) return null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            KitRender rd = KitRender.For(preview);
            Mesh me = rd.Mesh;
            Vector3[] v = me.vertices, n = me.normals;
            int[] tris = me.triangles;
            var l1 = new List<Vector2>(); var l2 = new List<Vector4>(); var l3 = new List<Vector4>();
            me.GetUVs(1, l1); me.GetUVs(2, l2);
            try { me.GetUVs(3, l3); } catch (KeyNotFoundException) { l3.Clear(); }   // the offline Mesh throws for a channel never set
            UnityEngine.Object.DestroyImmediate(me);
            Matrix4x4[] bw = SkinBones;
            var skin = new Matrix4x4[rd.BindPoses.Length];
            for (int b = 0; b < skin.Length && b < bw.Length; b++) skin[b] = bw[b] * rd.BindPoses[b];
            var o = new SkinPreview { Pos = new Vector3[v.Length], Nrm = new Vector3[v.Length], Tris = tris, Layer = new int[v.Length] };
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < v.Length; i++)
            {
                Vector4 s = l2[i], x = i < l3.Count ? l3[i] : default(Vector4);
                float extra = x.z + x.w;
                var m = new Matrix4x4();
                Add(ref m, skin[(int)(s.x + 0.5f)], s.z * (1f - extra));
                Add(ref m, skin[(int)(s.y + 0.5f)], s.w * (1f - extra));
                if (x.z > 0f) Add(ref m, skin[(int)(x.x + 0.5f)], x.z);
                if (x.w > 0f) Add(ref m, skin[(int)(x.y + 0.5f)], x.w);
                Vector3 p = m.MultiplyPoint3x4(v[i]);
                o.Pos[i] = p;
                o.Nrm[i] = m.MultiplyVector(n[i]).normalized;
                o.Layer[i] = i < l1.Count ? Mathf.RoundToInt(l1[i].x) : 0;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.x)) * 1099511628211UL;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.y)) * 1099511628211UL;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.z)) * 1099511628211UL;
            }
            foreach (int t in tris) h = (h ^ (uint)t) * 1099511628211UL;
            o.Hash = h;
            o.BakeMs = sw.Elapsed.TotalMilliseconds;
            return o;
        }

        static void Add(ref Matrix4x4 m, in Matrix4x4 b, float w)
        {
            if (!(w != 0f)) return;
            for (int e = 0; e < 16; e++) m[e] += b[e] * w;
        }

        // the profile key's place along the spine, in (fractional) joints
        float KeyJoint(int k)
        {
            FlowBody body = null;
            foreach (CreaturePart p in preview.parts) if (p is FlowBody f) body = f;
            return body.profile[k].t * (body.jointCount - 1);
        }

        // A handle moved / scaled in the scene (rig space = the rest pose's, metres at scale 1): its tunables from where it
        // is, in the frames of the rest pose it was placed on; then the rest pose rebuilt and every handle re-placed. Returns
        // whether any value changed.
        public bool MoveHandle(string id, Vector3 position, Vector3 scale)
        {
            TunerHandle h = Handle(id);
            if (Rest == null) return false;
            bool changed = false;
            switch (h.Kind)
            {
                case HandleKind.ProfileKey:
                {
                    int k = h.index;
                    changed |= SetSnapped(string.Format("PROFILE_{0}_HEIGHT", k), 0, position.y);
                    changed |= SetSnapped(string.Format("PROFILE_{0}_HALF_WIDTH", k), 0, 0.5f * scale.x);
                    changed |= SetSnapped(string.Format("PROFILE_{0}_HALF_HEIGHT", k), 0, 0.5f * scale.y);
                    break;
                }
                case HandleKind.Socket:
                {
                    // the right limb (side +1): the offset as authored (x not mirrored)
                    bool arm = h.Id == "ARM_SOCKET";
                    Vector3 off = ToJoint(JointOf(arm ? "ARM_JOINT" : "HIND_JOINT"), position);
                    if (arm)
                    {
                        changed |= SetSnapped("ARM_SOCKET_X", 0, off.x);
                        changed |= SetSnapped("ARM_SOCKET_Y", 0, off.y);
                        changed |= SetSnapped("ARM_SOCKET_Z", 0, off.z);
                    }
                    else for (int i = 0; i < 3; i++) changed |= SetSnapped("HIND_SOCKET", i, Comp(off, i));
                    break;
                }
                case HandleKind.Rest:
                {
                    // the rest is the point under joint + rotation x restOffset (flat ground: straight down). Solve the
                    // restOffset whose image lands over (x, z), keeping its y: v = (x - joint.x, vy, z - joint.z) in the
                    // world with vy such that (inverse rotation x v).y = restOffset.y.
                    bool arm = h.Id == "ARM_REST";
                    int j = JointOf(arm ? "ARM_JOINT" : "HIND_JOINT");
                    float roY = arm ? 0f : values["HIND_REST"][1];
                    Quaternion qi = Quaternion.Inverse(Rest.Rotations[j]);
                    Vector3 flat = new Vector3(position.x - Rest.Joints[j].x, 0f, position.z - Rest.Joints[j].z);
                    float upY = (qi * Vector3.up).y;
                    if (Mathf.Abs(upY) < 1e-4f) return false;
                    float vy = (roY - (qi * flat).y) / upY;
                    Vector3 ro = qi * (flat + Vector3.up * vy);
                    if (arm)
                    {
                        changed |= SetSnapped("ARM_REST_X", 0, ro.x);
                        changed |= SetSnapped("ARM_REST_Z", 0, ro.z);
                    }
                    else
                    {
                        changed |= SetSnapped("HIND_REST", 0, ro.x);
                        changed |= SetSnapped("HIND_REST", 2, ro.z);
                    }
                    break;
                }
                case HandleKind.ChainPoint:
                {
                    string C = h.chain.ToUpperInvariant();
                    bool start = h.index == 0;
                    Vector3 off = ToJoint(JointOf(C + (start ? "_JOINT" : "_END")), position);
                    for (int i = 0; i < 3; i++) changed |= SetSnapped(C + (start ? "_START" : "_END_OFFSET"), i, Comp(off, i));
                    break;
                }
                case HandleKind.ChainRadius:
                    changed |= SetSnapped(h.chain.ToUpperInvariant() + "_RADII", h.index, 0.5f * scale.x);
                    break;
                case HandleKind.Mass:
                {
                    // the offset in the bone's frame (the posed preview's, where it was placed), the radii from the scale
                    string M = "MASS_" + VesperTunables.Masses[h.index].ToUpperInvariant();
                    Vector3 off = SkinBones[MassBone(h.index)].inverse.MultiplyPoint3x4(position);
                    for (int i = 0; i < 3; i++) changed |= SetSnapped(M + "_OFFSET", i, Comp(off, i));
                    for (int i = 0; i < 3; i++) changed |= SetSnapped(M + "_RADII", i, 0.5f * Comp(scale, i));
                    break;
                }
            }
            if (changed) Rebuild();
            else Place(h);   // snap the handle back onto its value (a nudge, a locked axis)
            return changed;
        }

        // One component, rounded to the snap (Snap = 1e-4: 4 decimals, the nearest float to them); unchanged when the rounded
        // value is the current one (a nudge, a float round trip through the frames).
        bool SetSnapped(string name, int i, float x)
        {
            Tunable t = VesperTunables.Find(name);
            x = Mathf.Clamp((float)Math.Round(x, 4), t.Min, t.Max);
            float[] cur = values[name];
            if (x == cur[i]) return false;
            float[] nv = (float[])cur.Clone();
            nv[i] = x;
            values[name] = nv;
            return true;
        }
    }
}
