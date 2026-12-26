using System;
using UnityEngine;

// The stones of a camp: a kind for every loose stone, and a small heap to begin with.
public static class StoneCamp
{
    // For the stones that lie about anyway (LooseItems.Stones). Two of three are granite, as in a stream bed.
    public static Item Any(Item it) { float r = ItemMath.Hash01(it.seed, 77u); return StoneMeshes.Give(it, r < 0.55f ? "Granite" : r < 0.82f ? "Sandstone" : "Basalt"); }

    // Flint and basalt to chip, granite to strike with: a heap beside the camp's middle, a few more round it.
    public static void Strew(ItemWorld world, Func<float, float, float> ground, Vector3 middle, uint seed)
    {
        string[] heap = { "Flint", "Flint", "Flint", "Basalt", "Basalt", "Granite", "Granite", "Sandstone" };
        for (uint i = 0; i < 16; i++)
        {
            float H(uint k) => ItemMath.Hash01(seed * 61u + i, k); bool near = i < heap.Length; string kind = near ? heap[i] : H(1) < 0.6f ? "Flint" : "Basalt"; float half = kind == "Granite" ? Mathf.Lerp(0.038f, 0.048f, H(2)) : Mathf.Lerp(0.05f, 0.074f, H(2)), a = 6.2832f * H(3), r = near ? 0.12f + 0.3f * H(4) : Mathf.Lerp(2f, 6f, H(4));
            Vector3 p = middle + (near ? new Vector3(1.5f, 0f, -1.6f) : Vector3.zero) + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r; var it = StoneMeshes.New(kind, half, seed * 131u + i); p.y = ground(p.x, p.z) + it.half.y + 0.004f + (near ? 0.05f * i : 0f); world.Spawn(it, p, ItemMath.Turn(Vector3.up, 360f * H(5)));
        }
    }
}
