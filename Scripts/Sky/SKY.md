# Sky (Scripts/Sky)

The V10 sky: the user's Shadertoy sky (`docs/SkyWeather/Reference/ShadertoyV9_9`, frozen) in URP, driven by the world's clock and wind. Design:
`docs/superpowers/specs/2026-12-22-sky-and-weather-design.md`. Try it in `Scenes/SkyLab` (menu **Marching Cubes / Sky Lab**). It runs in Play only.

## How it fits together
- `SkySystem` (one per scene, `Config/Sky/Sky.asset`) is the owner. Each `LateUpdate`: time and place -> `SkyFrame` -> the globals of
  `Shaders/Sky/SkyShared.hlsl` -> every part's `Tick` -> light on the scene. It saves what the scene had (sun, skybox, ambient, fog colour, reflections)
  and puts it back when it stops.
- `ISkyModule` is a part: `Tick` once a frame, `Record` per camera, `Dispose`. Order: SkyAtmosphere, SkyClouds, SkyAurora, SkyWeather, SkyAir.
- `SkyFeature` (on `Assets/Settings/PC_Renderer`) calls `SkySystem.RecordAll` for Game and Scene view cameras, right after the skybox, so
  the opaque texture that water reads already has the haze. No running SkySystem: nothing is enqueued.
- **A new part needs no edit in SkySystem.** A class with one of the names above that implements `ISkyModule` is found by name and made: by its
  `public static ISkyModule Create(SkySettings)`, else by its constructor. Constructor arguments can be `SkySettings`, `SkySystem`, an earlier part, and
  shaders, chosen from `SkySettings.shaders` by the parameter's name (`SkyClouds(ComputeShader map)` gets `SkyCloudMap.compute`). A part that cannot be
  made gives one warning and the sky goes on. Such a class and its constructor (or `Create`) need `[Preserve]`, or a build strips them.

## Clear sky
- `SkyAtmosphere`: transmittance and multiple scattering (made when the air changes), sky view (when the sun or the altitude has moved).
  `SkyAirTable` is a small CPU copy for the light on the scene: nothing is read back from the GPU.
- `SkyBackground.shader` is the skybox: air, sun, moon, stars, meteors, twilight band (`SkyCelestial.hlsl`).
- The sun and the moon are drawn larger than they are: `sunSize` (3), `moonSize` (4), 1 = real. Only the picture; light, dusk, haze and halo keep the real
  `SKY_SUN_RADIUS`. Near the horizon the larger sun sinks a little lower, so its last edge goes when the real one and its light do (`SkySunSeen`). Its brightness
  is held at what the film shows as white (`SkySunBright`), so it is a pale disc through thin cloud. By day the haze round it is held back,
  in the evening the sky within some 15 degrees gets deeper (gold, orange, red): the film bleaches it to the sun's own brightness, or the disc drowns in it. The disc
  stays the brightest thing; only in the last degree its lower edge goes red (`SkySunOn`). Check: scene brightness of the disc is 2.5 to 10 times the sky 2 degrees off.
- Where there is a composite it draws the sun, not the skybox (`_SkyDiscs.w`, set per camera by `SkyAir`): it knows the depth. The land hides the sun as far as one
  still sees it (`AirSunFree`), and where the land ends under the horizon (a hill, the end of the world) the sun sets there (`SkyGlareDrop`, `s_SkySunDrop`).
- The moon has a face from about 2 on (`SkyMoonFace`), north to the celestial pole, and earthshine.
- The reflection cubemap is a 64 px probe, a face a frame. Realtime probes are off in the project's quality settings; `SkySystem` switches them on while
  it runs.
- `SkyAurora`: a texture per camera. `SkyAir` puts it on the sky; without a `SkyAir`, `SkyFeature` does (`SkyAuroraAdd.shader`).

## Clouds
`SkyClouds`: eight layers, one per kind of cloud a place can have, marched at half size, a quarter of the pixels a frame, the rest from the frames before (after a cut a plain mean, so it settles
in under a second). What the march reads is made ahead and refreshed in small pieces: a map per layer and a volume of the light's depth (about 80 to 150 MB: 16 for every kind of cloud that stands somewhere in sight).
- By place: rain, cover and thunder of the weather's map say how much of each kind stands where (`ClPlace` in `SkyCloudDensity.hlsl`, the same in `SkyWeatherGrid.Place`:
  change both). Neighbours overlap, so there is no border. A kind that is nowhere is not drawn; `CSReachFar` tells a ray which kinds stand on its way.
  Each kind has one base height for the whole sky. Stratus or stratocumulus, cirrus or cirrocumulus are chosen at the camera and change through nothing.
