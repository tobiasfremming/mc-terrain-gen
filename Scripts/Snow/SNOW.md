# Snow

It lies as deep as the weather says (`SkyWeather.SnowDepthAt`, cm). `SnowSystem` installs itself on Play and does nothing where there is no sky, no snow, or a planet.
Settings with tooltips: `Resources/Snow/Snow.asset`. By hand: the slider in the labs with a sky (lower right), `SnowSystem.HandDepth`, or `byHand` in the asset; it goes before the weather.

**On everything**: `Shaders/Sky/SkyWet.hlsl`, in the calls that make things wet. Patches first, in the grain of one small texture, then closed; melts from the south side and
the thin places and leaves wet ground. A shader that must stay clear of it sets `rain.snow = 0` (toon, water); creatures take a dusting. How deep it is stands in
`Sky/SnowDepth.hlsl`, which vertex and compute shaders can include too. **Every rock variant compiles both files: a change costs minutes.** The terrain does not, see below.

**Soft snow round the viewer**: `SnowField`, 72 m of 4.7 cm texels in three textures (top, thickness, prints), 18 m of 1.2 cm ones
close by where a print has its shape, and a mesh of five rings raised to them, 30 m far.
- Ground: whatever has a collider, drawn from above (`SnowGround`), when the window moves (every 3 m), a chunk's collider changes, or something else stands there (looked at every 2 s).
  It is made of flat triangles half a metre wide, and even snow on them looked like stairs next to the terrain's smooth normals. So the snow lies over the ground blurred by the width of a cell (`CSSmooth`, `CSRound`,
  when the ground is drawn): never under it, at most 3 cm lower; higher up to 22 cm, where it fills the corner at the foot of a bank, and how steep it is for the snow counts on that ground too: by the triangles there was a heap in every cell along a foot. Near a step no slope explains (beside a stone, over an overhang; `_GroundSmooth`.y) neither: at most 3 cm. Where a bare stone stands in snow the sheet goes on under it instead of up its side. The ground reaches 3.75 m further than the window (`Round`), for what counts what lies round a place.
- Texels belong to places in the world: prints never move.
- Trails are remembered (`SnowPrints`): not texels but every press, 44 bytes, the newest 100,000, for this run only; of many on one spot the last two. The windows are made
  of tiles (`SnowTiles`). One that comes in is laid and gets all its prints in one frame (one dispatch, a list of prints), the nearest first; until then it does not
  count: `_SnowFieldAt.y` and `_SnowFine.w` reach only as far as all is done, and beyond that the next coarser snow shows. What is on the screen is always what the
  memory gives, to the texel: a print loses a share of itself, not mm. When the depth has changed by 1 cm, tiles are made again; after a leap all is laid in one frame.
  In thinner snow than it was made in a print is a share of the depth (`SnThinner`, `thin` in `SnPrint`), so what is packed in it is not bare before the rest; in deeper snow it stays as many mm.
- Prints work on each other: a foot shakes down what stands round it, so many of them end in a trodden, lumpy floor, a third of the depth thick in deep snow. So their
  order counts and each may be made only once: a foot that is going down (`_landing`) is drawn with `goesOn`, and when it rests its surroundings are made again from memory.
- Steep ground, edges and water carry none; hollows and the lee of stones more. No collider changes: one stands on the ground, the snow is round one's feet.
- Prints: `SnowTracks` (whoever has a `GrassBender`, creatures' feet and low bellies, rigid bodies). For your own: `SnowSystem.Press(underside, radius, along)`, with a `SnowShape` (round, boot, drag,
  paw with toes) if it has one. They fill on the
  world's clock, faster in wind and while it snows.
- A foot goes down over 0.16 s, and the grass round it with it.
- `FootprintEmitter` is switched off while the snow is deeper than 5 cm (`quietTerrainPrints`).

**Little snow**: the soft surface is there only where the ground under it is as good as white; elsewhere it has holes, in the pattern of the ground's own snow and for the same depth, the weather's or what has drifted there
(`SnowThin.hlsl`, for SnowSurface and SnowTerrain; the formula of `SkySnowSolid`, **change both**). So its edge is never the line where the two cut. What is packed in a print covers as if nobody had trod on it.

Up to 3.5 cm the surface is lit as the ground with the prints in it (`SnowBody`): its mesh and the ground lie within mm of each other there, and whichever is in front must look the same.

