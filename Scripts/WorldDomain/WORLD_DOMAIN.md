# World Domain: the large-scale world map

A port of the Shadertoy "worlddomain" (Common, Buffers A–D, Image) to a Unity compute shader. It produces the fixed,
planet-scale maps that **guide** the terrain: base elevation, climate, volcanism and hydrology. Biomes then add their
own height and detail on top.

| File | Role |
|---|---|
| `Shaders/Compute/WorldDomain/WorldDomainCommon.hlsl` | Common tab: noise, temperature, precipitation, hydrology grid |
| `Shaders/Compute/WorldDomain/WorldDomain.compute` | Buffers A–D and Image as kernels |
| `Scripts/WorldDomain/WorldDomainSettings.cs` | every tunable; defaults = the Shadertoy constants (asset: `Config/WorldDomain.asset`) |
| `Scripts/WorldDomain/WorldDomainSimulator.cs` | frame loop (Begin / Step / RenderView / ReadBack / Generate) |
| `Scripts/WorldDomain/WorldDomainMaps.cs` | CPU copy, `Sample(uv)` → `WorldDomainSample` with every channel |
| `Editor/WorldDomain/WorldDomainWindow.cs` | **Marching Cubes / World Domain**: live preview, 19 views, hover read-out |

## The port, and where it differs from the Shadertoy

Same formulas, same constants, float32 everywhere (Shadertoy buffers are RGBA32F; the hydrology epsilon 2e-5 needs it).
The frame order matches the Shadertoy: Buffer C reads D from the previous frame, and D reads this frame's C.

- **Static passes run once:** A (terrain), B (analysis) and the wind half of C. They have no feedback, so running them
  every frame, as the Shadertoy does, gives the same result.
- **Feedback passes ping-pong:** hydrology (C.ba) and climate (D) run once per frame. Frame 0 is the reset frame
  (`iFrame == 0`).
- **Hydrology storage:** the three hydrology tiles are three `RGFloat` textures, not one atlas packed into C.ba.
  `texelFetch` becomes `Load`, and the Image pass's clamped linear tile reads become clamped linear reads of each tile.
  Both give the same values.
- **Wind storage:** wind is stored decoded (−1..1) instead of `*0.5+0.5`. Linear filtering commutes with that affine
  map, so the values are the same.
- **Mouse → seed:** the Shadertoy's mouse offset `m` is `terrainOffset`. Its default (−0.1, −0.1) is what the Shadertoy
  uses before the mouse is ever clicked. The "mouse drag resets the simulation" behaviour became: every settings edit
  restarts from frame 0.

**Map orientation:** uv (0,0) is the bottom-left corner. **x = east, y = north.** The bottom edge (y = 0) is the south
pole, the top edge (y = 1) is the north pole, and the middle (y = 0.5) is the equator. Every belt uses
`lat = |uv.y*2−1|`. The map does **not** wrap in x.

**Units:** "noise units" are uv scaled by `worldScale`. The map covers `worldScale × aspect` by `worldScale` noise
units (3.11 × 1.75 at 16:9). `worldUVScale` converts uv to noise units. Radii, coast distance and wind are in noise
units, so they do not depend on resolution. **The aspect ratio changes the world itself, not just the framing.**

## Output channels

Ranges below are the ranges seen at the default settings. "Static" means the channel does not depend on the frame
count. "Settles" means the channel converges over the frames.

### `World` (Buffer A, static, full resolution)
| Ch | Name | Range | What it is |
|---|---|---|---|
| R | **height** | ≈0.3–1.0; ocean below `seaLevel` 0.67 | fBm (6 octaves, lacunarity 2.25) with two levels of domain warp. **The base elevation of the world.** Land relief is roughly 0–0.3 above sea; the temperature model treats 0.25 above sea as "full mountain". |
| G | **volcanism** | 0–1 | A low-frequency region mask (smoothstep 0.55–0.88 of fBm) × a land preference (0.25 at sea → 1 on land) × detail noise (0.55–1). It is region noise, not plate tectonics. |
| B | raw pressure | 0–1 | Latitude belts (−0.17·cos 3π·lat: low at the equator, high at the subtropics, low at ~60°, high at the poles) + land/sea contrast (land low in the tropics, high at high latitudes) + regional noise. Only an input to B.a. |
| A | — | 1 | — |

### `Terrain` (Buffer B, static, full resolution)
| Ch | Name | Range | What it is |
|---|---|---|---|
| R | **slope** | 0–1 | Central difference of height at radius 0.012 noise units (height per noise unit), compressed as 1−exp(−0.35·g). Large-scale steepness, not cliffs. |
| G | **relief** (ruggedness) | 0–1 | Height standard deviation over 33 golden-angle samples within 0.08 noise units, as 1−exp(−10σ). Mountainous versus flat country. |
| B | **coast distance** | 0–1 (1 = ≥0.35 noise units) | Distance to the coastline, measured **on both sides**: land cells measure to the sea, ocean cells to land. Found with 10 quadratic rings × 12 directions, then 4 bisection steps, so it is accurate near the coast and coarse far away. |
| A | **pressure** (smoothed) | 0–1 | A.b blurred with a Gaussian over 0.2 noise units. This is what drives the wind. |

### `Wind` (Buffer C.rg, static, full resolution)
| Ch | Name | Range | What it is |
|---|---|---|---|
| RG | **wind velocity** | each −1..1, length < 1 | −∇p·0.4 (flow from high to low pressure) + Coriolis rotation of ∇p × sin(signed latitude)·2, then v/(1+length(v)). x = east, y = north. |

