using UnityEngine;

// An item that lies in the world: a rigid body. Made by ItemWorld.
public sealed class ItemBody : MonoBehaviour
{
    [System.NonSerialized] public Item item; [System.NonSerialized] public Rigidbody rb;
    [System.NonSerialized] public bool stands; [System.NonSerialized] public Vector3 apex;     // foot in the ground (does not move until hit or burnt)
    [System.NonSerialized] public int turn; [System.NonSerialized] public bool inFire, moved; [System.NonSerialized] public CampStage stage; [System.NonSerialized] public Vector3 air; /* m/s, only kept for hot wood */ [System.NonSerialized] public float quiet, thin = 1f, shown = -1f;
    [System.NonSerialized] public readonly float[] had = new float[3];      // kg of each piece the fire knows, when it was last read
    MeshRenderer _look; Vector3 _air; static MaterialPropertyBlock s_block; static readonly int kState = Shader.PropertyToID("_ItemState"), kTint = Shader.PropertyToID("_ItemTint"), kAir = Shader.PropertyToID("_ItemAir"), kAlong = Shader.PropertyToID("_ItemAlong"), kSkin = Shader.PropertyToID("_ItemSkin"), kRest = Shader.PropertyToID("_ItemRest"), kNow = Shader.PropertyToID("_ItemNow"), kBurn = Shader.PropertyToID("_ItemBurn"), kSides = Shader.PropertyToID("_ItemSides");
    static readonly Vector4[] s_none = new Vector4[BurnSkin.Most], s_nodes = new Vector4[BurnSkin.Most + 1];
    static PhysicsMaterial s_wood, s_stone;

    public static ItemBody Make(Item it, Vector3 at, Quaternion turn, Material material, Transform under)
    {
        ItemMeshes.Dress(it);
        if (s_wood == null) { s_wood = new PhysicsMaterial("Item wood") { dynamicFriction = 0.7f, staticFriction = 0.85f, bounciness = 0f, frictionCombine = PhysicsMaterialCombine.Maximum }; s_stone = new PhysicsMaterial("Item stone") { dynamicFriction = 0.7f, staticFriction = 0.8f, bounciness = 0f, frictionCombine = PhysicsMaterialCombine.Maximum }; }
        var go = new GameObject(it.name); go.transform.SetParent(under, false); go.transform.SetPositionAndRotation(at, turn); var b = go.AddComponent<ItemBody>(); b.item = it;
        // colliders before the MeshFilter: a new MeshCollider takes the mesh of a filter that is already there, and would cook the visible one as a hull
        if (it.kind == ItemKind.Stone || it.kind == ItemKind.Flint || it.kind == ItemKind.Bottle) { var c = go.AddComponent<MeshCollider>(); c.convex = true; c.sharedMesh = ItemMeshes.Hull(it); c.sharedMaterial = s_stone; }      // flat faces: it lies still
        else if (it.skin != null) b.Felt();
        else for (int i = 0; i < it.chain.Length; i++)
        {
            var p = it.chain[i]; Vector3 d = p.b - p.a; var host = go;
            if (it.chain.Length > 1 || Mathf.Abs(d.y) < 0.99f * d.magnitude) { host = new GameObject("part"); host.transform.SetParent(go.transform, false); host.transform.localPosition = 0.5f * (p.a + p.b); host.transform.localRotation = ItemMath.Along(d, 0f, 0f); }
            var c = host.AddComponent<CapsuleCollider>(); c.direction = 1; c.radius = p.Radius; c.height = d.magnitude + 2f * p.Radius; c.center = host == go ? 0.5f * (p.a + p.b) : Vector3.zero; c.sharedMaterial = s_wood; c.isTrigger = it.Soft;
        }
        go.AddComponent<MeshFilter>().sharedMesh = it.mesh; b._look = go.AddComponent<MeshRenderer>(); b._look.sharedMaterial = material;
        var rb = b.rb = go.AddComponent<Rigidbody>(); rb.mass = Mathf.Max(it.Mass, 0.05f); rb.maxDepenetrationVelocity = 0.6f; rb.solverIterations = 14; rb.solverVelocityIterations = 4; rb.maxAngularVelocity = 12f; rb.linearDamping = 0.05f; rb.angularDamping = it.Lies ? 1.6f : 0.6f;     // logs are not round enough to roll on for ever
        rb.interpolation = RigidbodyInterpolation.Interpolate; rb.collisionDetectionMode = it.radius < 0.04f && !it.Soft ? CollisionDetectionMode.ContinuousSpeculative : CollisionDetectionMode.Discrete;
        if (it.wick != null) { rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; go.AddComponent<BottleBody>().Begin(b); }
        if (it.Soft) rb.isKinematic = true;
        else if (MCChunkManager.Instance != null) { go.AddComponent<TerrainRigidbodyGuard>().rescueLift = 0.3f; if (PlanetGravity.UpAt(at) != Vector3.up) go.AddComponent<PlanetGravityBody>().alignToSurface = false; }
        b.Slim(true); return b;
    }

