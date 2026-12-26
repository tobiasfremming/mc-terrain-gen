using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Needs Unity: the colliders as they are cooked.
    public class ItemColliderTests
    {
        // PhysX makes do with part of a stone over 255 faces. Real stones and the flint, cooked: no complaint, and close to what is seen.
        [Test] public void Colliders_StayUnderTheLimit()
        {
            int bad = 0; string said = ""; void Hear(string s, string _, LogType k) { if (k != LogType.Log) { bad++; said = s; } } Application.logMessageReceived += Hear; var root = new GameObject("items"); var mat = new Material(Shader.Find("Hidden/InternalErrorShader")); var made = new System.Collections.Generic.List<Item>();
            try
            {
                for (uint i = 0; i < 24; i++) { float s = Mathf.Lerp(0.05f, 0.12f, ItemMath.Hash01(i, 3)); made.Add(i == 0 ? Item.Flintstone() : Item.Stone(new Vector3(s, 0.7f * s, 0.85f * s), i)); }
                made.Add(Item.Wood(1.2f, 0.06f, 0.05f, 0.15f)); made.Add(Item.Wood(0.8f, 0.015f, 0.01f, 0.12f)); made.Add(Item.TwigBundle(0.1f)); made.Add(Item.DryGrass(0.1f));
                foreach (var it in made)
                {
                    var b = ItemBody.Make(it, Vector3.zero, Quaternion.identity, mat, root.transform);
                    foreach (var c in b.GetComponentsInChildren<Collider>())
                    {
                        if (!(c is MeshCollider m)) { Assert.IsInstanceOf<CapsuleCollider>(c, it.name); continue; }
                        Assert.IsTrue(m.convex); Assert.LessOrEqual(m.sharedMesh.vertexCount, ItemHull.MostCorners); Assert.Less(m.sharedMesh.triangles.Length / 3, 200, it.name); Vector3 seen = it.mesh.bounds.size, felt = m.sharedMesh.bounds.size; for (int k = 0; k < 3; k++) Assert.AreEqual(seen[k], felt[k], 1e-4f, "as large as it looks");
                    }
                }
                Assert.AreEqual(0, bad, said);
            }
            finally { Application.logMessageReceived -= Hear; Object.DestroyImmediate(root); foreach (var it in made) { if (it.ownsMesh) Object.DestroyImmediate(it.mesh); Object.DestroyImmediate(it.hull); } Object.DestroyImmediate(mat); }
        }
    }
}
