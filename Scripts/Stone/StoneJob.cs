using System;
using System.Threading.Tasks;
using UnityEngine;

// One piece of work on a stone, off the main thread: its grid, a blow, the new skins. The main thread leaves the piece alone until Done.
public sealed class StoneJob
{
    public StonePiece piece, flake; public Func<StoneField> grid; public bool strike, plans, fit; public StonePlan plan; public StoneSkin skin, flakeSkin; public float gone; public Exception fault; public StoneTold told;       // told: what came of a swung blow
    public Vector3 from, way; public float force; public uint seed;        // plans: where a swung stone met it
    Task _task;
    public bool Done => _task != null && _task.IsCompleted;
    public StoneJob Start() { _task = Task.Run(Run); return this; }
    void Run()
    {
        try
        {
            if (piece.field == null) piece.field = grid(); Knap.Weighed(piece); if (plans) { plan = Knap.Near(piece.field, from, way, piece.kind, force, piece.worn, seed, out told); strike = plan.told == StoneTold.Flake || plan.told == StoneTold.Crumbles; if (!strike) return; }
            if (strike) flake = Knap.Strike(piece, plan, out gone); var other = flake != null ? Task.Run(() => flakeSkin = Knap.Skin(flake, true)) : null; skin = Knap.Skin(piece, fit); other?.Wait();
        }
        catch (Exception e) { fault = e; }
    }
}
