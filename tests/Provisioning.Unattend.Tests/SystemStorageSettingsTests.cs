using System.Diagnostics;
using Microsoft.Win32;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class SystemStorageSettingsTests
{
    [Fact]
    public void Disable8Dot3AndCustomPagingRunInSpecializeEvenInNativeMode()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Native },
            System = new()
            {
                Disable8Dot3Names = true,
                PagingFile = UnattendPagingFileMode.Custom,
                PagingInitialMb = 2048,
                PagingMaximumMb = 8192,
            },
        };

        var doc = UnattendXmlBuilder.BuildDocument(plan);
        var script = Files(doc)["Specialize.ps1"];

        Assert.Contains("fsutil.exe 8dot3name set C: 1;", script, StringComparison.Ordinal);
        Assert.Contains("NtfsDisable8dot3NameCreation", script, StringComparison.Ordinal);
        Assert.Contains("fsutil.exe 8dot3name strip /s /f C:\\;", script, StringComparison.Ordinal);
        Assert.Contains("PagingFiles", script, StringComparison.Ordinal);
        Assert.Contains("\"C:\\pagefile.sys 2048 8192\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void DisabledPagingWritesEmptyPagingFilesInSpecialize()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Interactive },
            System = new() { PagingFile = UnattendPagingFileMode.None },
        };

        var doc = UnattendXmlBuilder.BuildDocument(plan);
        var script = Files(doc)["Specialize.ps1"];

        Assert.Contains("PagingFiles", script, StringComparison.Ordinal);
        Assert.DoesNotContain("/d \"\"", script, StringComparison.Ordinal);
        Assert.Contains("/t REG_MULTI_SZ /f;", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UnattendPagingFileMode.None, "")]
    [InlineData(UnattendPagingFileMode.Custom, @"C:\pagefile.sys 2048 8192")]
    public void GeneratedPagingCommandWorksInWindowsPowerShell51(UnattendPagingFileMode mode, string expectedValue)
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Interactive },
            System = new()
            {
                PagingFile = mode,
                PagingInitialMb = 2048,
                PagingMaximumMb = 8192,
            },
        };

        var doc = UnattendXmlBuilder.BuildDocument(plan);
        var script = Files(doc)["Specialize.ps1"];
        var commandLine = script
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Single(l => l.Contains("reg.exe add", StringComparison.Ordinal) && l.Contains("PagingFiles", StringComparison.Ordinal));

        var subKey = $@"Software\WinProvisionTest\Paging_{Guid.NewGuid():N}";
        var testCommand = commandLine.Replace(
            @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management",
            $@"HKCU\{subKey}",
            StringComparison.Ordinal);

        try
        {
            // Pré-popula com um valor existente para garantir que /f não pergunte e realmente substitua.
            using (var created = Registry.CurrentUser.CreateSubKey(subKey))
                created.SetValue("PagingFiles", new[] { @"?:\\pagefile.sys" }, RegistryValueKind.MultiString);

            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -Command -",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi)!;
            process.StandardInput.WriteLine(testCommand);
            process.StandardInput.Close();

            Assert.True(process.WaitForExit(15_000), "powershell.exe 5.1 travou executando o comando de paginação.");
            Assert.Equal(0, process.ExitCode);

            using var key = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.NotNull(key);
            var actual = Assert.IsType<string[]>(key.GetValue("PagingFiles"));
            if (mode == UnattendPagingFileMode.None)
                Assert.True(actual.Length == 0 || (actual.Length == 1 && actual[0].Length == 0), $"Valor inesperado: [{string.Join(", ", actual)}]");
            else
                Assert.Equal([expectedValue], actual);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void InvalidCustomPagingFailsValidationInSystemSection()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Native },
            System = new()
            {
                PagingFile = UnattendPagingFileMode.Custom,
                PagingInitialMb = 4096,
                PagingMaximumMb = 1024,
            },
        };

        var result = UnattendValidator.Validate(plan);
        Assert.Contains(result.Errors, e => e.Code == "system.paging");
    }
}
