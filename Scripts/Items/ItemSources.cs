using System;
using System.Collections.Generic;
using UnityEngine;

// A handful of dry grass from the ground, wherever `grass` says some grows (0..1).
public sealed class GrassSource : IItemSource
{
    public Func<Vector3, float> grass; public Func<Vector3, float> wet = p => 0f; float _next; uint _seed;
    static readonly RaycastHit[] s_hits = new RaycastHit[8];
    public GrassSource(Func<Vector3, float> grass) { this.grass = grass; }
    public bool Aim(in Ray ray, float reach, out Pick pick)
    {
        pick = default; if (ray.direction.y > -0.2f) return false; int n = Physics.RaycastNonAlloc(ray, s_hits, reach, ~0, QueryTriggerInteraction.Ignore); int best = -1;
        for (int i = 0; i < n; i++) if (!(s_hits[i].collider is CharacterController) && (best < 0 || s_hits[i].distance < s_hits[best].distance)) best = i;
        if (best < 0 || s_hits[best].normal.y < 0.6f || s_hits[best].rigidbody != null || grass(s_hits[best].point) < 0.3f) return false;
        pick = new Pick { distance = s_hits[best].distance + 0.05f, point = s_hits[best].point, name = "dry grass", kind = ItemKind.Tinder, mass = 0.07f, small = true }; return true;
    }
    public Item Take(in Pick pick) { if (Time.time < _next) return null; _next = Time.time + 0.3f; return Item.DryGrass(0.10f + 0.6f * wet(pick.point), ++_seed); }
    public bool Chop(in Pick pick) => false;
}

// Things strewn over a scene.
public static class LooseItems
{
    // Stones on the ground round a place, none closer than `from`. The same for the same seed.
    public static void Stones(ItemWorld world, Func<float, float, float> ground, Vector3 middle, float from, float to, int count, uint seed, float small = 0.05f, float large = 0.12f)
    {
        for (uint i = 0; i < count; i++)
        {
            float H(uint k) => ItemMath.Hash01(seed + i * 131u, k); float size = Mathf.Lerp(small, large, H(3) * H(3) * 0.5f + H(3) * 0.5f); Vector3 p = Round(ground, middle, from, to, H(1), H(2));
            var it = Item.Stone(new Vector3(size, size * Mathf.Lerp(0.6f, 0.8f, H(4)), size * Mathf.Lerp(0.75f, 1f, H(5))), seed * 977u + i); StoneCamp.Any(it); p.y += it.half.y + 0.004f; world.Spawn(it, p, ItemMath.Turn(Vector3.up, 360f * H(6)));
        }
    }
    public static void Wood(ItemWorld world, Func<float, float, float> ground, Vector3 middle, float from, float to, int logs, int sticks, int twigs, int grass, float water, uint seed)
    {
        for (uint i = 0; i < logs + sticks + twigs + grass; i++)
        {
            float H(uint k) => ItemMath.Hash01(seed + i * 173u, k); Vector3 p = Round(ground, middle, from, to, H(1), H(2)); float yaw = 360f * H(3); Item it;
            if (i < logs) { float r = Mathf.Lerp(0.045f, 0.08f, H(4)); it = Item.Wood(Mathf.Lerp(0.6f, 1.5f, H(5)), r, r * 0.85f, water, seed + i); }
            else if (i < logs + sticks) { float r = Mathf.Lerp(0.010f, 0.022f, H(4)); it = Item.Wood(Mathf.Lerp(0.5f, 0.95f, H(5)), r, r * 0.6f, water, seed + i); }
            else it = i < logs + sticks + twigs ? Item.TwigBundle(water, seed + i) : Item.DryGrass(water * 0.8f, seed + i);
            p.y += (it.kind == ItemKind.Tinder ? it.half.y : it.radius) + 0.004f; world.Spawn(it, p, it.kind == ItemKind.Tinder ? ItemMath.Turn(Vector3.up, yaw) : ItemMath.Along(ItemMath.Ahead(yaw), 0f, 0f));
        }
    }
    static Vector3 Round(Func<float, float, float> ground, Vector3 m, float from, float to, float a, float b) { float r = Mathf.Sqrt(Mathf.Lerp(from * from, to * to, b)), x = m.x + Mathf.Cos(a * 6.2832f) * r, z = m.z + Mathf.Sin(a * 6.2832f) * r; return new Vector3(x, ground(x, z), z); }
}
