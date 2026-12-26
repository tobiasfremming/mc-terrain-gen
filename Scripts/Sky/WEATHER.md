# The weather

One simulation for the whole world, in `Scripts/WindSystem/Weather*.cs`, on the wind's worker thread. The sky, the game and the Wind Maps window all
read the same map. A place draws its weather by chance; the climate sets the odds; the wind carries what was drawn.

## What causes what

| What | From | Numbers |
|---|---|---|
| **The odds** of a place | World Domain's precipitation P (0..1), latitude, coast, season | hours of rain = 0.60 (P - 0.09)^1.15, at most 42 %; rain comes in summer in the tropics (+-60 %) and inland (+-30 %), in winter on temperate coasts (25 %) |
| **Wetter or drier air** | born by chance in patches of 33 and 75 km, carried by the wind, forgotten in 0.8 crossings | full rain uses it up (1.6 a crossing), wet warm ground gives some back (0.1) |
| **Warmer or colder air** | wind from another side than usual: from the pole cold, from the equator warm | at most 14 deg C off |
| **Unrest**: moisture + drifting bands + lows - highs + fronts + rising land - rain already fallen | the sum is compared with the place's odds: over the first threshold it clouds over, over the second it rains | low +2.3, high -1.7, front +1.0, land rising 400 m in a crossing +0.4 |
| **Lows and highs** | 24 systems, some 35 km in radius, moving with the wind; lows are born where it is wet, highs where it is dry | one low in ten is a big one: 1.6 x deeper, 1.25 x wider |
| **Fronts** | temperature changing by more than 6 deg C over 35 km while the wind squeezes it | full at 18 deg C |
| **Thunder** | sun-warmed ground (strongest at 17:00, felt some 20 km out to sea) + damp air + warmth + a restless day, or a cold front; over warm sea a little before dawn | builds up from 13:00, most from 15 to 18, gone by 22; showers live 4 to 6.5 minutes of the clock; thunder from instability 0.40, full at 0.66 |
| **Temperature** | latitude, season (+-14 inland, +-5 at sea), the hour (+-3.5, desert +-6), the air's own | thick cloud takes 65 % of the day's swing, rain 3 deg C more; -6.5 per km up |
| **Humidity, dew point** | the air's moisture against what it can hold (Magnus) | cloud base = 125 m for each degree between temperature and dew point |
| **Fog** | a calm (full under 5 m/s, none over 12), clear, damp night, more in valleys and on coasts; or mild air over cold sea | from humidity 0.85; 30 to 180 m high; gone in rain or sun |
| **Snow** | the same rain, below 2 deg C at the ground, all snow below -1 | 1 mm of water = 1 cm; melts 0.1 cm an hour for each degree |
| **Dust** | wind aloft from `dustWind` (11 m/s, by night 14) over dry, bare ground (P under 0.26 and too little rain for its warmth to be grown over, not wet, no snow, not frozen), or the gust of a thunderstorm there | up in 20 minutes, settles in 1.6 hours (over grown land in 0.3), washed out by rain in 10 minutes; carried by the wind. 0.1 haze, 1 one sees some 20 m |
| **Snowstorm** | not in the weather maps: `BlizzardWeather` works it out where the sky needs it. Under 0 deg C on the ground (all of it from -3), snowfall from 0.22 (all from 0.5), wind aloft from 9 m/s (all from 14), and a chance per 60 km and half a day that is 0 most of the time | as long as all four last, two or three hours; a cold front pushes a wall before it. 48 days, two seeds: 0.6 a game year where it snows 1 to 5 % of the hours, 2 at 5 to 15 %, 6 in the snowiest places. More often: a lower `kFrom` there |
| **Gust** of a thunderstorm | thunder; the cold air under it runs ahead 1.5 x as fast as the wind and to the sides, for 1.6 hours | with dust: a haboob, the wall before the storm. Also up to `stormGust` (7 m/s) more wind near the ground. No thunder, no gust |
| **Wet ground** | rain and melting | dry again after 5 hours (hot sun) to 30 (cold) |

A crossing is `stormCrossMinutes` = 12 minutes (was 20): the time a 10 m/s wind takes to carry weather over a storm's radius. An hour of the day is one
minute. The weather is worked out every 28.8 s, in 21 pieces, and blended between. A jump of the clock starts it anew from the odds: it
is right for the place and season, but not the same weather as if the clock had run there.

The sky may stand on another day than the world's clock (SkyLab's sliders and presets, `SkySystem.overrideDay`). Then the air takes the sky's season, and of the snow on the ground
only as much is left as that season would leave at the height of the place (`SkyWeatherGrid.SnowLeft`). Never more: a sky set to January brings no snow to a world in June.

## Does it hold? One game year (48 days), three seeds, the game's own world map

