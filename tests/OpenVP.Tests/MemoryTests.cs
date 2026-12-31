using System.Runtime.CompilerServices;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>What is closed has to go: version searches, replays and mutation tests make processors by the dozen inside a server that runs for months.</summary>
public static class MemoryTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Closed() { using var p = new Processor(Paths.TempData()); return new WeakReference(p); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ClosedServer() { using var s = new OpsTestServer(); s.LoadSample(1); s.Get("/api/slots"); return new WeakReference(s.P); }

    private static int Alive(List<WeakReference> refs)
    {
        for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        return refs.Count(r => r.IsAlive);
    }

    [Test]
    public static void A_closed_processor_leaves_no_threads_and_no_memory_behind()
    {
        var refs = Enumerable.Range(0, 8).Select(_ => Closed()).ToList();
        Assert.Eventually(() => Alive(refs) == 0, "all of them are gone", 10_000);
    }

    [Test]
    public static void A_closed_server_doesnt_stay_in_memory()
    {
        for (var i = 0; i < 5; i++) ClosedServer(); // .NET itself keeps a few of the first ones; what counts is that they don't add up
        var refs = Enumerable.Range(0, 5).Select(_ => ClosedServer()).ToList();
        Assert.Eventually(() => Alive(refs) <= 1, "all but perhaps the last are gone", 15_000);
    }
}
