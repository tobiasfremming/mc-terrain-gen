using System;
using System.Reflection;
using UnityEngine;

// How a hole gets into the terrain's edits. TerrainModificationSystem is getting two calls for it, SetVoxels and MarkChanged; where they are there they are used, and a hole then waits its
// turn with all other digging. Until then the voxels are written on the worker (GroundCrater.Write) and the event is raised by reflection. When the calls are in for good this becomes two lines.
public static class GroundTell
{
    delegate void SetCall(Vector3Int min, int nx, int ny, int nz, float[] totals, bool affectsPhysics);
    delegate void MarkCall(Bounds region, bool affectsPhysics);
    const BindingFlags kPublic = BindingFlags.Instance | BindingFlags.Public;
    static readonly Type[] s_set = { typeof(Vector3Int), typeof(int), typeof(int), typeof(int), typeof(float[]), typeof(bool) }, s_mark = { typeof(Bounds), typeof(bool) };
    static readonly FieldInfo s_heard = typeof(TerrainModificationSystem).GetField("RegionModified", BindingFlags.Instance | BindingFlags.NonPublic);

    // Do these edits have the new calls?
    public static bool Waits(object edits) => edits.GetType().GetMethod("SetVoxels", kPublic, null, s_set, null) != null;

    // Totals of the edits per voxel, x fastest, NaN: leave it. It may run later than this line
    public static void Set(object edits, Vector3Int min, Vector3Int n, float[] totals) => ((SetCall)Delegate.CreateDelegate(typeof(SetCall), edits, edits.GetType().GetMethod("SetVoxels", kPublic, null, s_set, null)))(min, n.x, n.y, n.z, totals, true);

    // Everyone who listens to digs: chunks, colliders, water, creatures. A stamp as wide as a crater would do it too, but costs the main thread milliseconds
    public static void Changed(object edits, Bounds b)
    {
        var m = edits.GetType().GetMethod("MarkChanged", kPublic, null, s_mark, null); if (m != null) { ((MarkCall)Delegate.CreateDelegate(typeof(MarkCall), edits, m))(b, true); return; }
        if (!(edits is TerrainModificationSystem t)) return; if (s_heard != null) { (s_heard.GetValue(t) as Action<Bounds, bool>)?.Invoke(b, true); return; }
        t.StampLine(b.min, b.max, 0.5f * t.physical.voxelSize, 0f, true);
    }
}
