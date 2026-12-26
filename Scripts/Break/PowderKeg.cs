using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// A keg that is burst and not set off: its staves fly apart (BreakWorld), and the powder lies there until a flame, a fire or a blast reaches it.
public static class PowderKeg
{
    static BreakMaterial s_oak; const int kStaves = 9;
    static List<BreakPartDef> One(Vector3 size) { var s = new BreakSets((d, n) => d.material = s_oak); return new List<BreakPartDef> { s.Part("stave", "Plank", Vector3.zero, size) }; }
    // push: m/s that it gets away from the blast or the blow.
    public static void Burst(ItemBody b, Vector3 push, float sticks)
    {
        if (b == null || ItemWorld.Instance == null || !ItemWorld.Instance.bodies.Contains(b)) return; var w = BreakWorld.Ensure(); if (s_oak == null) { s_oak = BreakMaterial.Make("Plank"); s_oak.hideFlags = HideFlags.DontSave; }
        Vector3 at = b.transform.position, v = b.rb.isKinematic ? push : b.rb.linearVelocity + push, half = b.item.half; Quaternion q = b.transform.rotation; ItemWorld.Discard(ItemWorld.Instance.Lift(b)); w.Puff(at, Vector3.up, 0.12f, s_oak); Vector3 stave = new Vector3(1.95f * half.y, 0.075f, 0.013f), head = new Vector3(1.5f * half.x, 0.09f, 0.013f);
        for (int i = 0; i < kStaves; i++) { float a = 6.28319f * i / kStaves; Vector3 o = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)), side = new Vector3(-o.z, 0f, o.x); Send(w, "keg stave", stave, at + q * (o * half.x), q * BreakMath.Axes(Vector3.up, side), v * Random.Range(0.6f, 1.1f) + q * o * Random.Range(0.8f, 2.4f) + Vector3.up * Random.Range(0.2f, 1.4f)); }
        for (int i = -1; i <= 1; i += 2) for (int j = -1; j <= 1; j += 2) Send(w, "keg head", head, at + q * new Vector3(0f, i * 0.85f * half.y, 0.05f * j), q * BreakMath.Axes(Vector3.right, Vector3.forward), v * Random.Range(0.5f, 1f) + q * Vector3.up * (i * Random.Range(0.5f, 1.8f)));
        Powder.Spill(at, sticks);
    }
    static void Send(BreakWorld w, string name, Vector3 size, Vector3 at, Quaternion turn, Vector3 v) => w.StartCoroutine(Go(w.Make(name, () => One(size), at, turn, null), v));
    // It gets its body some frames later.
    static IEnumerator Go(BreakThing t, Vector3 v) { for (int i = 0; i < 90 && t != null && !t.dead && t.body == null; i++) yield return null; if (t != null && !t.dead && t.body != null) { t.body.linearVelocity = v; t.body.angularVelocity = 7f * Random.insideUnitSphere; } }
}

// Loose powder on the ground. Lit it goes up in one flash that pushes and smokes, but hardly shatters.
public sealed class Powder : MonoBehaviour
{
    const int kMost = 8; const float kLies = 240f, kDeaf = 1.5f;      // kDeaf: s in which the glow of the very blast that burst the keg does not light it; flames that stay do, afterwards
    static readonly List<Powder> s_all = new List<Powder>(); static Mesh s_heap; static Material s_look; float _sticks, _hot, _ask, _left = -1f, _born;

