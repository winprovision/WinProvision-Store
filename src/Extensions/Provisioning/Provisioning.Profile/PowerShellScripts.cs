using System.Text;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Providers.Provisioning.Profile;

internal static partial class PowerShellText
{
    // O PowerShell também trata as aspas curvas como aspas simples: todas são dobradas.
    public static string Quote(string value) => "'" + SingleQuotes().Replace(value, "$0$0") + "'";

    /// <summary>Expressão que reconstrói o texto sem que ele vire código no script.</summary>
    public static string Decode(string value) =>
        $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";

    [GeneratedRegex("['\u2018\u2019\u201A\u201B]")]
    private static partial Regex SingleQuotes();
}

/// <summary>
/// Roda trechos num único Windows PowerShell; a falha de um não impede os outros. O trecho avisa com
/// <c>$wpCode = 3</c> e pede reinicialização com <c>$wpCode = 3010</c>.
/// </summary>
internal static class PowerShellScripts
{
    public const int WarningCode = 3;
    public const int RebootCode = 3010;

    private const string Preamble =
        "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $wpCode=0; $wpErrors=@()\n"
        + "function Assert-Exit { if ($LASTEXITCODE -ne 0) { throw \"o comando terminou com o código $LASTEXITCODE.\" } }\n";

    // A remoção de recursos pelo DISM pode demorar vários minutos.
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    public static string Build(IEnumerable<string> fragments) =>
        Preamble
        + string.Concat(fragments.Select(fragment => $"try {{\n{fragment}\n}} catch {{ $wpErrors += $_.Exception.Message }}\n"))
        + "if ($wpErrors) { [Console]::Out.WriteLine(($wpErrors -join ' | ')); exit 1 }\nexit $wpCode";

    /// <summary>Com <paramref name="elevation"/>, roda como administrador; sem, na sessão do usuário.</summary>
    public static async Task<OperationResult> RunAsync(
        IProcessRunner processes, IElevationService? elevation, IEnumerable<string> fragments, CancellationToken cancellationToken)
    {
        var fileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        IReadOnlyList<string> arguments =
        [
            "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(Build(fragments))),
        ];
        if (elevation is not null)
        {
            var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
            if (prepared.Value is not { } command)
                return OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "é preciso executar como administrador.");
            (fileName, arguments) = (command.FileName, command.Arguments);
        }

        var run = await processes.RunAsync(new(fileName, arguments, Timeout: Timeout, CloseStandardInput: true, OemOutput: true),
            cancellationToken).ConfigureAwait(false);
        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "tempo esgotado.", run.ExitCode);

        if (run.ExitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(fileName))
            return OperationResult.Fail(OperationErrorCode.ElevationRequired, "a permissão de administrador não foi concedida.", run.ExitCode);

        return run.ExitCode switch
        {
            0 => OperationResult.Ok(),
            WarningCode => new(OperationStatus.PartialSuccess, NativeExitCode: WarningCode),
            RebootCode => new(OperationStatus.NeedsReboot),
            _ => OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                run.StandardOutput.Trim() is { Length: > 0 } output ? output : $"o PowerShell terminou com o código {run.ExitCode}.",
                run.ExitCode),
        };
    }
}
