using System;
using UnityEngine;

// World Domain map <-> metres. Map metres: origin at the map's bottom-left (south-west) corner, x east, z north. Tiles, storms and
// trees are keyed by map metres, never by the scene, so a place always gets the same wind. The only code that knows the
// world is flat: a globe needs another version of this.
[Serializable]
public struct WorldMapFrame
{
    public float heightM, aspect;

    public WorldMapFrame(float mapHeightM, float mapAspect) { heightM = mapHeightM; aspect = mapAspect; }

    public double WidthM => (double)heightM * aspect;
    public double HeightM => heightM;

    // Clamped to the map: a place past the edge gets the edge's climate.
    public Vector2 UV(double mx, double mz) => new Vector2(
        (float)Math.Min(1.0, Math.Max(0.0, mx / WidthM)), (float)Math.Min(1.0, Math.Max(0.0, mz / HeightM)));

    // Signed latitude -1 (south pole) .. 1 (north pole).
    public float Latitude(double mz) => (float)(Math.Min(1.0, Math.Max(0.0, mz / HeightM)) * 2.0 - 1.0);
}
