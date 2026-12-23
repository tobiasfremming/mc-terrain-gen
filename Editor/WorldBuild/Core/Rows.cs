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

        [ThreadStatic] public static CancellationToken Stop;     // of the build this thread runs: looked at before every piece of work, so no stage runs on after a cancel
        [ThreadStatic] static bool _inside;             // a job of Each does its own rows itself

        public static void Run(int rows, Action<int, int> body)
        {
            Stop.ThrowIfCancellationRequested(); int n = _inside ? 1 : Math.Min(Threads, rows / 16); if (n <= 1) { body(0, rows); return; }
            var threads = new Thread[n - 1]; Exception fault = null;
            void Part(int k) { try { body((int)((long)rows * k / n), (int)((long)rows * (k + 1) / n)); } catch (Exception e) { Interlocked.CompareExchange(ref fault, e, null); } }
            for (int k = 1; k < n; k++) { int at = k; threads[k - 1] = new Thread(() => Part(at)) { IsBackground = true, Name = "World build rows" }; threads[k - 1].Start(); }
            Part(0); foreach (var t in threads) t.Join();
            if (fault != null) ExceptionDispatchInfo.Capture(fault).Throw();
        }

        // Whole jobs side by side; each job writes only what is its own
        public static void Each(int jobs, Action<int> body)
        {
            int n = _inside ? 1 : Math.Min(Threads, jobs), next = -1; Exception fault = null;
            void Work()
            {
                bool was = _inside; _inside = true;
                try { int k; while (Volatile.Read(ref fault) == null && (k = Interlocked.Increment(ref next)) < jobs) body(k); }
                catch (Exception e) { Interlocked.CompareExchange(ref fault, e, null); }
                finally { _inside = was; }
            }
            var threads = new Thread[Math.Max(n - 1, 0)]; for (int k = 0; k < threads.Length; k++) { threads[k] = new Thread(Work) { IsBackground = true, Name = "World build job" }; threads[k].Start(); }
            Work(); foreach (var t in threads) t.Join(); if (fault != null) ExceptionDispatchInfo.Capture(fault).Throw();
        }
    }
}