**Further off** nothing is laid on the ground: from 3 cm on the terrain itself is raised by the depth (`SnowRaise`, in `MC_TerrainPositionWS` and GrassLabGround), up to `thickest`. That follows from
the place alone, so chunks and LODs stay closed. Over the last 7 m the soft surface goes over into it. Drifts are slopes from one small texture, laid down twice (`SkySnowDrift`), near and far. Trails: `SnowTrail`,
half a metre a texel, 224 m far, from the same remembered prints; only darker, no shape. Colliders are not raised.

**The wind over the land** (`windLays`): `SnowLand` works out, on a thread of its own, what share of the snow lies at every place: windward slopes and crests thin, the lee, hollows and the edge behind a
crest deep, steep faces bare with their snow at the foot. 256 x 256 cells of 16 m and as many of 64 m round the viewer, 1 beyond 8 km. From the ground of the `WindSystem` and its wind of the last
three hours. `SnowLandView` asks when that has turned or the viewer is 256 m on, and goes over in 40 s (4 s at the start and after a jump of the clock; what comes late at the start takes 40).
- It is in the rows from 64 on of `_SnowMap` (`_SnowLandAt`), and `SnowLand(xz)` in SnowDepth.hlsl multiplies by it: terrain, grass, trees and the soft surface; `SnowSystem.DepthAt` the same in C#.
- Elsewhere than in WindLab and on the generated terrain the wind blows over a country that is not on the screen. No `WindSystem`: as it fell.
- Prints fill faster where it is swept, hardly in the lee.

