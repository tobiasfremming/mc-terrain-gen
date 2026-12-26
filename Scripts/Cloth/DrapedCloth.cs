using System;
using UnityEngine;

public enum ClothLevel { Fine, Coarse, Still }

// One cloth at all its levels of detail. What is seen always has the points of the fine sheet: worked out one by one near you; further off its shape at rest, moved as a coarse sheet moves; at last only at rest.
// When the level changes, what is seen goes on from where it was: the difference is kept and melts away. Any thread, one at a time
public sealed class DrapedCloth
{
    public readonly ClothBody fine, coarse; public readonly Vector3[] rest; readonly Vector3[] _coarseRest, _p, _left; readonly ClothBary[] _on, _back;      // _on: fine points in the coarse sheet, _back the other way
    public readonly ClothCorner[] shown; public readonly float[] free; public Vector3 low, high; public ClothLevel level = ClothLevel.Still; float _fade, _fadeOver = 1f; public bool Ready { get; private set; } public bool Moving => level != ClothLevel.Still || _fade > 0f;       // free: 0 held .. 1 flaps
    int _slice; const int kCoarse = 60, kFine = 45;       // slices of 1/12 s: how long it is given to come to rest

    public DrapedCloth(ClothSpec s)
    {
        coarse = new ClothBody(s, s.coarse, 1f / 240f); fine = new ClothBody(s, s.fine, 1f / 480f); int n = fine.x.Length; rest = new Vector3[n]; _p = new Vector3[n]; _left = new Vector3[n]; shown = new ClothCorner[n]; free = new float[n]; _coarseRest = new Vector3[coarse.x.Length]; _on = coarse.sheet.Find(fine.sheet.points); _back = fine.sheet.Find(coarse.sheet.points);
    }
    // A bit of falling into place, some ms; true: done. The coarse sheet falls first and the fine one goes on from there, which takes far fewer steps
    public bool Settle()
    {
        if (Ready) return true; var none = new ClothAir(Vector3.zero); if (_slice < kCoarse) coarse.Step(ClothBody.Longest, none, _slice < kCoarse / 2 ? 1.5f : 4f); else { if (_slice == kCoarse) { Array.Copy(coarse.x, _coarseRest, coarse.x.Length); From(fine, coarse.x, null, _on); fine.Clear(); } fine.Step(ClothBody.Longest, none, _slice < kCoarse + kFine / 2 ? 2f : 5f); }
        if (++_slice < kCoarse + kFine) return false; Array.Copy(fine.x, rest, rest.Length); fine.Still(); coarse.Still();
        var held = new System.Collections.Generic.List<int>(); for (int i = 0; i < rest.Length; i++) if (fine.Held(i) || fine.Lies(i, 0.035f)) held.Add(i); for (int i = 0; i < rest.Length; i++) { float d = 1e9f; foreach (int k in held) d = Mathf.Min(d, (fine.sheet.points[k] - fine.sheet.points[i]).sqrMagnitude); d = Mathf.Clamp01(Mathf.Sqrt(d) / 0.7f); free[i] = d * d * (3f - 2f * d); }
        Ready = true; Show(); return true;
    }
    public void SettleAll() { while (!Settle()) { } }

    static void From(ClothBody to, Vector3[] x, Vector3[] v, ClothBary[] on) { for (int i = 0; i < to.x.Length; i++) { if (to.Held(i)) continue; var b = on[i]; to.x[i] = x[b.a] * b.x + x[b.b] * b.y + x[b.c] * b.z; to.v[i] = v == null ? Vector3.zero : v[b.a] * b.x + v[b.b] * b.y + v[b.c] * b.z; } }

    void Go(ClothLevel to)
    {
        int n = rest.Length; var from = level; level = to; if (to == ClothLevel.Fine)
        {
            fine.Still(); if (from == ClothLevel.Coarse) From(fine, coarse.x, coarse.v, _on); for (int i = 0; i < n; i++) if (!fine.Held(i)) fine.x[i] = shown[i].p;      // it goes on from what is seen, once its threads are as long as they should be
            fine.Ease(); for (int i = 0; i < n; i++) _left[i] = shown[i].p - fine.x[i]; _fade = 1f; _fadeOver = 0.5f; return;
        }
        if (to == ClothLevel.Coarse)
        {
            coarse.Still(); for (int i = 0; i < coarse.x.Length; i++)
            {
                if (coarse.Held(i)) continue; var b = _back[i]; coarse.x[i] = _coarseRest[i] + (shown[b.a].p - rest[b.a]) * b.x + (shown[b.b].p - rest[b.b]) * b.y + (shown[b.c].p - rest[b.c]) * b.z; if (from == ClothLevel.Fine) coarse.v[i] = fine.v[b.a] * b.x + fine.v[b.b] * b.y + fine.v[b.c] * b.z;
            }
            coarse.Ease(); ClothFast.Lift(rest, _on, coarse.x, coarse.v, 0f, _coarseRest, _p);
        }
        else Array.Copy(rest, _p, n); for (int i = 0; i < n; i++) _left[i] = shown[i].p - _p[i]; _fade = 1f; _fadeOver = to == ClothLevel.Still ? 1.8f : 0.7f;
    }
    public void Step(ClothLevel want, float time, in ClothAir air)
    {
        if (!Ready) return; if (want != level) Go(want); if (level == ClothLevel.Fine) fine.Step(time, air); else if (level == ClothLevel.Coarse) coarse.Step(time, air); _fade = Mathf.Max(0f, _fade - time / _fadeOver); Show();
    }
    void Show()
    {
        if (level == ClothLevel.Coarse) ClothFast.Lift(rest, _on, coarse.x, coarse.v, coarse.Ahead, _coarseRest, _p); else if (level == ClothLevel.Still) Array.Copy(rest, _p, rest.Length); else { var x = fine.x; var v = fine.v; float a = fine.Ahead; for (int i = 0; i < _p.Length; i++) _p[i] = x[i] + a * v[i]; }
        ClothFast.Look(_p, _left, _fade * _fade * (3f - 2f * _fade), fine.sheet.tris, shown, out low, out high);
    }
}
