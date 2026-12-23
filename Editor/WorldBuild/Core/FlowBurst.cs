#if UNITY_5_3_OR_NEWER
using System;
using Unity.Burst;

namespace WorldBuild
{
    // Burst for the two steps that can only run on one thread. Strict float math, and neither uses pow or sin, so the numbers are those of plain C#.
    [BurstCompile]
    public static unsafe class FlowBurst
    {
        [BurstDiscard] static void Plain(ref int compiled) => compiled = 0;     // left out of compiled code
        static int Compiled() { int c = 1; Plain(ref c); return c; }

        // Without a grid they only tell whether they are compiled: Burst hands out a pointer to the plain method, without an error, when it does not know the method
        [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)] [AOT.MonoPInvokeCallback(typeof(Flow.FloodCall))]
        static int Flood(float* z, byte* outlet, int W, int H, int step, float* filled, int* receiver, int* order, int* work) => z == null ? Compiled() : Flow.PlainFlood(z, outlet, W, H, step, filled, receiver, order, work);
        [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)] [AOT.MonoPInvokeCallback(typeof(Flow.AccumulateCall))]
        static void Accumulate(int* receiver, int* order, int count, float* q) { if (q == null) *receiver = Compiled(); else Flow.PlainAccumulate(receiver, order, count, q); }

        public static bool Wanted => BurstCompiler.IsEnabled;       // Jobs / Burst / Enable Compilation

        // On the main thread, before a build. False: plain C# runs, slower and with the same result
        public static bool Prepare()
        {
            Flow.FastFlood = null; Flow.FastAccumulate = null; if (!Wanted) return false;
            try
            {
                var f = BurstCompiler.CompileFunctionPointer<Flow.FloodCall>(Flood); var a = BurstCompiler.CompileFunctionPointer<Flow.AccumulateCall>(Accumulate); if (!f.IsCreated || !a.IsCreated) return false;
                Flow.FloodCall flood = f.Invoke; Flow.AccumulateCall accumulate = a.Invoke; int second = 0; accumulate(&second, null, 0, null);
                if (flood(null, null, 0, 0, 0, null, null, null, null) != 1 || second != 1) { UnityEngine.Debug.LogWarning("World Build runs without Burst, slower and with the same result: Burst has not taken up TerrainGen.WorldBuild. It does when that assembly is compiled again: change and save a script in Editor/WorldBuild/Core, or restart Unity."); return false; }
                Flow.FastFlood = flood; Flow.FastAccumulate = accumulate; return true;
            }
            catch (Exception e) { UnityEngine.Debug.LogWarning("World Build runs without Burst: " + e.Message); return false; }
        }
    }
}
#endif
