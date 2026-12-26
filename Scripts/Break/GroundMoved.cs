using System;
using System.Collections.Generic;
using UnityEngine;

// "The ground is another here": one place to hear of it for everything that lies on the ground, whoever changed it (blast, shovel, filling), in the world and in the labs' patches.
//   Dug: it is in the edits now (DensityField); what one sees and touches follows some frames later.
//   Settled: the colliders are there too: from now on a ray finds the new ground, and sleeping bodies there have been woken.
// Both on the main thread, with the bounds of the change. Quick digs in one place come as one Settled.
public static class GroundMoved
{
    public static event Action<Bounds> Dug, Settled;
    sealed class Wait { public Bounds b; public float first, heard; } static readonly List<Wait> s_wait = new List<Wait>(); static TerrainModificationSystem s_world;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { Dug = Settled = null; s_wait.Clear(); Bind(null); MarchingChunk.ColliderChanged -= Chunk; }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin() { MarchingChunk.ColliderChanged -= Chunk; MarchingChunk.ColliderChanged += Chunk; Quits = false; Application.quitting -= End; Application.quitting += End; Sweep(); var o = new GameObject(kClock); UnityEngine.Object.DontDestroyOnLoad(o); o.AddComponent<GroundMovedClock>(); }
    // No DontSave on it: an object with that, outside every scene, is still there after Play. Earlier versions left such ones behind
    const string kClock = "Ground moved"; static void End() => Quits = true;
    static void Sweep()
    {
#if UNITY_EDITOR
        foreach (var o in Resources.FindObjectsOfTypeAll<GameObject>()) if (o != null && o.name == kClock && o.transform.parent == null && (o.hideFlags & HideFlags.DontSave) == HideFlags.DontSave && !UnityEditor.EditorUtility.IsPersistent(o)) UnityEngine.Object.DestroyImmediate(o);
#endif
    }
    // Play is ending. What is only destroyed 'later' now stays, if it is marked DontSave: meshes, textures and fields of the ground go through this
    public static bool Quits { get; private set; }
    public static void Gone(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying && !(Quits && !(o is GameObject))) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }

    static void Bind(TerrainModificationSystem to) { if (s_world == to) return; if (s_world != null) s_world.RegionModified -= Edited; s_world = to; if (to != null) to.RegionModified += Edited; }
    static void Edited(Bounds b, bool physics) { if (!physics || !Application.isPlaying) return; Dug?.Invoke(b); for (int i = 0; i < s_wait.Count; i++) { var w = s_wait[i]; if (Time.unscaledTime - w.first > 0.3f || !w.b.Intersects(b)) continue; w.b.Encapsulate(b); w.heard = 0f; return; } s_wait.Add(new Wait { b = b, first = Time.unscaledTime }); }
    static void Chunk(MarchingChunk c) { if (s_wait.Count == 0) return; var b = c.WorldBounds; foreach (var w in s_wait) if (w.b.Intersects(b)) w.heard = Time.unscaledTime; }

    // For ground that is not the world (GroundPatch)
    public static void Tell(Bounds b) => Dug?.Invoke(b);
    public static void Lies(Bounds b) { TerrainPhysicsWaker.Wake(b); Settled?.Invoke(b); }

    // Far from everything, so that what listens has run once before the first real dig
    internal static void Rehearse(Vector3 at) { var b = new Bounds(at, Vector3.one); Dug?.Invoke(b); Lies(b); }

    internal static void Tick()
    {
        using var clocked = BlastClock.Of("GroundMoved.Tick");
        if (Time.frameCount % 30 == 0) GroundBreak.WarmLater();      // ground may come after the scene
        var m = MCChunkManager.Instance; Bind(m != null ? m.Modifications : null); float t = Time.unscaledTime;
        for (int i = s_wait.Count - 1; i >= 0; i--) { var w = s_wait[i]; if ((w.heard <= 0f || t - w.heard < 0.1f) && t - w.first < 2.5f) continue; s_wait.RemoveAt(i); Lies(w.b); }      // all its chunks have come, or none will: too far off for colliders
    }
}
[DefaultExecutionOrder(-40)] public sealed class GroundMovedClock : MonoBehaviour { void Update() => GroundMoved.Tick(); }