| | clear | cloudy | rain | thunder | snow | fog | mm a game year | longest rain, h (95 %) | longest dry, days | 3 kinds in 4 days | days with thunder |
|---|---|---|---|---|---|---|---|---|---|---|---|
| sea | 48 % | 41 % | 8.6 % | 0.5 % | 2.4 % | 0.1 % | 192 | 23 | 6.3 | 87 % | 5 % |
| desert | 89 % | 8 % | 2.3 % | 0.1 % | 0.4 % | 0.7 % | 44 | 14 | 15.2 | 48 % | 2 % |
| dry land | 65 % | 26 % | 6.8 % | 0.5 % | 1.2 % | 0.7 % | 154 | 21 | 8.1 | 80 % | 5 % |
| temperate | 43 % | 38 % | 11.8 % | 2.0 % | 2.1 % | 2.6 % | 360 | 27 | 5.8 | 94 % | 15 % |
| wet coast | 31 % | 40 % | 19.7 % | 2.1 % | 5.9 % | 0.8 % | 704 | 34 | 3.5 | 99 % | 15 % |
| wet tropics | 27 % | 42 % | 18.9 % | 5.4 % | 0.0 % | 7.0 % | 648 | 32 | 5.1 | 98 % | 39 % |
| cold land | 64 % | 24 % | 2.7 % | 0.0 % | 8.5 % | 0.1 % | 232 | 25 | 6.1 | 78 % | 0 % |
| mountains | 67 % | 23 % | 4.7 % | 0.1 % | 5.8 % | 0.1 % | 228 | 23 | 7.4 | 75 % | 1 % |

Yearly rain over land follows World Domain's precipitation: correlation 0.90. Hours of rain: 13.9 % where the odds say 13.5 %. In the wet tropics 86 % of the
thunder falls between 12:00 and 20:00, and a place there has it every second or third day. Near warm coasts thunder thins out over the water: 4 % of the hours on the first 5 km of
land, 2 % on the first 5 km of sea, 0.7 % at 10 km, 0.4 % at 30 km. Run it again: `python Tools~/WindHarness/wind_harness.py climate 3 48`; maps of a day: `... weather 1 12 3 8`.

## Dust storms: how often (the same year, three seeds)

| land | hours with haze | hours in a storm | wide blows a game year | haboobs a game year | a storm lasts, h | days with thunder a year |
|---|---|---|---|---|---|---|
| bare desert | 11 % | 3.9 % | 6.7 | 1.4 | 9 | 0.5 |
| half bare | 12 % | 2.7 % | 6.6 | 3.7 | 8 | 1.1 |
| its edge | 10 % | 0.7 % | 2.7 | 4.6 | 6 | 1.5 |

Grown land (`WeatherClimate.Grown`: the year's rain against what the warmth could dry out, as the plants have it in `SiteRules`) raises no dust, and what drifts in settles there within a
km or two: no sandstorm in a cool wood with little rain. A hot land with the same rain stays a desert.

So a wide blow every seven game days or so in a desert, and a haboob one to five times a game year, most at the desert's edge (13 in the 5 % of places with most). There are more haboobs than days with
thunder because the gust of a storm next door reaches a place too. Dust changes no rain and no thunder. Settings, in the wind's asset under Dust storms: `dustWind` (lower: more wide blows; 13 gives about two fewer a year), `haboobs`
(0: none), `stormGust`. Anything the asset does not name yet has these defaults.

## Using it

- `WindSystem.Active.WeatherAt(scenePos, out WeatherPoint p)`: kind, temperature, humidity, cover, rain, snow, thunder, fog, dust, gust, snow depth, wetness, front.
- `WindSystem.Active.Forecast(scenePos, points)`: every two hours, up to a day ahead. The same simulation run ahead, so it comes true, at 9 km detail. It
  fills up over some minutes after the start. `SkyWeather.RainAt / SnowAt / FogAt / SnowDepthAt / TemperatureAt` say what the sky shows, by hand or not.
- **Marching Cubes / Wind Maps** has a view for each part, and the day ahead for the place you click.
- By hand (`SkyWeatherSettings.choice`, SkyLab's row): one choice sets cover, thunder, rain, snow, fog and dust together. A slider adjusts one of them, but rain, snow
  and storms always keep the cloud they need (`SkyHandWeather`).

## Maps for the ground (the fog is drawn by `SkyFog`; the wetness by `SkyWet.hlsl`; the snow by `Scripts/Snow`)

`SkyWeather.GroundMap` and `KindMap`: 64 x 64, RGBA float, over `Grid.Corner` and `Grid.Size` (world km). Ground: fog 0..1, its height in m, snow in cm,
wetness 0..1. Kinds: the low, middle and high cloud kind (1..10, 0 none; point sampled), and the base of the low clouds in km above the sea.
