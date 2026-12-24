using WinProvision.Contracts.Health;
using WinProvision.Platform.ManagerHealth;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class ManagerHealthTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-health-").FullName;

    private string FilePath => Path.Combine(_directory, "manager-health.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static void Record(ManagerHealthStore store, string provider, ManagerListingKind kind,
        string? failure = null, int count = 5, bool timedOut = false) =>
        store.RecordListing(provider, kind, TimeSpan.FromSeconds(1), count, failure, timedOut);

    [Fact]
    public void UnknownThenHealthyAndPersisted()
    {
        var store = new ManagerHealthStore(FilePath);
        Assert.Equal(ManagerHealthState.Unknown, store.Evaluate("chocolatey").State);

        Record(store, "chocolatey", ManagerListingKind.Installed);

        var report = new ManagerHealthStore(FilePath).Evaluate("chocolatey");
        Assert.Equal(ManagerHealthState.Healthy, report.State);
        Assert.Equal(5, report.Record.Installed.LastPackageCount);
    }

    [Fact]
    public void SecondFailureInARowNeedsAttentionAndSuccessClearsIt()
    {
        var store = new ManagerHealthStore(FilePath);

        Record(store, "chocolatey", ManagerListingKind.Updates, "quebrou");
        Assert.False(store.Evaluate("chocolatey").NeedsAttention);

        Record(store, "chocolatey", ManagerListingKind.Updates, "quebrou");
        var failing = store.Evaluate("chocolatey");
        Assert.Equal(ManagerHealthState.Failing, failing.State);
        Assert.True(failing.NeedsAttention);
        Assert.Equal(2, failing.ConsecutiveFailures);

        Record(store, "chocolatey", ManagerListingKind.Updates);
        Assert.Equal(ManagerHealthState.Healthy, store.Evaluate("chocolatey").State);
    }

    [Fact]
    public void TimeoutsDoNotAlarmWhileAnotherListingStillWorks()
    {
        var store = new ManagerHealthStore(FilePath);

        Record(store, "chocolatey", ManagerListingKind.Search, "tempo", timedOut: true);
        Record(store, "chocolatey", ManagerListingKind.Installed);
        Record(store, "chocolatey", ManagerListingKind.Search, "tempo", timedOut: true);

        var report = store.Evaluate("chocolatey");
        Assert.Equal(ManagerHealthState.Failing, report.State);
        Assert.False(report.NeedsAttention);
    }

    [Fact]
    public void EmptyInstalledListIsAMalfunctionOnlyForWinGet()
    {
        var store = new ManagerHealthStore(FilePath);
        Record(store, "winget", ManagerListingKind.Installed, count: 0);
        Record(store, "chocolatey", ManagerListingKind.Installed, count: 0);

        Assert.Equal(ManagerHealthState.Malfunctioning, store.Evaluate("winget").State);
        Assert.Equal(ManagerHealthState.Healthy, store.Evaluate("chocolatey").State);
    }

    [Fact]
    public void DisabledAndMissingWinOverHistory()
    {
        var store = new ManagerHealthStore(FilePath);
        Record(store, "winget", ManagerListingKind.Installed, "quebrou");

        Assert.Equal(ManagerHealthState.Disabled, store.Evaluate("winget", enabled: false).State);
        Assert.Equal(ManagerHealthState.NotFound, store.Evaluate("winget", found: false).State);
    }

    [Fact]
    public void CredentialsAreRemovedAndCorruptFileIsIgnored()
    {
        File.WriteAllText(FilePath, "{ quebrado");
        var store = new ManagerHealthStore(FilePath);

        Record(store, "chocolatey", ManagerListingKind.Search, "falha em https://user:segredo@feed.test/v3");

        var reason = store.Evaluate("chocolatey").Record.Search.LastFailureReason;
        Assert.DoesNotContain("segredo", reason);
    }
}
