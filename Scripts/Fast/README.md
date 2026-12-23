# Fast: maths compiled by Burst

Loops over plain numbers, some 7 to 12 times faster than the same loop in C# under Mono. One file per user (`GemsFlowFast` for `GemsFlow`).

**The pattern.** A `[BurstCompile] public static unsafe class` with
1. a public method that takes ordinary arrays and pins them with `fixed`: the caller needs no `unsafe`, no jobs and no native arrays, and may be on any thread;
2. a private `[BurstCompile] static` method that takes only pointers and numbers (`bool` parameters: `[MarshalAs(UnmanagedType.U1)]`) and does the work. Pass a struct with `ref`.

Public methods take plain numbers, arrays and `UnityEngine` vectors, never `float4` and the like: the callers' assembly does not know Unity.Mathematics.

**Rules.** No classes, delegates, Unity objects or `Mathf` inside: `Unity.Mathematics`. A function the loop needs (ground, wind) is written into an array first.
Pin once per piece of work, not once per number: a call costs some 10 ns. Loops that read what they have just written are not vectorised: copy the row first, or use `float4`.
Until Burst has compiled (the first seconds in the Editor), or when it is switched off, the same code runs as ordinary C#: slower, same answer to about 1e-5. Without Burst `float4` and `float2` are slow under Mono: a loop that Burst does not make four-at-a-time is better written in plain floats.
Without Burst (measured): water step 42 ms (old C# 19), snow 290 ms (169), wind 60 ms (50).

**Switching Burst off for a test:** start Unity with `--burst-disable-compilation` or `--burst-force-sync-compilation`. Never set `BurstCompiler.Options` from code: it is stored per user and changes every Unity project on the machine.

Nothing checks bounds in the compiled part, and a bad address crashes the Editor: check the lengths in the public method and throw, and clamp every index that is worked out from a float.

**Before converting:** time the old loop. Keep the change only if a timing shows a gain and the results agree.

| 2026-12-23, Unity's Mono, no graphics | before | Burst | results differ by at most |
|---|---|---|---|
| Gems water, 191 blocks awake, a step | 14.3 ms | 2.0 ms | 0.01 mm of depth (rms, 10 s) |
| Wind flow solve, 128 x 128 | 49.7 ms | 7.1 ms | 1.1e-6 |
| Snow on the land, 256 x 256 | 169 ms | 13.7 ms | 8.3e-6 |
| Cave network, 12 boxes of 36 m, the project's settings | 3.6 s | 1.8 s | 1.3e-5, no point changes side |

The caves gain least: only their noise and rock blocks are here, the shapes and lookups are still C#.

Not converted: the terrain's density fields and mesher (`DensityField`, `ChunkMesher`).
