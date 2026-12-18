// A debug probe (VesperStance): the Vesper skin mesh's open edges - where they are, and the dominant primitive (kind,
// part) at each.
using System;
using System.Collections.Generic;
using CreatureKit;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests.VesperStance
{
    public class VesperFieldProbe
    {
        [Test]
        public void Probe()
        {
            CreatureSpecies sp = CreatureKitAssets.Load("Vesper").Compiled.Runtime;
            SkinMesh mesh = ImplicitSkin.Bake(sp, out SkinField f);
            var count = new Dictionary<long, int>();
            int[] t = mesh.Tris;
            for (int i = 0; i < t.Length; i += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = t[i + e], b = t[i + (e + 1) % 3];
                    long k = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    count[k] = count.TryGetValue(k, out int c) ? c + 1 : 1;
                }
            int open = 0;
            foreach (var kv in count)
                if (kv.Value != 2)
                {
                    int a = (int)(kv.Key >> 32);
                    int d = mesh.dominantPrim[a];
                    if (open++ < 64) Console.WriteLine($"vfp: open at {mesh.Pos[a]} prim {d} kind {f[d].kind} part {f[d].part} bones {f[d].boneA}-{f[d].boneB}");
                }
            Console.WriteLine($"vfp: {open} open edges of {count.Count}");
        }
    }
}
