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
        public float worldSize = 1f;                    // 1: 267 x 149 km; 0.5: the same continents at half the distances, worn by rivers of their own
        public float calmSlope = 0.085f, ruggedSlope = 0.20f;   // the land's mean slope at which it starts to be rugged, and is fully so
        public float plainSlope = 0.018f, hillSlope = 0.09f, mountainSlope = 0.8f;   // the steepest slopes that last, m per m
        public float smallStreams = 1.2e6f;             // water (m2 of wet land) below which slopes creep smooth instead of being cut
        public float pitArea = 60f;                     // km2: closed pits below the sea smaller than this become land
        public float canyonHardness = 0.75f, dolomiteHardness = 0.7f, dolomiteHeight = 430f;
        public int deltas = 60;
        public float deltaSize = 0.2f, lakeDepth = 1f;  // m of water from which a hollow counts as a lake
        public int lakes = 0;                           // extra lake basins
        public float riverBends = 1f;                   // how much rivers wander on flat land: 0 not at all, as in the first chosen world
        public float ice = 0f;                          // how hard the ice age's glaciers dug: 0 not at all, 1 as in Norway, 2 extreme
        public float iceCold = 0.35f;                   // temperature (0..1) below which snow became ice
        public float fjordDepth = 1300f;                // m the largest glaciers dug

        public WorldSettings Copy() { var c = (WorldSettings)MemberwiseClone(); c.steps = (int[])steps?.Clone(); return c; }

        // What cannot be built, in words; null when all is well
        public string Problem()
        {
            bool In(float v, float a, float b) => v >= a && v <= b;
            if (!In(cell, 50f, 600f)) return "The cell must be 50 to 600 m.";
            if (!In(worldSize, 0.25f, 1.5f)) return "The world's size must be 0.25 to 1.5 times the full one.";
            if (steps == null || steps.Length < 1 || steps.Length > 6 || Array.Exists(steps, k => k < 0 || k > 500)) return "There must be 1 to 6 levels of erosion with 0 to 500 steps each.";
            if (!In(calmSlope, 0f, 5f) || !In(ruggedSlope, 0f, 5f) || !(ruggedSlope > calmSlope)) return "The rugged slope must be steeper than the calm one.";
            if (!In(plainSlope, 0.001f, 10f) || !In(hillSlope, 0.001f, 10f) || !In(mountainSlope, 0.001f, 10f)) return "The slopes must lie between 0.001 and 10 m per m.";
            if (!In(smallStreams, 1f, 1e9f) || !In(pitArea, 0f, 1e6f) || !In(lakeDepth, 0.01f, 1000f)) return "Small streams, pit area or lake depth is out of range.";
            if (!In(canyonHardness, 0f, 1f) || !In(dolomiteHardness, 0f, 1f) || !In(dolomiteHeight, 0f, 10000f)) return "The hardness of rock lies between 0 and 1.";
            if (deltas < 0 || deltas > 1000 || !In(deltaSize, 0f, 5f) || lakes < 0 || lakes > 1000) return "There can be 0 to 1000 deltas and lakes.";
            if (!In(riverBends, 0f, 3f)) return "The river bends must lie between 0 and 3.";
            return In(ice, 0f, 3f) && In(iceCold, 0f, 1f) && In(fjordDepth, 0f, 4000f) ? null : "The ice must lie between 0 and 3, its cold between 0 and 1, the fjords' depth between 0 and 4000 m.";
        }
    }

    // What the plates and the climate hand to the erosion: a coarse map of the whole world. scale, tall: how much smaller it is than it was made, along and up.
    public sealed class Land { public Size size; public float cell, scale = 1f, tall = 1f; public float[] height, rain, temperature, volcanism, noiseHeat, noiseRain, noisePressure; public float[] plate; }   // plate: which one, for the map; null for the saved land

    // The eroded world, one value per cell.
    public sealed class World
    {
        public Size size; public float cell;
        public float[] height, flow, sediment, rain, temperature, canyon, dolomite, ruggedness, sand, filled, seaBed, yield;   // seaBed: the land's own height, below 0 in the sea; yield: the sediment a cell gives
        public int[] receiver, order; public bool[] outlet, delta, channel;
    }
}