- Thunder towers (`SkyTowers`): one per storm of the weather map, eight at most, 28 km apart. They follow their storm and grow or sink in about 1.5 minutes. A storm by hand
  has one tower in every 80 km instead.
  They are built of bulging cells (`ClTowerCells`), stand 0.7 km higher than a storm by hand, keep their fine shape to 170 km (`ClNear`; the original stops at 33) and
  shine through less haze than the rest (`TOWER_AIR` in SkyCloudMarch.compute); at their foot and before them the small clouds thin out.
- Without a weather the settings' three layers are 0 (low), 3 (third) and 6 (high) of the eight.
- `lifeAmount`, `lifePeriod`: clouds grow and dissolve. 360 s; the original's time-lapse had 48, where a lone cloud blinks. It is the world's clock: WindLab
  runs that at 8, SkyLab at 1.
- `reference` is the original's full march, for comparing single small pictures. At full size it can hit the GPU's time limit.
- A jump of the hour or of 20 km makes everything new in one frame (about 13 ms GPU). A clock that leaps in every frame does not: it is spread.

## Weather
What makes the weather, with the numbers: `WEATHER.md`. `SkyWeather` reads the world's weather (`SkyWeatherGrid`) and says which clouds stand where, how they drift, where it rains.
By hand, in `Sky.asset` or the lab's panel: one choice (world, clear, cloudy, rain, storm, snow, fog, dust), then cover, storm, rain, snow, fog, dust, snowstorm one by one; -1 = as chosen.
Rain, snow and storms keep the cloud they need, whatever the cover says. Fog: see Air.
- For the game: `SkyWeather.RainAt / SnowAt / TemperatureAt(world)`, `Wetness`, `Struck` (lightning), `TriggerLightning()`, `GroundHeight` (where there are no
  colliders). No clouds, no rain.
- Drops and flakes round the camera follow `_WindTex`; colliders keep them off (`shelter`). Snow falls in three depths (2.75 particles for each of `flakes`; `nearFlakes` more within 12 m): a few big soft flakes within 4 m, single ones to some 12 m, sheets of up to six
  each to 30 m, and beyond that a veil in three blowing layers (`SkySnowOver` in the composite; at the heaviest one sees some 200 m), with streaks of flakes from 16 to 80 m. Flakes are nearly twice as light as the veil, before sky and land. Temporal anti-aliasing would leave a tenth of every small flake, grain and drop: `SkyPrecip.Mark` writes a motion vector that leaves the picture where they are seen, so it keeps no history there (all flakes and grains, half the drops). The veil and the sheets go where the camera is under a roof. Curtains far away are marched at a quarter of the size; seen from the dry they are darker and stand apart as shafts.
- Lightning is seen for `boltSeconds` (0.55): a leader in uneven steps, the stroke, one or two weaker ones in the same channel, a channel that cools and breaks up. At most three
  flashes in any second, each weaker; the button waits its turn too.
- While a storm is over the camera one ground strike in eight (`nearStrikes`) comes down 15-150 m away (`SkyStrike`, shader `SkyStrike`). When, how far and at what angle is the
  strike's id; the camera gives only the place it is measured from, read once as the leader starts. None in caves, where no ground is known and in dust. It picks the tallest thing
  with a collider within 8 m. `SkyStrike.Draws`: what has no
  collider can draw it to itself (the breakable trees do, `Scripts/Wood/TreeStrikes.cs`). Known limits: other trees and stones drawn by the GPU cannot, so it can hit beside or inside a trunk; its light throws no shadows; fog dims it as a whole.
  A pit in soft snow, a small crater in sand, nothing on soil. Its light on the land (`Shape.land`) comes up with each of three strokes and dies away, 0.4 s in all; the sky's flash is as short as before. `SkyLab`: "strike near", which asks for a tree (`SkyStrike.Asked`). There is no thunder; `Struck` has place and strength for one.
- A strike lights the scene through the ambient probe for its frames; drops add it themselves. `reducedFlashes`: a slow glow, no flash on the land; a strike close by still
  hits, but shows no bolt and no sparks.
- Under a closed cover the eye opens (`SkySystem.OvercastOpens`) and the sky's light on the land turns grey and weaker (`overcastDims`).

