using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Orchestration;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Runtime.CliRunner;

namespace WinProvision.Cli.Commands;

/// <summary>O que os handlers compartilham: serviços, saída, consulta a provedores e montagem do envelope.</summary>
internal sealed class CliContext(
    CliServices services,
    TextWriter stdout,
    TextWriter stderr,
    TerminalCapabilities capabilities)
{
    private Action? stopActiveProgress;

    public CliContext(CliServices services, TextWriter stdout, TextWriter stderr)
        : this(services, stdout, stderr, TerminalCapabilities.Plain)
    {
    }

    public CliServices Services { get; } = services;

    public TextWriter Stdout { get; } = stdout;

    public TextWriter Stderr { get; } = stderr;

    public TerminalCapabilities Capabilities { get; } = capabilities;

    public CliWriter Writer { get; } = new(stdout, stderr, capabilities);

    public async Task<AggregatedResult<T>> QueryAsync<T>(
        string? source,
        Func<MultiProviderOrchestrator, Task<AggregatedResult<T>>> fanOut,
        Func<IPackageProvider, CancellationToken, Task<OperationResult<IReadOnlyList<T>>>> single,
        CancellationToken ct)
    {
        var providerId = ProviderIdFor(source);
        if (providerId is null)
            return await fanOut(Services.Packages);

        var resolved = Services.Registry.Resolve(providerId);
        if (!resolved.IsSuccess || resolved.Value is null)
            return new AggregatedResult<T>(Array.Empty<T>(), new List<ProviderFailure> { new(providerId, resolved) });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MultiProviderOrchestrator.DefaultProviderTimeout);
        try
        {
            var result = await single(resolved.Value, timeout.Token);
            var failures = result.IsSuccess ? new List<ProviderFailure>() : new List<ProviderFailure> { new(providerId, result) };
            IReadOnlyList<T> values = result.Value ?? Array.Empty<T>();
            return new AggregatedResult<T>(values, failures);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var timedOut = OperationResult.Fail(OperationErrorCode.Timeout,
                $"'{providerId}' excedeu o limite de {MultiProviderOrchestrator.DefaultProviderTimeout.TotalSeconds:0} s.");
            return new AggregatedResult<T>(Array.Empty<T>(), new List<ProviderFailure> { new(providerId, timedOut) });
        }
    }

    public int EmitOperation(CliArguments cli, string command, string subject, OperationResult result)
    {
        var code = ExitCodes.From(result);
        if (result.IsSuccess)
        {
            var jsonMessage = CliMessages.JsonOperationMessage(command, subject, result);
            if (cli.Has("json"))
                return Emit(cli, command, code, StatusName(result.Status), jsonMessage);

            var humanMessage = CliMessages.HumanOperationMessage(command, subject, result);
            return Emit(cli, command, code, StatusName(result.Status), humanMessage);
        }

        return Emit(cli, command, code, StatusName(result.Status), null, null, [FailureOf(subject, result)]);
    }

    public int Emit(
        CliArguments cli,
        string command,
        int exitCode,
        string status,
        string? message,
        List<CliItem>? items = null,
        List<CliFailure>? failures = null)
    {
        StopProgress();
        var envelope = new CliEnvelope(command, exitCode, status, message,
            items ?? new List<CliItem>(), failures ?? new List<CliFailure>());
        if (cli.Has("json"))
            Stdout.WriteLine(JsonSerializer.Serialize(envelope, CliJsonContext.Default.CliEnvelope));
        else
            CliConsoleRenderer.Write(Writer, envelope);

        return exitCode;
    }

    public CliProgressRenderer? ProgressFor(CliArguments cli, string? label = null)
    {
        if (cli.Has("json"))
            return null;

        StopProgress();
        var renderer = new CliProgressRenderer(Writer, label);
        stopActiveProgress = renderer.Dispose;
        return renderer;
    }

    public CliProgressRenderer? StartActivity(CliArguments cli, string message)
    {
        var progress = ProgressFor(cli);
        progress?.Report(new OperationProgress(CliProgressRenderer.StatusStage, Message: message));
        return progress;
    }

    public async Task<T> RunActivityAsync<T>(CliArguments cli, string message, Func<Task<T>> action)
    {
        using var _ = StartActivity(cli, message);
        return await action();
    }

    public void StopProgress() => Interlocked.Exchange(ref stopActiveProgress, null)?.Invoke();

    public static CliItem PackageItem(PackageIdentity identity, string name, string version, string? available) =>
        new("package", identity.ProviderId, identity.PackageId, name, version, available, null, null);

    public static CliItem OperationItem(string id, string providerId, string? name, OperationResult result, string? statusOverride = null) =>
        new("operation", providerId, id, name, null, null, statusOverride ?? StatusName(result.Status), result.Message);

    public static List<CliFailure> FailuresOf<T>(AggregatedResult<T> result) =>
        result.Failures.Select(failure => FailureOf(failure.ProviderId, failure.Result)).ToList();

    public static CliFailure FailureOf(string provider, OperationResult result) =>
        new(provider, result.ErrorCode.ToString(), result.Message ?? "Falha na operação.");

    public static string StatusFor(int exitCode) => exitCode switch
    {
        ExitCodes.Success => "success",
        ExitCodes.RebootRequired => "needs_reboot",
        ExitCodes.Partial => "partial",
        ExitCodes.AccessDenied => "requires_elevation",
        ExitCodes.Cancelled => "cancelled",
        _ => "failed",
    };

    public static string StatusName(OperationStatus status) => status switch
    {
        OperationStatus.Success => "success",
        OperationStatus.PartialSuccess => "partial",
        OperationStatus.NeedsReboot => "needs_reboot",
        OperationStatus.RequiresElevation => "requires_elevation",
        OperationStatus.Cancelled => "cancelled",
        OperationStatus.Failed => "failed",
        _ => "unknown",
    };
}
