using System.ComponentModel;
using System.Globalization;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>O que cada seção fechada mostra à direita, tirado das próprias escolhas.</summary>
public sealed partial class WinPeAutonomousConfigViewModel
{
    private static readonly string[] SummaryNames =
    [
        nameof(ImageSummary), nameof(DiskSummary), nameof(NetworkSummary), nameof(AnswerSummary),
        nameof(OemDriversMsuSummary), nameof(FfuSummary), nameof(SafetySummary), nameof(WinPeSummary), nameof(OutputSummary),
    ];

    public string ImageSummary => Join(
        IsLocalImage ? FileName(LocalImageSourcePath) ?? Localizer.T("No file chosen")
            : IsInteractiveMode && IsDownloadImage ? Localizer.T("Chosen in WinPE") : DownloadRelease.Label,
        IsInteractiveMode ? null : IsLocalImage ? LocalEditionId : DownloadEditionId,
        IsIncludeOfficialImage ? Localizer.T("on media") : null,
        LocaleLanguage);

    public string DiskSummary => Join(
        IsInteractiveMode ? null : WipeScope.Label,
        PartitionLayout.Label,
        CompactOs ? "CompactOS" : null);

    public string NetworkSummary => Join(
        ProxyEnabled ? Localizer.T("With proxy") : Localizer.T("No proxy"),
        NtpEnabled ? "NTP" : Localizer.T("No NTP"));

    public string AnswerSummary => Join(
        AnswerFileMode.Label,
        OemEnabled && Has(OemSourceDirectory) ? "$OEM$" : null,
        Has(DriversSourceDirectory) ? Localizer.T("Drivers") : null,
        Has(PackagesSourceDirectory) ? "MSU" : null,
        Has(BootstrapSourceDirectory) ? Localizer.T("App folder") : null);

    public string OemDriversMsuSummary => Join(
        OemEnabled && Has(OemSourceDirectory) ? "$OEM$" : null,
        Has(DriversSourceDirectory) ? Localizer.T("Drivers") : null,
        Has(PackagesSourceDirectory) ? "MSU" : null) is { Length: > 0 } text
        ? text
        : Localizer.T("Not configured");

    public string FfuSummary => FfuEnabled ? FfuDestinationMode.Label : Localizer.T("No backup");

    public string SafetySummary => Join(
        IsInteractiveMode ? null : Format("Countdown {0} s", SafetyCountdownSeconds ?? 30),
        IsInteractiveMode ? null : PostInstallAction.Label,
        BlockOnBattery ? Localizer.T("Blocks on battery") : WarnOnBattery ? Localizer.T("Warns on battery") : null,
        HighPerformancePowerPlan ? Localizer.T("High performance") : null,
        LogToMedia ? Localizer.T("Logs") : null,
        PauseBeforeReboot || (PauseBeforeWipe && !IsInteractiveMode) ? Localizer.T("With pauses") : null);

    public string WinPeSummary => Join(
        ProfilePreset.Label,
        Format("{0} components", OptionalComponents.Count(item => item.IsSelected)),
        ScratchSpace.Label);

    public string OutputSummary => Join(
        OutputTarget.Label,
        IsIsoOutput ? FileName(IsoOutputPath) : null,
        IsFolderOutput ? FileName(FolderOutputPath) : null);

    private void RaiseSummaries()
    {
        foreach (var name in SummaryNames)
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
    }

    private static bool Has(string text) => !string.IsNullOrWhiteSpace(text);

    private static string? FileName(string path) =>
        Has(path) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path.Trim())) : null;

    private static string Format(string key, object? value) =>
        string.Format(CultureInfo.CurrentCulture, Localizer.T(key), value);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
}
