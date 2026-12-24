using UnityEngine;

// Shift+B (GPU trees plan 2026-12-23, Task 7f): a look at the driven trees hook, nothing more. On the nearest oak (system
// path) the biggest level-1 limb is cut at 35 % of its first segment: the standing tree keeps (0, b) there and hides the
// limb's descendants (it stays on the wind, cut per instance); a piece (ShrubSystem.AddPiece) with the inverse range is
// driven (SetDriven + UploadPose) in its rest pose moved 4 m out along the limb. Shift+B again undoes both. The end caps
// and any motion are the fire / wood tool's, not this key's.
public partial class GpuFloraLab
{
    TreeRun _cutRun;
    int _cutPiece = -1;
    const float CutAt = 0.35f, CutOffset = 4f;

    void UpdateCutKey()
    {
        if (!KeyDown(KeyCode.B) || !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) return;
        if (_cutRun != null) { UndoCut(); return; }
        Camera cam = Camera.main;
        if (cam == null) return;
        TreeRun best = null;
        float bestD = float.MaxValue;
        foreach (var t in _trees)
        {
            if (t.tree.species >= GpuFloraLayout.OakSpeciesCount || t.inst < 0 || _treeSystems[t.tree.species] == null) continue;
            float dd = (t.pos - cam.transform.position).sqrMagnitude;
            if (dd < bestD) { bestD = dd; best = t; }
        }
        if (best == null) { Debug.Log("GpuFloraLab Shift+B: no oak on the system path (F3)", this); return; }
        var sys = _treeSystems[best.tree.species];
        ShrubData d = sys.Variant(best.variant);
        var segs = d.Segments;

        // the biggest limb: the level-1 axis start with the most segments under it (parents come first: index order)
        int n = segs.Length, limb = -1, most = 0;
        var under = new int[n];
        for (int j = n - 1; j >= 0; j--)
        {
            under[j] += 1;
            if (segs[j].parent >= 0) under[segs[j].parent] += under[j];
        }
        for (int j = 0; j < n; j++)
            if (segs[j].level == 1 && segs[j].axisStart == j && under[j] > most) { most = under[j]; limb = j; }
        if (limb < 0) { Debug.Log("GpuFloraLab Shift+B: the oak has no level-1 limb", this); return; }
        var inLimb = new bool[n];
        for (int j = 0; j < n; j++) inLimb[j] = j == limb || (segs[j].parent >= 0 && inLimb[segs[j].parent]);

        var stand = new uint[n];
        var fall = new uint[n];
        for (int j = 0; j < n; j++)
        {
            stand[j] = j == limb ? ShrubSystem.PackRange(0f, CutAt) : inLimb[j] ? ShrubCut.Hidden : ShrubCut.Whole;
            fall[j] = j == limb ? ShrubSystem.PackRange(CutAt, 1f) : inLimb[j] ? ShrubCut.Whole : ShrubCut.Hidden;
        }
        if (!sys.ReserveCut(best.inst) || !sys.SetSegRange(best.inst, stand, n)) { Debug.Log("GpuFloraLab Shift+B: cut pool full", this); sys.ClearCut(best.inst); return; }
        int piece = sys.AddPiece(best.inst);
        if (piece < 0 || !sys.SetSegRange(piece, fall, n) || !sys.SetDriven(piece))
        {
            Debug.Log("GpuFloraLab Shift+B: no piece (piece limit, cut pool or wind pool full)", this);
            if (piece >= 0) sys.RemovePiece(piece);
            sys.ClearCut(best.inst);
            return;
        }

        // the piece's pose: rest frames moved out along the limb (object space), still (prev = now), volumes at rest
        Vector3 ax = segs[limb].Axis;
        Vector3 offObj = new Vector3(ax.x, 0f, ax.z);
        offObj = offObj.sqrMagnitude > 1e-6f ? offObj.normalized * CutOffset : Vector3.right * CutOffset;
        var frames = new ShrubSegFrame[n];
        for (int j = 0; j < n; j++) frames[j] = ShrubSegFrame.Rest(segs[j].Pivot + offObj);
        var vols = new ShrubVolState[d.Volumes != null ? d.Volumes.Length : 0];
        ShrubSystemCpu.RestBounds(d, out Vector3 rc, out Vector3 re);
        Vector3 offWorld = best.rot * (offObj * best.tree.scale);
        Bounds box = ShrubSystemCpu.InstanceBounds(new ShrubVariant { restCentre = rc, restExtents = re }, best.pos + offWorld, best.rot, best.tree.scale);
        sys.UploadPose(piece, frames, n, vols, vols.Length, box);
        _cutRun = best;
        _cutPiece = piece;
        Debug.Log($"GpuFloraLab Shift+B: oak {best.seed} limb segment {limb} ({most} segments) cut at {CutAt:F2}; piece instance {piece} driven {CutOffset} m out (Shift+B again: undo)", this);
    }

    void UndoCut()
    {
        var sys = _treeSystems[_cutRun.tree.species];
        if (sys != null)
        {
            if (_cutPiece >= 0) sys.RemovePiece(_cutPiece);
            sys.ClearCut(_cutRun.inst);
        }
        _cutRun = null;
        _cutPiece = -1;
    }
}
