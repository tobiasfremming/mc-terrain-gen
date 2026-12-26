using System;

// The runtime's clock and the blend between two wind grids, apart from Unity so it can be tested. The blend runs on play time, not on the grids'
// own times, and the next grid only takes over when the blend has arrived: whatever the clock does (slower, paused, set back) and however late a
// grid is, the wind shown never steps, and a request never lies further ahead than the two blends still to come.
public sealed class WindTimeline
{
    public double Clock;                       // seconds of world time
    public float Blend { get; private set; } = 1f;
    public bool CanSwap => Blend >= 1f;

    // dt: seconds of play; tick: length of a blend.
    public void Advance(double dt, double tick) => Blend = (float)Math.Min(1.0, Blend + dt / Math.Max(0.02, tick));
    public void Swapped() { Blend = 0f; _from = 0f; }

    // Something changed that must show at once, not two grids later: what is shown now becomes the start of the rest of this blend (Shown goes from 0 to 1 in it),
    // and the next grid is made again for where it ends. The blend itself, and with it the grids to come, goes on as it was.
    float _from;
    public float Shown => _from <= 0f ? Blend : _from >= 1f ? 1f : (Blend - _from) / (1f - _from);
    public void Turned() => _from = Blend;
    public float Left(double tick) => (float)((1.0 - Blend) * tick);       // s until the next grid is fully shown

    // The moment to compute next: where the clock will be when that grid is fully shown.
    public double PostTime(double timeScale, double tick) => Clock + (2.0 - Blend) * tick * Math.Max(0.0, timeScale);

    // What to multiply a wind of 'speed' m/s by for the grass: 1 at 'tuned', more below it, less above.
    public static float GrassFactor(float speed, float tuned, float response) => (float)Math.Pow(Math.Max(speed, 0.05f) / tuned, response - 1f);
}
