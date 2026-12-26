using UnityEngine;

// The lab's ground: level with low bumps, in stripes of different ground side by side along x. Its middle is `origin`.
public sealed class GroundStripes : DensityField
{
    public static readonly GroundKind[] Kinds = { GroundKind.Soil, GroundKind.Clay, GroundKind.Gravel, GroundKind.Sand, GroundKind.Rock };
    public Vector3 origin; public float stripe = 16f, length = 64f;
    public float Wide => stripe * Kinds.Length;

    public int Index(float x) => Mathf.Clamp(Mathf.FloorToInt((x - origin.x) / stripe + 0.5f * Kinds.Length), 0, Kinds.Length - 1);
    public GroundStuff StuffAt(Vector3 p) => GroundStuff.Of(Kinds[Index(p.x)]);
    public float Middle(int stripeIndex) => origin.x + (stripeIndex + 0.5f - 0.5f * Kinds.Length) * stripe;

    public float Height(float x, float z)
    {
        x -= origin.x; z -= origin.z; float edge = Mathf.Clamp01(Mathf.Min(0.5f * Wide - Mathf.Abs(x), 0.5f * length - Mathf.Abs(z)) / 3f);      // level at its border, where a floor may meet it
        return origin.y + edge * (0.16f * Mathf.Sin(0.31f * x + 1f) * Mathf.Cos(0.27f * z) + 0.05f * Mathf.Sin(0.9f * x + 0.6f * z));
    }
    public override float Sample(Vector3 p, float filterWidth) => Height(p.x, p.z) - p.y;
    public override float SurfaceHardness(Vector3 p) { switch (Kinds[Index(p.x)]) { case GroundKind.Rock: return 1f; case GroundKind.Gravel: return 0.6f; case GroundKind.Clay: return 0.4f; case GroundKind.Sand: return 0.05f; default: return 0.3f; } }
    public override bool TryGetHeightBounds(out float minH, out float maxH) { minH = origin.y - 0.25f; maxH = origin.y + 0.25f; return true; }
    protected override void OnValidate() { }
}
