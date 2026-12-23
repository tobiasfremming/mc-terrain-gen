# SkyHarness

Compares our HLSL sky with the original Shadertoy (`docs/SkyWeather/Reference/ShadertoyV9_9`, frozen, never edited by these tools).
Run from `Assets/TerrainGen`. Needs Python 3.12 with numpy, PIL, moderngl, and `fxc.exe` (Windows SDK). Write outputs to a scratch folder.

## The original: sky_ref.py
```
python Tools~/SkyHarness/sky_ref.py --preset Three_cloud_decks --out C:/scratch/decks
python Tools~/SkyHarness/sky_ref.py --define-sun 0,0.1,1 --cam 0,20,55 --set CLOUDS=0 --set TERRAIN=0 --what image --out C:/scratch/sky
```
- `--preset` (name or path), `--set NAME=VALUE` (any `#define`, also `const float`s such as `CAMERA_HEIGHT`), `--define-sun`, `--define-moon`, `--time`, `--size`,
  `--cam yaw,pitch,fov` (vertical fov), `--what image|A|B|C|D|clouds`, `--lens`.
- `.npy`: float32. **image** and **clouds**: row 0 = top. **A..D**: raw texels, row 0 = texel y 0; the table fills only its corner (`size_A`, `size_C_tile` in the json).
- **image** is linear radiance before exposure and tone curve, without the camera lens (vignette, ghosts); `--lens` keeps it. The PNG is the original's final picture, lens included.
- **clouds** is radiance (air in front of the cloud included) and transmittance in alpha, so `picture = behind * a + rgb`; `_dist.npy` is the mean distance in km.
  The prototype's mountains are off here unless `--set TERRAIN=1`.
- `.json`: sun, moon, camera axes, `exposure` (`meter()`), all settings. `sky_ref.ray_dirs(json)` gives the world ray of each pixel; `Sky(...).render(what)` is the import form.

## Ours: sky_hlsl.py
```python
from sky_hlsl import run, device, Resource
r = run('Shaders/Sky/X.compute:Kernel', constants={'_SkySun': (0, .1, 1, 1)}, textures={'_Lut': array}, outputs={'_Out': (960, 540)}, repeat=9)
r['_Out'], r['_ms']
```
- Everything is bound by name. Arrays are `[y, x, channel]` or `[z, y, x, channel]`; row 0 = texel y 0 (use `sky_diff --flip-a` against a picture if the kernel's y points up).
- Outputs: `(w,h)`, `(w,h,d)`, `((w,h), 'rgba16f')`, a buffer's element count, an array to start from, or a `Resource`. `Resource(device(), (w,h), 'rgba16f')` stays on the GPU: pass it to
  one kernel as output and the next as texture, `read()` it when needed. Structured buffers read back as float32: `.view('u4')` for integers.
- Matrices: give `M` so that `mul(M, v)` is `M @ v`. Samplers follow Unity's inline names; others are linear clamp unless `samplers={'name': 'point_repeat'}`.
- `defines=['REFERENCE']` for keywords. `tile=('_Offset', 16, 16)` splits a heavy dispatch, if the kernel adds that constant to its pixel.
- Names that were not given are read as 0 and listed on stderr; `strict=True` makes that an error.
- `python Tools~/SkyHarness/sky_hlsl.py file.compute:Kernel --info` lists what a kernel binds; `--selftest` checks the runner itself.

## The difference: sky_diff.py
`python Tools~/SkyHarness/sky_diff.py ours.npy ref.npy --out C:/scratch/d [--exposure e] [--flip-a] [--max-mean 0.02]`
Prints and saves the relative error (mean, 95th percentile, max), SSIM after the display transform, NaN count, and a picture: a, b, difference x 8.
Relative to the larger of the two values, with a floor of 2 % of b's mean, so near-black pixels do not decide the number.

## Reference sets
`python Tools~/SkyHarness/make_sets.py --out C:/scratch/refs [--only golden_hour,storm]`: nine sets at 960x540, about 2 minutes, 410 MB. Not in git.

## Limits
- sky_ref runs on whichever GPU the OpenGL driver picks (here the Radeon 780M). Submissions are cut into tiles of about 0.1 s or less; its seconds are not a cost measure of the look.
- Below about 800x450 (640x360 for example) the original falls back to smaller cloud noise and looks different; the json then has a `warning`. LUT sizes also follow the picture size when it is tiny.
- The clouds and rays use a per-pixel jitter (`hash21(pixel)`, pixel y up): compare converged results or use the same jitter.
- A raised `CAMERA_HEIGHT` runs, but the original was only written for a camera near the ground, below the clouds.
- sky_hlsl runs compute only (no vertex/pixel shaders), mip 0 only, no cube maps, no append buffers. GPU times are rough while the Editor or other jobs share the card, and an
  idle card reports slow times until its clock rises: use `repeat`. It cannot stop a dispatch that is too long (Windows resets the GPU, and Unity with it, at 2 s): start small.
- Kernels that include `Packages/...` need `PlantGates/grass_fxc.py` to have run once (it makes the copy of the URP headers).

## Ground fog: fog_picture.py
A made-up land with trees through `SkyFog.compute` and the composite's own fragment function: `python Tools~/SkyHarness/fog_picture.py --out C:/scratch --view valley,in,hill,night,wisps`,
`--time` for ms, `--same HEAD` to see that the picture without fog is that revision's, `--set fog=0.5` and so on (BASE in the script).

## Beams between leaves: leaf_picture.py
The project's own oaks (`leaf_wood.py` reads the prototypes and draws them with OpenGL, package moderngl) on a made-up land, with a shadow map as URP's (2 cascades of 1024), through `SkyLeafRays.compute`, `SkyFog.compute` and the composite's own fragment function:
`python Tools~/SkyHarness/leaf_picture.py --out C:/scratch --view edge,noon,damp,lone,fog,away,open,moon` writes each with and `_without`, in fog also `_old` (the fog's own coarse shafts);
`--set damp=0.5` and so on (W in the script), `--time` for ms.

## Sun, moon and glare: sun_picture.py
`python Tools~/SkyHarness/sun_picture.py --out C:/scratch --view noon,hazy,cloud,trees,low,set,full,half,thin,mlow,mfog --set sun=3 moon=4 glare=1`: the drawn discs and the glare over
fog_picture.py's land. `--adapter basic` runs it on the processor (Windows' software renderer) while the graphics card is busy; `--time` for ms. The cloud is made up.
