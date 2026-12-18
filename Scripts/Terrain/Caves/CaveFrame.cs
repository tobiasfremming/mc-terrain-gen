using UnityEngine;

// The up/altitude frame the caves live in, so every cave function is
// frame-agnostic. Flat: up = +Y, alt = y. Planet: up = normalize(p - center),
// alt = |p - center| - radius. Altitude maths is done in double: at planet
// radius 100000 a float norm is only good to ~0.01 m.
public readonly struct CaveFrame
{
    public readonly Vector3 center;
    public readonly float radius;
    public readonly bool planet;

    CaveFrame(Vector3 c, float r) { center = c; radius = r; planet = true; }

    // default(CaveFrame): planet == false.
    public static CaveFrame Flat => default;
    public static CaveFrame Planet(Vector3 c, float r) => new CaveFrame(c, r);

    public Vector3 Up(Vector3 p)
    {
        if (!planet) return Vector3.up;
        double x = (double)p.x - center.x, y = (double)p.y - center.y, z = (double)p.z - center.z;
        double m = System.Math.Sqrt(x * x + y * y + z * z);
        if (m < 1e-9) return Vector3.up;
        return new Vector3((float)(x / m), (float)(y / m), (float)(z / m));
    }

    public float Altitude(Vector3 p)
    {
        if (!planet) return p.y;
        double x = (double)p.x - center.x, y = (double)p.y - center.y, z = (double)p.z - center.z;
        return (float)(System.Math.Sqrt(x * x + y * y + z * z) - radius);
    }

    // p moved along its own up axis to altitude alt.
    public Vector3 AtAltitude(Vector3 p, float alt)
    {
        if (!planet) return new Vector3(p.x, alt, p.z);
        double x = (double)p.x - center.x, y = (double)p.y - center.y, z = (double)p.z - center.z;
        double m = System.Math.Sqrt(x * x + y * y + z * z);
        if (m < 1e-9) return center + new Vector3(0f, (float)(radius + alt), 0f);
        double s = (radius + (double)alt) / m;
        return new Vector3((float)(center.x + x * s), (float)(center.y + y * s), (float)(center.z + z * s));
    }
}
