# Terrain layer sources (CC0)

The terrain layer builder (`Marching Cubes/Build/Terrain Layers`, `Editor/TerrainLayerBuilder.cs`) takes a
layer from `Textures/TerrainLayers/Sources/<Layer>/{albedo,normal,height}.png` when those files exist, and
records the provider, asset id, URL and licence from `Textures/TerrainLayers/sources.json`. Layers without
files stay on the project textures (Sandstone; Scree's Textures/Pebble* is not seamless, so Scree is imported) or
the procedural generator. `TerrainLayerBuilderTests.EveryLayerSource_TilesSeamlessly` rejects a source whose wrap seam
stands out from its interior.

1. Add or edit an entry in `Textures/TerrainLayers/sources.json` (CC0 sets only; `license` must be `"CC0 1.0"`).
   - ambientCG: `"download"` is the 1K-PNG zip (`https://ambientcg.com/get?file=<Id>_1K-PNG.zip`), `"files"`
     name members by suffix: `"_Color.png"`, `"_NormalGL.png"` (`"normalConvention": "OpenGL"`),
     `"_Displacement.png"`.
   - Poly Haven: `"download": ""`, `"files"` are the direct 1k PNG URLs from `https://api.polyhaven.com/files/<id>`
     (`..._diff_1k.png`, `..._nor_gl_1k.png`, `..._disp_1k.png`).
2. From the project root:
   `python -I Assets/TerrainGen/Tools~/terrain_textures/fetch_cc0.py Assets/TerrainGen/Textures/TerrainLayers/sources.json Assets/TerrainGen/Textures/TerrainLayers/Sources`
   It prints a sha256 per file; a failed entry is a warning, not an abort.
3. In Unity: `Marching Cubes/Build/Terrain Layers`, then run `TerrainGen.Tests.TerrainLayerBuilderTests`.

Removing a layer's folder (or its entry and folder) puts that layer back on its project/procedural source on the
next build; its tuning in `Config/TerrainLayers/TerrainLayerTable.asset` is kept.
