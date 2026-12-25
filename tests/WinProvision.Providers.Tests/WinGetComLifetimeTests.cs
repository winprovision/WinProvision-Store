using System.Runtime.CompilerServices;
using WinProvision.Providers.WinGet.Interop.Com;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class WinGetComLifetimeTests
{
    [Fact]
    public async Task OwnerSurvivesCollectionUntilTheCallEnds()
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (call, probe) = Start(gate.Task);

        Assert.True(probe.AliveDuringStart);
        Collect();
        Assert.True(probe.Owner.IsAlive);

        gate.SetResult(7);
        Assert.Equal(7, await call);
    }

    // Fora do teste: nenhuma variável local daqui pode manter o objeto vivo.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> Call, Probe Probe) Start(Task<int> pending)
    {
        var probe = new Probe();
        return (WinGetComSession.HoldAsync(NewOwner(probe), owner => Begin(owner, probe, pending)), probe);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object NewOwner(Probe probe)
    {
        var owner = new object();
        probe.Owner = new WeakReference(owner);
        return owner;
    }

    // Como a projeção: usa o objeto só no começo e segue sem referência a ele.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> Begin(object owner, Probe probe, Task<int> pending)
    {
        _ = owner.GetHashCode();
        Collect();
        probe.AliveDuringStart = probe.Owner.IsAlive;
        return pending;
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class Probe
    {
        public WeakReference Owner { get; set; } = null!;
        public bool AliveDuringStart { get; set; }
    }
}
