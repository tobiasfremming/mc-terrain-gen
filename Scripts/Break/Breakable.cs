using System.Collections.Generic;
using UnityEngine;

// Put this on any object with a mesh and a collider: it keeps its own look until something breaks it, then the pieces take its place.
public sealed class Breakable : MonoBehaviour
{
    public BreakMaterial material; [Min(0.01f)] public float durable = 1f;
    [Tooltip("It stands fast on its lowest side. Off: a loose thing (give it a Rigidbody).")] public bool anchored;
    [Range(20, 48)] public int fineness = 36;
    [System.NonSerialized] public BreakThing thing;

    void Start()
    {
        var f = GetComponentInChildren<MeshFilter>(); if (f == null || f.sharedMesh == null || material == null) { Debug.LogWarning("Breakable: needs a mesh and a material.", this); return; } if (!f.sharedMesh.isReadable) { Debug.LogWarning("Breakable: the mesh is not readable (Read/Write in its import settings).", this); return; }
        var back = Quaternion.Inverse(transform.rotation); var v = new List<Vector3>(); f.sharedMesh.GetVertices(v); for (int i = 0; i < v.Count; i++) v[i] = back * (f.transform.TransformPoint(v[i]) - transform.position); var t = f.sharedMesh.triangles; float low = float.MaxValue; foreach (var p in v) low = Mathf.Min(low, p.y); int n = fineness;
        var d = new BreakPartDef { name = name, material = material, durable = durable, at = Vector3.zero }; thing = BreakWorld.Ensure().Make(name, () => { d.field = BreakField.FromMesh(v, t, n); return new List<BreakPartDef> { d }; }, transform.position, transform.rotation, anchored ? (x, z) => low + 0.01f : null, gameObject);
    }
    void OnDestroy() { if (thing != null && thing.disguise == gameObject) Destroy(thing.gameObject); }
}
