using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPePostApplyServiceTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private const long MiB = WinPePartitionPlanner.BytesPerMiB;
    private static readonly Guid TestMediaId = Guid.Parse("55555555-6666-7777-8888-999999999999");
    private static readonly Guid RecoveryPartId = Guid.Parse("10000004-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 26, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecutesBcdbootWinReUnattendDriversOemBootstrapAndStamp()
    {
        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        fs.AddBinaryFile(@"W:\Windows\System32\Recovery\winre.wim", 500 * MiB, new string('r', 64));
        fs.AddFile(@"M:\WinProvision\Unattend\autounattend.xml", "<unattend />");
        fs.CreateDirectory(@"M:\$WinPEDriver$");
        fs.CreateDirectory(@"M:\$OEM$");
        fs.CreateDirectory(@"M:\$OEM$\$$");
        fs.CreateDirectory(@"M:\$OEM$\D");
        fs.CreateDirectory(@"M:\$OEM$\$1");
        fs.CreateDirectory(@"M:\WinProvision\App");
        fs.CreateDirectory(@"M:\WinProvision\WinPE");

        var invocations = new List<ProcessRunOptions>();
        var runner = new FakeProcessRunner(options =>
        {
            invocations.Add(options);
            // robocopy retorna 1 (arquivos copiados com sucesso; < 8 é sucesso).
            if (options.FileName.EndsWith("robocopy.exe", StringComparison.OrdinalIgnoreCase))
                return new ProcessRunResult(1, "Copied", string.Empty, false);
            return new ProcessRunResult(0, "OK", string.Empty, false);
        });

        var osDisk = new WinPeDiskInfo(
            0, "NVMe", "SER-0", 256 * GiB, WinPeStorageBusType.Nvme, false, false, true, false, false,
            WinPeDiskPartitionStyle.Gpt, 4, ["S:\\", "W:\\", "R:\\"],
            Partitions: [new WinPeDiskPartitionEntry(4, RecoveryPartId, Guid.Empty, 250 * GiB, 1000 * MiB, "R:\\")]);
        var snapshot = new WinPeDiskProbeSnapshot(WinPeFirmwareType.Uefi, null, [osDisk], []);
        var diskPlan = new WinPeDiskSelectionPlan(osDisk, [osDisk], [], [], [], WinPePartitionLayout.Gpt, [WinPeDiskIdentity.FromDisk(osDisk)]);

        var config = new WinPeAutonomousConfig
        {
            MediaId = TestMediaId,
            Disk = new WinPeDiskConfig { Recovery = WinPeRecoveryMode.Partition },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.FromProvisioning },
            Oem = new WinPeOemConfig { Enabled = true, RelativePath = "$OEM$" },
            Bootstrap = new WinPeBootstrapConfig { IncludeWinProvision = true },
        };

        var service = new WinPePostApplyService(runner, fs, new FixedTimeProvider(FixedNow), @"X:\Windows\System32");
        var result = await service.ApplyAsync(new WinPePostApplyRequest(
            Config: config,
            DiskPlan: diskPlan,
            PostPartitionSnapshot: snapshot,
            MediaRoot: @"M:\",
            AnswerFilePath: @"M:\WinProvision\Unattend\autounattend.xml"));

        Assert.True(result.IsSuccess, result.Message);
        var value = result.Value!;
        Assert.True(value.BootConfigured);
        Assert.True(value.WinReConfigured);
        Assert.True(value.MediaStampWritten);

        // bcdboot UEFI foi chamado.
        Assert.Contains(invocations, i =>
            i.FileName.EndsWith("bcdboot.exe", StringComparison.OrdinalIgnoreCase)
            && i.Arguments.Contains("/f")
            && i.Arguments.Contains("UEFI"));

        // WinRE copiado para R: e registrado pelo reagentc do Windows aplicado; o original permanece.
        Assert.True(fs.FileExists(@"R:\Recovery\WindowsRE\winre.wim"));
        Assert.True(fs.FileExists(@"W:\Windows\System32\Recovery\winre.wim"));
        Assert.Contains(invocations, i =>
            i.FileName == @"W:\Windows\System32\reagentc.exe"
            && i.Arguments.Contains("/setreimage"));

        // $OEM$\D nunca vai para a letra D: do WinPE.
        Assert.DoesNotContain(invocations, i => i.Arguments.Contains(@"D:\"));
        Assert.Contains(value.Warnings, w => w.Contains("D:", StringComparison.Ordinal));

        // Arquivo de resposta copiado para os dois locais oficiais em Windows\Panther.
        Assert.True(fs.FileExists(@"W:\Windows\Panther\unattend.xml"));
        Assert.True(fs.FileExists(@"W:\Windows\Panther\Unattend\unattend.xml"));

        // Drivers offline injetados via DISM.
        Assert.Contains(invocations, i =>
            i.FileName.EndsWith("dism.exe", StringComparison.OrdinalIgnoreCase)
            && i.Arguments.Contains("/Add-Driver"));

        // $OEM$ e WinProvision\App copiados com robocopy; WinProvision\WinPE nunca vai para o Windows.
        var roboCalls = invocations.Where(i => i.FileName.EndsWith("robocopy.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(3, roboCalls.Count);

        // As ferramentas do Windows escrevem na página OEM; em UTF-8 os acentos das falhas saem trocados.
        Assert.All(invocations, i => Assert.True(i.OemOutput, i.FileName));
        Assert.Contains(roboCalls, r =>
            r.Arguments[0] == @"M:\WinProvision\App"
            && r.Arguments[1] == @"W:\WinProvision\App");
        Assert.DoesNotContain(roboCalls, r => r.Arguments[0].Contains(@"WinProvision\WinPE", StringComparison.OrdinalIgnoreCase));

        // Carimbo winprovision-media-stamp.json gravado e válido.
        var stampPath = @"W:\Windows\Panther\winprovision-media-stamp.json";
        Assert.Equal(stampPath, value.MediaStampPath);
        var parsedStamp = WinPeConfigSerializer.DeserializeMediaStamp(fs.ReadAllText(stampPath)!);
        Assert.True(parsedStamp.IsSuccess, parsedStamp.Message);
        Assert.Equal(TestMediaId, parsedStamp.Value!.MediaId);
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(options));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
