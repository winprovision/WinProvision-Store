using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Agent;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class DismWinPeImageApplierTests
{
    private const string MultiIndexSummary = """
        Details for image : E:\sources\install.esd

        Index : 1
        Name : Windows 11 Home
        Description : Windows 11 Home

        Index : 6
        Name : Windows 11 Pro
        Description : Windows 11 Pro
        """;

    [Fact]
    public async Task ResolvesIndexByEditionIdAndAppliesWithSwmAndCompactOs()
    {
        var invocations = new List<ProcessRunOptions>();
        var runner = new FakeProcessRunner(options =>
        {
            invocations.Add(options);
            if (options.Arguments.Contains("/Get-WimInfo"))
            {
                if (options.Arguments.Contains("/Index:1"))
                    return new ProcessRunResult(0, "Index : 1\nName : Windows 11 Home\nEdition : Core", string.Empty, false);
                if (options.Arguments.Contains("/Index:6"))
                    return new ProcessRunResult(0, "Index : 6\nName : Windows 11 Pro\nEdition : Professional", string.Empty, false);
                return new ProcessRunResult(0, MultiIndexSummary, string.Empty, false);
            }

            options.OnStandardOutput?.Invoke("[=========== 50.0%           ]");
            options.OnStandardOutput?.Invoke("[===========100.0%===========]");
            return new ProcessRunResult(0, "The operation completed successfully.", string.Empty, false);
        });

        var applier = new DismWinPeImageApplier(runner, @"X:\dism.exe");
        var request = new WinPeImageApplyRequest(
            ImagePath: @"E:\sources\install.swm",
            ApplyDirectory: @"W:\",
            EditionId: "Professional",
            EditionIndex: null,
            CompactOs: true,
            ScratchDirectory: @"W:\Windows\Temp",
            SplitPartPaths: [@"E:\sources\install.swm", @"E:\sources\install2.swm"]);

        var progress = new List<OperationProgress>();
        var result = await applier.ApplyAsync(request, new SyncProgress(progress.Add));

        Assert.True(result.IsSuccess, result.Message);
        var applyCall = invocations.Single(i => i.Arguments.Contains("/Apply-Image"));
        Assert.Contains(@"/ImageFile:E:\sources\install.swm", applyCall.Arguments);
        Assert.Contains(@"/SWMFile:E:\sources\install*.swm", applyCall.Arguments);
        Assert.Contains("/Index:6", applyCall.Arguments);
        Assert.Contains(@"/ApplyDir:W:\", applyCall.Arguments);
        Assert.Contains("/Compact", applyCall.Arguments);
        Assert.DoesNotContain("/CheckIntegrity", applyCall.Arguments);
        Assert.Contains(@"/ScratchDir:W:\Windows\Temp", applyCall.Arguments);
        Assert.Contains(progress, p => p.Stage == "dism.apply" && p.Percentage == 50.0);
    }

    [Fact]
    public async Task FailsWhenEditionIdIsMissingOrAmbiguous()
    {
        var runner = new FakeProcessRunner(options =>
        {
            if (options.Arguments.Contains("/Index:1"))
                return new ProcessRunResult(0, "Index : 1\nEdition : Professional", string.Empty, false);
            if (options.Arguments.Contains("/Index:6"))
                return new ProcessRunResult(0, "Index : 6\nEdition : Professional", string.Empty, false);
            return new ProcessRunResult(0, MultiIndexSummary, string.Empty, false);
        });

        var applier = new DismWinPeImageApplier(runner, @"X:\dism.exe");

        var ambiguous = await applier.ApplyAsync(new WinPeImageApplyRequest(
            @"E:\sources\install.esd", @"W:\", "Professional", null, false, @"W:\Windows\Temp", []));
        Assert.False(ambiguous.IsSuccess);
        Assert.Contains("Mais de um índice", ambiguous.Message, StringComparison.OrdinalIgnoreCase);

        var notFound = await applier.ApplyAsync(new WinPeImageApplyRequest(
            @"E:\sources\install.esd", @"W:\", "Enterprise", null, false, @"W:\Windows\Temp", []));
        Assert.False(notFound.IsSuccess);
        Assert.Equal(OperationErrorCode.PackageNotFound, notFound.ErrorCode);
    }

    [Fact]
    public void ToolOutputSummaryDropsProgressBarsAndBanner()
    {
        var output = "Deployment Image Servicing and Management tool\r\nVersion: 10.0.26100.1\r\n\r\nApplying image\r\n"
            + "[==   4.0%   ]\r\n[===  6.0%   ]\r\n\r\nError: 433\r\n\r\nA device which does not exist was specified.\r\n\r\n"
            + "The DISM log file can be found at X:\\windows\\Logs\\DISM\\dism.log\r\n";

        var summary = WinPeToolOutput.Summarize(new ProcessRunResult(433, output, string.Empty, false));

        Assert.Equal("Error: 433 A device which does not exist was specified.", summary);
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(options));
        }
    }

    private sealed class SyncProgress(Action<OperationProgress> cb) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => cb(value);
    }
}
