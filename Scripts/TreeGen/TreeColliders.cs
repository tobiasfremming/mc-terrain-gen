using System.Collections.Generic;
using UnityEngine;

// Solid trunks and limbs for the trees of a WoodWorld: capsules that stand, fall and lie where the wood does.
// Loose bodies meet them through PhysX; a walker without a body of its own asks Walk.
[DefaultExecutionOrder(60)]   // after WoodStage has moved the wood
public sealed class TreeColliders : MonoBehaviour
{
    [Tooltip("m: thinner wood than this radius is no obstacle.")] public float thinnest = 0.04f;

    sealed class Body
    {
        public int tree, version = -1; public WoodShape shape; public GameObject root; public bool resting; public Quaternion tip = Quaternion.identity;
        public readonly List<CapsuleCollider> parts = new List<CapsuleCollider>();   // by rod; null: too thin
        public readonly List<Vector4> a = new List<Vector4>(), b = new List<Vector4>();   // the ends, w = radius (0: not there)
        public Vector3 lo, hi;
    }
    readonly List<Body> _bodies = new List<Body>();
    public WoodWorld world;

    public void Add(int tree, WoodShape shape)
    {
        var root = new GameObject("Tree " + tree + " solid");
        root.transform.SetParent(transform, false);
        root.AddComponent<Rigidbody>().isKinematic = true;   // it moves when the tree falls
        var body = new Body { tree = tree, shape = shape, root = root };
        _bodies.Add(body);
        Fit(body);
    }

    public void Remove(int tree)
    {
        int i = _bodies.FindIndex(x => x.tree == tree);
        if (i < 0) return;
        Destroy(_bodies[i].root);
        _bodies.RemoveAt(i);
    }

    void LateUpdate() { foreach (var body in _bodies) Fit(body); }

    void Fit(Body o)
    {
        WoodTree t = world.Tree(o.tree);
        if (t == null)
        {
            Quaternion tip = world.Tipped(o.tree, out var q) ? q : Quaternion.identity;
            if (o.resting && Quaternion.Dot(tip, o.tip) > 0.9999999f) return;
            world.Place(o.tree, out Vector3 foot, out Quaternion turn, out float scale);
            turn = tip * turn;
            Clear(o);
            for (int i = 0; i < o.shape.count; i++)
            {
                WoodRod r = o.shape.rods[i];
                Vector3 at = foot + turn * (o.shape.still[i].at * scale);
                Set(o, i, at, at + turn * (r.end * scale), 0.5f * (r.radius + r.tipRadius) * scale);
            }
            for (int i = o.shape.count; i < o.parts.Count; i++) Set(o, i, default, default, 0f);
            o.resting = true; o.tip = tip; o.version = -1;
            return;
        }
        if (!o.resting && !t.Awake && o.version == t.version) return;   // it lies still
        o.resting = false; o.version = t.version;
        Clear(o);
        for (int i = 0; i < t.count; i++)
            Set(o, i, t.ShownAt(i, 0f), t.ShownAt(i, 1f), t.Has(i) ? 0.5f * (t.rods[i].radius + t.rods[i].tipRadius) : 0f);
        for (int i = t.count; i < o.parts.Count; i++) Set(o, i, default, default, 0f);
    }

    static void Clear(Body o) { o.lo = Vector3.one * 1e9f; o.hi = Vector3.one * -1e9f; }

    void Set(Body o, int i, Vector3 a, Vector3 b, float radius)
    {
        while (o.parts.Count <= i) { o.parts.Add(null); o.a.Add(default); o.b.Add(default); }
        bool on = radius >= thinnest;
        o.a[i] = new Vector4(a.x, a.y, a.z, on ? radius : 0f);
        o.b[i] = b;
        CapsuleCollider c = o.parts[i];
        if (!on) { if (c != null) c.enabled = false; return; }
        if (c == null)
        {
            var go = new GameObject("Wood");
            go.transform.SetParent(o.root.transform, false);
            c = o.parts[i] = go.AddComponent<CapsuleCollider>();
        }
        Vector3 d = b - a;
        c.enabled = true;
        c.radius = radius;
        c.height = d.magnitude + 2f * radius;
        c.transform.SetPositionAndRotation(0.5f * (a + b), d.sqrMagnitude > 1e-10f ? Quaternion.FromToRotation(Vector3.up, d) : Quaternion.identity);
        Vector3 r = Vector3.one * radius;
        o.lo = Vector3.Min(o.lo, Vector3.Min(a, b) - r);
        o.hi = Vector3.Max(o.hi, Vector3.Max(a, b) + r);
    }

    // Where a walker's eye ends up who wants to go to `to`: pushed sideways out of the wood. What is lower than the knee is stepped over.
    public Vector3 Walk(Vector3 to, float eyeHeight, float radius = 0.3f)
    {
        for (int round = 0; round < 3; round++)
        {
            Vector3 low = to - Vector3.up * (eyeHeight - 0.45f - radius), high = to;
            Vector3 lo = low - Vector3.one * radius, hi = high + Vector3.one * radius, push = Vector3.zero;
            float most = 0f;
            foreach (var o in _bodies)
            {
                if (lo.x > o.hi.x || hi.x < o.lo.x || lo.y > o.hi.y || hi.y < o.lo.y || lo.z > o.hi.z || hi.z < o.lo.z) continue;
                for (int i = 0; i < o.a.Count; i++)
                {
                    float r = o.a[i].w + radius;
                    if (o.a[i].w <= 0f) continue;
                    Vector3 out1 = Out(low, high, o.a[i], o.b[i], r);
                    if (out1.sqrMagnitude > most) { most = out1.sqrMagnitude; push = out1; }
                }
            }
            if (most <= 1e-8f) break;
            to += push;
        }
        return to;
    }

    // The sideways step that brings the upright line low - high at least r away from the line a - b; zero when it is.
    public static Vector3 Out(Vector3 low, Vector3 high, Vector3 a, Vector3 b, float r)
    {
        Vector3 d = b - a, e = high - low, w = a - low;
        float dd = Mathf.Max(d.sqrMagnitude, 1e-12f), ee = Mathf.Max(e.sqrMagnitude, 1e-12f), de = Vector3.Dot(d, e), dw = Vector3.Dot(d, w), ew = Vector3.Dot(e, w), den = dd * ee - de * de;
        float u = den > 1e-6f * dd * ee ? Mathf.Clamp01((de * ew - ee * dw) / den) : 0f;
        float v = Mathf.Clamp01((u * de + ew) / ee);
        u = Mathf.Clamp01((v * de - dw) / dd);
        Vector3 gap = low + e * v - (a + d * u);
        float up = gap.y, side = Mathf.Sqrt(gap.x * gap.x + gap.z * gap.z);
        if (up * up + side * side >= r * r) return Vector3.zero;
        float need = Mathf.Sqrt(r * r - up * up) - side;
        if (side > 1e-4f) return new Vector3(gap.x, 0f, gap.z) * (need / side);
        Vector3 across = new Vector3(d.z, 0f, -d.x);   // right in the middle: off to the side of the limb
        return (across.sqrMagnitude > 1e-8f ? across.normalized : Vector3.right) * need;
    }
}
