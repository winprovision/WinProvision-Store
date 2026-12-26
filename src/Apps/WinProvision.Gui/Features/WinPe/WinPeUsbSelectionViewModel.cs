using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>
/// Gerencia a listagem somente leitura de pendrives USB candidatos, inspeção superficial de volumes,
/// seleção explícita (nunca pré-selecionada) e revalidação de identidade antes da confirmação de apagamento.
/// </summary>
public sealed partial class WinPeUsbSelectionViewModel : ObservableObject
{
    private readonly IWinPeUsbMediaCreator? _usbCreator;
    private readonly IWinPeVolumeInspector _volumeInspector;
    private readonly Action<Action> _dispatch;

    public WinPeUsbSelectionViewModel(
        IWinPeUsbMediaCreator? usbCreator,
        IWinPeVolumeInspector? volumeInspector = null,
        Action<Action>? dispatch = null)
    {
        _usbCreator = usbCreator;
        _volumeInspector = volumeInspector ?? RealWinPeVolumeInspector.Instance;
        _dispatch = dispatch ?? (action => action());

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsLoading && _usbCreator is not null);
        SelectCandidateCommand = new RelayCommand<WinPeUsbCandidateItem?>(SelectCandidate);
    }

    public event Action? SelectionChanged;

    public ObservableCollection<WinPeUsbCandidateItem> Candidates { get; } = [];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IRelayCommand<WinPeUsbCandidateItem?> SelectCandidateCommand { get; }

    public bool IsSupported => _usbCreator is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCandidate))]
    private WinPeUsbCandidateItem? _selectedCandidate;

    [ObservableProperty]
    private bool _allowLargeDisk;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _statusMessage = Localizer.T("Click Refresh to list connected USB drives.");

    public bool HasSelectedCandidate => SelectedCandidate is { IsEligible: true };

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    partial void OnIsLoadingChanged(bool value) => RefreshCommand.NotifyCanExecuteChanged();

    partial void OnSelectedCandidateChanged(WinPeUsbCandidateItem? oldValue, WinPeUsbCandidateItem? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;

        if (newValue is not null)
        {
            if (!newValue.IsEligible)
            {
                // Discos recusados nunca podem ser selecionados.
                SelectedCandidate = null;
                return;
            }

            newValue.IsSelected = true;
        }

        SelectionChanged?.Invoke();
    }

    partial void OnAllowLargeDiskChanged(bool value)
    {
        ClearSelection();
        SelectionChanged?.Invoke();
    }

    public void SelectCandidate(WinPeUsbCandidateItem? item)
    {
        if (item is null || !item.IsEligible)
            return;

        SelectedCandidate = ReferenceEquals(SelectedCandidate, item) ? null : item;
    }

    public void ClearSelection()
    {
        if (SelectedCandidate is not null)
            SelectedCandidate = null;
    }

    /// <summary>
    /// Lista discos físicos candidatos sem elevação e inspeciona volumes montados fora da UI thread.
    /// Nunca pré-seleciona nenhum disco.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_usbCreator is null)
        {
            ErrorMessage = Localizer.T("USB drive listing service is not available.");
            return;
        }

        if (IsLoading)
            return;

        IsLoading = true;
        ErrorMessage = string.Empty;
        StatusMessage = Localizer.T("Scanning USB drives...");
        ClearSelection();

        try
        {
            var listResult = await Task.Run(
                () => _usbCreator.ListCandidatesAsync(allowLargeDisk: AllowLargeDisk, mediaDirectory: null, cancellationToken: cancellationToken),
                cancellationToken);

            if (!listResult.IsSuccess || listResult.Value is null)
            {
                Candidates.Clear();
                ErrorMessage = listResult.Message ?? Localizer.T("Failed to list USB drives.");
                StatusMessage = string.Empty;
                return;
            }

            var items = await BuildCandidateItemsAsync(listResult.Value, cancellationToken);

            _dispatch(() =>
            {
                Candidates.Clear();
                foreach (var item in items)
                    Candidates.Add(item);

                // Regra de segurança: nunca pré-selecionar nenhum disco.
                ClearSelection();

                var eligibleCount = items.Count(i => i.IsEligible);
                StatusMessage = items.Count == 0
                    ? Localizer.T("No disks found.")
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        Localizer.T("{0} disk(s) found ({1} eligible). Select a USB drive explicitly."),
                        items.Count,
                        eligibleCount);
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("USB drive scan cancelled.");
        }
        catch (Exception ex)
        {
            ErrorMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Failed to list USB drives: {0}"), ex.Message);
            StatusMessage = string.Empty;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Atualiza a lista de discos antes de abrir o diálogo de confirmação; se o disco selecionado mudou
    /// ou deixou de ser elegível, cancela com erro claro. Caso contrário, abre o diálogo exigindo confirmação explícita.
    /// </summary>
    public async Task<OperationResult<WinPeUsbTarget>> RevalidateAndConfirmAsync(
        Func<WinPeUsbCandidateItem, Task<bool>> confirmEraseDialog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmEraseDialog);

        if (_usbCreator is null)
        {
            return OperationResults.Fail<WinPeUsbTarget>(
                OperationErrorCode.ProviderUnavailable,
                Localizer.T("USB drive listing service is not available."));
        }

        var previouslySelected = SelectedCandidate;
        if (previouslySelected is null || !previouslySelected.IsEligible)
        {
            return OperationResults.Fail<WinPeUsbTarget>(
                OperationErrorCode.InvalidArgument,
                Localizer.T("Select an eligible USB drive before generating."));
        }

        var freshResult = await Task.Run(
            () => _usbCreator.ListCandidatesAsync(allowLargeDisk: AllowLargeDisk, mediaDirectory: null, cancellationToken: cancellationToken),
            cancellationToken);

        if (!freshResult.IsSuccess || freshResult.Value is null)
        {
            return OperationResults.Fail<WinPeUsbTarget>(
                freshResult.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : freshResult.ErrorCode,
                freshResult.Message ?? Localizer.T("Failed to refresh USB drives before confirmation."));
        }

        var freshItems = await BuildCandidateItemsAsync(freshResult.Value, cancellationToken);
        var matched = freshItems.FirstOrDefault(item => item.DiskNumber == previouslySelected.DiskNumber);

        _dispatch(() =>
        {
            Candidates.Clear();
            foreach (var item in freshItems)
                Candidates.Add(item);
        });

        if (matched is null || !matched.IsEligible || !previouslySelected.MatchesIdentity(matched.Candidate))
        {
            _dispatch(ClearSelection);
            return OperationResults.Fail<WinPeUsbTarget>(
                OperationErrorCode.InvalidArgument,
                Localizer.T("The selected USB drive changed or is no longer eligible. Operation cancelled; please review the updated disk list."));
        }

        _dispatch(() => SelectedCandidate = matched);

        var confirmed = await confirmEraseDialog(matched);
        if (!confirmed)
        {
            return OperationResults.Cancelled<WinPeUsbTarget>(
                Localizer.T("USB drive creation cancelled by user."));
        }

        return OperationResults.Ok(new WinPeUsbTarget
        {
            DiskNumber = matched.Candidate.DiskNumber,
            ExpectedModel = matched.Candidate.Model,
            ExpectedSerial = matched.Candidate.SerialNumber,
            ExpectedSizeBytes = matched.Candidate.SizeBytes,
            ConfirmErase = true,
            AllowLargeDisk = AllowLargeDisk,
        });
    }

    private async Task<List<WinPeUsbCandidateItem>> BuildCandidateItemsAsync(
        IReadOnlyList<WinPeUsbDiskCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var items = new List<WinPeUsbCandidateItem>(candidates.Count);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var volumes = new List<WinPeVolumeSummary>(candidate.VolumeRoots.Count);
            foreach (var root in candidate.VolumeRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                volumes.Add(await _volumeInspector.InspectAsync(root, cancellationToken));
            }

            items.Add(new WinPeUsbCandidateItem(candidate, volumes, SelectCandidate));
        }

        return items;
    }
}
