using UnityEngine;

// How snow gathers on trees and leaves them again, kg per m2 of crown from above. Rules only: TreeSnow keeps the number. One cm of the weather's snow is one kg per m2.
public static class SnowLoad
{
    public const float Most = 32f;                      // more than this no crown holds
    // 0..1, how well it clings: four times as well just below 0 degrees as below -3 (after Andreadis et al. 2009, Water Resour. Res. 45).
    public static float Grip(float degrees) => Mathf.Clamp01(0.25f + 0.75f * Mathf.InverseLerp(-3f, -1f, degrees));
    // fell: kg/m2 in this step, hours: how long it was (of the world), wind: m/s in the crowns.
    public static float Next(float load, float fell, float degrees, float wind, float hours)
    {
        float grip = Grip(degrees), most = Most * Mathf.Lerp(0.45f, 1f, grip), s = 3600f * hours;
        if (fell > 0f && load < most) load = most - (most - load) * Mathf.Exp(-fell * Mathf.Lerp(0.6f, 0.9f, grip) / most);        // less of it stays the fuller the crown is (Hedstrom and Pomeroy 1998)
        // it goes with warmth and with wind (in the manner of Roesch et al. 2001), dry snow in a gale much faster
        float gale = Mathf.Max(0f, wind - 8f) / 8f, goes = Mathf.Max(0f, degrees + 3f) / 1.87e5f + wind / 1.56e5f + gale * gale * (1.2f - grip) / 1800f;
        return Mathf.Max(0f, load * Mathf.Exp(-goes * s) - 0.15f * Mathf.Max(0f, degrees) * hours);
    }
}
