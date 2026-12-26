using System.Collections.Generic;
using UnityEngine;

// Several ShrubSystems (one per species) as one, for a WoodStage takes only one. Its numbers: the system's own times kMost, plus which system.
public sealed class DrivenMany : IDrivenShrubs
{
    public const int kMost = 16; readonly List<IDrivenShrubs> _of = new List<IDrivenShrubs>();
    // The place of a new system, or -1: no more room.
    public int Add(IDrivenShrubs system) { if (_of.Count >= kMost) return -1; _of.Add(system); return _of.Count - 1; }
    public static int Number(int place, int instance) => instance < 0 ? -1 : instance * kMost + place;
    public static int Place(int number) => number % kMost;
    public static int Own(int number) => number / kMost;

    public bool SetDriven(int i) => _of[Place(i)].SetDriven(Own(i));
    public bool ReserveCut(int i) => _of[Place(i)].ReserveCut(Own(i));
    public void UploadPose(int i, ShrubSegFrame[] pose, int segments, ShrubVolState[] clusters, int volumes, Bounds world) => _of[Place(i)].UploadPose(Own(i), pose, segments, clusters, volumes, world);
    public void SetSegRange(int i, uint[] range, int segments) => _of[Place(i)].SetSegRange(Own(i), range, segments);
    public void ReleaseDriven(int i, bool keepCut) => _of[Place(i)].ReleaseDriven(Own(i), keepCut);
    public void ClearCut(int i) => _of[Place(i)].ClearCut(Own(i));
    public int AddPiece(int i) => Number(Place(i), _of[Place(i)].AddPiece(Own(i)));
    public void RemovePiece(int i) => _of[Place(i)].RemovePiece(Own(i));
    public GraphicsBuffer Frames(int i, out int first) => _of[Place(i)].Frames(Own(i), out first);
    public bool Waits(int i) => _of[Place(i)].Waits(Own(i));
}
