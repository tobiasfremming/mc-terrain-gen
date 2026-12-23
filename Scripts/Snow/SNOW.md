# Snow

It lies as deep as the weather says (`SkyWeather.SnowDepthAt`, cm). `SnowSystem` installs itself on Play and does nothing where there is no sky, no snow, or a planet.
Settings with tooltips: `Resources/Snow/Snow.asset`. By hand: the slider in the labs with a sky (lower right), `SnowSystem.HandDepth`, or `byHand` in the asset; it goes before the weather.

**On everything**: `Shaders/Sky/SkyWet.hlsl`, in the calls that make things wet. Patches first, in the grain of one small texture, then closed; melts from the south side and
the thin places and leaves wet ground. A shader that must stay clear of it sets `rain.snow = 0` (toon, water); creatures take a dusting. How deep it is stands in
`Sky/SnowDepth.hlsl`, which vertex and compute shaders can include too. **Every terrain and rock variant compiles both files: a change costs minutes.**

**Soft snow round the viewer**: `SnowField`, 72 m of 4.7 cm texels in three textures (top, thickness, prints), 18 m of 1.2 cm ones
close by where a print has its shape, and a mesh of five rings raised to them, 30 m far.
- Ground: whatever has a collider, drawn from above (`SnowGround`), when the window moves (every 3 m), a chunk's collider changes, or something else stands there (looked at every 2 s).
- Texels belong to places in the world: prints never move.
- Trails are remembered (`SnowPrints`): not texels but every press, 44 bytes, the newest 100,000, for this run only. What comes back into a window is pressed again, 700
  to 2400 a second, with what has been left of it since. For that a print loses a share of itself, not mm, and nothing depends on its neighbours: keep it so. Gone when it has
  filled up or no snow lies there. How fast it fills is taken from the weather where the viewer is.
- Steep ground, edges and water carry none; hollows and the lee of stones more. No collider changes: one stands on the ground, the snow is round one's feet.
- Prints: `SnowTracks` (whoever has a `GrassBender`, creatures' feet and low bellies, rigid bodies). For your own: `SnowSystem.Press(underside, radius, along)`, with a `SnowShape` (round, boot, drag,
  paw with toes) if it has one. They fill on the
  world's clock, faster in wind and while it snows.
- A foot goes down over 0.16 s (`_landing`), and the grass round it with it.
- `FootprintEmitter` is switched off while the snow is deeper than 5 cm (`quietTerrainPrints`).

**Further off** nothing is laid on the ground: from 3 cm on the terrain itself is raised by the depth (`SnowRaise`, in `MC_TerrainPositionWS` and GrassLabGround), up to `thickest`. That follows from
the place alone, so chunks and LODs stay closed. Over the last 7 m the soft surface goes over into it. Drifts are slopes from one small texture, laid down twice (`SkySnowDrift`), near and far. Trails: `SnowTrail`,
half a metre a texel, 224 m far, from the same remembered prints; only darker, no shape. Colliders are not raised.

**Grass**: `Shaders/Snow/SnowGrass.hlsl`. A dusting on the tips; from 1 cm on the blades bow, the tall ones first; from 6 lie down, and what lies under the snow is culled. One tuft in 35 m2 stays, frozen.
Beside a print they are trodden down. `CSCull` works it out once a blade (`_BladeSnow`), `Grass.shader` only bends. Another shader that draws from `_Blades` must bind `_BladeSnow`.

**Trees far off**: the baked cards carry a snow mask (`PlantPrototypeBaker`); after pulling, plants need baking once.

Pictures and times without the Editor: `Tools~/SkyHarness/snow_picture.py`, `snow_far_picture.py` (far out, with grass), `snow_field_picture.py` (`--test`: stayed against remembered), `snow_cost.py`.
