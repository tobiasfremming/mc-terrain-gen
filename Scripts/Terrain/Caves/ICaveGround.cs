using UnityEngine;

// The uncarved ground a cave network's lake basins sit on (Task 4c): a basin's
// rim follows the uncarved surface at its centre, so the network needs the
// field that carves with it. Implemented by BiomeDensityField (flat) and
// PlanetField. Must be a pure, thread-safe function of position (the GPU
// atlas builds primitive lists on a worker thread).
public interface ICaveGround
{
    // The density before any cave carve (positive = solid).
    float SampleUncarved(Vector3 p, float fw);

    // Altitude range (cave frame: flat y, planet height above the radius)
    // holding every surface point; false if unknown.
    bool TryGetSurfaceAltitudes(out float lo, out float hi);
}