    public static void Spill(Vector3 from, float sticks)
    {
        if (!Physics.Raycast(from, Vector3.down, out var h, 6f, ~0, QueryTriggerInteraction.Ignore) || h.rigidbody != null) return; if (s_look == null) { var s = Shader.Find("Universal Render Pipeline/Lit"); if (s == null) return; s_look = new Material(s) { name = "Powder", color = new Color(0.045f, 0.045f, 0.05f) }; s_look.SetFloat("_Smoothness", 0.08f); } if (s_heap == null) s_heap = Heap();
        while (s_all.Count >= kMost) { var o = s_all[0]; s_all.RemoveAt(0); if (o != null) Destroy(o.gameObject); }
        var go = new GameObject("Spilt powder") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(BreakWorld.Ensure().transform, false); go.transform.SetPositionAndRotation(h.point, Quaternion.FromToRotation(Vector3.up, h.normal) * Quaternion.Euler(0f, Random.Range(0f, 360f), 0f)); go.AddComponent<MeshFilter>().sharedMesh = s_heap; go.AddComponent<MeshRenderer>().sharedMaterial = s_look; var p = go.AddComponent<Powder>(); p._sticks = Mathf.Clamp(0.02f * sticks, 0.1f, 1f); p._born = Time.time; s_all.Add(p);
    }
    // At once: what glows already must not go off in this frame.
    public static void Clear() { var l = s_all.ToArray(); s_all.Clear(); foreach (var p in l) if (p != null) { p.enabled = false; Destroy(p.gameObject); } }
    static Mesh Heap()
    {
        const int n = 22; var at = new List<Vector3> { new Vector3(0f, 0.045f, 0f) }; var tri = new List<int>(); for (int k = 1; k <= 3; k++) for (int i = 0; i < n; i++) { float a = 6.28319f * i / n, r = 0.13f * k * (1f + (k == 3 ? 0.35f : 0.12f) * Mathf.Sin(3f * a + k) * Mathf.Cos(5f * a)); at.Add(new Vector3(Mathf.Cos(a) * r, k == 1 ? 0.03f : k == 2 ? 0.012f : -0.004f, Mathf.Sin(a) * r)); }
        for (int k = 0; k < 3; k++) for (int i = 0; i < n; i++) { int p = 1 + k * n + i, q = 1 + k * n + (i + 1) % n; if (k == 0) { tri.Add(0); tri.Add(q); tri.Add(p); } else { tri.Add(p - n); tri.Add(q); tri.Add(p); tri.Add(p - n); tri.Add(q - n); tri.Add(q); } }
        var m = new Mesh { name = "Powder", hideFlags = HideFlags.DontSave }; m.SetVertices(at); m.SetTriangles(tri, 0); m.RecalculateNormals(); m.RecalculateBounds(); return m;
    }
    void OnEnable() { GroundMoved.Settled += Moved; Explosion.Happened += Near; Bottles.Flame += Touched; }
    void OnDisable() { GroundMoved.Settled -= Moved; Explosion.Happened -= Near; Bottles.Flame -= Touched; s_all.Remove(this); }
    void Moved(Bounds b) { b.Expand(0.2f); if (_left < 0f && b.Contains(transform.position)) { if (Physics.Raycast(transform.position + 0.3f * Vector3.up, Vector3.down, out var h, 8f, ~0, QueryTriggerInteraction.Ignore)) transform.SetPositionAndRotation(h.point, Quaternion.FromToRotation(Vector3.up, h.normal)); else Destroy(gameObject); } }
    void Near(ExplosionHit e) { float d = Vector3.Distance(transform.position, e.point); if (_left < 0f && d < 0.5f * e.radius && Explosion.Push(e.energy, d) > Chain.Powder) _left = Chain.Delay(true, d, Random.value); }
    void Touched(Vector3 p, float joules, float reach) { if (_left < 0f && (p - transform.position).magnitude < 0.35f + reach) _left = 0.05f; }
    void Update()
    {
        using var clocked = BlastClock.Of("Powder.Update");
        if (_left < 0f) { if (Time.time - _born > kLies) { Destroy(gameObject); return; } if (Time.time - _born < kDeaf || (_ask += Time.deltaTime) < 0.2f) return; _ask = Mathf.Min(_ask, 0.3f); _hot = Dynamite.Heat(_hot, FireHeat.At(transform.position + 0.06f * Vector3.up, true), _ask); _ask = 0f; if (_hot > 4e3f) _left = 0.05f; return; }
        if ((_left -= Time.deltaTime) > 0f) return; Vector3 at = transform.position + 0.1f * Vector3.up; float s = _sticks; enabled = false; Destroy(gameObject); Explosion.At(at, s * Explosion.Stick, 1f, 1f);
    }
}