**Loose snow** (`SnowBlow`): fresh, below about 0 degrees, wind over 6 m/s: streamers over the ground, 160 m far, laid on what the depth texture shows (`SnowStreams.shader`); over 8 m/s plumes from up to
48 crests (`SnowPlumes.shader`, a card each; only in the game's world). Both read y of the same map: how freely it blows. No shadow falls on plumes but that of clouds.

**Grass**: `Shaders/Snow/SnowGrass.hlsl`. A dusting on the tips; from 1 cm on the blades bow, the tall ones first; from 6 lie down, and what lies under the snow is culled. One tuft in 35 m2 stays, frozen.
Beside a print they are trodden down. `CSCull` works it out once a blade (`_BladeSnow`), `Grass.shader` only bends. Another shader that draws from `_Blades` must bind `_BladeSnow`.

**Beyond the last blade** the ground stands in for them (`SkySnowMeadow` in GrassLabGround and SnowTerrain.shader): how much of the blades still shows and how white they are, for every depth, in a
table of 64 texels (`CSMeadow`). Blades and table share `Shaders/Snow/SnowBlade.hlsl`: change a blade under snow there only. Who draws grass calls `SnowSystem.Grass(...)` every frame. Its share of
white is in the albedo, so `lit` goes down with it: both would count twice.

**The generated terrain** knows nothing of snow: `SandTerrain` compiles for ten minutes, again for every changed byte in a file it includes. Its snow is a drawing of its own over the same chunks
(`Shaders/Snow/SnowTerrain.shader`, `SnowOver`; `TerrainDrawList.Over` for pulled chunks, else `TerrainOver`: a further material on the chunks' own renderers, which costs nothing from frame to frame; MCChunkManager
sets a chunk's material through it), three seconds to compile, only while snow lies. What SandTerrain still has is in two files to be left alone: `TerrainGround.hlsl`
(vertices up and down: the snow's height, the same formula as `SnowRaise`, **change both**, `ground_check.py` compares them; and `_GroundMap`, any height C# likes round the viewer, for sand and mud) and `TerrainRain.hlsl` (rain, a copy of
SkyWet's). The rocks still compile SkyWet.hlsl.

**Glitter** (`SkySnowGlitter`): crystals in the cells of two lattices turned against each other, each shines for a narrow angle; a pixel or so, few bigger, in clusters. Cells grow with the distance, so there
are as many on the screen everywhere. Snow that is only in the albedo (blades, shrubs, the meadow far off) has it too, on a blade it sways with it (`SkyWet.still`); plants and trees have none, their shader
knows no shade. All of it is set in `Snow.asset`, heading Glitter, without a shader compile. In the labs the slider "glitter" turns all of it from 0 to 4; the asset's own value is 1.

**Trees far off**: the baked cards carry a snow mask (`PlantPrototypeBaker`); after pulling, plants need baking once.

**Sand** (`SandSystem`, `Resources/Snow/Sand.asset`): prints on the generated terrain where it is nothing but Sand style, less the harder it is, none on rock. The same feet (`SnowTracks`), memory (`SnowPrints`, one of
its own) and tiles as in snow. What a foot pushes away stands round it as a wall.
- `SandShape` works each print out once, from the sand as it lies there: how deep, and how high the wall must be to hold `keep` of what has gone. It does that on a coarse map; the factors at the end of `Press` are measured
  on what the shader lays (`sand_field_picture.py`). **Change a shape in SandField.hlsl and SandShape.cs, both.**
- `SandField.compute` presses the prints in their order and lets steep sand slide, 30 steps: that is the dear part, so a foot's sand comes in two goes and a trail's every third frame. 16 m of 8 mm, 64 m of 3 cm.
- Wind and rain wear them (`wear`, `rainWear`): the maps keep heights as of a time of their own and readers multiply. Crests faster than hollows. No new ones under more than `snowKeepsOff` of snow.
- `SandPrints.shader` draws the chunks once more where there are prints (`TerrainDrawList.Prints`), traces the sand and shades it with SandTerrain's own includes: **what changes in SandTerrain's fragment must change there.**
  Triangles with no print near are dropped in the vertex shader; that counts on cells of at most 1 m within `reach`. Pixels that come out as the ground are dropped before the shading.
- Depth: walls are written in the prepass up to 12 m off, hollows cannot be (the chunk's own depth is nearer). So a foot stands at the height of the ground, over its print, and what is below the ground in a hollow is hidden.
  While snow lies no walls are written, and the prints are drawn only onto the ground's own depth, to the bit: soft snow lies a hair over it here and there and must not be taken for it.
- Under snow (`SandUnderSnow.hlsl`): the snow lies in their shape, deeper in a hollow and thinner on a wall, the less so the deeper it is; `CSCompose` and `SnowTerrain.shader` both ask for it.
  Colliders and terrain stay as they are, and `FootprintEmitter` is quiet there (`quietTerrainPrints`).

**Sand from a sandstorm** (`SandCover`, `Snow.asset`, heading Sand): the same layer with another top. `_SnowHere.x` is snow and sand together, so all that only asks how deep it is needs no change; `_SandOn` and
`_SandTint` say how much of the top is sand (`SkySandShare`, by place) and its colour (`SkyCover`): the storm's tan, or the biome's sand. What came last lies on top, over half a cm.
`Cm` is how much is **about**, not how deep it lies: open ground has a film of it (`SandCover.Film`), the rest lies where the air is slow (`SandDrift.hlsl`, near the viewer): behind stones, banks and trunks, in hollows, at most 9 cm deep
for each cm about, no steeper than 33 degrees, always a little on its way there, so it turns with the wind. Shelter comes from the ground's height and a list of trunks and stones (`SnowGround.Posts`; what is only drawn, without a collider, comes through `SoftStands.Ask`: WindLab answers for its own); in Fluid mode the averaged wind counts too.
In a drift a blade, stalk or flower stands as far as it reaches out, its root lifted to the surface (`SnowOnGrass.lift`), and is gone where little would show; beside it they are dusty from below (`SnowGrass.hlsl`).
A print knows how deep the drifts could be when it was made (`SnowPrint.sand`), so what is made again from memory fits what has stayed. The lab's button "find drift" names the deepest one near by.
It stays where it fell: `WeatherSim` keeps it for the world, `SandCover` 16 km round the viewer for storms by hand; the deeper of the two counts. Rules: `WeatherSand`. The far share lies in `_SnowMap` right of the depths.
**Snowstorm** (`SkyDust.Blizzard`, the sky's): `SnowSystem.Heap` counts the snow it blows about, at most twice what lies; the same drifts as the sand's (`SandDrift.hlsl`, `SnowGround.Posts`, `SoftStands`) lay it behind things, on top of the even cover. No
depth on open ground comes from it, prints fill about four times as fast, and the loose snow's own streamers all but stop. Kept near the viewer only.
In the labs the slider "sand"; "storm" gives it back. Pictures: `sand_cover_picture.py --cpu`.

Pictures and times without the Editor: `Tools~/SkyHarness/snow_picture.py`, `snow_far_picture.py` (far out, with grass), `snow_field_picture.py` (`--cells 0.5 --view dunes`: on flat triangles, `--bank 1 --view bank`: the foot of a wall, `--bank 2 --view stones,under`: stones, one over an overhang, `--rings`: through the drawn mesh; `--sand`: over prints in sand; `--test`: stayed against remembered, a much trodden place, the slider down and up), `snow_cost.py`,
`snow_land_picture.py` (a range the wind has swept; its input comes from SnowLand, run in a console).
Sand: `sand_field_picture.py` (how much lies round the prints; `--test`: made against remembered), `sand_pass_picture.py` (the pass itself, with depth priming as URP has it, and its times).
