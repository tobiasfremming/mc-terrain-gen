using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

// Threads of its own for building chunks, for a field that waits for the graphics card while it is sampled. There are more threads than may work at a time: one that waits (Aside .. Back) lends its place to another, so the processor always has a chunk to work on and never more than `places`.
public sealed class MeshWorkers : IDisposable
{
    readonly BlockingCollection<(Action work, TaskCompletionSource<bool> done)> _todo = new BlockingCollection<(Action, TaskCompletionSource<bool>)>(new ConcurrentQueue<(Action, TaskCompletionSource<bool>)>());
    readonly SemaphoreSlim _places; volatile bool _over; [ThreadStatic] static MeshWorkers t_of;
    public readonly int Places, Threads;
    public static bool Measure; public static long Worked, Built; [ThreadStatic] static long t_since;      // ticks at work, chunks built: only while someone measures

    public MeshWorkers(int places, int threads)
    {
        Places = Math.Max(1, places); Threads = Math.Max(Places, threads); _places = new SemaphoreSlim(Places);
        for (int i = 0; i < Threads; i++) new Thread(Loop) { IsBackground = true, Name = "Chunk " + i, Priority = ThreadPriority.BelowNormal }.Start();
    }

    // Done when the work is, also when it was dropped (Dispose)
    public Task Run(Action work)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_over) done.SetResult(false); else try { _todo.Add((work, done)); } catch (InvalidOperationException) { done.TrySetResult(false); }
        return done.Task;
    }

    void Loop()
    {
        t_of = this;
        foreach (var (work, done) in _todo.GetConsumingEnumerable())
        {
            if (_over) { done.TrySetResult(false); continue; }
            Take(); try { work(); done.TrySetResult(true); } catch (Exception e) { done.TrySetException(e); } finally { Leave(); if (Measure) Interlocked.Increment(ref Built); }
        }
    }
    void Take() { _places.Wait(); t_since = Measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L; }
    void Leave() { if (t_since != 0L) Interlocked.Add(ref Worked, System.Diagnostics.Stopwatch.GetTimestamp() - t_since); _places.Release(); }

    // Round a wait, on any thread: only those of a MeshWorkers have a place to lend
    public static void Aside() => t_of?.Leave();
    public static void Back() => t_of?.Take();

    // What has not begun is dropped; what has runs to its end
    public void Dispose() { if (_over) return; _over = true; _todo.CompleteAdding(); }
}
