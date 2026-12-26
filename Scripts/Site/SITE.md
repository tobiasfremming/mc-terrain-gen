# Site conditions: what a place is like for plants

`SiteModel.At(mx, mz)` (map metres, any thread, the same place always the same answer) says everything a plant, a fire or a terrain tool may ask of a place in the saved world:
warmest and coldest season, rain, sun, wind of the years, slope, ridge or hollow, which grounds, soil moisture, soil depth, how rich the soil is, how far fresh water and the sea are, salt.

See it: **Marching Cubes / Site Maps**. Click the world for a closer look, point at a place for its numbers.

## Where it comes from
- **Temperature:** the weather's own (`WeatherClimate`), 6.5 degrees colder per km up. So snow, frost and tree lines agree.
- **Wind:** `WindModel.LongTerm` with the world's own ground (`WorldWindGround`). Maps of the whole world use `LongTermBroad`, without small ridges, or they would take minutes.
- **Rain:** the world's rain, the mean over some kilometres. The map itself has spots a kilometre wide; forests and deserts would become islands of that size.
- **Ground:** the map has no ground of its own, so `SiteRules.Grounds` picks shares of ten grounds from slope, moisture, summer, and the map's sand, canyon, Dolomite and volcano layers. Pebble rock has no place on the map yet.
- **Soil moisture:** rain against what heat, sun and wind can dry, times what the ground keeps; more in hollows; and near a river, a lake or a stream, but only as high as its water reaches.
- **Soil depth:** each ground has a usual and a most (`GroundType.soil`). Ridges and steep slopes have less, hollows and river flats more, with some noise.
- **Rich soil:** each ground has its best. Dry, cold and boggy places have less; river silt and old volcanic ash add to it.

## Plants
`Config/Site/Plants/*.asset` (`PlantNeeds`) says what a species needs; one file for all its forms. `PlantFit.Of` compares that with a place: 0..1, and what holds the plant back most. One thing it cannot stand rules it out.
`PlantFit.Leads` picks the tree that leads where several would grow. `PlantFit.Health` turns a fit into how full the crown is. Wind hardiness is not in the file: it comes from the plant's `PlantWind`, as for breaking.
`Config/Site/Grasses/*.asset` are the same for grasses, flowers and herbs (`low`: wind does not hold them back). Site Maps shows them, `GrassSolver` places them.
A new plant: one more file there (Create / Marching Cubes / Plant Needs). Site Maps shows it at once.

## Raised land
`RaisedLand`: the ice of the ice age pressed cold land down; it has been rising out of the sea since, and the waves washed its soil off. So cold coasts up to about `raised` metres are bare rock, with soil in the cracks (`crackSpacing`) and the old sea floor's clay in sheltered hollows. Coasts that never had ice keep their soil. Pines stand in rows along the cracks; oaks need the deeper soil behind.
`SiteConditions.raised` says how much (`washed`, `bare`, `crack`, `clay`), Site Maps shows it as "Bare washed rock". `raised` 0 turns it off. The cracks are in the soil only: the ground's shape does not have them yet; whoever carves them should ask `RaisedLand.Crack`.

## Svaberg

What raised land looks like (`Svaberg.cs`; `SvabergPatch.cs` works out a square of it, with a picture). `Svaberg.At` gives the form and the soil in one go, in this order:

1. whalebacks, long in the direction the ice went; the side it left is steeper and broken into blocks
2. sheets: benches along the slope with a step between
3. the great joints (`RaisedLand.Split`, `SiteParams.crackSpacing`): gullies with rounded shoulders; and the small ones, some to a hand or a foot wide
4. soil settles up to a level and shows only where the rock is lower, so in cracks and hollows. The level is lower on steep ground and where waves reach (there it is gravel), higher in hollows with clay

`RaisedLand.At` takes its soil from this, so trees and grass stand where the soil is. `Svaberg.Colour`: grey and pink gneiss with bands and light veins, a black belt over the tide, orange lichen over that,
grey-green lichen higher up. Still to come: pools left by the sea, single boulders, and the form in the walkable world and World Build. The sea in the Plant Lab is only a flat stand-in.

## Islands and shores
Two layers over the saved world (`WorldData.With`), added after loading, always in this order: `Shores.Add`, then `Islands.Add`. The files of the world never change, and `WorldData.Height` then has them. World Lab's shader (`WorldHeight.hlsl`) does not know them yet.

- `Shores`: coasts that had no ice. `Beach` (bars, wet slope, first dune with gaps, older dunes), `Cliff` (platform at the height of the water, a wall of beds, gullies along `RaisedLand.Split`, stacks), `Reef` (white beach, lagoon, crest, drop) and `Basalt` (columns). The land behind the coast (low or high), the warmth of the sea and the volcanoes choose. Atolls stand in warm, open sea. `SiteParams.shores` 0 turns them off. `WorldData.ShoreAt` says what lies there, `Shores.Colour` how it looks.
- `Islands`: belts of skerries off cold coasts (`SiteParams.islands`), and real islands (`SiteSettings.islands`) from a height file in `Config/Site/Islands`. `SiteWater.Without` makes their cells land.
- `Tjome.bytes`: Tjome, Hvasser and their skerries in Norway, at real size (`RealIsland.size`, `tall`). Heights: © Kartverket (hoydedata.no), CC BY 4.0. Name them in the game's credits. The sea floor is made up; the measurements end at the water.
- Everything here is a height: no overhangs, so no sea caves or arches yet.
- `SiteParams.raisedReach`: further from the sea than this, the clay of the old sea floor stayed and the land is not bare.

