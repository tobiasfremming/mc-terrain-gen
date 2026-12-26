using System;
using UnityEngine;

// The numbers the site conditions are tuned with (Config/Site/Site.asset)
[Serializable]
public class SiteParams
{
    [Range(0.2f, 4f), Tooltip("Millimetres of rain in an hour of rain: more makes the whole world wetter.")] public float rainAnHour = 0.7f;
    [Range(20f, 600f), Tooltip("Metres from a river or lake at which a third of its water still reaches the ground.")] public float seepReach = 130f;
    [Range(1f, 40f), Tooltip("Metres above the river or lake where none of it reaches the ground any more.")] public float seepRise = 9f;
    [Range(20f, 1500f), Tooltip("Metres salt spray is carried in from the sea in an ordinary wind.")] public float saltReach = 220f;
    [Range(0f, 1f), Tooltip("How much the soil's depth differs from spot to spot on even ground.")] public float depthNoise = 0.45f;
    [Range(0f, 0.6f), Tooltip("Moisture under which the land is desert. More: larger deserts.")] public float desert = 0.31f;
    [Range(0.1f, 0.9f), Tooltip("Moisture over which the ground is closed turf. Between the two lies half-dry, open soil.")] public float meadow = 0.52f;
    [Range(0f, 1f), Tooltip("How much of the dry, flat land is dunes; the rest is bare desert rock.")] public float dunes = 0.55f;
    [Range(0f, 1f), Tooltip("How many warm oases volcanic land has.")] public float oases = 0.6f;
    [Range(5f, 30f), Tooltip("Deg C in summer in the middle of an oasis, however cold it is round it. Where it is warmer anyway nothing changes.")] public float oasisSummer = 17f;
    [Range(-10f, 25f), Tooltip("The same for the winter.")] public float oasisWinter = 2f;
    [Range(0f, 300f), Tooltip("Cold coasts: metres above the sea that were sea floor after the ice age, now rock with soil in the cracks. 0: none.")] public float raised = 130f;
    [Range(200f, 20000f), Tooltip("Metres from the sea at which that rock gives way to the clay of the old sea floor.")] public float raisedReach = 2500f;
    [Range(12f, 120f), Tooltip("Metres between the cracks of that rock.")] public float crackSpacing = 36f;
    [Range(0f, 1f), Tooltip("Islands and skerries off cold coasts. 0: only the real ones.")] public float islands = 0.5f;
    [Range(0f, 1f), Tooltip("Beaches with dunes, cliffs with stacks, reefs and basalt on coasts that had no ice. 0: the plain ground of the map.")] public float shores = 0.7f;
    public SiteParams Copy() => (SiteParams)MemberwiseClone();
}

// How a place's climate, shape and ground make its soil. Pure arithmetic: any thread, always the same answer. SITE.md has the reasons.
public static class SiteRules
{
    public static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // mm a year, from the world's rain 0..1, with the weather's own share of wet hours
    public static float Millimetres(float rain, SiteParams p) => WeatherClimate.WetShare(rain) * 8760f * p.rainAnHour;

    // mm a year that heat, sun and wind could dry out: Holdridge's 59 mm per degree of the time above freezing. sun: 1 as on level ground
    public static float Drying(float mean, float swing, float sun, float wind)
    {
        float warm = 0f; foreach (float s in kYear) warm += 0.25f * Mathf.Clamp(mean + s * swing, 0f, 32f);
        return Mathf.Max(40f, 58.9f * warm) * (0.6f + 0.4f * sun) * Mathf.Clamp(0.85f + 0.03f * wind, 0.85f, 1.3f);
    }
    static readonly float[] kYear = { -0.92f, -0.38f, 0.38f, 0.92f };

    // 0..1: how moist rain alone keeps the ground: a third at half the water that could dry, 0.6 at as much
    public static float RainMoisture(float millimetres, float drying) => 1f - Mathf.Exp(-0.9f * millimetres / drying);

    // The midday sun on a slope against level ground, 0..1.8. dx, dz: the ground's rise east and north; latitude -1..1, north positive
    public static float Sun(float dx, float dz, float latitude)
    {
        float a = Mathf.Abs(latitude) * 65f * Mathf.Deg2Rad, y = Mathf.Cos(a), z = -Mathf.Sin(a) * Mathf.Sign(latitude); return Mathf.Clamp((y - z * dz) / (Mathf.Sqrt(1f + dx * dx + dz * dz) * y), 0f, 1.8f);
    }

    // 0..1: water that runs together here, from the river flow 0..1 of the file (its area is 10^(4 + 4 flow) m2) and the slope as rise over run
    public static float Collects(float flow, float slope) => Smooth(6f, 8f, 4f + 4f * flow - Mathf.Log10(Mathf.Max(slope, 0.01f)));

