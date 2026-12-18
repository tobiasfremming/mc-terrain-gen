using UnityEngine;

// A flat body of water: an elliptic footprint on a plane. World-generic - it knows nothing of caves or
// planets. Whoever registers it (WaterBodyAuthoring, WaterLab, a cave spawner) describes it in world space.
//
//   centre  any point near the middle of the body; it is projected onto the surface plane
//   up      the surface normal (+Y in a flat world, radial on a planet)
//   radii   the ellipse half-axes in metres: x along the plane's tangent, y along its bitangent
//           (see WaterSystem.TangentFrame), so a flat-world body's x radius lies on world X
//   level   the surface plane, as an offset along `up` from the world origin: every surface point p
//           has dot(up, p) == level. In a flat world that is simply the world y of the water.
//   preset  the look (absorption, scatter, normals, reflection)
//   footprint  optional: the flood-filled wet cells (WaterFlood.Fill). When set it IS the body's shape (mesh,
//           containment, caustic bounds) and the radii are only the bound the fill was run with; null keeps the
//           ellipse (raw ellipse registrations, the cave spawner, older tests).
public struct WaterBodyDesc
{
    public Vector3 centre;
    public Vector3 up;
    public Vector2 radii;
    public float level;
    public WaterPreset preset;
    public WaterFootprint footprint;
    // Caves Task 7: 0 under the open sky (the default), 1 in a cave with no sky: the sky's ambient, the sun,
    // reflections of the sky and the fog colour fade by (1 - darkness) (squared for the ambient), as the
    // terrain's CaveLight does with its per-vertex sky visibility.
    public float darkness;

    // Where the surface plane meets the line through `centre` along `up`.
    public Vector3 SurfaceCentre
    {
        get
        {
            Vector3 n = up.sqrMagnitude > 1e-8f ? up.normalized : Vector3.up;
            return centre + n * (level - Vector3.Dot(n, centre));
        }
    }

    public float MaxRadius => Mathf.Max(radii.x, radii.y);
}
