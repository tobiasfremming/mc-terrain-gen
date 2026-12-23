using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
// Digging remembers the rock (ProbeMemory, TerrainModificationCache._rock). It must come to exactly what it comes to without.
public class DigMemoryTests
{
    sealed class Hills : DensityField
    {
        public int asked;
        public override float Sample(Vector3 p, float fw) { System.Threading.Interlocked.Increment(ref asked); return 1.3f * Mathf.Sin(p.x * 0.7f) + Mathf.Cos(p.z * 0.9f + p.x * 0.2f) - p.y + 4f; }
    }
    static ChunkMeshJob Job(DensityField field, ProbeMemory memory) => new ChunkMeshJob { origin = Vector3.zero, cells = new Vector3Int(16, 16, 16), cellSize = 0.5f, renderField = field, physicsField = field, modsOverlapChunk = true, probes = memory };

    [Test] public void A_dug_chunk_is_the_same_with_and_without_memory()
    {
        var rock = ScriptableObject.CreateInstance<Hills>(); var edits = new TerrainModificationCache(0.5f); var field = ModifiedDensityField.Create(rock, edits); var memory = new ProbeMemory();
        try
        {
            int first = 0;
            for (int bite = 0; bite < 6; bite++)
            {
                edits.Shape(new Vector3(4f, 4.5f - 0.2f * bite, 4f), 1.5f, bite == 4 ? -0.3f : 0.3f, rock, 0f);
                var with = Job(field, memory); rock.asked = 0; ChunkMesher.Build(with); int asked = rock.asked; var without = Job(field, null); ChunkMesher.Build(without);
                Assert.IsNull(with.error); Assert.Greater(with.vertexCount, 200); Assert.AreEqual(without.vertexCount, with.vertexCount);
                for (int k = 0; k < with.vertexCount; k++) { Assert.IsTrue(with.packedVerts[k].position == without.packedVerts[k].position); Color a = with.packedVerts[k].color, b = without.packedVerts[k].color; Assert.IsTrue(a.r == b.r && a.g == b.g && a.a == b.a, "vertex " + k + " after bite " + bite); }
                int grid = 19 * 19 * 19; if (bite == 0) first = asked - grid; else Assert.Less(asked - grid, first / 2, "looks at the rock for shading, bite " + bite);
            }
        }
        finally { Object.DestroyImmediate(field); Object.DestroyImmediate(rock); }
    }

    [Test] public void Digging_again_in_one_place_asks_the_rock_once()
    {
        var rock = ScriptableObject.CreateInstance<Hills>(); var other = ScriptableObject.CreateInstance<Hills>(); var edits = new TerrainModificationCache(0.5f);
        try
        {
            edits.Shape(new Vector3(4f, 4f, 4f), 1.5f, 0.2f, rock, 0f); Assert.Greater(rock.asked, 50); rock.asked = 0; edits.Shape(new Vector3(4f, 4f, 4f), 1.5f, 0.2f, rock, 0f); Assert.AreEqual(0, rock.asked);
            edits.CarveSphere(new Vector3(4f, 4f, 4f), 1f, other, 0f); Assert.Greater(other.asked, 20, "another rock is asked afresh");
            other.asked = 0; TerrainTuning.NotifyChanged(); edits.CarveSphere(new Vector3(4f, 4f, 4f), 1f, other, 0f); Assert.Greater(other.asked, 20, "and one that has been changed");
        }
        finally { Object.DestroyImmediate(rock); Object.DestroyImmediate(other); }
    }
}
}
