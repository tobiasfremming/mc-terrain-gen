using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Growing a tree takes up to a second (grammar, build, its rods, its mesh's points). Here a thread of its own does it, the main thread only makes the Mesh, one a frame.
public sealed partial class WoodStage
{
    const int kKept = 8;                                    // grown trees that nobody uses now, kept for the next Reset
    sealed class Soon { public Build build; public Vector3 foot; public WoodCondition condition; public float yaw; public Action<int> then; }
    readonly List<Soon> _soon = new List<Soon>(); readonly Queue<Build> _toGrow = new Queue<Build>(); Thread _grower; bool _stop; int _meshAt = -1;

    // Has this tree been grown, so that Plant costs next to nothing? If not, it begins to grow now: ask again next frame. In a coroutine: while (!stage.Grown(s, seed, kind)) yield return null;
    // True as well when it could not be grown: Plant then says why.
    public bool Grown(ShrubSpecies species, uint seed, WoodKind kind)
    {
        Begin(); var b = Have(species, seed, kind); if (!b.grown) return false; if (b.mesh != null || b.wrong != null) return true;
        if (_meshAt == Time.frameCount) return false; _meshAt = Time.frameCount; Finish(b); return true;
    }

    // Plants it when it is grown, a second or so later the first time; then gets its number. Clear forgets those that still wait.
    public void PlantSoon(ShrubSpecies species, uint seed, Vector3 foot, WoodKind kind, WoodCondition condition = default, float yaw = 0f, Action<int> then = null)
    {
        Begin(); _soon.Add(new Soon { build = Have(species, seed, kind), foot = foot, condition = condition, yaw = yaw, then = then });
    }

    void Growing()
    {
        for (int i = 0; i < _soon.Count; i++)
        {
            var s = _soon[i]; var b = s.build; if (!b.grown) continue; _soon.RemoveAt(i); if (b.wrong != null) { _builds.Remove(b); Debug.LogException(b.wrong, this); return; }
            if (b.species == null) return; int id = Plant(b.species, b.seed, s.foot, b.kind, s.condition, s.yaw); s.then?.Invoke(id); return;      // one a frame
        }
    }

    // The build of a tree, known or begun.
    Build Have(ShrubSpecies species, uint seed, WoodKind kind)
    {
        var b = _builds.Find(x => x.species == species && x.seed == seed && x.kind.Equals(kind)); if (b != null) { b.used = Time.frameCount; return b; }
        b = new Build { species = species, seed = seed, kind = kind, used = Time.frameCount, job = ShrubBuild.Job(species, seed) }; _builds.Add(b);
        lock (_toGrow) { _toGrow.Enqueue(b); if (_grower == null) { _stop = false; _grower = new Thread(Grower, 16 * 1024 * 1024) { IsBackground = true, Name = "WoodStage grows" }; _grower.Start(); } }
        return b;
    }

    // Waits until it is grown and makes its mesh.
    void Finish(Build b)
    {
        if (!b.grown) lock (_toGrow) while (!b.grown) Monitor.Wait(_toGrow);
        if (b.wrong != null) { _builds.Remove(b); throw new InvalidOperationException("WoodStage: this tree does not grow", b.wrong); }
        if (b.mesh == null) { b.mesh = Riding(b.skin); b.skin = null; }
    }

    // The thread: ends when there is nothing left to grow. No Unity objects here, only sums.
    void Grower()
    {
        while (true)
        {
            Build b; lock (_toGrow) { if (_stop || _toGrow.Count == 0) { _grower = null; foreach (var x in _toGrow) { x.wrong = new OperationCanceledException(); x.grown = true; } _toGrow.Clear(); Monitor.PulseAll(_toGrow); return; } b = _toGrow.Dequeue(); }
            try { ShrubData d = ShrubBuild.BuildMaths(b.job); b.skin = Shaped(d, b.kind, settings, thinnestDrawn, mostLeaves, out b.shape); } catch (Exception e) { b.wrong = e; }
            lock (_toGrow) { b.grown = true; Monitor.PulseAll(_toGrow); }
        }
    }
    static WoodSkin Shaped(ShrubData d, WoodKind kind, WoodSettings settings, float thinnest, int leaves, out WoodShape shape)
    {
        shape = new WoodShape(d, kind, settings); _ = shape.Limbs; _ = shape.Limber; var skin = new WoodSkin(); WoodMeshes.Bark(skin, shape, thinnest); WoodMeshes.Leaves(skin, shape, d, leaves); WoodMeshes.Pads(skin, shape, d); return skin;
    }

    // Play ends or the scene goes: no thread may be left behind when the scripts are loaded anew.
    void StopGrowing() { Thread t; lock (_toGrow) { _stop = true; t = _grower; } t?.Join(5000); }

    // Of the grown trees that nobody uses only the last few stay.
    void Forget(int keep)
    {
        while (true)
        {
            int idle = 0; Build old = null; foreach (var b in _builds) { if (b.users > 0 || !b.grown || _soon.Exists(s => s.build == b)) continue; idle++; if (old == null || b.species == null && old.species != null || b.used < old.used) old = b; }
            if (old == null || idle <= keep && old.species != null) return; if (old.mesh != null) Destroy(old.mesh); _builds.Remove(old);
        }
    }
}