    public struct Place { public float degrees, damp, summer, sand, canyon, dolomite, volcanism, patch; }      // damp: moisture before the ground itself counts; patch: slow noise -1..1; summer: deg C

    // Which grounds lie here. Soft borders everywhere, or the plants would stop at a line; the slow noise bends the edge of the ice, which would else follow the latitude like a ruler
    public static GroundMix Grounds(in Place q, SiteParams p)
    {
        float steep = Smooth(30f, 42f, q.degrees), middle = (1f - steep) * Smooth(19f, 30f, q.degrees), flat = 1f - steep - middle, arid = 1f - Smooth(p.desert - 0.07f, p.desert + 0.07f, q.damp), felt = q.summer + 3f * q.patch, cold = 1f - Smooth(3f, 8f, felt), ice = 1f - Smooth(-2f, 1f, felt), sulfur = Smooth(0.8f, 0.95f, q.volcanism) * (1f - steep);
        float rock = 1f - q.dolomite; var m = new GroundMix();
        float wall = steep * rock, slab = wall * q.canyon; m[SiteGround.Dolomite] = steep * q.dolomite; m[SiteGround.Sandstone] = slab + middle * rock * q.canyon; m[SiteGround.DesertRock] = (wall - slab) * arid; m[SiteGround.Granite] = (wall - slab) * (1f - arid);
        float mid = middle * rock * (1f - q.canyon), earth = mid * (1f - arid); m[SiteGround.DesertRock] += mid * arid; m[SiteGround.Scree] = middle * q.dolomite + earth * cold; m[SiteGround.Soil] = earth * (1f - cold);
        float open = flat * (1f - q.sand), dry = open * arid, grown = open - dry, dunes = Smooth(-0.12f, 0.12f, q.patch * 0.5f + p.dunes - 0.5f), turf = Smooth(p.meadow - 0.09f, p.meadow + 0.09f, q.damp), bare = 1f - Smooth(1f, 5f, felt);
        m[SiteGround.Sand] = flat * q.sand + dry * dunes; m[SiteGround.DesertRock] += dry * (1f - dunes); m[SiteGround.Scree] += grown * bare; m[SiteGround.Turf] = grown * (1f - bare) * turf; m[SiteGround.Soil] += grown * (1f - bare) * (1f - turf);
        for (int i = 0; i < GroundMix.Count; i++) m[i] *= (1f - ice) * (1f - sulfur); m[SiteGround.Sulfur] = sulfur * (1f - ice); m[SiteGround.Ice] = ice; return m;
    }

    // Metres. hollow: -1 a ridge .. 1 a hollow; steepest: degrees at which the ground no longer lies; floor 0..1: a river's flat ground; noise -1..1
    public static float Depth(Vector2 depth, float hollow, float degrees, float steepest, float floor, float noise, SiteParams p)
    {
        float f = Mathf.Clamp(hollow + floor + noise * p.depthNoise, -1f, 1f), d = f < 0f ? depth.x * (1f + 0.85f * f) : Mathf.Lerp(depth.x, Mathf.Max(depth.x, depth.y), f); return d * (1f - Smooth(0.35f, 1f, degrees / Mathf.Max(steepest, 1f)));
    }

    // 0 dry .. 0.5 fresh .. 1 waterlogged. rain: RainMoisture; near: 0..1 of a river's, a lake's or the collected water
    public static float Moisture(float rain, float near, float hollow, float degrees, float holds, float depth)
    {
        float stays = rain * Mathf.Lerp(0.5f, 1f, holds) * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(depth / 0.5f)) * (1f - 0.35f * Smooth(12f, 45f, degrees)) * (1f + 0.25f * hollow);
        return Mathf.Clamp01(1f - (1f - Mathf.Clamp01(stays)) * (1f - 0.9f * near * Mathf.Lerp(0.6f, 1f, holds)));
    }

    // 0 nothing to live on .. 1 black earth: the ground's own at its best, less where it is dry or cold (no humus) and in a bog. floor: a river's flat ground, where its silt lies
    public static float Richness(float rich, float moisture, float mean, float floor, float volcanism)
    {
        float humus = Mathf.Sqrt(Smooth(0.05f, 0.5f, moisture) * Smooth(-6f, 10f, mean)), ash = Smooth(0.12f, 0.45f, volcanism) * (1f - Smooth(0.7f, 0.95f, volcanism));
        return Mathf.Clamp01(rich * (0.35f + 0.65f * humus) * (1f - 0.4f * Smooth(0.75f, 1f, moisture)) + 0.35f * floor + 0.25f * ash * humus);
    }

    // 0..1: salt from the sea. speed: the strong wind, m/s
    public static float Salt(float metres, float height, float speed, SiteParams p) => Mathf.Exp(-metres / (p.saltReach * Mathf.Clamp(speed / 9f, 0.4f, 2f))) * Mathf.Exp(-Mathf.Max(0f, height) / 45f);
}