- `_SkyCloudData.y`, how far the cloud is, is averaged over the frames like the colour: a flash lights the cloud by its place, and one frame's rays alone showed as a comb.
- After a cut (camera, hour, `SkyWeather.Jump`) the clouds are drawn twice in each of the first two frames: twice their cost there.
- Another weather: `SkyWeather.Hurry()` in two seconds, the old picture dissolves into the new one (buttons, sliders), `SkyWeather.Jump()` in one frame, for a cut. Do not switch the `SkySystem` off and on for it.
  `SkyWeather` ticks before `SkyClouds`, so the clouds of a frame are the weather's of that frame.

## The clouds' shadow
`SkyShadow`, ticked by `SkyAir`, makes a 512 x 512 map a frame of the light the clouds let through (32 km across, fixed to the world). Every lit shader reads it itself:
`#include "Assets/TerrainGen/Shaders/Sky/SkyShadow.hlsl"`, then `light.color *= SkySunShadow(positionWS);`. No keyword and no variants, so it is the same in a
build, and 1 where no sky runs. Unity's own shadows stay as they are. A new lit shader needs this line, else it stays sunlit under clouds.

## Wet in the rain
`SkyWeather.Wetness` (half a minute of rain, four minutes to dry) goes to every lit shader as `_SkyWet`; `Shaders/Sky/SkyWet.hlsl` says how to use it: pores darken, a film
mirrors the ambient probe, flat ground gets puddles. From 1 to 5 km off the wetness is the weather map's own (`GroundMap`, `_SkyWetMap`), so a valley without rain stays dry; far off the film mirrors
next to nothing, else wet plains look like a lake. No keyword, no sampler, a few instructions when dry. Settings: `wetness`, `wetDarkening`, `wetGloss`, `puddles`.
- Dry: undersides, below the terrain's own roof (`CaveLight`), above the freezing height. Shaders that do not know about caves take the camera's place (five rays up), as far as its roof reaches (rays down in rings of 3 to 150 m): a hut does not dry the meadow.
- Not known: the dry ground under a tree, a roof or a shallow overhang.
- `MarchingCubes/Sky Lit` is URP/Lit with the clouds' shadow and the rain, for props. Picture without the Editor: `Tools~/SkyHarness/wet_picture.py`.

## Known limits
- Under a closed cover the sun still shows as a small pale point where one looks straight at it.
- Unity's own shaders (URP/Lit) read neither the clouds' shadow nor the rain: under a closed cover they stay sunlit and look white. Use `MarchingCubes/Sky Lit`.
  The labs get it with `Shader.Find`, which in a player build finds only shaders that a material or scene in the build uses.
- MSAA above 1 is not supported: the composite's picture has one sample, the depth would have more.
- Trees do not keep rain off unless they have colliders.

## Air
`SkyAir` draws one full-screen pass (`SkyComposite.shader`): haze over the land, clouds, god rays, optics, aurora. Unity's fog is off while it runs.
- `hazeDistanceScale` makes metres count for more, because the game's views are a few km. SkyLab has 10; 1 is physical and hardly shows at 2 km.
- `worldEnd` (m): the land fades into the sky before it. SkyLab has 2200, where WindLab's hills end; 0 takes the chunks' own reach.
- By day the faded land goes to the air's own colour below the horizon; at night to the sky just above it, else a black band stands there.
- Transparent things (water) get no haze themselves.
- Halo, sun dogs and corona are added in the cloud march (`SKY_OPTICS_IN_CLOUDS`), the rainbow in the composite.
- Ground fog (`SkyFog`, `SkyFog.compute`): the weather's fog fills the hollows up to a level over the lowest ground within some 200 m, lower where the hills are low, so they look out
  of it. The land's shape is the `WindSystem`'s own 4 km grid; without a WindSystem the fog is level. A volume of an eighth of the picture's size and 64 slices is filled per camera
  and put on last in the composite; hills, clouds and (within the shadow distance) trees shade it. No fog within about 2 km: no passes, no textures.
  Settings `fogAmount`, `fogHeight`, `fogDrift`. A transparent shader calls `SkyApplyFog` of `Shaders/Sky/SkyFog.hlsl`; none does yet. Pictures and ms without the Editor: `Tools~/SkyHarness/fog_picture.py`.
