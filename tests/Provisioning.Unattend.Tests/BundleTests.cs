using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class BundleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("unattend-bundle-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ValidateDirectoryChecksHashesAndThePeScript()
    {
        var target = Path.Combine(_root, "media");
        Assert.Contains(UnattendMediaBundleBuilder.ValidateDirectory(_root).Errors, e => e.Code == "bundle.manifest");

        UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions { Plan = Preset(UnattendPresets.VirtualMachine), TargetDirectory = target });
        Assert.Empty(UnattendMediaBundleBuilder.ValidateDirectory(target).Errors);

        File.Delete(Path.Combine(target, "pe.cmd"));
        var codes = UnattendMediaBundleBuilder.ValidateDirectory(target).Errors.Select(e => e.Code).ToList();
        Assert.Equal(["bundle.missingFile", "bundle.peScript"], codes);

        File.AppendAllText(Path.Combine(target, "autounattend.xml"), " ");
        Assert.Contains(UnattendMediaBundleBuilder.ValidateDirectory(target).Errors, e => e.Code == "bundle.hash");
    }

    [Fact]
    public void ExportsNativeBundleWithProfileAssetsDriversMsiAndManifest()
    {
        var sourceDir = Path.Combine(_root, "src");
        var targetDir = Path.Combine(_root, "usb");
        var driverDir = Path.Combine(sourceDir, "IRST");
        Directory.CreateDirectory(driverDir);

        var wallPath = Path.Combine(sourceDir, "wall.png");
        var officeXmlPath = Path.Combine(sourceDir, "configuration.xml");
        var msiPath = Path.Combine(sourceDir, "WinProvision.Store-2.0.0-x64.msi");
        var infPath = Path.Combine(driverDir, "iaStorVD.inf");
        File.WriteAllBytes(wallPath, [1, 2, 3, 4, 5]);
        File.WriteAllText(officeXmlPath, "<Configuration />");
        File.WriteAllBytes(msiPath, [9, 8, 7, 6]);
        File.WriteAllText(infPath, "[Version]");

        var profileBytes = Encoding.UTF8.GetBytes("{\"schemaVersion\":2}");
        var vm = Preset(UnattendPresets.VirtualMachine);
        var result = UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
        {
            Plan = vm with { DiskAndPe = vm.DiskAndPe with { PeMode = UnattendPeMode.Native } },
            TargetDirectory = targetDir,
            ProfileJsonBytes = profileBytes,
            ProfileAssets =
            [
                new(wallPath, "wallpapers/wall.png"),
                new(officeXmlPath, "office/configuration.xml"),
            ],
            MsiPath = msiPath,
            LocalDriverFolders = [driverDir],
            Timestamp = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero),
        });

        Assert.DoesNotContain(result.Warnings, w => w.Code == "bundle.missingMsi");
        Assert.True(File.Exists(Path.Combine(targetDir, "autounattend.xml")));
        Assert.False(File.Exists(Path.Combine(targetDir, "pe.cmd")));
        Assert.True(File.Exists(Path.Combine(targetDir, "WinProvision", "App", "winprovision-profile.json")));
        Assert.True(File.Exists(Path.Combine(targetDir, "WinProvision", "App", "wallpapers", "wall.png")));
        Assert.True(File.Exists(Path.Combine(targetDir, "WinProvision", "App", "office", "configuration.xml")));
        Assert.True(File.Exists(Path.Combine(targetDir, "WinProvision", "App", "WinProvision.Store-2.0.0-x64.msi")));
        Assert.True(File.Exists(Path.Combine(targetDir, "$WinPEDriver$", "IRST", "iaStorVD.inf")));

        var xml = File.ReadAllText(Path.Combine(targetDir, "autounattend.xml"));
        Assert.Contains(UnattendFirstLogonBuilder.Marker, xml);

        var manifestPath = Path.Combine(targetDir, "WinProvision", "bundle-manifest.json");
        Assert.True(File.Exists(manifestPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal("autounattend.xml", doc.RootElement.GetProperty("answerFile").GetString());
        foreach (var entry in doc.RootElement.GetProperty("files").EnumerateArray())
        {
            var rel = entry.GetProperty("relativePath").GetString()!;
            var expectedHash = entry.GetProperty("sha256").GetString()!;
            var actualHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(targetDir, rel))));
            Assert.Equal(expectedHash, actualHash);
        }
    }

    [Fact]
    public void ExportsGeneratedScriptBundleWithExternalPeCmdAndSingleWinPeCommand()
    {
        var targetDir = Path.Combine(_root, "script-usb");
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.GeneratedScript, Layout = UnattendPartitionLayout.Gpt },
        };

        UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
        {
            Plan = plan,
            TargetDirectory = targetDir,
        });

        Assert.True(File.Exists(Path.Combine(targetDir, "pe.cmd")));
        var doc = UnattendXmlBuilder.ParseXml(File.ReadAllText(Path.Combine(targetDir, "autounattend.xml")));
        var winPeCommands = Settings(doc, "windowsPE")!.Descendants(U + "RunSynchronousCommand").ToList();
        Assert.Single(winPeCommands);
        Assert.Contains(@"call %d:\pe.cmd", winPeCommands[0].Element(U + "Path")!.Value);
    }

    [Theory]
    [InlineData(@"..\escape.txt")]
    [InlineData(@"C:\Windows\win.ini")]
    public void RejectsPathTraversalInBundleAssets(string relativePath)
    {
        var src = Path.Combine(_root, "asset.bin");
        File.WriteAllBytes(src, [1]);

        Assert.Throws<UnattendException>(() => UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
        {
            Plan = new UnattendPlan(),
            TargetDirectory = Path.Combine(_root, "bad-usb"),
            ProfileJsonBytes = Encoding.UTF8.GetBytes("{}"),
            ProfileAssets = [new(src, relativePath)],
        }));
    }

    [Fact]
    public void WarnsWhenMsiIsNotProvidedWithProfile()
    {
        var result = UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
        {
            Plan = new UnattendPlan(),
            TargetDirectory = Path.Combine(_root, "no-msi"),
            ProfileJsonBytes = Encoding.UTF8.GetBytes("{}"),
        });

        Assert.Contains(result.Warnings, w => w.Code == "bundle.missingMsi");
        Assert.Contains(result.Warnings, w => w.Message.Contains(UnattendMediaBundleBuilder.AppFolder, StringComparison.Ordinal));
    }

    [Fact]
    public void BundleMsiFolderMatchesFirstLogonSearchRoot()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();
        Assert.Contains($"Join-Path $_.Root '{UnattendMediaBundleBuilder.AppFolder}'", snippet, StringComparison.Ordinal);
    }
}
