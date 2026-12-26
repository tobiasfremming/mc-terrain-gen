using System;
using NUnit.Framework;
using UnityEngine;

public class ErosionFastTests
{
    // The World's ground is made with one, or without Burst with the other
    [Test] public void AddsTheSameHeightAsThePlainFilter()
    {
        var r = new System.Random(5); double most = 0, sum = 0; const int n = 4000;
        for (int i = 0; i < n; i++)
        {
            var p = i % 2 == 0 ? ErosionParams.Mountain : ErosionParams.DesertMountain; if (i % 3 == 0) p.assumedSlope.y = 0.6f; float x = (float)(r.NextDouble() * 133000), z = (float)(r.NextDouble() * 75000), a = (float)(r.NextDouble() * 6.28), steep = (float)(r.NextDouble() * r.NextDouble() * 1.5), fw = i % 4 == 0 ? 0f : (float)(r.NextDouble() * 40), at = (float)(r.NextDouble() * 2 - 1); var land = new Vector3(500f, steep * Mathf.Cos(a), steep * Mathf.Sin(a));
            float d = Math.Abs(ErosionNoise.Filter(x, z, land, at, p, 7u, fw, out _).x - ErosionFast.Height(x, z, land.x, land.y, land.z, at, ref p, 7u, TerrainNoise.DetailFade(1e6f, 1f) < 1f ? fw : 0f)); sum += d; most = Math.Max(most, d);
        }
        Assert.Less(sum / n, 0.002, "m, on the whole"); Assert.Less(most, 0.1, "m, the worst of them: the direction of a gully hangs on the sign of a sine");
    }
}
