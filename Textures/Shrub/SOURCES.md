# Shrub texture sources

All files here are generated (no third-party source) by `Assets/TerrainGen/Tools~/ShrubTextures/gen_bramble_textures.py`
(numpy + PIL), seed `20261222`. Re-run the script to rebuild them; the .meta files are kept (written only when missing,
guids derived from the asset path). Plan: `docs/superpowers/plans/2026-12-22-bramble-berries-tips.md`, Task 1.

| File | Size | Import | Content |
|---|---|---|---|
| `Berry_Drupelet_Albedo.png` | 512 | sRGB, clamp | full-sphere octahedral map of one blackberry, berry frame +Z = toward the stalk. Neutral grey drupelets (dark seams, style dot); tint per ripeness in the shader |
| `Berry_Drupelet_Normal.png` | 512 | linear, Default type (NOT normal map), clamp | object-space normal in the berry frame, rgb = n * 0.5 + 0.5 |
| `Berry_Drupelet_Mask.png` | 512 | linear, clamp | R gloss (smoothness), G AO, B height, A sepal coverage |
| `Bark_Bramble_Albedo.jpg` | 1024 x 512 | sRGB, repeat | reddish-purple cane, lengthwise striations, waxy bloom, lenticels, prickle bases; u around, v along, square tile in metres (~0.10 m) |
| `Bark_Bramble_Normal.jpg` | 1024 x 512 | normal map (OpenGL +Y), repeat | from the cane height |
| `Bark_Bramble_Mask.png` | 1024 x 512 | linear, repeat | R roughness, G AO, B height, A 255 (the hazel bark layout) |

Octahedral encode (berry frame direction d -> uv): `d /= |d.x|+|d.y|+|d.z|; xy = d.z >= 0 ? d.xy : (1-|d.yx|)*sign(d.xy); uv = xy*0.5+0.5`.
