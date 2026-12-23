using System;

namespace WorldBuild
{
    // Everything about the erosion one may want to change. The defaults make the world the user chose.
    [Serializable]
    public class WorldSettings
    {
        public float cell = 75f;                        // m between points, 50..300
        public int[] steps = { 90, 26, 11, 5 };         // erosion steps, coarse to fine; the last level has the cell above, each before it twice the one after
        public int seed = 0;                            // 0: the saved land; anything else: new plates and continents
        public float calmSlope = 0.085f, ruggedSlope = 0.20f;   // the land's mean slope at which it starts to be rugged, and is fully so
        public float plainSlope = 0.018f, hillSlope = 0.09f, mountainSlope = 0.8f;   // the steepest slopes that last, m per m
        public float smallStreams = 1.2e6f;             // water (m2 of wet land) below which slopes creep smooth instead of being cut
        public float pitArea = 60f;                     // km2: closed pits below the sea smaller than this become land
        public float canyonHardness = 0.75f, dolomiteHardness = 0.7f, dolomiteHeight = 430f;
        public int deltas = 60;
        public float deltaSize = 0.2f, lakeDepth = 1f;  // m of water from which a hollow counts as a lake
        public int lakes = 0;                           // extra lake basins
        public float ice = 1f;                          // how hard the ice age's glaciers dug: 0 not at all, 2 extreme
        public float iceCold = 0.35f;                   // temperature (0..1) below which snow became ice
        public float fjordDepth = 1300f;                // m the largest glaciers dug
    }

    // What the plates and the climate hand to the erosion: a coarse map of the whole world.
    public sealed class Land { public Size size; public float cell; public float[] height, rain, temperature, volcanism, noiseHeat, noiseRain, noisePressure; }

    // The eroded world, one value per cell.
    public sealed class World
    {
        public Size size; public float cell;
        public float[] height, flow, sediment, rain, temperature, canyon, dolomite, ruggedness, sand, filled, seaBed, yield;   // seaBed: the land's own height, below 0 in the sea; yield: the sediment a cell gives
        public int[] receiver, order; public bool[] outlet, delta, channel;
    }
}
