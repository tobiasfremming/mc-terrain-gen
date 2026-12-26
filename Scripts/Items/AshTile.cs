using UnityEngine;

// A square of ground under a fire: how scorched it is, how much ash lies where (kg of char per m2) and how hot that is. Squares lie on a grid of the world and share their edge points, so ash runs across from one to the next without a seam.
// All of it follows from the wood that has really gone, never from time. No native Unity calls: tested offline.
public sealed class AshTile
{
    public const int N = 17; public const float Cell = 0.075f, Size = (N - 1) * Cell, Reach = 0.4f;
    public int x, z; public float y; public bool moved;       // which square; height of the ground where it began; moved: to be drawn anew
    public readonly float[] kg = new float[N * N], shown = new float[N * N], heat = new float[N * N], burnt = new float[N * N], black = new float[N * N];      // burnt: kg/m2 of all that burnt above it; black: 0..1 how scorched, as shown

    public static int Square(float v) => Mathf.FloorToInt(v / Size);
    public float X(int i) => x * Size + i % N * Cell; public float Z(int i) => z * Size + i / N * Cell;
    public void Clear(int ax, int az, float ay) { x = ax; z = az; y = ay; moved = true; for (int i = 0; i < kg.Length; i++) { kg[i] = shown[i] = burnt[i] = black[i] = 0f; heat[i] = 15f; } }
    // Wood gives off gas and turns to char first; only the char leaves ash. gone: share of the wood that has burnt.
    public static float Falls(float gone) { float t = Mathf.Clamp01((gone - 0.35f) / 0.65f); return t * t * (3f - 2f * t); }
    // lost: kg of wood that burnt `high` metres over the ground at (px, pz); char: the part of it that falls as ash, kg.
    public void Add(float px, float pz, float lost, float high, float ash, float deg)
    {
        lost *= Mathf.Exp(-Mathf.Max(high, 0f) / 0.25f);
        for (int i = 0; i < kg.Length; i++)
        {
            float dx = X(i) - px, dz = Z(i) - pz, d = dx * dx + dz * dz; if (d > Reach * Reach) continue; float w = Mathf.Exp(-d / (2f * 0.07f * 0.07f)); moved = true;
            burnt[i] += lost * Mathf.Exp(-d / (2f * 0.12f * 0.12f)) / (6.28319f * 0.12f * 0.12f); if (ash <= 0f) continue; kg[i] += ash * w / (6.28319f * 0.07f * 0.07f); heat[i] = Mathf.Max(heat[i], Mathf.Lerp(heat[i], 15f + (Mathf.Min(deg, 750f) - 15f) * w, 0.3f));
        }
    }
    public void Step(float dt)
    {
        float cool = 1f - Mathf.Exp(-dt / 90f), come = 1f - Mathf.Exp(-dt / 3f);
        for (int i = 0; i < kg.Length; i++) { heat[i] = Mathf.Lerp(heat[i], 15f, cool); float s = Mathf.Lerp(shown[i], kg[i], come), k = Mathf.Lerp(black[i], 1f - Mathf.Exp(-burnt[i] / 2.5f), come); if (s - shown[i] > 1e-4f || k - black[i] > 1e-4f || heat[i] > 300f) moved = true; shown[i] = s; black[i] = k; }
    }
}