    // Burnt wood is thinner; the colliders follow the scale.
    public bool Slim(bool force = false) { if (item.skin != null && !force) { bool did = Felt(); if (did) rb.mass = Mathf.Max(item.Mass, 0.05f); return did; } float f = item.Thin; if (!force && Mathf.Abs(f - thin) < 0.02f) return false; thin = f; transform.localScale = item.Lies ? new Vector3(f, 1f, f) : item.Soft ? Vector3.one * Mathf.Lerp(0.5f, 1f, f) : Vector3.one; rb.mass = Mathf.Max(item.Mass, 0.05f); return true; }

    // The colliders of burnt wood: one capsule for two pieces, set anew only when the wood has moved or shrunk so far that it can be seen. They only ever get thinner, and lie where the old ones lay:
    // nothing in the heap is pushed. True: something changed.
    CapsuleCollider[] _felt; ItemCapsule[] _was;
    public bool Felt()
    {
        var c = item.chain; int n = c.Length, m = (n + 1) / 2; bool fresh = _felt == null; if (fresh && rb != null && item.Left > 0.985f && item.state.charred < 0.15f) return false; if (!fresh) { bool far = false; for (int i = 0; i < n && !far; i++) { float d = Mathf.Max(0.004f, 0.12f * _was[i].ra); far = (c[i].a - _was[i].a).sqrMagnitude > d * d || (c[i].b - _was[i].b).sqrMagnitude > d * d || Mathf.Abs(c[i].ra - _was[i].ra) > 0.07f * _was[i].ra; } if (!far) return false; }
        if (fresh)
        {
            _felt = new CapsuleCollider[m]; _was = new ItemCapsule[n]; foreach (var o in GetComponentsInChildren<Collider>()) { o.enabled = false; Destroy(o); }
            for (int i = 0; i < m; i++) { var host = new GameObject("part"); host.transform.SetParent(transform, false); var k = _felt[i] = host.AddComponent<CapsuleCollider>(); k.direction = 1; k.sharedMaterial = s_wood; }
        }
        for (int i = 0; i < m; i++)
        {
            int j = Mathf.Min(2 * i + 1, n - 1); Vector3 a = c[2 * i].a, d = c[j].b - a; float r = 0.5f * (c[2 * i].ra + c[j].ra), l = Mathf.Max(d.magnitude, 1e-4f); d /= l;
            // round ends stay inside the wood, also where it broke
            float first = i == 0 ? Mathf.Clamp(r - (item.skin.rest[0].y + item.skin.half), 0f, 0.45f * l) : 0f, last = i == m - 1 ? Mathf.Clamp(r - (item.skin.half - item.skin.rest[n].y), 0f, 0.45f * l) : 0f; a += d * first; l -= first + last;
            var t = _felt[i].transform; t.localPosition = a + d * (0.5f * l); t.localRotation = ItemMath.Along(d, 0f, 0f); _felt[i].radius = r; _felt[i].height = l + 2f * r;
        }
        for (int i = 0; i < n; i++) _was[i] = c[i]; return true;
    }

    public void Stand(bool on) { if (item.Soft) return; stands = on; rb.isKinematic = on; if (!on) rb.WakeUp(); }

    public void Stale() => shown = -1f;
    // glow: 0..1, looked at.
    public void Show(float glow)
    {
        float key = glow + 2f * Mathf.Round(item.state.heat * 0.2f) + 3000f * Mathf.Round(item.state.charred * 40f) + 200000f * Mathf.Round(item.Wet * 20f) + 5000000f * Mathf.Round(100f * item.Left); if (key == shown && (air - _air).sqrMagnitude < 0.04f) return; shown = key; _air = air;
        if (item.skin != null) _look.localBounds = Box(item);      // it bends out of its mesh's box
        s_block ??= new MaterialPropertyBlock(); Fill(s_block, item, glow, 0f, air); _look.SetPropertyBlock(s_block);
    }
    public static Bounds Box(Item it) { var b = new Bounds((Vector3)it.skin.now[0], Vector3.zero); for (int i = 1; i <= it.skin.n; i++) b.Encapsulate((Vector3)it.skin.now[i]); b.Expand(2f * it.skin.radius + 0.3f); return b; }
    public static void Fill(MaterialPropertyBlock m, Item it, float glow, float ghost, Vector3 air = default) { m.SetVector(kState, new Vector4(it.state.charred, it.state.heat, it.Wet, ghost > 0f ? -ghost : glow)); m.SetColor(kTint, it.tint); m.SetVector(kAir, new Vector4(air.x, air.y, air.z, 1f - it.Left)); Along(m, it); }
    // Up to eight pieces from the thick end to the thin one, and where they are now.
    static void Along(MaterialPropertyBlock m, Item it)
    {
        var k = it.skin; m.SetVector(kSkin, k != null ? new Vector4(1f, k.seed, k.half, k.radius) : new Vector4(0f, ItemMath.Hash01(it.seed, 77u), 0f, 0f)); m.SetVector(kAlong, k != null ? new Vector4(k.n, k.rest[0].y, k.rest[k.n].y, k.slip) : Vector4.zero);
        m.SetVectorArray(kRest, k != null ? k.rest : s_nodes); m.SetVectorArray(kNow, k != null ? k.now : s_nodes); m.SetVectorArray(kBurn, k != null ? k.burn : s_none); m.SetVectorArray(kSides, k != null ? k.sides : s_none);
    }

    void OnCollisionEnter(Collision c) { if (stands && c.impulse.magnitude > 1.2f + 6f * item.Mass) Stand(false); }
}
