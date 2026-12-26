using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Representação de um disco físico avaliado como candidato USB na página WinPE.</summary>
public sealed partial class WinPeUsbCandidateItem : ObservableObject
{
    public WinPeUsbCandidateItem(
        WinPeUsbDiskCandidate candidate,
        IReadOnlyList<WinPeVolumeSummary> volumes,
        Action<WinPeUsbCandidateItem>? onSelect = null)
    {
        Candidate = candidate ?? throw new ArgumentNullException(nameof(candidate));
        Volumes = volumes ?? [];
        SelectCommand = new RelayCommand(() => onSelect?.Invoke(this), () => candidate.IsEligible);

        Title = string.Format(
            CultureInfo.InvariantCulture,
            Localizer.T("Disk {0} — {1} ({2})"),
            candidate.DiskNumber,
            string.IsNullOrWhiteSpace(candidate.Model) ? Localizer.T("Unknown model") : candidate.Model.Trim(),
            WinPeSizeFormatter.FormatBytes(candidate.SizeBytes));

        ModelText = string.IsNullOrWhiteSpace(candidate.Model) ? Localizer.T("Not available") : candidate.Model.Trim();
        SerialText = string.IsNullOrWhiteSpace(candidate.SerialNumber) ? Localizer.T("Not available") : candidate.SerialNumber.Trim();
        SizeText = WinPeSizeFormatter.FormatBytes(candidate.SizeBytes);
        BusText = candidate.BusType.ToString();
        VolumeRootsText = candidate.VolumeRoots.Count == 0
            ? Localizer.T("No mounted volumes")
            : string.Join(", ", candidate.VolumeRoots);

        VolumeDetails = Volumes.Count == 0
            ? [Localizer.T("No mounted volumes")]
            : Volumes.Select(v => v.SummaryLine).ToList();

        StatusText = candidate.IsEligible ? Localizer.T("Eligible") : Localizer.T("Refused");
        StatusTone = candidate.IsEligible ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Error;
        RejectionReason = candidate.RejectionReason ?? string.Empty;
    }

    public WinPeUsbDiskCandidate Candidate { get; }

    public IReadOnlyList<WinPeVolumeSummary> Volumes { get; }

    public int DiskNumber => Candidate.DiskNumber;

    public string Title { get; }

    public string ModelText { get; }

    public string SerialText { get; }

    public string SizeText { get; }

    public string BusText { get; }

    public string VolumeRootsText { get; }

    public IReadOnlyList<string> VolumeDetails { get; }

    public bool IsEligible => Candidate.IsEligible;

    public bool IsRefused => !Candidate.IsEligible;

    public string StatusText { get; }

    public StatusBadgeSeverity StatusTone { get; }

    public string RejectionReason { get; }

    public bool HasRejectionReason => !string.IsNullOrWhiteSpace(RejectionReason);

    public IRelayCommand SelectCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectButtonText))]
    private bool _isSelected;

    public string SelectButtonText => IsSelected
        ? Localizer.T("Selected")
        : Localizer.T("Select");

    /// <summary>Confere se a identidade física e elegibilidade do disco permanecem idênticas a outro snapshot.</summary>
    public bool MatchesIdentity(WinPeUsbDiskCandidate other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Candidate.DiskNumber == other.DiskNumber
            && Candidate.SizeBytes == other.SizeBytes
            && Candidate.IsEligible == other.IsEligible
            && string.Equals(Normalize(Candidate.Model), Normalize(other.Model), StringComparison.Ordinal)
            && string.Equals(Normalize(Candidate.SerialNumber), Normalize(other.SerialNumber), StringComparison.Ordinal);
    }

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
