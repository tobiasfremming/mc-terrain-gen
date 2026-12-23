using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace WorldBuild
{
    // Work split over rows on threads of our own: the thread pool has crashed Mono in this project.
    // The body must not depend on how the rows are split, or the world would depend on the computer.
    public static class Rows
    {
        public static int Threads = Math.Max(1, Environment.ProcessorCount - 2);

        public static void Run(int rows, Action<int, int> body)
        {
            int n = Math.Min(Threads, rows / 16); if (n <= 1) { body(0, rows); return; }
            var threads = new Thread[n - 1]; Exception fault = null;
            void Part(int k) { try { body((int)((long)rows * k / n), (int)((long)rows * (k + 1) / n)); } catch (Exception e) { Interlocked.CompareExchange(ref fault, e, null); } }
            for (int k = 1; k < n; k++) { int at = k; threads[k - 1] = new Thread(() => Part(at)) { IsBackground = true, Name = "World build rows" }; threads[k - 1].Start(); }
            Part(0); foreach (var t in threads) t.Join();
            if (fault != null) ExceptionDispatchInfo.Capture(fault).Throw();
        }
    }
}
