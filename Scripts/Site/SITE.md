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

## Tuning
`Config/Site/Site.asset` (made the first time the window opens) has the world's numbers, `Config/Ground/*.asset` each ground's soil (sliders in the Ground Lab). Both are the user's: code never writes over them.

## To know
- About 0.1 to 0.2 ms a place, nearly all of it the 17 heights it reads. Whoever asks for thousands of places close together should read the heights once for all of them.
- A river is a line with its real width here, but still runs from cell to cell of the 75 m map.
- World Lab's own colours use the map's unsmoothed rain, so its green differs a little from these maps until the surface comes from here.