- Dust storms (`SkyDust`, `SkyDust.compute`, `SkyDust.hlsl`): `DustStorm` finds the front in the weather's dust along the wind and follows it; a thunderstorm's gust makes a wall, wind alone thickens the air without
  one. The way it runs stays while there is dust. The storm (22 x 2.7 km, 3.2 high) is baked in the frame of its front, a sixteenth a frame, and shown when it is whole. Each camera marches what is farther than 300 m
  at a quarter of its size and fills a volume (a sixteenth, 48 slices) with the rest; the composite lays both on after the fog, with streamers over the ground (only up to half a metre over the land as `DustGround` knows it: 128 x 128 heights round the camera, asked for 0.04 ms a frame; no streamers where nobody knows it; `SkyDust.Streamers` turns them off) and grains near the eye. The far part's air is as far as
  what is seen of it lies on average, not as its first wisp does: that made hard dark patches. Inside, clouds take half their steps. No dust: no passes, no textures, one test in the composite. Settings `dustAmount`, `dustSteps`.
  `SkyDust.Here` is 0..1 at the camera; sand prints wear faster with it. `SkyDust.Summon(place, strength, distance, seconds)` calls a storm: distance 0 is over the place in 3 s, 350 m is there in 12; from 4.5 km a wall rises at the horizon and is there in some 46; `CallOff` ends it.
  Snowstorms are the same storm with snow in it (`DustStorm.Snow`, `_DustSnow` in the shaders: other colours, light and gusts, no second volume). One at a time: the other kind comes when there is nothing left of the
  first (by hand or `SummonSnow` it goes in 2 s; the weather's own runs out). `SkyDust.SummonSnow(place, strength, distance, seconds)` calls one; the clouds stay as they are. In it at least 0.35 + 0.9 x strength of snow
  falls (`RainAt`, `SnowAt`, `Precipitation` too), blown nearly level, no rain; no grains. Only a share of the flakes is marked for the anti-aliasing (a tenth of the
  picture; all of them: half of it, and trees and grass would shimmer); in plain snowfall those one sees well. March rays along the front get up to three times `dustSteps`. It counts the dust between two steps, not a step of what is at one: else the heads get light and dark grains; and its jumps through clear air stay short, or whole heads are missed. Flakes and grains live 3 to 7 s and less where the wind runs together, or they would gather into upright pillars (`PrShrinks`).
  `Here`, `Strength`, `Cover` and `RainLeft` are of sand alone; `Blizzard` (0..1 at the camera) of snow alone; `AnyStrength`, `AnyCover` and `BlowsAt(place)` of both, for the wind.
  From 4.5 km on thin dust runs ahead of a wall (`DustStorm.Veil`). Where the dust is thick (`SkyDust.Cover`) no rain or snow falls (`SkyDust.RainLeft`: drops, wet ground, `RainAt`), and the particles' box holds sand instead: grains
  that hop, puffs torn off where the ground falls away before the wind (`SkyPrecip`; `sandGrains`, `sandPuffs`, `sandSize`). They come and go by their share of the particles. Grains (two for each of `sandGrains`), puffs and, near the camera, the streamers go with `_WindTex`, so whirls and wakes show in the sand; they rise where it runs together. Now and then a gust shuts the view for a second or two.
  Dust devils: if the wind publishes `_WindStorm` and `_WindDevils`, each gets a ragged column in the near air and a ring of grains (`SkyDust.Devils` reads them by name; without them nothing happens). Gust ribbons take the dust's colour and nearly go. The eight point and spot lights that matter most light the dust of the first 300 m (`SkyDust.Lamps`, without shadows); grains and puffs take no light from them, and transparent things are not covered yet (`SkyDustThrough` is there for them).
- Beams between leaves (`SkyLeafRays`, `SkyLeafRays.compute`): the main light's shadow map becomes a small volume along the light (how much comes through a
  column a quarter of a metre wide, 60 m of them before the camera), so that the gaps between single leaves melt together and the big ones stay; a march of 12 steps for each 4 x 4 pixels goes through it, in a thin haze that is always there: weak in dry air
  under a high sun, more with a low sun, humidity, wet ground and fog, strongest towards the light. A beam is a gap with shade round it and 3 m
  further up the light: none in open land (there the first pass ends it), little in and before the crowns. Fewer or narrower beams: `kGap`, `kWhole`; less haze round a tree: `kShade`, `kDeep`, `kEven`. Its 4 x 4 pattern is filtered out
  exactly: it needs no TAA. In ground fog it takes the trees' shadow out of the fog's own sunlight (`_FogSunOut`), and the fog's coarser tree shadow stays off. Settings `leafRays`, `leafDamp`,
  `leafReach`. Only what casts into the shadow map makes beams: real leaves do, far cards do not, and nothing does past the shadow distance (50 m). No shadow map, no caster or a closed
  cover: no passes. Pictures: `Tools~/SkyHarness/leaf_picture.py`.