### `Hydro0/1/2` (Buffer C.ba, settles, one cell per `hydroCellSize`² pixels: 200×112 at 800×450)
| Tex.Ch | Name | Range | What it is |
|---|---|---|---|
| 0.R | **flow** accumulation | 0–~1e-2 | Runoff summed down the D8 drainage tree. Runoff is divided by the cell count, so flow ≈ (mean runoff ≈ 0.1–0.4) × (the fraction of the map draining through this cell), roughly independent of resolution. Shown as a river above `majorRiverFlow` 1.8e-4. |
| 0.G | **filled elevation** | height scale; 2 = not yet reached | The drainage surface: the height with every depression filled up to its spill point (priority-flood relaxation, one cell per frame from the outlets inward). **Lake water surface = this value.** |
| 1.R | **downstream direction** | (dir+1)/8; dir −1 = none | The D8 neighbour with the steepest descent of the filled surface. D8 order is +x, then counter-clockwise (0 E, 1 NE, 2 N, 3 NW, 4 W, 5 SW, 6 S, 7 SE). |
| 1.G | transported sediment | ~flow scale | The sediment carried on downstream. |
| 2.R | **sediment deposition** | 0–~1e-4 | Sediment dropped here, where the transport capacity falls: lakes (capacity ×0.08), river mouths and deltas (×0.15), flattening grades. Shown yellow above `depositThreshold` 2e-5. **Alluvial soil, floodplains, sand and gravel bars, deltas.** |
| 2.G | **lake depth** | height units | filled − height on land. A lake where it is above `lakeMinDepth` 0.012. Below that it is only a puddle in the fill. |

Oceans and **the map's border cells** are outlets. Ocean cells always read 0 except the fill.

### `Climate` (Buffer D, settles, full resolution)
| Ch | Name | Range | What it is |
|---|---|---|---|
| R | **temperature** | 0–1 | lerp(1, 0.2, lat^1.2) − (mountain height/0.25)³·0.85 − ocean cooling (0.3 + depth²·0.6) + fBm·0.45. Latitude + altitude, as planned for the climate map. Static (it only depends on A and noise). The ocean is deliberately colder than the coast. |
| G | **precipitation** (final) | 0–1 | lerp(baseline, simulated, 0.72). The baseline is latitude belts (equatorial wet, subtropical dry at lat 0.34, temperate wet at 0.65, drier poles) + a coastal boost + fBm. The simulated rain is vapour × condensation, where condensation rises with orographic lift. |
| B | atmospheric **vapour** | 0–1 | Advected semi-Lagrangian along the wind (3-step midpoint trace, 0.065 noise units per frame), refilled by evaporation (warm sea strongly, land weakly), drained by rain. **Rain shadows form here.** |
| A | precipitation difference | stored d·0.5+0.5, d −1..1 | (final − baseline)/0.45: below 0 is a rain shadow / drier than the belts, above 0 is a wet windward slope. |

Derived (in `WorldDomainSample`, and view 14): **moisture availability** = P / (P + lerp(0.2, 0.6, T)). This is
effective humidity: the same rain counts as less water where it is hot.

## How it should guide the terrain (proposal, not wired yet)

1. **Base elevation.** `elevation_m = (height − seaLevel) × verticalScale`. One texel is a large distance, so sample it
   smoothly (bicubic, or bilinear + a low-pass) and let the biome fields add everything below the texel scale. Ocean is
   `height < seaLevel`.
2. **Biome choice.** Temperature × moisture availability is the Whittaker plane: cold/dry → tundra or frost, hot/dry →
   desert or dunes, hot/wet → jungle, and so on. Overrides on top of that:
   - volcanism → volcanic and sulfur (hydrothermal) biomes, geysers
   - relief → mountain and eroded biomes
   - small coast distance on land → beaches and coast
   - deposition → floodplain, pebble canyon floors, river sand
   - precipitation difference below 0 next to high relief → rain-shadow deserts
3. **Biome amplitude.** Scale each biome's height amplitude by relief (and slope), so a mountain biome on low-relief
   ground stays hills and the large-scale shape stays in charge.
4. **Water.** Rivers are cells with flow > threshold. Their direction comes from the downstream direction, and their
   width and depth grow with ~√flow. Lakes are cells with lake depth > `lakeMinDepth`, with the surface at filled
   elevation. This fits the existing terrain-following water.
5. **Wind.** Dune crest orientation (dune field), plant lean, which side of a slope gets snow, cloud drift.

## Quirks found while porting (kept as-is)

- **Climate noise ignores the seed.** The temperature and precipitation noise use `p = uv/scale` without the offset, so a
  new `terrainOffset` moves the continents under the same climate noise.
- **Map borders drain.** Rivers can run off the edge in the middle of a continent. If the world should be bounded by
  ocean, the edges need a falloff.
- **The aspect ratio and the resolution set the noise extent and the hydrology grid.** Compare against the Shadertoy at
  the same canvas size (800×450 is the default canvas; fullscreen or HiDPI differ).
- **Frames:** fill and flow move one hydrology cell per frame, so the map has settled once the frame count exceeds the
  longest drainage path in cells. 1000 frames is plenty at 200×112 cells; raise it with the resolution.
- `perlin` uses `ceil` for the far corner, which collapses the cell at exact integer coordinates. The effect is negligible.
- View 5 "Biomes" is a placeholder in the Shadertoy too.

## Credit

The simulation descends from David A. Roberts' work: https://davidar.io/post/sim-glsl. The layered wind
(`Scripts/WindSystem/WIND_SYSTEM.md`) blows over this map.
