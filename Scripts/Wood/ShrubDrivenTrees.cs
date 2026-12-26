using System.Collections.Generic;
using UnityEngine;

// The real trees: passes WoodShrubs' calls on to a ShrubSystem. One per system, and one WoodStage per system.
//   var trees = new ShrubDrivenTrees(system); stage.Use(trees);
//   int id = trees.Follow(stage, species, WoodKind.Oak, system.AddInstance(variant, p, q, 1f), variant, p, q, 1f, seed);
//   stage.shrubs.Fell += (instance, tree) => trees.RemoveInstance(instance);
// Each frame: WoodStage.Update (steps, uploads), the owner's LateUpdate (system.Tick), WoodStage.LateUpdate (torn ends).
public sealed class ShrubDrivenTrees : IDrivenShrubs
{
    public readonly ShrubSystem system; readonly Dictionary<int, WoodShape> _shapes = new Dictionary<int, WoodShape>(); readonly HashSet<int> _driven = new HashSet<int>(), _cut = new HashSet<int>(); int _told;
    public int driven => _driven.Count; public int cuts => _cut.Count;
    public ShrubDrivenTrees(ShrubSystem system) { this.system = system; }

    // An instance that can break from now on; place as it was given to AddInstance. Returns the tree's number for WoodWorld. The shape is made once per variant, so a variant has one kind of wood.
    public int Follow(WoodStage stage, ShrubSpecies species, WoodKind kind, int instance, int variant, Vector3 foot, Quaternion turn, float scale, uint seed, WoodCondition condition = default, PlantWind? plant = null, PlantSnow? snow = null)
    {
        if (!_shapes.TryGetValue(variant, out var shape)) _shapes[variant] = shape = new WoodShape(system.Variant(variant), kind, stage.settings);
        return stage.Follow(instance, shape, foot, turn, scale, seed, condition, species, plant, snow);
    }

    // What the ShrubSystem refuses is said once each: no slot and no place may be right (WoodShrubs makes room), a lost cut never is.
    bool Told(bool did, int bit, string what, int instance) { if (!did && (_told & bit) == 0) { _told |= bit; Debug.LogWarning("ShrubDrivenTrees: the ShrubSystem refused " + what + " of instance " + instance); } return did; }
    public bool SetDriven(int instance) { bool did = Told(system.SetDriven(instance), 1, "a slot for the pose", instance); if (did) _driven.Add(instance); return did; }
    public bool ReserveCut(int instance) { bool did = Told(system.ReserveCut(instance), 2, "a place for the cut", instance); if (did) _cut.Add(instance); return did; }
    public void UploadPose(int instance, ShrubSegFrame[] pose, int segments, ShrubVolState[] clusters, int volumes, Bounds world) => system.UploadPose(instance, pose, segments, clusters, volumes, world);
    // The tree itself out of the ShrubSystem, and out of the count.
    public void RemoveInstance(int instance) { system.RemoveInstance(instance); _driven.Remove(instance); _cut.Remove(instance); }
    public void SetSegRange(int instance, uint[] range, int segments) => Told(system.SetSegRange(instance, range, segments), 4, "the cut", instance);
    public void ReleaseDriven(int instance, bool keepCut) { system.ReleaseDriven(instance, keepCut); _driven.Remove(instance); if (!keepCut) _cut.Remove(instance); }
    public void ClearCut(int instance) { system.ClearCut(instance); _cut.Remove(instance); }
    public int AddPiece(int instance) { int piece = system.AddPiece(instance); Told(piece >= 0, 8, "a piece", instance); return piece; }
    public void RemovePiece(int piece) { system.RemovePiece(piece); _driven.Remove(piece); _cut.Remove(piece); }
    public GraphicsBuffer Frames(int instance, out int first) => system.Frames(instance, out first);
    public bool Waits(int instance) => system.IsDriven(instance) && system.Frames(instance, out _) == null;
}
