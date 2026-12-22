# Bark texture sources

CC0 1.0 (public domain) from ambientCG (https://ambientcg.com, licence https://docs.ambientcg.com/license/). Downloaded 2026-12-22 as `Bark005_2K-JPG.zip` from https://ambientcg.com/get?file=Bark005_2K-JPG.zip. Original resolution 2048x2048.

| Layer | Asset | Page | Role |
|---|---|---|---|
| Hazel | Bark005 | https://ambientcg.com/view?id=Bark005 | smooth pale grey-green bark with small knots/lenticel marks (hazel shrub stems; tint grey-brown in shader) |

Made by `Tools~/GroundTextures/pack_masks.py` (layer name Hazel, output renamed from Ground_ to Bark_):
- `Bark_Hazel_Albedo.jpg`: 2048, sRGB, JPG q86.
- `Bark_Hazel_Normal.jpg`: 2048, OpenGL normals (+Y), JPG q92 4:4:4. Normal-map import type.
- `Bark_Hazel_Mask.png`: 1024, linear (sRGB off). R = roughness, G = AO, B = displacement (height, white = high), A = 255.
