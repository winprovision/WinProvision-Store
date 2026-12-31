using WinProvision.Contracts.Settings;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;

namespace WinProvision.Core.Elevation;

/// <summary>The wired elevation pieces.</summary>
/// <param name="Elevation">Wraps commands with the elevator.</param>
/// <param name="ProcessRunner">Runner that providers must use so elevated commands get the piped-mode fallback.</param>
/// <param name="Cache">Consent cache, so the UI can drop it.</param>
public sealed record ElevationModule(IElevationService Elevation, IProcessRunner ProcessRunner, IElevationCache Cache)
{
    public static ElevationModule Create(
        IExecutionEnvironment environment,
        IToolLocator tools,
        ISettingsStore settings,
        Func<bool> isInteractive,
        IProcessRunner? processRunner = null,
        IStructuredLogger? logger = null)
    {
        var runner = new TokenSwitchFallbackProcessRunner(processRunner ?? new ProcessRunner());
        var cache = new ElevationCache(runner, logger: logger);
        var service = new WinProvisionElevationService(
            environment, tools, isInteractive, new SettingsElevationPolicyProvider(settings), cache);
        return new ElevationModule(service, runner, cache);
    }
}
