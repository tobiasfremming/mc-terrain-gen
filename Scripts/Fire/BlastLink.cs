using UnityEngine;

// Joins the picture of an explosion (FireBlast) to what happens: Explosion.At, the ground's stuff and flying clods (GroundBreak), flying pieces (BreakWorld).
static class BlastLink
{
    static float s_when; static int s_trails, s_clods;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Join()
    {
        Explosion.Happened -= Seen; Explosion.Happened += Seen; GroundBreak.Flung -= Clods; GroundBreak.Flung += Clods; BreakWorld.Flew -= Piece; BreakWorld.Flew += Piece; Quiet(); FireBlast.Coming = Soon; FireBlast.WarmUp();
    }
    // The next charge with a burning fuse. Asked a few times a second, and only while all fluids are in use.
    static (Vector3, float)? Soon(float within)
    {
        Dynamite first = null; foreach (var d in Object.FindObjectsByType<Dynamite>(FindObjectsSortMode.None)) if (d.lit && d.left < within && d.charge != null && d.charge.kind != null && (first == null || d.left < first.left)) first = d; if (first == null) return null; return (first.transform.position, FireBlast.RadiusOf(first.charge.kind.Energy));
    }
    static void Quiet() { var w = Object.FindAnyObjectByType<BreakWorld>(); if (w != null) w.standInFlash = false; }
    static void Seen(ExplosionHit e)
    {
        Quiet(); s_when = Time.time; s_trails = s_clods = 0; Vector3? dust = null; float dusty = 0.7f; System.Func<float, float> hole = null;
        if (GroundBreak.StuffAt(e.point, out var stuff)) { dust = GroundCrater.Linear(stuff.dry); dusty = stuff.kind == GroundKind.Rock ? 0.35f : stuff.kind == GroundKind.Sand ? 1.1f : stuff.kind == GroundKind.Gravel ? 0.6f : stuff.kind == GroundKind.Clay ? 0.75f : 1f; float grown = e.energy * GroundBreak.Bigger * GroundBreak.Bigger * GroundBreak.Bigger; hole = buried => { GroundSize.Hole(grown, buried, stuff, out float r, out _); return r; }; }
        FireBlast.At(e.point, e.energy, e.heave, e.smoke, dust, dusty, hole, !Blast.Dry(e.point));
        if (Blast.Dry(e.point)) { float L = FireBlast.RadiusOf(e.energy); FireGround.Heat(e.point, L, 0.66f * Mathf.Pow(FireBlast.Kilos(e.energy) / 0.2f, 1f / 6f) * Mathf.Sqrt(L / 9.81f), hole != null ? 1.3f * hole(0f) : 0f, e.heave); }
    }
    static void Piece(Vector3 at, Vector3 speed, float size) { if (Time.time - s_when > 2f || s_trails >= 7 || size < 0.10f) return; s_trails++; FireBlast.Trail(at, speed, 0.7f * size, 0.5f + 0.9f * Mathf.Min(1.5f, size * 2f)); }
    static void Clods(GroundCrater c)
    {
        if (Time.time - s_when > 4f) return; Vector3 smoke = Vector3.Lerp(GroundCrater.Linear(c.stuff.dry), new Vector3(0.2f, 0.18f, 0.16f), 0.4f);
        for (int i = 0; i < c.staying && s_clods < 7; i++) { var o = c.clods[i]; float s = o.land - o.start; if (o.land < 0f || s < 0.4f || o.size < 0.08f) continue; s_clods++; FireBlast.Trail(o.from, o.speed, 0.8f * o.size, Mathf.Min(s, 2.2f), 0f, smoke); }
    }
}
