using UnityEngine;

// Digs into the voxel terrain: press (or hold) the dig key to raycast from the
// aim transform and carve a physical hole where the ray hits the ground.
//
// Self-contained on purpose: attach it to anything with an aim direction — the
// player for now, a shovel item later. All it needs is MCChunkManager's
// Modifications API (StampSphere with affectsPhysics = true, so the collider
// deforms and you can actually walk down into the hole you dug).
public class TerrainDigger : MonoBehaviour
{
    [Header("Input")]
    public KeyCode digKey = KeyCode.R;
    [Tooltip("Builds the ground up where you look (soft digging only).")]
    public KeyCode buildKey = KeyCode.X;
    [Tooltip("Seconds between digs while the key is held.")]
    public float repeatInterval = 0.2f;

    [Header("Aim")]
    [Tooltip("Ray origin/direction. Defaults to the main camera (crosshair digging).")]
    public Transform aimSource;
    public float maxDistance = 4.5f;

    [Header("Dig shape")]
    public float digRadius = 1.1f;
    [Tooltip("The ground gives way little by little, with soft edges; held against a wall it becomes a tunnel. Off: whole round scoops.")]
    public bool soft = true;
    [Tooltip("Radius of the soft brush (m).")]
    public float softRadius = 1.5f;
    [Tooltip("Metres a second that the ground gives way, or grows.")]
    public float softSpeed = 2.2f;
    [Tooltip("Seconds between two soft bites: each one meshes the ground again.")]
    public float softInterval = 0.1f;
    [Tooltip("Physical digs deform the collider so you can descend into the hole or walk into the tunnel.")]
    public bool affectsPhysics = true;
    [Tooltip("How far past the surface the dig sphere is pushed, as a fraction of the radius. Makes each scoop bite into the ground instead of grazing it.")]
    [Range(0f, 1f)] public float bite = 0.35f;

    MCChunkManager _terrain;
    float _nextDigTime;

    void Start()
    {
        _terrain = FindFirstObjectByType<MCChunkManager>();
        if (!aimSource && Camera.main) aimSource = Camera.main.transform;
    }

    void Update()
    {
        if (_terrain == null || aimSource == null) return;

        bool build = soft && !Input.GetKey(digKey) && Input.GetKey(buildKey);
        bool wantDig = soft ? (build || Input.GetKey(digKey)) && Time.time >= _nextDigTime
                            : Input.GetKeyDown(digKey) || (Input.GetKey(digKey) && Time.time >= _nextDigTime);
        if (!wantDig) return;
        _nextDigTime = Time.time + (soft ? softInterval : repeatInterval);

        if (!Physics.Raycast(aimSource.position, aimSource.forward, out RaycastHit hit, maxDistance))
            return;
        // A cave crystal (its capsule): dig at its root in the rock, so the dig takes it out (CaveCrystals).
        if (CaveCrystals.TryCrystalDigPoint(hit.collider, out Vector3 root))
        {
            if (build) return;
            _terrain.Modifications.CarveSphere(root, digRadius, affectsPhysics);
            return;
        }
        if (hit.collider.GetComponentInParent<MarchingChunk>() == null)
            return; // only dig terrain

        if (soft)
        {
            // not round your own body: you would be walled in
            Vector3 feet = transform.position, body = new Vector3(feet.x, Mathf.Clamp(hit.point.y, feet.y - 0.2f, feet.y + 1.8f), feet.z);
            if (build && (hit.point - body).magnitude < softRadius * 0.7f + 0.4f) return;
            _terrain.Modifications.Shape(hit.point, softRadius, (build ? -softSpeed : softSpeed) * softInterval, affectsPhysics);
            return;
        }

        // Push the sphere slightly into the ground so each scoop removes a
        // solid bite rather than half a sphere of air. CarveSphere is true 3D
        // material removal, so digging sideways bores tunnels with roofs.
        Vector3 center = hit.point + aimSource.forward * (digRadius * bite);
        _terrain.Modifications.CarveSphere(center, digRadius, affectsPhysics);
    }
}
