using System;
using System.Collections.Generic;
using UnityEngine;

// The game's own terrain on top of the World Domain elevation, metres, at map metres (any thread). filter: ignore detail finer than this.
public interface IWindTerrain
{
    float Height(double mx, double mz, float filter);
}

// The wind of the years at one place, 10 m up: what shapes a tree and decides what grows there.
public struct LongWind
{
    public float strong, mean;      // m/s: the windiest tenth or so of the time; all of it
    public Vector2 toward;          // where the strong winds push, map x east / z north. Its length is how steady that is: 0 from everywhere .. 1 always the same way
    public float Steady => Mathf.Min(1f, toward.magnitude);
    public float Degrees => Mathf.Atan2(toward.y, toward.x) * Mathf.Rad2Deg;   // from east toward north, as ShrubSpecies.windDirDeg
}

public enum WindLayer { World, Region, Local }

// The layered wind: world -> region -> local. Unity-free maths, any thread; WindSystem runs it in the game, the Wind Maps window in the
// Editor, Tools~/WindHarness offline. A new map, new params or new terrain means a new WindModel (tiles are never mixed).
public sealed class WindModel
{
    public readonly WindMapData map;
    public readonly WindParams p;
    public readonly WorldMapFrame frame;
    public readonly WindWorldLayer world;
    public readonly WindTileCache region, local;
    readonly IWindTerrain terrain;

    const int kSeasons = 4, kDirections = 8;
    readonly Lazy<WindWorldState[]> climate;   // season winds without weather
    readonly Lazy<WeatherClimate> odds;
    public WeatherClimate weather => odds.Value;
    // The usual wind of quarter k of the year (0: from the spring equinox), on the world's grid.
    public Vector2[] SeasonWind(int k) => climate.Value[k].wind;

    public WindModel(WindMapData map, WindParams settings, IWindTerrain terrain = null)
    {
        this.map = map; this.terrain = terrain;
        p = settings.Clone();
        frame = new WorldMapFrame(p.MapHeightM, map.Aspect);
        world = new WindWorldLayer(map, p);
        region = new WindTileCache(p.regionCell, p.maxTiles, BakeRegion);
        local = new WindTileCache(p.localCell, p.maxTiles, BakeLocal);
        odds = new Lazy<WeatherClimate>(() => new WeatherClimate(map, p, world.w, world.h));
        climate = new Lazy<WindWorldState[]>(() =>
        {
            var s = new WindWorldState[kSeasons];
            for (int i = 0; i < kSeasons; i++)
            {
                s[i] = NewState();
                world.Evaluate((i + 0.5) / kSeasons * p.yearDays * p.DaySeconds, s[i], WindTerms.All & ~WindTerms.Weather);
            }
            return s;
        });
    }

    public WindWorldState NewState() => new WindWorldState(world.w, world.h);

    // ---- ground -------------------------------------------------------------------------------------------------------

    // World Domain elevation, metres above sea level (negative = sea floor).
    public float MapElevation(double mx, double mz) => (map.HeightAt(mx / frame.WidthM, mz / frame.HeightM) - map.seaLevel) * p.ElevationScale;

    // The surface the wind blows over: map + game terrain, the sea at 0.
    public float Ground(double mx, double mz, float filter) =>
        Mathf.Max(0f, MapElevation(mx, mz) + (terrain != null ? terrain.Height(mx, mz, filter) : 0f));

    // Map elevation without features narrower than about radius.
    float BroadElevation(double mx, double mz, double radius)
    {
        float s = 0f, w = 0f;
        for (int j = -2; j <= 2; j++)
            for (int i = -2; i <= 2; i++)
            {
                float k = Mathf.Exp(-0.4f * (i * i + j * j));
                s += k * Mathf.Max(0f, MapElevation(mx + i * radius * 0.5, mz + j * radius * 0.5));
                w += k;
            }
        return s / w;
    }

