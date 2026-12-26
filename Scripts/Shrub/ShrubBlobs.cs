using System;
using System.Collections.Generic;
using UnityEngine;

// Leaf blobs (ShrubBuildSettings.leafBlobs): the crown a second time, as some dozens of lumpy balls that fill the same space as
// the leaves. They cast the leaves' shadows at every distance, and far away they stand for the leaves (ShrubSystem, blobFrom).
// Records and mesh are the volume core's (ShrubCore: 42 vertices, drawn by Shrub.shader _SHRUB_CORE with _ShrubBlob.x 1):
//   volumeRank   the leaf volume nearest its middle, rank 0
//   segmentT     the leaf pin nearest its middle: the cull sphere rides on it;  sizePetiole f16 reach round it
//   localPos     the middle, object space;  rollHash its hash
// Bind: a vertex rides on the pin of the leaf nearest it, so the blob moves in the wind exactly as its leaves do.
// Shape, 2 words a vertex: f16 metres from the middle | unorm8 baked shade | unorm8 how dense; the oct normal of the light.
// Managed code only: runs on the build's thread.
public static class ShrubBlobs
{
    public const int Most = 160;

    public static void Build(ShrubData d, ShrubBuildSettings s, uint seed)
    {
        ShrubSegment[] S = d.Segments; ShrubLeaf[] L = d.Leaves; ShrubLeafVolume[] V = d.Volumes;
        if (L == null || L.Length == 0) return;
        var mid = new Vector3[L.Length]; var foot = new Vector3[L.Length];
        for (int i = 0; i < L.Length; i++)
        {
            foot[i] = S[L[i].Segment].PointAt(L[i].T);
            mid[i] = foot[i] + ShrubPack.OctDecode(L[i].tipOct) * (L[i].PetioleLength + 0.5f * L[i].BladeLength);
        }
        // the volumes, gathered: farthest first until every one is within blobSize of a middle, then a few steps of k-means
        var vols = new List<int>(); var vc = new Vector3[V.Length];
        for (int v = 0; v < V.Length; v++)
        {
            if (V[v].leafCount <= 0) continue;
            Vector3 c = Vector3.zero; for (int i = V[v].firstLeaf; i < V[v].firstLeaf + V[v].leafCount; i++) c += mid[i];
            vc[v] = c / V[v].leafCount; vols.Add(v);
        }
        float size = Mathf.Max(0.02f, s.blobSize * d.Height);
        var at = new List<Vector3> { vc[vols[0]] }; var near = new float[V.Length]; var of = new int[V.Length];
        foreach (int v in vols) near[v] = float.MaxValue;
        while (at.Count < Most)
        {
            int far = -1; float most = size * size;
            foreach (int v in vols) { near[v] = Mathf.Min(near[v], (vc[v] - at[at.Count - 1]).sqrMagnitude); if (near[v] > most) { most = near[v]; far = v; } }
            if (far < 0) break;
            at.Add(vc[far]);
        }
        for (int step = 0; step < 5; step++)
        {
            var sum = new Vector4[at.Count];
            foreach (int v in vols)
            {
                float best = float.MaxValue;
                for (int k = 0; k < at.Count; k++) { float q = (vc[v] - at[k]).sqrMagnitude; if (q < best) { best = q; of[v] = k; } }
                float w = V[v].leafCount; sum[of[v]] += new Vector4(vc[v].x * w, vc[v].y * w, vc[v].z * w, w);
            }
            for (int k = 0; k < at.Count; k++) if (sum[k].w > 0f) at[k] = (Vector3)sum[k] / sum[k].w;
        }
        var own = new List<int>[at.Count]; for (int k = 0; k < own.Length; k++) own[k] = new List<int>();
        foreach (int v in vols) for (int i = V[v].firstLeaf; i < V[v].firstLeaf + V[v].leafCount; i++) own[of[v]].Add(i);

        var cores = new List<ShrubLeaf>(); var bind = new List<uint>(); var shape = new List<uint>(); var r = new float[ShrubCore.Vertices]; var ends = new List<float>();
        foreach (List<int> mine in own)
        {
            if (mine.Count == 0) continue;
            Vector3 c = Vector3.zero; foreach (int i in mine) c += mid[i]; c /= mine.Count;
            float mean = 0f, area = 0f; foreach (int i in mine) { mean += (mid[i] - c).magnitude; area += 0.5f * L[i].BladeLength * L[i].BladeLength; } mean /= mine.Count;
            int pin = Nearest(mine, foot, c);
            // out to where the leaves end, that way: the farthest seventh of them in a cone; where there are none, drawn in
            for (int vid = 0; vid < ShrubCore.Vertices; vid++)
            {
                Vector3 dir = ShrubCore.Dir(vid); ends.Clear();
                foreach (int i in mine) { Vector3 q = mid[i] - c; float m = q.magnitude; if (Vector3.Dot(q, dir) > 0.86f * m) ends.Add(m + 0.25f * L[i].BladeLength); }
                ends.Sort(); float drawn = 0.45f * mean;
                r[vid] = ends.Count == 0 ? drawn : Mathf.Lerp(drawn, ends[Mathf.Min(ends.Count - 1, (int)(0.86f * ends.Count))], Mathf.Clamp01(ends.Count / 4f));
            }
            float outline = 0f; for (int vid = 0; vid < ShrubCore.Vertices; vid++) outline += r[vid] * r[vid]; outline /= ShrubCore.Vertices;
            // leaves lie every way: half their area is what one sees of them
            float dense = 1f - Mathf.Exp(-0.5f * area * s.blobDensity / Mathf.Max(Mathf.PI * outline, 1e-6f)), reach = 0f;
            uint hash = ShrubCore.Hash(seed ^ 0xB10Bu, (uint)cores.Count); int vol = L[pin].Volume;
            Vector3 ride = foot[pin], lobe = d.VolumeLobes != null && vol < d.VolumeLobes.Length ? (Vector3)d.VolumeLobes[vol] : d.Bounds.center;
            for (int vid = 0; vid < ShrubCore.Vertices; vid++)
            {
                Vector3 dir = ShrubCore.Dir(vid), x = c + dir * r[vid]; int leaf = Nearest(mine, foot, x);
                bind.Add(L[leaf].segmentT); reach = Mathf.Max(reach, (x - ride).magnitude);
                float shade = 0f, sum = 1e-4f;
                foreach (int i in mine) { float w = 1f / (0.02f * outline + (mid[i] - x).sqrMagnitude); w *= w; shade += w * ShrubLeafShapes.CloudAo(L[i].Hash16); sum += w; }
                Vector3 crown = x - lobe; crown = crown.sqrMagnitude > 1e-8f ? crown.normalized : dir;
                Vector3 n = (dir * (1f - 0.5f * s.crownNormalBlend) + crown * s.crownNormalBlend).normalized;
                shape.Add((uint)ShrubPack.FloatToHalf(r[vid]) | ShrubPack.Unorm(shade / sum, 8) << 16 | ShrubPack.Unorm(dense, 8) << 24); shape.Add(ShrubPack.OctEncode(n));
            }
            cores.Add(new ShrubLeaf
            {
                volumeRank = (uint)vol & 0xFFFFu, segmentT = L[pin].segmentT, localPos = c,
                sizePetiole = ShrubPack.FloatToHalf(reach * 1.15f + 0.05f), tipOct = 0u, rollHash = hash,      // a share more: its twigs swing against each other
            });
        }
        d.Cores = cores.ToArray(); d.CoreBind = bind.ToArray(); d.CoreShape = shape.ToArray(); d.Blobs = true;
    }

    static int Nearest(List<int> of, Vector3[] p, Vector3 to)
    {
        int best = of[0]; float least = float.MaxValue;
        foreach (int i in of) { float q = (p[i] - to).sqrMagnitude; if (q < least) { least = q; best = i; } }
        return best;
    }

    public static Vector3 Vertex(ShrubData d, int blob, int vid) =>
        d.Cores[blob].localPos + ShrubCore.Dir(vid) * ShrubPack.HalfToFloat((ushort)(d.CoreShape[2 * (blob * ShrubCore.Vertices + vid)] & 0xFFFFu));
}
