using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;

namespace WinProvision.Core.Process;

/// <summary>
/// Default AOT-compatible process runner with streaming output, timeout, and cancellation support.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>Teto por fluxo (docs/desenvolvimento/desempenho-e-recursos.md): o streaming entrega tudo; o resultado guarda só o final da saída.</summary>
    internal const int MaxBufferedChars = 4 * 1024 * 1024;

    /// <summary>Espera pelo fim e pela saída de um processo já encerrado por tempo esgotado.</summary>
    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(5);

    public async Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.FileName);
        cancellationToken.ThrowIfCancellationRequested();

        var outputEncoding = options.OemOutput ? OemEncoding.Current : Encoding.UTF8;
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = options.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = options.CloseStandardInput || options.StandardInput is not null,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding
        };

        if (options.StandardInput is not null)
            process.StartInfo.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
            process.StartInfo.WorkingDirectory = options.WorkingDirectory;

        foreach (var arg in options.Arguments)
            process.StartInfo.ArgumentList.Add(arg);

        if (options.EnvironmentVariables is not null)
        {
            foreach (var (key, value) in options.EnvironmentVariables)
                process.StartInfo.Environment[key] = value;
        }

        var stdout = new BoundedTextBuffer(MaxBufferedChars);
        var stderr = new BoundedTextBuffer(MaxBufferedChars);
        var stdoutClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { stdoutClosed.TrySetResult(); return; }
            stdout.AppendLine(e.Data);
            options.OnStandardOutput?.Invoke(e.Data);
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) { stderrClosed.TrySetResult(); return; }
            stderr.AppendLine(e.Data);
            options.OnStandardError?.Invoke(e.Data);
        };

        if (!process.Start())
            throw new InvalidOperationException($"Failed to start process '{options.FileName}'.");

        if (options.StandardInput is not null)
        {
            try
            {
                await process.StandardInput.WriteAsync(options.StandardInput).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // O processo filho encerrou antes de ler todo o stdin; o código de saída e stderr informarão o motivo.
            }
        }
        else if (options.CloseStandardInput)
        {
            process.StandardInput.Close();
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = options.Timeout is { } timeout
            ? new CancellationTokenSource(timeout)
            : new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            TryKillTree(process);
        }
        catch (OperationCanceledException)
        {
            var killed = TryKillTree(process);
            var elevated = ElevatorCommandLine.IsElevator(options.FileName) && options.Arguments is not ["cache", ..];
            if (!killed || elevated)
                throw new ProcessStillRunningException(elevated ? options.Arguments[0] : options.FileName, cancellationToken);
            throw;
        }

        var closed = Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), stdoutClosed.Task, stderrClosed.Task);
        if (timedOut)
            // Um processo que não pôde ser encerrado mantém a saída aberta: sem limite, a espera não terminaria.
            await Task.WhenAny(closed, Task.Delay(KillGrace, CancellationToken.None)).ConfigureAwait(false);
        else
            await closed.ConfigureAwait(false);

        return new ProcessRunResult(
            process.HasExited ? process.ExitCode : -1,
            stdout.ToString(),
            stderr.ToString(),
            timedOut);
    }

    /// <summary>Falso quando o Windows recusou encerrar o processo ou algum filho dele.</summary>
    private static bool TryKillTree(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Terminou entre a verificação e o encerramento.
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException)
        {
            AppLog.Warn($"Não foi possível encerrar '{process.StartInfo.FileName}': {ex.Message}");
            return false;
        }
    }
}
