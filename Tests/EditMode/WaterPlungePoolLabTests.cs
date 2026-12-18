using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Diagnosis (feedback round, plunge pools 5/18): every fall of the CaveLab world (StreamPaths within 1500 m)
    // gets its plunge pool poured as the lab does; for each one that holds no water the log has the reason with the
    // seed column and where the flood left the box, and the carved column under the pool centre ('#' rock, '.' air,
    // 0.5 m steps from pool.y + 2 down 12 m; '|' marks the pool floor).
    public class WaterPlungePoolLabTests
    {
        [Test]
        public void Lab_PlungePools_HoldWater()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var streams = new List<CaveStream>();
            var falls = new List<CaveFall>();
            net.StreamPaths(Vector3.zero, 1500f, streams, falls);
            int pools = 0, ok = 0;
            var log = new System.Text.StringBuilder();
            foreach (var f in falls)
            {
                if (f.poolRadius <= 0f) continue;
                pools++;
                var r = WaterCaveLakes.Pour(world, WaterCaveStreams.PlungePoolRequest(f, null));
                if (r.ok) { ok++; log.Append($"\n  ok   {f.pool} level {r.desc.level:F2} cells {r.desc.footprint.wetCount}"); continue; }
                var col = new System.Text.StringBuilder();
                for (float y = f.pool.y + 2f; y > f.pool.y - 10f; y -= 0.5f)
                {
                    if (Mathf.Abs(y - f.pool.y) < 0.25f) col.Append('|');
                    col.Append(world.Sample(new Vector3(f.pool.x, y, f.pool.z), 0f) > 0f ? '#' : '.');
                }
                log.Append($"\n  DRY  {f.pool} r {f.poolRadius} top {f.top} bottom {f.bottom}: {r.why}\n       column {col}");
            }
            Debug.Log($"[WaterPlungePoolLabTests] {falls.Count} falls, {pools} pools: {ok} hold water{log}");
            Assert.GreaterOrEqual(ok, Mathf.CeilToInt(0.9f * pools), "plunge pools holding water:" + log);
        }
    }
}
