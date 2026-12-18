using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class CreatureReferenceOverlayTests
    {
        static Vector3[] Points()
        {
            return new[]
            {
                new Vector3(0.1f, -1.72f, 2.5f), new Vector3(-0.62f, 0.35f, 1.55f), new Vector3(0.03f, -0.42f, 1.82f),
                new Vector3(-0.49f, 0.24f, 0.45f), new Vector3(0.14f, -0.85f, 1.1f), new Vector3(0.9f, 0.3f, -0.2f),
                new Vector3(-1.1f, 1.2f, 0.7f),
            };
        }

        [Test] public void FitSimilarity_RecoversKnownTransform()
        {
            Vector3[] from = Points(), to = new Vector3[from.Length];
            Matrix4x4 known = Matrix4x4.TRS(new Vector3(3f, -1f, 2f), Quaternion.Euler(30f, 70f, -50f), Vector3.one * 0.5f);
            for (int i = 0; i < from.Length; i++) to[i] = known.MultiplyPoint3x4(from[i]);
            Matrix4x4 m = CreatureReferenceOverlay.FitSimilarity(from, to, out float rms);
            Assert.Less(rms, 1e-4f);
            for (int i = 0; i < from.Length; i++) Assert.Less((m.MultiplyPoint3x4(from[i]) - to[i]).magnitude, 1e-4f);
            Assert.AreEqual(0.5f, m.lossyScale.x, 1e-4f);
        }

        [Test] public void FitSimilarity_RecoversMirroredTransform()
        {
            Vector3[] from = Points(), to = new Vector3[from.Length];
            Matrix4x4 known = Matrix4x4.TRS(new Vector3(-2f, 1f, 0.5f), Quaternion.Euler(-20f, 110f, 15f), Vector3.one * 0.5f) * Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
            for (int i = 0; i < from.Length; i++) to[i] = known.MultiplyPoint3x4(from[i]);
            CreatureReferenceOverlay.FitSimilarity(from, to, out float rms);
            Assert.Less(rms, 1e-4f);
        }
    }
}
