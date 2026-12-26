using Microsoft.Win32;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Storage;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeEnvironmentDetectorTests
{
    private const string KitsRoot = @"C:\Program Files (x86)\Windows Kits\10";
    private const string DismPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string OscdimgPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";
    private const string CopypePath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\copype.cmd";
    private const string MakeWinPeMediaPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\MakeWinPEMedia.cmd";
    private const string WinPeWimPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";

    [Fact]
    public async Task DetectAsyncReturnsMissingWhenKitsRootAbsent()
    {
        var detector = new WinPeEnvironmentDetector(new FakeRegistry(null), new FakeFileSystem());

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Missing, status.Health);
        Assert.False(status.IsReady);
        Assert.Null(status.KitsRoot);
    }

    [Fact]
    public async Task DetectAsyncReturnsMissingWhenOnlyWindowsSdkExists()
    {
        var detector = new WinPeEnvironmentDetector(new FakeRegistry(KitsRoot), new FakeFileSystem());

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Missing, status.Health);
        Assert.Equal(KitsRoot, status.KitsRoot);
    }

    [Fact]
    public async Task DetectAsyncReturnsPartialWhenWinPeWimIsMissing()
    {
        var fs = new FakeFileSystem()
            .Add(DismPath, WinPeRequiredVersions.AdkAndWinPeVersion)
            .Add(OscdimgPath, WinPeRequiredVersions.AdkAndWinPeVersion)
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath);

        var detector = new WinPeEnvironmentDetector(new FakeRegistry(KitsRoot), fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Partial, status.Health);
        Assert.True(status.DeploymentTools.IsInstalled);
        Assert.True(status.Oscdimg.IsInstalled);
        Assert.False(status.WinPeAddon.IsInstalled);
    }

    [Fact]
    public async Task DetectAsyncReturnsVersionMismatchWhenAdkAndWinPeDiffer()
    {
        var fs = new FakeFileSystem()
            .Add(DismPath, "10.1.26100.9457")
            .Add(OscdimgPath, "10.1.26100.9457")
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath)
            .Add(WinPeWimPath, "10.1.26100.2454");

        var detector = new WinPeEnvironmentDetector(new FakeRegistry(KitsRoot), fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.VersionMismatch, status.Health);
        Assert.False(status.IsReady);
        Assert.Contains("10.1.26100.9457", status.Message);
        Assert.Contains("10.1.26100.2454", status.Message);
    }

    [Fact]
    public async Task DetectAsyncReturnsOutdatedWhenBothAreOlderThanRequired()
    {
        var fs = new FakeFileSystem()
            .Add(DismPath, "10.1.26100.2454")
            .Add(OscdimgPath, "10.1.26100.2454")
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath)
            .Add(WinPeWimPath, "10.1.26100.2454");

        var detector = new WinPeEnvironmentDetector(new FakeRegistry(KitsRoot), fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Outdated, status.Health);
        Assert.False(status.IsReady);
    }

    [Fact]
    public async Task DetectAsyncReturnsReadyWhenAllComponentsMatchRequiredVersion()
    {
        var fs = new FakeFileSystem()
            .Add(DismPath, "10.1.26100.9457 (WinBuild.160101.0800)")
            .Add(OscdimgPath, "10.1.26100.9457")
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath)
            .Add(WinPeWimPath, "10.1.26100.9457");

        var detector = new WinPeEnvironmentDetector(new FakeRegistry(KitsRoot), fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Ready, status.Health);
        Assert.True(status.IsReady);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, status.RequiredVersion);
        Assert.Equal(WinPeWimPath, status.WinPeAddon.Path);
    }

    private sealed class FakeRegistry(string? kitsRoot) : IRegistryService
    {
        public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            hive == RegistryHive.LocalMachine
            && subKey == WinPeEnvironmentDetector.InstalledRootsKey
            && valueName == WinPeEnvironmentDetector.KitsRootValueName
                ? kitsRoot
                : null;

        public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();

        public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();

        public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();

        public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) => [];
    }

    private sealed class FakeFileSystem : IWinPeFileSystem
    {
        private readonly Dictionary<string, string?> _files = new(StringComparer.OrdinalIgnoreCase);

        public FakeFileSystem Add(string path, string? version = null)
        {
            _files[path] = version;
            return this;
        }

        public bool FileExists(string path) => _files.ContainsKey(path);

        public string? GetFileVersion(string path) => _files.TryGetValue(path, out var version) ? version : null;
    }
}
