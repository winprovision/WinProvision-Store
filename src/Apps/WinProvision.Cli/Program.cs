using System.Text;
using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using WinProvision.Extensions.WinPe.Build;
using WinProvision.Providers.WinGet.ComInstaller;

try
{
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
catch (IOException)
{
    // Console sem suporte a troca de codificação (ex.: redirecionado em alguns hosts). Segue com a padrão.
}

if (args.Length > 0 && args[0] == ElevatedComProtocol.Command)
    return await CliComposition.RunWinGetComWorkerAsync(AppContext.BaseDirectory, args[1..], Console.Out);

if (args.Length >= 2
    && args[0] == WinPeElevatedMediaClient.WinPeCommand
    && args[1] == WinPeElevatedMediaClient.GenerateSubcommand)
{
    using var workerCancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        workerCancellation.Cancel();
    };
    return await CliComposition.RunWinPeGenerateWorkerAsync(
        AppContext.BaseDirectory, args[2..], Console.Out, workerCancellation.Token);
}

using var cancellation = new CancellationTokenSource();
var interrupts = new CancelKeyHandler(cancellation, Console.Error, Environment.Exit, CliProgressRenderer.RestoreActiveCursor);
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    interrupts.Press();
};

var executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "winprovision.exe");
var services = CliComposition.Create(AppContext.BaseDirectory, executable);

try
{
    var runner = new CliRunner(services, Console.Out, Console.Error, TerminalCapabilities.Detect());
    return await runner.RunAsync(args, cancellation.Token);
}
finally
{
    services.Packages.Dispose();
}
