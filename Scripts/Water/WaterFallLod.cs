using UnityEngine;

// A fall's LOD: the strands near the camera, the simple ribbon body beyond `range` (water, fall bodies redo).
public class WaterFallLod : MonoBehaviour
{
    public Renderer near, far;
    public float range = 120f;
    public Vector3 centre;

    void Update()
    {
        var cam = Camera.main;
        if (cam == null || near == null || far == null) return;
        bool close = (cam.transform.position - centre).sqrMagnitude < range * range;
        if (near.enabled != close) near.enabled = close;
        if (far.enabled == close) far.enabled = !close;
    }
}
