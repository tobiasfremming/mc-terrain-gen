using System.Collections.Generic;
using UnityEngine;

// Crystal cave (docs/superpowers/specs/2026-12-19-crystal-cave-design.md, Task 1): a rare flavour of node
// cavern (pCrystal of the caverns), a modest, slightly elongated chamber the quartz crystals (CaveCrystals)
// line. It keeps everything a node cavern has (its passages and attach points, its CPU/GPU carve: the
// primitive is an ordinary kCavern one, so DensityCaves.hlsl evaluates it unchanged) and drops the rest:
//   - a fixed size: radii (15, 7, 7.5), elongated along its trunk passage (NodeBasis), floor 0.55 ry under
//     the level, a flat slab ceiling 0.75 ry over it: 9.1 m floor to ceiling, ~30 x 15 m in plan;
//   - no lake, skylight or cliff mouth, no lobes (AddNodePrims), no dipping floor;
//   - n2 = 1, as a lobe: it never hosts speleothems (no stalactites, stalagmites or boulders in the field),
//     and CaveDripstones skips it (Scan: no cavern site; gallery sites stop short of it), so the crystals have
//     the walls to themselves.
// Flat worlds only (ruling 2026-12-19): the crystal fill scans the flat world, so a planet frame gets none
// (pCrystal is 0 there) rather than bare chambers.
// Hash salts 80-86 of the node hash are reserved for crystal use (80: the roll).
public sealed partial class CaveNetwork
{
    // The chamber's semi-axes (local e1, up, e2): 30 x 15 m in plan, the floor at -0.55 ry.
    public static readonly Vector3 CrystalRadii = new Vector3(15f, 7f, 7.5f);

    const float kCrystalFloorFrac = 0.55f;   // floor at the level altitude - 0.55 ry (as every node cavern)
    const float kCrystalSlabFrac = 0.75f;    // slab ceiling at + 0.75 ry: 0.55 + 0.75 = 1.3 ry = 9.1 m

    float pCrystal;   // effective: 0 on a planet frame

    // (frame is set before this runs: the constructor's first line)
    float EffectiveCrystal(CaveSettings s) => frame.planet ? 0f : Mathf.Clamp01(s.pCrystal);

    void InitCrystal(CaveSettings s) => pCrystal = EffectiveCrystal(s);

    bool CrystalSettingsMatch(CaveSettings s) => EffectiveCrystal(s) == pCrystal;

    // CaveDripstones' gallery sites: no cluster centre within this plan distance of a crystal node (warped space,
    // as the passage centreline): 1.1 x the chamber's long radius (its shape bound) plus a gallery cluster's
    // largest spread (4 m), so no dripstone of a passage reaches into the chamber.
    public static float CrystalKeepOut => 1.1f * CrystalRadii.x + 4f;

    // True if warped-space point p is within CrystalKeepOut (plan) of a crystal end of e.
    public static bool NearCrystalEnd(in CaveEdge e, Vector3 p)
    {
        float k2 = CrystalKeepOut * CrystalKeepOut;
        if (e.a.crystal && PlanDist2(e.a.pos, p) < k2) return true;
        return e.b.crystal && PlanDist2(e.b.pos, p) < k2;
    }

    static float PlanDist2(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return dx * dx + dz * dz; }

    // TryGetNode, after the cavern radii: a cavern becomes a crystal cave with probability pCrystal.
    void ApplyCrystal(ref CaveNode n, uint h, float lvlAlt)
    {
        if (pCrystal <= 0f || U01(Salt(h, 80u, seed)) >= pCrystal) return;
        n.crystal = true;
        n.lake = n.skylight = n.entrance = false;
        n.radii = CrystalRadii;
        n.floorAlt = lvlAlt - kCrystalFloorFrac * CrystalRadii.y;
    }

    // MakeCavern, after FloorSafeSeed: a bare, flat chamber.
    void CrystalPrim(in CaveNode n, ref Prim p)
    {
        p.n2 = 1f;                 // never a speleothem host (CPU prims[i].n2 == 0f, GPU P.n2 == 0.0)
        p.lake = Vector3.zero;
        p.b = p.a + new Vector3(kCrystalSlabFrac * CrystalRadii.y, 0f, 0f);   // flat slab ceiling, level floor (no dip)
        p.s0 = p.len = 0f;         // no bare-cell list (FloorSafeSeed): nothing stands on the floor anyway
        p.r = p.y1 = 0f;
    }

    // The crystal caves whose node lies within `radius` (plan) of `centre`, nearest first (flat world: a plan
    // scan of the shell cells, y = round(shellAlt / cellSize) +- 2).
    public void CrystalCavernsNear(Vector2 centre, float radius, List<CaveNode> into)
    {
        if (frame.planet || pCrystal <= 0f || pCavern <= 0f || radius < 0f) return;
        int start = into.Count;
        int x0 = Mathf.FloorToInt((centre.x - radius) / cellSize), x1 = Mathf.FloorToInt((centre.x + radius) / cellSize);
        int z0 = Mathf.FloorToInt((centre.y - radius) / cellSize), z1 = Mathf.FloorToInt((centre.y + radius) / cellSize);
        int cy = Mathf.RoundToInt(shellAlt / cellSize);
        for (int z = z0; z <= z1; z++)
            for (int y = cy - 2; y <= cy + 2; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!TryGetNode(new Vector3Int(x, y, z), out var n) || !n.crystal) continue;
                    if (new Vector2(n.pos.x - centre.x, n.pos.z - centre.y).magnitude <= radius) into.Add(n);
                }
        // nearest first, in place (a handful of nodes: insertion sort, no allocation); ties by cell
        for (int i = start + 1; i < into.Count; i++)
        {
            var n = into[i];
            float d = PlanDist2(n.pos, new Vector3(centre.x, 0f, centre.y));
            int j = i - 1;
            for (; j >= start; j--)
            {
                float dj = PlanDist2(into[j].pos, new Vector3(centre.x, 0f, centre.y));
                if (dj < d || (dj == d && !CellLess(n.cell, into[j].cell))) break;
                into[j + 1] = into[j];
            }
            into[j + 1] = n;
        }
    }

    // Test hook: a crystal node's cavern primitive (n2, lake, slab = b - a) and how many lobes AddNodePrims gives it.
    internal void CrystalPrimForTest(in CaveNode n, out float n2, out Vector3 lake, out Vector3 slab, out int lobes)
    {
        var P = MakeCavern(n);
        n2 = P.n2; lake = P.lake; slab = P.b - P.a;
        var list = new List<Prim>(8);
        AddNodePrims(n, list);
        lobes = 0;
        for (int i = 0; i < list.Count; i++) if (list[i].kind == kCavern) lobes++;
        if (n.cavern) lobes--;   // the main cavern itself
    }
}