## Warm oases
`WarmGround`: volcanic land has oases, 100 to 750 m from the middle to the rim, in low places. Heat from below lifts summer and winter to `oasisSummer` and `oasisWinter` in the middle (nothing changes where it is warmer anyway), melts the ice and wets the ground; it does not climb the hills round it. A few spots boil: bare mineral ground.
`SiteConditions.warm` and `boils` say how much, both 0..1. Snow, steam and hot water should ask `SiteModel.warmth` (`At`, `Within`) and not work it out again.

## The solver
`PlantSolver.At(tx, tz)` gives every tree and shrub of a tile of 128 m: place, kind, size, age, how well it does, and the strong wind there (for shape and lean). The answer depends on the place and the seed only, so neighbouring tiles always agree. Any thread.
1. One possible tree in every 4 m (shrub: 1.6 m), at a hashed spot. The conditions are asked every 8 m and blended.
2. Its kind: fit x how it crowds x a number of its stand. So a stand has one leading kind, with some strays, and its trees are of an age.
3. Whether it comes up: everywhere it suits, thinner where the fit is low, never in water. Woods are not painted: what is open on good land has a reason (`PlantPast`): a fire (dry land; dies on wet ground), a storm (windy land), or animals that keep a meadow open (level, rich, near water). Burnt and thrown land comes back: shrubs, then young trees that like light, later the ones that crowd.
4. The biggest claim their room first, `Settle`. On poor ground a plant keeps more room than its crown (`room`).
5. Trees come in two passes. First those that stand the open wind. Behind their crowns it is calmer (`Canopy.Calm`, down to 0.4 of the wind, up to 80 m away), and there a second pass finds places for trees that could not have stood alone. The first ones stay as they are. `PlantSpot.strong` is the wind that is left.
6. Shrubs do the same under the trees, where it is light enough for them (`PlantForm.casts`, `stands`) and in the wind the trees leave.
What may grow on a tile and what does are kept (`Kept`), as neighbours need them too. Measured over 1 km of the real world on one thread: 0.7 to 1.1 s a tile; the first one asked for takes 8 to 13 s, as it needs those round it.
Sizes run from the youngest variant to the oldest (`PlantForm.least`, `height`); the age and the fit choose, a big tree is never shrunk.
Shores (`SiteModel.WaterAt`): the sea ends where the ground rises above 0. A lake is flat in the saved world, so its shore is a smooth line round its cells, a little crooked. Whoever draws lake water should ask the same function.

## Grass
`GrassSolver.At(x, z, conditions, shade)` gives how much of the ground is covered and the four kinds that grow there with their shares. Fields (`fieldSize`) are cells with soft, bent borders; each has a number for each kind, and fit squared x `PlantNeeds.leads` x that number decides. Soil moisture decides the cover (`moisture`: first tufts, full cover). A kind grows in as much shade as its `form.stands`.
`GrassSolver.On` gives the kind on one spot, or -1 for bare ground: tufts where it is dry, small clumps of each kind elsewhere.

## Plant Lab
Marching Cubes / Plant Lab makes `Scenes/PlantLab.unity`: a piece of the world, life size, with the trees and shrubs of the solver, to walk in. Buttons for the places, sliders for `PlantSolverParams`, then "Plant again with these".
Each low plant is drawn by its own `GrassSystem` on the triangles it stands on (`PlantLab.kLooks`: which layer and kind); some grass grows between straws and flowers. A plant without a model is named in the panel. `PlantLab.PineStyle` picks the pine from the wind and the fit. There is no far form of the trees yet, so the piece is at most 256 m across.
More plants: `Scripts/TreeGen/PlantBook.cs` holds the generated models (trees, coloured, flowering and berry shrubs) under the name of their needs file; `Scripts/Flora/WildFlowers.cs` the extra ground flowers. A plant = a line there and `Config/Site/Plants|Grasses/<name>.asset`. The assets and the models of one plant are equal looks of it (the old and the new olives): the size decides first, then chance by the number of shapes. `PlantNeeds.standsWind` is the wind it stands (0: by name, `PlantWind`). Many of one look in a place get fewer, larger leaves (`Species`).
"many kinds close together" makes the stands small and adds strays, in this lab only. The place "Every plant" shows one of each model in rows, whatever the climate. Species are built on threads and appear one by one.

## Tuning
`Config/Site/Site.asset` (made the first time the window opens) has the world's numbers, `Config/Ground/*.asset` each ground's soil (sliders in the Ground Lab). Both are the user's: code never writes over them.

## To know
- About 0.1 to 0.2 ms a place, nearly all of it the 17 heights it reads. Whoever asks for thousands of places close together should read the heights once for all of them.
- A river is a line with its real width here, but still runs from cell to cell of the 75 m map.
- World Lab's own colours use the map's unsmoothed rain, so its green differs a little from these maps until the surface comes from here.
