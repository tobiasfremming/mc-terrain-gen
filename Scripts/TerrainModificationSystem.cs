using System;
using UnityEngine;

// Facade for all runtime terrain edits, decoupled from the chunk manager and
// from whoever triggers the edits (player footprints, digging tools,
// explosions...). Edits are voxel-delta stamps in one of two layers:
//
//   VISUAL  (affectsPhysics = false): rendered but ignored by collision.
//           Footprints live here, so walking never re-cooks colliders and the
//           character stands on the smooth base terrain.
//   PHYSICAL (affectsPhysics = true): rendered AND baked into collision.
//           Use for gameplay digging, craters, etc.
//
// Each layer is a TerrainModificationCache with the short-term -> persistent
// two-tier storage. Listeners (the chunk manager) subscribe to RegionModified
// to remesh affected chunks.
public class TerrainModificationSystem
{
    public readonly TerrainModificationCache visual;
    public readonly TerrainModificationCache physical;

    // Maximum accumulated lowering per voxel, meters (stamps only; carving is
    // self-limiting and ignores this).
    public float maxDepth = 2.35f;

    // Base terrain field, needed by CarveSphere to know how much density to
    // remove. Set by the chunk manager.
    public DensityField baseField;

    // (world bounds of the edit, affectsPhysics)
    public event Action<Bounds, bool> RegionModified;

    public TerrainModificationSystem(float voxelSize, float shortTermSeconds)
    {
        visual = new TerrainModificationCache(voxelSize) { shortTermSeconds = shortTermSeconds };
        physical = new TerrainModificationCache(voxelSize) { shortTermSeconds = shortTermSeconds };
    }

    // While the chunks round an edit are being built (MCChunkManager's edit round), further digging waits: chunks that lie side by side
    // must be built from the same ground, or a crack shows between them. It is a few hundredths of a second.
    readonly System.Collections.Generic.List<Action> _waiting = new System.Collections.Generic.List<Action>();
    public bool Held { get; private set; }
    public void Hold() => Held = true;
    public void Release() { if (!Held) return; Held = false; var due = _waiting.ToArray(); _waiting.Clear(); foreach (var edit in due) edit(); }
    bool Waits(bool affectsPhysics, Action edit) { if (!Held || !affectsPhysics) return false; _waiting.Add(edit); return true; }

    TerrainModificationCache Layer(bool affectsPhysics) => affectsPhysics ? physical : visual;

    // depth > 0 lowers the terrain, depth < 0 raises it.
    public void StampSphere(Vector3 center, float radius, float depth, bool affectsPhysics = false)
    {
        if (Waits(affectsPhysics, () => StampSphere(center, radius, depth, affectsPhysics))) return;
        Layer(affectsPhysics).Stamp(center, radius, depth, maxDepth, Time.time);
        Notify(center, center, radius, affectsPhysics);
    }

    // Carve a smooth capsule-shaped groove from a to b (continuous trails).
    public void StampLine(Vector3 a, Vector3 b, float radius, float depth, bool affectsPhysics = false)
    {
        if (Waits(affectsPhysics, () => StampLine(a, b, radius, depth, affectsPhysics))) return;
        Layer(affectsPhysics).StampSegment(a, b, radius, depth, maxDepth, Time.time);
        Notify(a, b, radius, affectsPhysics);
    }

    // Remove a full sphere of material (true 3D carving: digging, tunnels,
    // caves). One call excavates the whole sphere regardless of rock depth.
    public void CarveSphere(Vector3 center, float radius, bool affectsPhysics = true)
    {
        if (baseField == null)
        {
            Debug.LogWarning("[TerrainModificationSystem] CarveSphere needs baseField set.");
            return;
        }
        if (Waits(affectsPhysics, () => CarveSphere(center, radius, affectsPhysics))) return;
        var layer = Layer(affectsPhysics);
        layer.CarveSphere(center, radius, baseField, Time.time);
        Notify(center, center, radius + layer.voxelSize * 2f, affectsPhysics);
    }

    // Take `amount` metres off the surface round `center`, softly (below 0: build it up). Repeated, it digs as deep as you like.
    public void Shape(Vector3 center, float radius, float amount, bool affectsPhysics = true)
    {
        if (baseField == null) { Debug.LogWarning("[TerrainModificationSystem] Shape needs baseField set."); return; }
        if (Waits(affectsPhysics, () => Shape(center, radius, amount, affectsPhysics))) return;
        var layer = Layer(affectsPhysics);
        layer.Shape(center, radius, amount, baseField, Time.time);
        Notify(center, center, radius + layer.voxelSize, affectsPhysics);
    }

    // Write a whole box of voxels and tell the listeners once (see TerrainModificationCache.SetVoxels for the order and the meaning of
    // the values). The values are copied if they have to wait, so the array may be used again straight away.
    public void SetVoxels(Vector3Int min, int nx, int ny, int nz, float[] totals, bool affectsPhysics = true)
    {
        if (Held && affectsPhysics && totals != null)
        {
            var kept = (float[])totals.Clone();
            _waiting.Add(() => SetVoxels(min, nx, ny, nz, kept, affectsPhysics)); return;
        }
        var layer = Layer(affectsPhysics);
        layer.SetVoxels(min, nx, ny, nz, totals, Time.time);
        Vector3 a = (Vector3)min * layer.voxelSize, b = (Vector3)(min + new Vector3Int(nx - 1, ny - 1, nz - 1)) * layer.voxelSize;
        Notify(a, b, layer.voxelSize, affectsPhysics);
    }

    // Add to a box of voxels (see TerrainModificationCache.AddVoxels). by: whoever hears of its own edit again can know it by EditedBy.
    public void AddVoxels(Vector3Int min, int nx, int ny, int nz, float[] adds, bool affectsPhysics = true, object by = null)
    {
        if (Held && affectsPhysics && adds != null)
        {
            var kept = (float[])adds.Clone();
            _waiting.Add(() => AddVoxels(min, nx, ny, nz, kept, affectsPhysics, by)); return;
        }
        var layer = Layer(affectsPhysics);
        layer.AddVoxels(min, nx, ny, nz, adds, Time.time);
        EditedBy = by;
        try { Notify((Vector3)min * layer.voxelSize, (Vector3)(min + new Vector3Int(nx - 1, ny - 1, nz - 1)) * layer.voxelSize, layer.voxelSize, affectsPhysics); }
        finally { EditedBy = null; }
    }
    public object EditedBy { get; private set; }   // only while RegionModified is being told

    // For edits written straight into a layer: tell the listeners what changed. Such an edit does not wait for the chunks being
    // built (Hold), so a crack can show for a moment: use the calls above where they will do.
    public void MarkChanged(Bounds region, bool affectsPhysics = true) => RegionModified?.Invoke(region, affectsPhysics);

    void Notify(Vector3 a, Vector3 b, float radius, bool affectsPhysics)
    {
        var bounds = new Bounds((a + b) * 0.5f, Vector3.zero);
        bounds.Encapsulate(a);
        bounds.Encapsulate(b);
        bounds.Expand(radius * 2f);
        RegionModified?.Invoke(bounds, affectsPhysics);
    }

    public void SetShortTermSeconds(float seconds)
    {
        visual.shortTermSeconds = seconds;
        physical.shortTermSeconds = seconds;
    }

    // Consolidate idle short-term entries into the persistent tier.
    public void Flush(float now)
    {
        visual.Flush(now);
        physical.Flush(now);
    }
}
