# Ground texture sources

All sets are CC0 1.0 (public domain) from ambientCG (https://ambientcg.com, licence https://docs.ambientcg.com/license/). Downloaded 2026-12-22 as `<Id>_2K-JPG.zip` from https://ambientcg.com/get?file=<Id>_2K-JPG.zip. Original resolution 2048x2048 for every map.

| Layer | Asset | Page | Role |
|---|---|---|---|
| Soil | Ground048 | https://ambientcg.com/view?id=Ground048 | dark forest/meadow soil |
| CrackedMud | Ground031 | https://ambientcg.com/view?id=Ground031 | dried cracked mud (grey-brown; tint in shader) |
| DryGrass | Ground066 | https://ambientcg.com/view?id=Ground066 | flattened dry grass / straw fibre litter on soil |
| Moss | Ground037 | https://ambientcg.com/view?id=Ground037 | grass-root / moss mat (optional layer) |

Files used per set: `_Color.jpg`, `_NormalGL.jpg` (OpenGL, +Y), `_Roughness.jpg`, `_AmbientOcclusion.jpg`, `_Displacement.jpg`. All five maps exist for every set, so nothing was synthesized.

Repo files (made by `Tools~/GroundTextures/pack_masks.py`):
- `Ground_<Layer>_Albedo.jpg`: 2048, sRGB, re-encoded JPG q86 (smaller than the original).
- `Ground_<Layer>_Normal.jpg`: 2048, OpenGL normals, re-encoded JPG q92 4:4:4. Normal-map import type.
- `Ground_<Layer>_Mask.png`: 1024, linear (sRGB off). R = roughness, G = AO, B = displacement (height, white = high), A = 255.
