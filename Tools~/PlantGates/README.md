# PlantGates - offline gates for the GPU plants (grass, meadow layers, shrub)

Run from this folder (`Assets/TerrainGen/Tools~/PlantGates`; Unity ignores `Tools~`). Windows, Python 3, the Windows 10 SDK
`fxc.exe`, the .NET SDK (Roslyn `csc.dll`) and Unity 6000.2.6f2 installed under `C:\Program Files\Unity\Hub`. No Editor needed.
**Never** point the fxc tools at SandTerrain or Rock shaders (minutes per compile; `grass_fxc.py` refuses them).

| Gate | Command | Passing looks like |
|---|---|---|
| fxc, grass compute + shader | `python grass_fxc.py` (GrassScatter.compute kernels + every Grass.shader pass, vs/ps) | one `rc=0` line per entry, last line `ALL OK`, exit 0 |
| fxc, one keyword config | `python grass_fxc.py --no-compute --defs _GRASS_FLOWER,_MAIN_LIGHT_SHADOWS_CASCADE` | `ALL OK` |
| fxc, shrub | `python grass_fxc.py --shader ../../Shaders/Shrub.shader --compute ../../Shaders/Compute/ShrubWind.compute` (+ `--defs _SHRUB_LEAF` for the leaf variant) | `ALL OK` (3 kernels, 5 passes x vs/ps) |
| nine configs + grass byte-identical | `python fxc_variants.py` (3 variants x 3 light configs vs `HEAD`; `--base <ref>` after committing) | every row `ok`, the three `(plain)`/light rows `changed  0/12`, last line `PASS` |
| fxc, ShrubSystem (instanced) | `python grass_fxc.py --no-compute --shader ../../Shaders/Shrub.shader --defs _SHRUB_INSTANCED` and `--defs _SHRUB_LEAF,_SHRUB_INSTANCED`; kernels `python grass_fxc.py --no-shader --compute ../../Shaders/Compute/ShrubSystem.compute` | `ALL OK` (5 passes x vs/ps; 6 kernels `rc=0`, CSTubeCull included) |
| fxc, bark tubes | `python grass_fxc.py --no-compute --shader ../../Shaders/Shrub.shader --defs _SHRUB_TUBE` (`_SHRUB_TUBE` implies the instanced data path) | `ALL OK` (5 passes x vs/ps, no warnings with `GRASS_FXC_WARN=1`) |
| shrub keyword configs + old path byte-identical | `python fxc_variants.py --shader Shrub --base <ref>` (5 variants x 3 light configs) | every row `ok`; the `(plain)` and `_SHRUB_LEAF` rows (the ShrubRenderer / F3 baseline) `changed  0/10`; `_SHRUB_INSTANCED` and `_SHRUB_TUBE` rows report only (against the commit before a tube / instanced edit they show what that edit changed); `PASS` |
| depth-priming parity | `python ../ShaderParity/shader_parity.py Grass Shrub` (Shrub: '', `_SHRUB_LEAF`, `_SHRUB_INSTANCED`, both, `_SHRUB_TUBE`) | last line `PASS: every Forward/DepthNormals/DepthOnly position identical, every clip reproduced` (MotionVectors is not compared: keep its position chain the same by hand) |
| EditMode tests compile | `python ../../../../.claude/skills/marchingcubes-workflow/scripts/compile_check.py` then `python test_compile.py GrassLayerTests.cs GrassLabPerfTests.cs PlantCullFreezeTests.cs GrassHiZTests.cs ShrubBuildTests.cs ShrubWindTests.cs ShrubSystemTests.cs ShrubTubeTests.cs` | no error lines, `rc 0` (compiles only: tests stay UNRUN) |
| shrub build + wind | `cd shrub && python run_shrub.py` (`--dump` adds `out/shrubs.png`, `--grammar <txt or .asset>`) | build: every seed `checks: fails 0  \| NaN 0`, `overBudget 0`, `deterministic True`, a `tVerts` row (tube vertices at 5 / 15 / 30 m vs the LOD mesh there); seed 11 `TUBETEST ... worst centre` / `radius` under 0.1 mm, `bad 0 order 0`, leaf base under 2 mm, `NaN 0`; wind: `ids True subset True stems True`, `bad False`, `nan False`, LEAFTEST bark under ~0.1 mm |

Notes
- `grass_fxc.py` copies the URP ShaderLibrary from `Library/PackageCache` once into `%TEMP%/mc_plant_fxc/<hash>` and applies
  the one fix FXC needs (`#define PopMarker()` -> `PopMarker(_x)`); `MC_FXC_ROOT2` overrides the include root, `FXC` the compiler.
  Outputs (`out/`) are gitignored; `fxc_variants.py` reads them per config.
- Shrub identity base: the plan named `--base c01237a3`, but the layered-wind commit 5d7e9117 (another session: WindCommon.hlsl
  includes WindBase.hlsl) already changed every old-path Shrub binary against c01237a3 (`(plain)` 10/10, `_SHRUB_LEAF` 7/10 on
  an untouched tree). Ruling (controller, 2026-12-22): compare the old path against the newest wind-session commit that touched
  `WindCommon.hlsl` / `WindBase.hlsl` (`git log -1 -- Shaders/Compute/WindCommon.hlsl Shaders/Compute/WindBase.hlsl`; 566ccde3
  at Task 5 fix round 1).
- `fxc_variants.py` compares DXBC from the working tree against `git archive <base> Shaders`; only the plain grass variant
  (grass + thatch) must be byte-identical. Straw / flower rows report how many pass binaries changed, for the report.
  `--allow-grass-diff` when a change to the grass itself is intended (say so in the report).
- `shrub/`: `Program.cs` (build stats + structural checks + determinism per seed; the bark tube `tVerts` model: per strand
  `ShrubTubeCpu.PickBin` at a 1080 px, 60 deg camera, the whole template of each drawn strand counted (`used` = without
  the NaN rings of strands under 4 segments), drops excluded, against the LOD mesh ShrubSystem draws at that distance;
  `all-near` = every strand at its level's finest bin, nothing dropped or culled; and on seed 11 `TUBETEST`, the three
  ShrubTubeTests checks on the harness settings), `WindProg.cs` (bark LOD ratios, the
  CPU wind mirror `ShrubWindModel` at high wind, leaf pinning), `TurtlePatched.cs` (`TurtleInterpreter.cs` with
  `Quaternion.LookRotation/AngleAxis` -> `MQ.*`; `run_shrub.py` re-derives it from the source each run), `MQ.cs` (managed
  quaternion maths), `h.rsp` / `w.rsp` (Roslyn response files, paths relative to `shrub/`), `plot.py` (side/top plots of
  the dumps), `rt.py` / `rt2.py` (`python rt.py <grammar.asset> <grammar.txt>`: does the asset's `source` equal the text
  file; rt2 prints the first differing line).