    // BroadElevation at every cell of a tile. It is smooth, so every fourth point and a blend between is the same to well under a metre.
    float[] BroadGrid(double x0, double z0, float cell, double radius)
    {
        const int step = 4, n = N / step + 2;
        var a = new float[n * n]; var o = new float[N * N];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++) a[j * n + i] = BroadElevation(x0 + (i * step - 1.5) * cell, z0 + (j * step - 1.5) * cell, radius);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                float fx = (i + 2f) / step, fz = (j + 2f) / step; int k = (int)fx, l = (int)fz, c = l * n + k; fx -= k; fz -= l;
                o[j * N + i] = Mathf.Lerp(Mathf.Lerp(a[c], a[c + 1], fx), Mathf.Lerp(a[c + n], a[c + n + 1], fx), fz);
            }
        return o;
    }

    // Tiles overlap by half, so each quarter of terrain heights serves four of them. Heights are what a local bake mostly waits for.
    const int Q = N / 2;
    readonly Dictionary<(long, long), Lazy<float[]>> quarters = new Dictionary<(long, long), Lazy<float[]>>();

    float[] LocalGround(double x0, double z0)
    {
        var o = new float[N * N]; double size = Q * (double)p.localCell;
        long kx = (long)Math.Round(x0 / size), kz = (long)Math.Round(z0 / size);
        for (int b = 0; b < 4; b++)
        {
            long qx = kx + (b & 1), qz = kz + (b >> 1);
            Lazy<float[]> lazy;
            lock (quarters)
                if (!quarters.TryGetValue((qx, qz), out lazy))
                {
                    if (quarters.Count >= 2 * p.maxTiles) quarters.Clear();   // only a shortcut: they are computed again
                    quarters.Add((qx, qz), lazy = new Lazy<float[]>(() =>
                    {
                        var g = new float[Q * Q];
                        for (int j = 0; j < Q; j++)
                            for (int i = 0; i < Q; i++) g[j * Q + i] = Ground(qx * size + (i + 0.5) * p.localCell, qz * size + (j + 0.5) * p.localCell, p.localCell);
                        return g;
                    }));
                }
            float[] src;
            try { src = lazy.Value; }
            catch { lock (quarters) quarters.Remove((qx, qz)); throw; }
            for (int j = 0; j < Q; j++) Array.Copy(src, j * Q, o, ((b >> 1) * Q + j) * N + (b & 1) * Q, Q);
        }
        return o;
    }

    // ---- tiles --------------------------------------------------------------------------------------------------------

    const int N = WindTerrainTile.N;

    WindTerrainTile BakeRegion(double x0, double z0)
    {
        float cell = p.regionCell;
        var ground = new float[N * N];
        double wide = Math.Max(world.BroadScale, 6.0 * cell);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                double mx = x0 + (i + 0.5) * cell, mz = z0 + (j + 0.5) * cell;
                ground[j * N + i] = Mathf.Max(0f, MapElevation(mx, mz));
            }
        var t = new WindTerrainTile(x0, z0, cell, ground, BroadGrid(x0, z0, cell, wide), p.layerDepth.y, p);
        // coast and surface, from the map
        double e = Math.Max(cell, frame.HeightM / map.height);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                double mx = x0 + (i + 0.5) * cell, mz = z0 + (j + 0.5) * cell;
                int o = (j * N + i) * WindTerrainTile.Stride;
                t.data[o + 17] = CoastDistance(mx, mz);
                var g = new Vector2(CoastDistance(mx + e, mz) - CoastDistance(mx - e, mz), CoastDistance(mx, mz + e) - CoastDistance(mx, mz - e));
                float len = g.magnitude, full = (float)(2.0 * e);
                g = len > 1e-3f ? g / Mathf.Max(len, 0.5f * full) : Vector2.zero;   // fades where the nearest coast is ambiguous
                t.data[o + 18] = g.x; t.data[o + 19] = g.y;
                t.data[o + 20] = Roughness(mx, mz);
            }
        return t;
    }

    WindTerrainTile BakeLocal(double x0, double z0)
    {
        float cell = p.localCell;
        var ground = LocalGround(x0, z0);
        var broad = BroadGrid(x0, z0, cell, 6.0 * p.regionCell);
        float mean = 0f;
        for (int i = 0; i < ground.Length; i++) mean += ground[i] - broad[i];
        mean /= N * N;   // the terrain's own base height is not an obstacle
        for (int i = 0; i < broad.Length; i++) broad[i] += mean;
        var t = new WindTerrainTile(x0, z0, cell, ground, broad, p.layerDepth.z, p, true);
        t.exposureBake = () => BakeExposure(t);
        return t;
    }

    // Metres to the coast, land positive. Accurate near the coast, coarse far away (World Domain's search).
    public float CoastDistance(double mx, double mz)
    {
        var uv = frame.UV(mx, mz);
        float d = map.Bilinear(map.coast, uv) * map.maxCoastDistance / map.worldScale * frame.heightM;
        return map.Bilinear(map.elevation, uv) >= map.seaLevel ? d : -d;
    }

    // -1 sea, 0 bare land .. 1 wet, wooded land.
    public float Roughness(double mx, double mz)
    {
        var uv = frame.UV(mx, mz);
        float e = map.Bilinear(map.elevation, uv) - map.seaLevel;
        float land = Mathf.Clamp01(e / 0.004f + 0.5f);
        float wet = WindTerrainTile.Smooth(0.25f, 0.65f, map.Bilinear(map.precipitation, uv));
        float warm = WindTerrainTile.Smooth(0.12f, 0.35f, map.Bilinear(map.temperature, uv));
        return Mathf.Lerp(-1f, wet * warm, land);
    }

    // ---- sampling -----------------------------------------------------------------------------------------------------

    public WindEnv Env(double t, double mz)
    {
        double hour = t / p.DaySeconds * 24.0;
        float day = (float)Math.Sin((hour - p.heatingStartHour) / 24.0 * 2.0 * Math.PI);
        float lat = frame.Latitude(mz);
        float summer = 1f + 0.35f * world.Season(t) * Mathf.Clamp(lat * 2.5f, -1f, 1f);
        return new WindEnv { heating = Mathf.Clamp(day * Mathf.Lerp(1f, 0.45f, Mathf.Abs(lat)) * summer, -1f, 1f) };
    }

    // The wind at a place. mayBake false: never blocks; uses the layers that are ready.
    public WindSample Sample(WindWorldState s, double mx, double mz, float heightAboveGround, bool mayBake = true,
                             WindTerms terms = WindTerms.All, WindLayer deepest = WindLayer.Local)
    {
        Span<float> r = stackalloc float[WindTerrainTile.Stride];
        Span<float> l = stackalloc float[WindTerrainTile.Stride];
        bool hasLocal = Cells(mx, mz, r, l, mayBake, deepest);
        return ComposeAt(s, mx, mz, r, hasLocal ? l : default, heightAboveGround, terms);
    }

    // The terrain's part of a sample: it does not depend on the wind or the time. False: no local cell.
    internal bool Cells(double mx, double mz, Span<float> r, Span<float> l, bool mayBake, WindLayer deepest)
    {
        if (deepest == WindLayer.World || !region.Sample(mx, mz, r.Slice(0, WindTerrainTile.Shared), mayBake))
        {
            r.Clear(); r[0] = 1f; r[3] = 1f; r[17] = 1e9f; r[20] = Roughness(mx, mz); r[22] = 1f;
            r[16] = Mathf.Max(0f, MapElevation(mx, mz));
        }
        return deepest == WindLayer.Local && local.Sample(mx, mz, l, mayBake);
    }

    internal WindSample ComposeAt(WindWorldState s, double mx, double mz, ReadOnlySpan<float> r, ReadOnlySpan<float> l, float heightAboveGround, WindTerms terms)
    {
        var uv = frame.UV(mx, mz);
        float storm = WindMapData.Bilinear(s.storm, s.w, s.h, uv);
        Vector2 re = default, le = default; float own = 0f;
        if ((terms & WindTerms.Eddies) != 0)
        {
            re = s.region.At(mx, mz, out own);
            if (l.Length > 0 && s.local.on) le = s.local.At(mx, mz, out own);
        }
        var o = WindComposer.Compose(s.Wind(uv), storm, Env(s.time, mz), r, l, heightAboveGround, p, terms, re, le);
        if (s.weather != null && p.stormGust > 0f && (terms & WindTerms.Weather) != 0) StormGust(ref o, s.weather, s.weather.At(uv), heightAboveGround);
        o.ownPressure = own;
        o.pressure = WindMapData.Bilinear(s.pressure, s.w, s.h, uv);
        o.moisture = s.moisture != null ? WindMapData.Bilinear(s.moisture, s.w, s.h, uv) : map.Bilinear(map.vapour, uv);
        return o;
    }

    // The cold air of a thunderstorm runs out along the ground, the way the wind blows here already (it was turned by the terrain): at most stormGust, less in
    // shelter, gone a kilometre up.
    void StormGust(ref WindSample o, WeatherMap w, in WeatherMap.Spot at, float height)
    {
        float gust = w.Read(w.gust, at); if (gust <= 0.01f) return;
        float speed = o.Speed, k = WeatherRules.Smooth(0.01f, 0.5f, gust) * (1f - 0.6f * o.shelter) * Mathf.Exp(-Mathf.Max(0f, height) / 400f); if (speed < 0.1f) return;
        float more = p.stormGust * k / speed; o.velocity.x *= 1f + more; o.velocity.z *= 1f + more; o.turbulence = Mathf.Min(1f, o.turbulence + 0.3f * k);
    }

    // ---- trees --------------------------------------------------------------------------------------------------------

    // The long-term wind 10 m up: x strong (the windiest tenth or so of the time), y mean, m/s. Never depends on the current weather, on who
    // asks or in what order. Blocks while the tile bakes the first time.
    public Vector2 LongTermWind(double mx, double mz) => local.Exposure(mx, mz);

    // The same with its direction
    public LongWind LongTerm(double mx, double mz) { var e = local.Exposure(mx, mz); return new LongWind { strong = e.x, mean = e.y, toward = new Vector2(e.z, e.w) }; }

    // The same from the 250 m layer alone: for maps of the whole world, where the local tiles would take minutes. It misses small ridges and hollows
    public LongWind LongTermBroad(double mx, double mz)
    {
        Span<float> r = stackalloc float[WindTerrainTile.Stride], speed = stackalloc float[kSeasons * kDirections]; region.Sample(mx, mz, r.Slice(0, WindTerrainTile.Shared), true);
        var e = Years(mx, mz, r, default, speed, new WindEnv()); return new LongWind { strong = e.x, mean = e.y, toward = new Vector2(e.z, e.w) };
    }

    // Four seasons x eight storm directions. The storm wind is its climate by latitude, not the storms of this seed: their
    // tracks would print stripes into the forests.
    float[] BakeExposure(WindTerrainTile t)
    {
        const int n = N / 2;
        var o = new float[n * n * 4];
        Span<float> r = stackalloc float[WindTerrainTile.Stride];
        Span<float> l = stackalloc float[WindTerrainTile.Stride];
        Span<float> speed = stackalloc float[kSeasons * kDirections];
        var env = new WindEnv();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double mx = t.x0 + (i + 0.5) * t.cell * 2.0, mz = t.z0 + (j + 0.5) * t.cell * 2.0;
                region.Sample(mx, mz, r.Slice(0, WindTerrainTile.Shared), true);
                l.Clear();
                t.Add(mx, mz, 1f, l);
                var e = Years(mx, mz, r, l, speed, env); int c = (j * n + i) * 4; o[c] = e.x; o[c + 1] = e.y; o[c + 2] = e.z; o[c + 3] = e.w;
            }
        return o;
    }

    // The wind of the years over one cell: strong, mean, toward x and z. speed: room for the 32 winds
    Vector4 Years(double mx, double mz, ReadOnlySpan<float> r, ReadOnlySpan<float> l, Span<float> speed, WindEnv env)
    {
        const WindTerms terms = WindTerms.TerrainFlow | WindTerms.Shelter | WindTerms.Valley | WindTerms.Roughness;
        var uv = frame.UV(mx, mz);
        float lat = Mathf.Abs(frame.Latitude(mz));
        float storm = p.climateStormWind * Mathf.Lerp(0.35f, 1f, WindTerrainTile.Smooth(0.12f, 0.45f, lat));
        float mean = 0f, force = 0f; Vector2 push = default;
        for (int a = 0; a < kSeasons; a++)
        {
            Vector2 b = climate.Value[a].Wind(uv);
            for (int d = 0; d < kDirections; d++)
            {
                float ang = (d + 0.5f * (a & 1)) * (2f * Mathf.PI / kDirections);
                var w = b + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * storm;
                var h = WindComposer.Compose(w, 0f, env, r, l, 10f, p, terms).Horizontal; float v = h.magnitude;
                push += h * v; force += v * v;      // a wind bends a tree with the square of its speed
                speed[a * kDirections + d] = v;
                mean += v;
            }
        }
        // the four windiest of the 32
        float strong = 0f;
        for (int k = 0; k < 4; k++)
        {
            int best = 0;
            for (int q = 1; q < speed.Length; q++) if (speed[q] > speed[best]) best = q;
            strong += speed[best]; speed[best] = -1f;
        }
        strong /= 4f; mean /= kSeasons * kDirections;
        return force > 1e-6f ? new Vector4(strong, mean, push.x / force, push.y / force) : new Vector4(strong, mean, 0f, 0f);
    }

    // 0..1: how well a plant that stands up to maxWind m/s grows here.
    public float Suitability(double mx, double mz, float maxWind, float softness) => Suitability(LongTermWind(mx, mz).x, maxWind, softness);

    public static float Suitability(float strongWind, float maxWind, float softness)
    {
        if (maxWind <= 0f) return 1f;   // off
        float half = Mathf.Max(0.05f, softness) * 0.5f;
        return 1f - WindTerrainTile.Smooth(maxWind - half, maxWind + half, strongWind);
    }

    public void InvalidateLocal(double minX, double minZ, double maxX, double maxZ)
    {
        lock (quarters) quarters.Clear();
        local.Invalidate(minX, minZ, maxX, maxZ);
    }

    // Bakes what a rectangle needs, several tiles at once. longTerm: also what LongTermWind reads. Blocks.
    public void Prewarm(double minX, double minZ, double maxX, double maxZ, WindLayer deepest, bool longTerm = false)
    {
        if (deepest == WindLayer.World) return;
        double edge = longTerm ? local.Spacing * 2.0 : 0.0;   // exposure reads the region layer all over its tiles
        region.Prewarm(minX - edge, minZ - edge, maxX + edge, maxZ + edge);
        if (deepest == WindLayer.Local) local.Prewarm(minX, minZ, maxX, maxZ, longTerm);
    }
}

