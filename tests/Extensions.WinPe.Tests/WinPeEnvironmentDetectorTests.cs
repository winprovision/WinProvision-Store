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

    private const string AdkBundle = @"C:\ProgramData\Package Cache\{4f4f4626-ccb4-41ba-9c62-7ec9b0e113f3}\adksetup.exe";
    private const string WinPeBundle = @"C:\ProgramData\Package Cache\{f567a246-97ac-4217-a1ba-020ced2a8187}\adkwinpesetup.exe";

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
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.26100.9457")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.26100.9457");
        var fs = new FakeFileSystem()
            .Add(DismPath)
            .Add(OscdimgPath)
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath);

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Partial, status.Health);
        Assert.True(status.DeploymentTools.IsInstalled);
        Assert.True(status.Oscdimg.IsInstalled);
        Assert.False(status.WinPeAddon.IsInstalled);
    }

    [Fact]
    public async Task DetectAsyncReadsVersionsFromUninstallRegistryIgnoringWimAndDismFileVersions()
    {
        // Cenário real: dism.exe tem FileVersion 10.0.x e winpe.wim não tem FileVersionInfo (null).
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.26100.9457")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.26100.9457");
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Ready, status.Health);
        Assert.True(status.IsReady);
        Assert.Equal("10.1.26100.9457", status.DeploymentTools.Version);
        Assert.Equal("10.1.26100.9457", status.Oscdimg.Version);
        Assert.Equal("10.1.26100.9457", status.WinPeAddon.Version);
        Assert.Equal(WinPeWimPath, status.WinPeAddon.Path);
    }

    [Fact]
    public async Task DetectAsyncAcceptsHigherRevisionInSame26100Line()
    {
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.26100.9999")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.26100.9999");
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Ready, status.Health);
        Assert.True(status.IsReady);
    }

    [Fact]
    public async Task DetectAsyncRejectsDifferentAdkLineSuchAs28000()
    {
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.28000.1")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.28000.1");
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.UnsupportedLine, status.Health);
        Assert.False(status.IsReady);
        Assert.Contains("10.1.26100", status.Message);
    }

    [Fact]
    public async Task DetectAsyncReturnsVersionMismatchWhenAdkAndWinPeDiffer()
    {
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.26100.9457")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.26100.2454");
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.VersionMismatch, status.Health);
        Assert.False(status.IsReady);
        Assert.Contains("10.1.26100.9457", status.Message);
        Assert.Contains("10.1.26100.2454", status.Message);
    }

    [Fact]
    public async Task DetectAsyncReturnsOutdatedWhenRevisionBelowRequiredIn26100Line()
    {
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("adk-guid", AdkBundle, "10.1.26100.2454")
            .AddUninstall("winpe-guid", WinPeBundle, "10.1.26100.2454");
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.Outdated, status.Health);
        Assert.False(status.IsReady);
    }

    [Fact]
    public async Task DetectAsyncReturnsVersionMismatchWhenUninstallEntriesAreMissing()
    {
        var reg = new FakeRegistry(KitsRoot);
        var fs = AllFiles();

        var detector = new WinPeEnvironmentDetector(reg, fs);

        var status = await detector.DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.VersionMismatch, status.Health);
        Assert.False(status.IsReady);
        Assert.Contains("desconhecida", status.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DetectAsyncIgnoresInternalMsiEntriesWithoutBundleCachePath()
    {
        var reg = new FakeRegistry(KitsRoot)
            .AddUninstall("msi-guid", string.Empty, "10.1.26100.9457");

        var status = await new WinPeEnvironmentDetector(reg, AllFiles()).DetectAsync();

        Assert.Equal(WinPeEnvironmentHealth.VersionMismatch, status.Health);
        Assert.Null(status.DeploymentTools.Version);
    }

    private static FakeFileSystem AllFiles() =>
        new FakeFileSystem()
            .Add(DismPath)
            .Add(OscdimgPath)
            .Add(CopypePath)
            .Add(MakeWinPeMediaPath)
            .Add(WinPeWimPath);

    private sealed class FakeRegistry(string? kitsRoot) : IRegistryService
    {
        private const string UninstallWow64 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        private readonly Dictionary<string, (string BundleCachePath, string DisplayVersion)> _uninstall = new(StringComparer.OrdinalIgnoreCase);

        public FakeRegistry AddUninstall(string keyName, string bundleCachePath, string displayVersion)
        {
            _uninstall[keyName] = (bundleCachePath, displayVersion);
            return this;
        }

        public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default)
        {
            if (hive != RegistryHive.LocalMachine)
                return null;

            if (subKey.Equals(WinPeEnvironmentDetector.InstalledRootsKey, StringComparison.OrdinalIgnoreCase)
                && valueName.Equals(WinPeEnvironmentDetector.KitsRootValueName, StringComparison.OrdinalIgnoreCase))
                return kitsRoot;

            var prefix = UninstallWow64 + @"\";
            if (subKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var key = subKey[prefix.Length..];
                if (_uninstall.TryGetValue(key, out var entry))
                {
                    if (valueName.Equals("BundleCachePath", StringComparison.OrdinalIgnoreCase))
                        return entry.BundleCachePath;
                    if (valueName.Equals("DisplayVersion", StringComparison.OrdinalIgnoreCase))
                        return entry.DisplayVersion;
                }
            }

            return null;
        }

        public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) =>
            hive == RegistryHive.LocalMachine && subKey.Equals(UninstallWow64, StringComparison.OrdinalIgnoreCase)
                ? [.. _uninstall.Keys]
                : [];

        public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();

        public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();

        public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeFileSystem : IWinPeFileSystem
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

        public FakeFileSystem Add(string path)
        {
            _files.Add(path);
            return this;
        }

        public bool FileExists(string path) => _files.Contains(path);

        public bool DirectoryExists(string path) => false;

        public void DeleteDirectory(string path) => throw new NotSupportedException();

        public void DeleteFile(string path) => throw new NotSupportedException();
    }
}
