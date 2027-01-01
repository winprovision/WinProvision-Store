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
    public async Task GeneratedPagingCommandWorksInWindowsPowerShell51(UnattendPagingFileMode mode, string expectedValue)
    {
        var plan = new UnattendPlan
        {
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

        const string parentKeyPath = @"Software\WinProvisionTest";
        var subKey = $@"{parentKeyPath}\Paging_{Guid.NewGuid():N}";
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
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            await process.StandardInput.WriteLineAsync(testCommand);
            process.StandardInput.Close();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                Assert.Fail("powershell.exe 5.1 travou executando o comando de paginação.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            Assert.True(process.ExitCode == 0, $"ExitCode={process.ExitCode}; stdout={stdout}; stderr={stderr}");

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
            TryDeleteEmptyParentKey(parentKeyPath);
        }
    }

    private static void TryDeleteEmptyParentKey(string parentKeyPath)
    {
        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(parentKeyPath, writable: false);
            if (parent is not { SubKeyCount: 0, ValueCount: 0 })
                return;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or System.Security.SecurityException)
        {
            return;
        }

        try
        {
            // DeleteSubKey não-recursivo falha (sem apagar) se outro teste criar uma subchave em paralelo.
            Registry.CurrentUser.DeleteSubKey(parentKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Outra execução paralela voltou a usar a chave pai; preserve-a.
        }
    }

    [Fact]
    public void InvalidCustomPagingFailsValidationInSystemSection()
    {
        var plan = new UnattendPlan
        {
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
