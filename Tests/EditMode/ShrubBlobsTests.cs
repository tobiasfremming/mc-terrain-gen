using LSystems;
using NUnit.Framework;
using UnityEngine;

// Leaf blobs (ShrubBlobs): they stand where the leaves are, ride on the leaves' own twigs and are the same every time
public class ShrubBlobsTests
{
    static ShrubData Box(bool blobs)
    {
        PlantModel m = PlantBook.Find("Box");
        Assert.IsTrue(LSystemParser.TryParse(TreeGrammar.Compose(m.recipe), out var g, out _));
        var s = new ShrubBuildSettings();
        TreeGenerator.Tune(s, m.recipe); m.Tune(s); s.leafBlobs = blobs;
        return ShrubBuild.BuildMaths(new ShrubBuild.BuildJob { grammar = g, iterations = g.DefaultIterations, settings = s, leafShape = ShrubLeafShape.Lanceolate, seed = 1, name = "Box" });
    }

    [Test]
    public void BlobsFillTheLeavesSpace()
    {
        ShrubData d = Box(true), again = Box(true), without = Box(false);
        Assert.IsTrue(d.Blobs); Assert.IsFalse(without.Blobs); Assert.AreEqual(0, without.Cores.Length);
        Assert.AreEqual(without.Leaves.Length, d.Leaves.Length);
        Assert.That(d.Cores.Length, Is.InRange(8, ShrubBlobs.Most));
        Assert.AreEqual(d.Cores.Length * ShrubCore.Vertices, d.CoreBind.Length);
        Assert.AreEqual(2 * d.CoreBind.Length, d.CoreShape.Length);
        CollectionAssert.AreEqual(d.CoreShape, again.CoreShape);
        ShrubSystemCpu.RestBounds(d, out Vector3 centre, out Vector3 extents);
        var box = new Bounds(centre, 2f * extents + 0.01f * Vector3.one);
        for (int b = 0; b < d.Cores.Length; b++)
        {
            Vector3 pin = d.Segments[d.Cores[b].Segment].PointAt(d.Cores[b].T);
            for (int v = 0; v < ShrubCore.Vertices; v++)
            {
                Vector3 p = ShrubBlobs.Vertex(d, b, v);
                Assert.IsTrue(box.Contains(p), "blob " + b + " leaves the plant's box");
                Assert.LessOrEqual((p - pin).magnitude, d.Cores[b].BladeLength, "blob " + b + " leaves its cull sphere");
                Assert.Less(ShrubCore.BindSegment(d.CoreBind[b * ShrubCore.Vertices + v]), d.Segments.Length);
            }
        }
    }
}
