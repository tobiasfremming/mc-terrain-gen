using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

public class MeshWorkersTests
{
    [Test] public void OneThatWaitsLendsItsPlace_AndNoMoreThanThePlacesWorkAtOnce()
    {
        using var w = new MeshWorkers(2, 6); using var gate = new ManualResetEventSlim(false); int now = 0, most = 0, waiting = 0;
        void Busy() { int n = Interlocked.Increment(ref now); int m; while (n > (m = Volatile.Read(ref most)) && Interlocked.CompareExchange(ref most, n, m) != m) { } Thread.Sleep(5); Interlocked.Decrement(ref now); }
        var held = Enumerable.Range(0, 4).Select(_ => w.Run(() => { Busy(); MeshWorkers.Aside(); Interlocked.Increment(ref waiting); gate.Wait(5000); MeshWorkers.Back(); Busy(); })).ToArray();
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref waiting) == 4, 3000), "four wait though there are two places");
        Assert.IsTrue(Task.WaitAll(Enumerable.Range(0, 10).Select(_ => w.Run(Busy)).ToArray(), 3000), "others work meanwhile");
        gate.Set(); Assert.IsTrue(Task.WaitAll(held, 3000)); Assert.LessOrEqual(most, 2);
    }
    [Test] public void WhatHasNotBegunIsDroppedAndDone()
    {
        var w = new MeshWorkers(1, 1); using var gate = new ManualResetEventSlim(false); int ran = 0; var first = w.Run(() => gate.Wait(5000)); Thread.Sleep(50); var rest = Enumerable.Range(0, 5).Select(_ => w.Run(() => Interlocked.Increment(ref ran))).ToArray();
        w.Dispose(); gate.Set(); Assert.IsTrue(first.Wait(3000)); Assert.IsTrue(Task.WaitAll(rest, 3000)); Assert.AreEqual(0, ran); Assert.IsTrue(w.Run(() => ran++).Wait(100)); Assert.AreEqual(0, ran);
    }
}
