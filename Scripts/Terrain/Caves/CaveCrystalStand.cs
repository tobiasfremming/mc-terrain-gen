using System.Collections.Generic;
using UnityEngine;

// Crystal cave, final review I1: where CaveLab's F2 (and F5 on a crystal node) puts the player in a crystal chamber.
// The crystals are not in the density field, so the field-only stand (CaveLab.FindStandPoint, a column at the node's
// WARPED plan position, 1-8 m off the chamber's centre) landed the player inside a crystal's capsule in a third of
// the chambers. Here:
//   - the candidate columns: first the chamber's centre (CaveNetwork.Unwarped(n.pos), the end of every walk lane,
//     which CaveCrystalPlacer keeps 1.4 m clear at the real floor + 1), then along the walk lanes (its KeepOuts),
//     then on rings round the centre;
//   - in each: the first floor down from under the slab ceiling, the player's centre StandClearance over it, air at
//     the feet, the middle and the head (CaveLab.IsStandable's rule), and no crystal within the controller's radius
//     of the controller's whole drop, from where it lands to where it stands on the floor. A crystal counts at its
//     full radius: the outer bound of its mesh and of its 0.9 r capsule (CaveCrystals.CapsuleRadius), so the player
//     neither stands inside quartz nor gets shoved by a capsule built round him;
//   - the look: along the chamber's long axis e1 (NodeBasis), toward its farther end.
// Pure math on the calling thread (the offline runner and the EditMode tests drive it).
internal static class CaveCrystalStand
{
    public const float StandClearance = 2f;      // CaveLab.StandClearance: the centre over the floor (controller height 2)
    public const float ControllerHeight = 2f;    // PlayerBootstrap's CharacterController
    public const float ControllerRadius = 0.5f;  // its 0.45, plus 5 cm
    const float kTop = 8f;        // the columns start this far over floorAlt (the slab ceiling is at 9.1 m) ...
    const float kBottom = 12f;    // ... and look down to this far under it (pits)
    const float kStep = 0.5f;
    const float kLaneStep = 1f;   // candidate spacing along a walk lane (m)
    static readonly float[] kRings = { 1.5f, 3f, 4.5f, 6f, 8f };

    // A player centred at p (height 2) has air at the feet, the middle and the head (CaveLab.IsStandable).
    public static bool IsStandable(DensityField f, Vector3 p)
        => f.Sample(p - Vector3.up * (StandClearance - 0.3f)) < 0f && f.Sample(p) < 0f && f.Sample(p + Vector3.up * 0.8f) < 0f;

    // The stand in crystal node n, clear of `crystals` (the node's, CaveCrystalPlacer.Place or its built site).
    // False if no candidate column is standable and clear: the caller skips the site.
    public static bool Find(DensityField f, CaveNetwork net, in CaveNode n, IReadOnlyList<CaveCrystal> crystals, out Vector3 pos, out Vector3 look)
    {
        pos = look = default;
        if (ReferenceEquals(f, null) || net == null) return false;
        Vector3 c = net.Unwarped(n.pos, 1f);
        net.NodeBasis(n, out Vector3 e1, out _, out _);
        e1.y = 0f;
        e1 = e1.sqrMagnitude > 1e-8f ? e1.normalized : Vector3.right;
        foreach (var q in Candidates(net, n, c))
        {
            if (!Column(f, n, q.x, q.z, out float floorY)) continue;
            var p = new Vector3(q.x, floorY + StandClearance, q.z);
            if (!IsStandable(f, p) || !Clear(crystals, p, floorY)) continue;
            pos = p;
            Vector3 d = new Vector3(p.x - c.x, 0f, p.z - c.z);
            Vector3 dir = Vector3.Dot(d, e1) > 0f ? -e1 : e1;   // toward the farther end of the long axis
            look = p + dir * 10f;
            return true;
        }
        return false;
    }

    // No crystal (at its full radius) within ControllerRadius of the controller's drop: its lower sphere's centre on
    // the floor (floorY + R) up to its upper sphere's centre where it lands (landing + H/2 - R).
    public static bool Clear(IReadOnlyList<CaveCrystal> crystals, Vector3 landing, float floorY)
        => Overlaps(crystals, landing, floorY) < 0;

    // The first crystal that overlaps the controller's drop (see Clear), or -1.
    public static int Overlaps(IReadOnlyList<CaveCrystal> crystals, Vector3 landing, float floorY)
    {
        if (crystals == null) return -1;
        Vector3 s0 = new Vector3(landing.x, Mathf.Min(floorY, landing.y - 0.5f * ControllerHeight) + ControllerRadius, landing.z);
        Vector3 s1 = landing + Vector3.up * (0.5f * ControllerHeight - ControllerRadius);
        for (int i = 0; i < crystals.Count; i++)
        {
            var cr = crystals[i];
            if (CaveCrystalPlacer.SegmentDistance(cr.Base, cr.Apex, s0, s1) < cr.radius + ControllerRadius) return i;
        }
        return -1;
    }

    // The first floor (solid) down the column at (x, z), from floorAlt + kTop (which must be air) to floorAlt - kBottom.
    static bool Column(DensityField f, in CaveNode n, float x, float z, out float floorY)
    {
        floorY = 0f;
        float top = n.floorAlt + kTop;
        if (f.Sample(new Vector3(x, top, z)) > 0f) return false;
        float airY = top;
        for (float y = top - kStep; y >= n.floorAlt - kBottom; y -= kStep)
        {
            if (f.Sample(new Vector3(x, y, z)) > 0f)
            {
                float lo = y, hi = airY;
                for (int i = 0; i < 10; i++)
                {
                    float mid = 0.5f * (lo + hi);
                    if (f.Sample(new Vector3(x, mid, z)) > 0f) lo = mid; else hi = mid;
                }
                floorY = 0.5f * (lo + hi);
                return true;
            }
            airY = y;
        }
        return false;
    }

    // The centre, then the walk lanes outward (the lanes' nominal plan: CaveCrystalPlacer.KeepOuts without the field,
    // the capsules ending at the centre), every kLaneStep, the lanes interleaved; then the rings.
    static IEnumerable<Vector3> Candidates(CaveNetwork net, CaveNode n, Vector3 c)
    {
        yield return c;
        var keep = new List<CrystalKeepOut>();
        CaveCrystalPlacer.KeepOuts(net, n, keep);
        var lanes = new List<Vector3>();   // each lane's far (entry) end
        foreach (var k in keep)
            if (k.r == CaveCrystalPlacer.kLaneClear && Mathf.Abs(k.b.x - c.x) < 1e-4f && Mathf.Abs(k.b.z - c.z) < 1e-4f) lanes.Add(k.a);
        float longest = 0f;
        foreach (var a in lanes) longest = Mathf.Max(longest, Plan(a - c));
        for (float d = kLaneStep; d <= longest; d += kLaneStep)
            foreach (var a in lanes)
            {
                float L = Plan(a - c);
                if (d <= L) yield return Vector3.Lerp(c, a, d / L);
            }
        foreach (float r in kRings)
            for (int k = 0; k < 8; k++)
            {
                float ang = k * 0.785398f;
                yield return c + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * r;
            }
    }

    static float Plan(Vector3 d) => Mathf.Sqrt(d.x * d.x + d.z * d.z);
}