- Glare (`SkyGlare.hlsl`, `sunGlare` 0..2): a soft glow and a few fine rays round the sun, a faint glow round the moon, over everything before them. How much of the
  drawn disc is seen (48 places: depth, clouds, ground fog, horizon) goes into one pixel per camera, eased over 0.08 s, with the end of the land under the sun (0.8 s); out of the picture it fades within 0.3 of half
  its size. Pictures: `Tools~/SkyHarness/sun_picture.py`.

## Brightness: one exposure, one tone curve
- `exposure = eye x noon scale`. The eye is the prototype's `meter()`; the noon scale makes the sun `noonSun` (1.4) at a clear noon.
- The curve is Unity's ACES with **post exposure +2.45 EV** (`Config/Sky/SkyLabPost.asset`, `SkySettings.post`). That is the prototype's look:
  it undoes the noon scale (0.306) and the factor 0.6 between the prototype's curve and Unity's. No other tone mapping, no colour grading.
- `SkySystem` lays that profile over the scene's own (a hidden global volume, priority 10) while there is a sky, unless the scene has it already, as SkyLab does. The scene's bloom and
  vignette stay. Without it everything is 5.5 times too dark. The camera must have Post Processing on.
- The land's share of that light: `dayOnScene` (sun, 0.22), `daySkyOnScene` (sky, 0.65), `nightOnScene` (moon and sky after sunset, 4). Its colours were painted
  for a sun of 1.4 and no tone curve; the curve adds contrast, so a weaker sun and more sky give the soft look of GrassLab (mean ground colour within 7 of 255).
  Between day and night the sky's share changes late and in even steps (`SkySystem.SkyOnScene`), else the land gets brighter while the sun sets.

## Grading (SkyGrade.hlsl, in the composite)
- By day `dayShadeNeutral` takes blue out of the sky's light on the land, `dayShadeMuted` a little colour out of the darkest land.
- By night `nightColourLoss` and `nightLandDim`: dark land loses its colour, and what is brighter than a tree's crown is dimmed. From the sun 2 to 8 degrees down.
  Anything bright (lamps, glow, lightning) keeps its colour; the sky is not touched.
- A closed rain cover gets grey (`coverGrey`) and a base with structure (`coverStructure`); the cloud march shows it as one even light.
  How grey goes by the cover where the cloud stands (`SkyCoverAt`), so a front is grey from far off.
- Transparent things drawn after the composite (water, drops, gust particles) get none of this; sand and gust ribbons take the storm's light and colour themselves.

## SkyLab
WindLab's land, grass, trees, creatures and wind (the WindLab and GrassLab components, not copies), plus `SkyLab`.
Tab panel, C next preset, X clock runs / stands, `,` `.` back / forward in time. All other keys are WindLab's and GrassLab's.
The presets have the days and hours of the prototype's own pictures.
`Config/Sky/SkyLabWind.asset` is WindLab's wind at another place: a low plain with an open horizon.
The lab runs on a copy of `Sky.asset`: whatever you move lasts for this Play. "save as default" writes it to the asset (with Undo), all but the weather by hand.
"soak the land" / "dry the land" makes everything wet or dry at once; from there the weather goes on.

## Cost (RTX 3050 Laptop on mains power, 1920x1080, Editor, GPU ms; the clouds' shadow still made the old way)
| | clouds | curtains | god rays | air | aurora | all of the sky |
|---|---|---|---|---|---|---|
| clear noon | 0.5 | 0 | 0.2 | 0.35 | 0 | 1.3 |
| scattered clouds, day / golden hour | 1.5 / 2.1 | 0 | 0.24 | 0.45 | 0 | 2.6 / 3.3 |
| overcast rain | 0.6 | 0.35 | 0.24 | 0.75 | 0 | 2.6 |
| storm at night | 1.1 | 0.3 | 0 | 0.5 | 0.1 | 2.1 |
| aurora between clouds | 2.1 | 0 | 0.3 | 0.5 | 0.3 | 3.5 |

Hot, or on battery, this laptop's GPU runs at a fraction of its speed and everything costs 2 to 8 times more: look at `nvidia-smi` before believing a number.
