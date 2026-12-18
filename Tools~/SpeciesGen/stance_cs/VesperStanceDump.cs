// VesperStance's dump (compiled into the offline harness with -p:HarnessExtra=<this folder>; the tree's harness build is
// untouched): one [Test] that writes, for the species in VSD_SPECIES (default Vesper), into VSD_OUT:
//   bind.obj      the drawn mesh as meshed, in the bind (the stance) - "v x y z layer" and "f a b c" (1-based)
//   <pose>.obj    the drawn mesh skinned as the renderer does (helpers, four bones, DQS) in each pose: stand (1 s x sqrt s
//                 standing), walkA / walkB / walkC (3, 3.4, 3.8 s x sqrt s into WalkAround), glide (the first gliding
//                 tick 3 s x sqrt s into the air), down (mid downstroke: the stroke angle crossing 0 going down)
//   bones.json    the bind's bone matrices (bind) and the stand's (stand), the bone ranges, the spine joints
// Every pose is at scale 1 about the girdle's ground point, heading +z (the bind as it is). Seed 1.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using CreatureKit;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests.VesperStance
{
    public class VesperStanceDump
    {
        static readonly CultureInfo ci = CultureInfo.InvariantCulture;
        static string F(float x) => x.ToString("0.#####", ci);
        static string Env(string k, string d) { string v = Environment.GetEnvironmentVariable(k); return string.IsNullOrEmpty(v) ? d : v; }

        static void Obj(string path, Vector3[] pos, Vector2[] uv1, int[] tris, Matrix4x4 to)
        {
            var sb = new StringBuilder();
            int bad = 0;
            for (int i = 0; i < pos.Length; i++)
            {
                Vector3 p = to.MultiplyPoint3x4(pos[i]);
                if (!(Math.Abs(p.x) + Math.Abs(p.y) + Math.Abs(p.z) < 1e6f)) { bad++; p = Vector3.zero; }
                sb.Append("v ").Append(F(p.x)).Append(' ').Append(F(p.y)).Append(' ').Append(F(p.z)).Append(' ').Append(Mathf.RoundToInt(uv1[i].x)).Append('\n');
            }
            for (int k = 0; k < tris.Length; k += 3) sb.Append("f ").Append(tris[k] + 1).Append(' ').Append(tris[k + 1] + 1).Append(' ').Append(tris[k + 2] + 1).Append('\n');
            File.WriteAllText(path, sb.ToString());
            Console.WriteLine($"vsd: {Path.GetFileName(path)} {pos.Length} vertices{(bad > 0 ? $", {bad} NaN / huge" : "")}");
        }

        static void Bones(StringBuilder js, string name, Matrix4x4[] m, Matrix4x4 to)
        {
            js.Append("  \"").Append(name).Append("\": [");
            for (int b = 0; b < m.Length; b++)
            {
                Matrix4x4 x = to * m[b];
                js.Append('[');
                for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) js.Append(F(x[r, c])).Append(r == 2 && c == 3 ? "" : ",");
                js.Append(']').Append(b + 1 < m.Length ? "," : "");
            }
            js.Append("],\n");
        }

        [Test]
        public void Dump()
        {
            string name = Env("VSD_SPECIES", "Vesper"), dir = Env("VSD_OUT", ".");
            Directory.CreateDirectory(dir);
            CreatureSpecies sp = CreatureKitAssets.Load(name);
            Assert.IsNotNull(sp, "no species asset " + name);
            var d = CreatureImplicitSkinTests.DrawnOf(sp);
            Obj(Path.Combine(dir, "bind.obj"), d.pos, d.uv1, d.tris, Matrix4x4.identity);
            var js = new StringBuilder("{\n");
            var bind = new Matrix4x4[d.bind.Length];
            for (int b = 0; b < bind.Length; b++) bind[b] = d.bind[b].inverse;
            Bones(js, "bind", bind, Matrix4x4.identity);

            var r = new CreatureCommandBrainTests.Rig(sp, null, 1);
            var bones = new Matrix4x4[sp.BoneCount];
            var pos = new Vector3[d.pos.Length]; var nrm = new Vector3[d.pos.Length];
            float s = r.sim.SizeScale;
            int g = r.sim.Flight.Girdle;
            void Take(string pose)
            {
                r.sim.WriteBoneWorld(bones, 0);
                Matrix4x4[] rb = CreatureImplicitSkinTests.RendererBones(d, bones);
                CreatureImplicitSkinTests.SkinCpu(d, rb, pos, nrm);
                Vector3 o = r.sim.Joints[g]; o.y = 0f;
                Vector3 fwd = Vector3.ProjectOnPlane(r.sim.Rotations[g] * Vector3.forward, Vector3.up);
                Quaternion inv = Quaternion.Inverse(Quaternion.LookRotation(fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward, Vector3.up));
                Matrix4x4 to = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.one / s) * Matrix4x4.TRS(Vector3.zero, inv, Vector3.one) * Matrix4x4.TRS(-o, Quaternion.identity, Vector3.one);
                Obj(Path.Combine(dir, pose + ".obj"), pos, d.uv1, d.tris, to);
                Bones(js, pose, bones, to);
                Console.WriteLine($"vsd: {pose} {r.State}");
            }
            r.Run(1f); Take("stand");
            r.brain.Command(CreatureCommand.WalkAround);
            r.Run(3f); Take("walkA");
            r.Run(0.4f); Take("walkB");
            r.Run(0.4f); Take("walkC");
            string e = r.Airborne();
            if (e != null) Console.WriteLine("vsd: " + e);
            else
            {
                int n = Mathf.CeilToInt(6f * r.T * 60f);
                bool glide = false, down = false;
                float prev = r.sim.Flight.Wings.PosedAngle(0);
                for (int i = 0; i < n && !(glide && down); i++)
                {
                    r.Tick();
                    float a = r.sim.Flight.Wings.PosedAngle(0);
                    if (!glide && r.sim.Flight.Model.Gliding) { Take("glide"); glide = true; }
                    if (!down && !r.sim.Flight.Model.Gliding && prev > 0f && a <= 0f) { Take("down"); down = true; }
                    prev = a;
                }
            }
            // the section outlines F3 draws (ImplicitSkin.Outlines), on the bind's bones: world polylines
            ImplicitSkin.Outline[] outl = ImplicitSkin.Outlines(sp);
            js.Append("  \"outlines\": [");
            for (int i = 0; i < outl.Length; i++)
            {
                js.Append('[');
                Matrix4x4 bm = bind[outl[i].bone];
                for (int k = 0; k < outl[i].local.Length; k++)
                {
                    Vector3 p = bm.MultiplyPoint3x4(outl[i].local[k]);
                    js.Append($"[{F(p.x)},{F(p.y)},{F(p.z)}]").Append(k + 1 < outl[i].local.Length ? "," : "");
                }
                js.Append(']').Append(i + 1 < outl.Length ? "," : "");
            }
            js.Append("],\n");
            js.Append("  \"ranges\": [");
            BoneRange[] rs = sp.Compiled.Runtime.Layout.Ranges;
            for (int i = 0; i < rs.Length; i++) js.Append($"\"{rs[i]}\"").Append(i + 1 < rs.Length ? ", " : "");
            js.Append("],\n  \"joints\": ").Append(sp.JointCount).Append("\n}\n");
            File.WriteAllText(Path.Combine(dir, "bones.json"), js.ToString());
        }
    }
}
