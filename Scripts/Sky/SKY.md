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
  made gives one warning and the sky goes on. In a build with code stripping, such a class needs `[Preserve]` or a `link.xml`.

## Clear sky
- `SkyAtmosphere`: transmittance and multiple scattering (made when the air changes), sky view (when the sun or the altitude has moved).
  `SkyAirTable` is a small CPU copy for the light on the scene: nothing is read back from the GPU.
- `SkyBackground.shader` is the skybox: air, sun, moon, stars, meteors, twilight band (`SkyCelestial.hlsl`).
- The reflection cubemap is a 64 px probe, a face a frame. Realtime probes are off in the project's quality settings; `SkySystem` switches them on while
  it runs.
- `SkyAurora`: a texture per camera. `SkyAir` puts it on the sky; without a `SkyAir`, `SkyFeature` does (`SkyAuroraAdd.shader`).

## Air
`SkyAir` draws one full-screen pass (`SkyComposite.shader`): haze over the land, clouds, god rays, optics, aurora. Unity's fog is off while it runs.
- `hazeDistanceScale` makes metres count for more, because the game's views are a few km. SkyLab has 10; 1 is physical and hardly shows at 2 km.
- `worldEnd` (m): the land fades into the sky before it. SkyLab has 2200, where WindLab's hills end; 0 takes the chunks' own reach.
- By day the faded land goes to the air's own colour below the horizon; at night to the sky just above it, else a black band stands there.
- Transparent things (water) get no haze themselves.

## Brightness: one exposure, one tone curve
- `exposure = eye x noon scale`. The eye is the prototype's `meter()`; the noon scale makes the sun `noonSun` (1.4) at a clear noon.
- The curve is Unity's ACES in the scene's own post volume (`Config/Sky/SkyLabPost.asset`), with **post exposure +2.45 EV**. That is the prototype's look:
  it undoes the noon scale (0.306) and the factor 0.6 between the prototype's curve and Unity's. No other tone mapping, no colour grading.
- The camera must have Post Processing on. A scene without this volume gets a dark sky, 5.5 times under.
- `dayOnScene`, `nightOnScene`: the share of that light the scene's materials get. Their colours were painted for a sun of 1.4 and no tone curve, so at 1
  grass burns out under the right sky.

## SkyLab
WindLab's land, grass, trees, creatures and wind (the WindLab and GrassLab components, not copies), plus `SkyLab`.
Tab panel, C next preset, X clock runs / stands, `,` `.` back / forward in time. All other keys are WindLab's and GrassLab's.
The presets have the days and hours of the prototype's own pictures. Haze writes to `Sky.asset`, like its inspector.
`Config/Sky/SkyLabWind.asset` is WindLab's wind at another place: a low plain with an open horizon.
Clouds and weather are switched off in `Config/Sky/Sky.asset` until they have been looked at in the lab.

## Cost (RTX 3050 Laptop, 1920x1080, Editor, other programs on the GPU)
Air pass 0.13 ms over an empty sky, 0.26 to 0.52 ms with the lab's land; aurora 0.35 ms, only while it shows. CPU: `LateUpdate` 0.02 ms, no garbage.