// A fixed grid of points whose terrain cells are fetched once and then composed with any number of winds: what the runtime texture and the
// wind maps redraw as the wind changes. Row 0 = south; (x0, z0) = map metres of the south-west corner.
public sealed class WindGrid
{
    const int S = WindTerrainTile.Stride;
    public readonly WindModel model;
    public readonly double x0, z0, cell;
    public readonly int nx, nz;
    readonly float[] region, local;   // local null: no local layer

    // Bakes missing tiles (blocks).
    public WindGrid(WindModel model, WindLayer deepest, double x0, double z0, double cell, int nx, int nz)
    {
        this.model = model; this.x0 = x0; this.z0 = z0; this.cell = cell; this.nx = nx; this.nz = nz;
        region = new float[nx * nz * S];
        if (deepest == WindLayer.Local) local = new float[nx * nz * S];
        model.Prewarm(x0, z0, x0 + nx * cell, z0 + nz * cell, deepest);
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int o = (j * nx + i) * S;
                model.Cells(x0 + (i + 0.5) * cell, z0 + (j + 0.5) * cell, region.AsSpan(o, S), local != null ? local.AsSpan(o, S) : default, true, deepest);
            }
    }

    public void Compose(WindWorldState s, float heightAboveGround, WindSample[] dst, WindTerms terms = WindTerms.All)
    {
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i, o = c * S;
                dst[c] = model.ComposeAt(s, x0 + (i + 0.5) * cell, z0 + (j + 0.5) * cell, region.AsSpan(o, S), local != null ? local.AsSpan(o, S) : default, heightAboveGround, terms);
            }
    }
}
