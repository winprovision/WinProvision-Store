using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.WinPe;

namespace WinProvision.PeUi;

// Modelos de tela do WinPE. As Views só ligam nestas propriedades; a lógica fica em PeUiController.

public sealed partial class ShellViewModel : ObservableObject
{
    [ObservableProperty] private string _modeLabel = "Modo autônomo";
    [ObservableProperty] private string _networkLabel = "Rede";
    [ObservableProperty] private string? _driversLabel;
    [ObservableProperty] private string _firmwareLabel = "UEFI";
    [ObservableProperty] private string _powerLabel = "AC";
    [ObservableProperty] private string _clock = "";

    /// <summary>Barra lateral de etapas (só no modo interativo).</summary>
    [ObservableProperty] private bool _showSidebar;
    public ObservableCollection<WizardStep> Steps { get; } = [];

    /// <summary>Página atual: um dos modelos *PageViewModel abaixo.</summary>
    [ObservableProperty] private object? _page;

    // Rodapé. O botão "Prompt de comando" fica sempre à esquerda.
    [ObservableProperty] private ICommand? _openPromptCommand;
    [ObservableProperty] private string? _secondaryText;
    [ObservableProperty] private ICommand? _secondaryCommand;
    [ObservableProperty] private string? _primaryText;
    [ObservableProperty] private ICommand? _primaryCommand;
    [ObservableProperty] private bool _primaryIsDanger;
    /// <summary>"Voltar", quando há uma pergunta anterior.</summary>
    [ObservableProperty] private string? _backText;
    [ObservableProperty] private ICommand? _backCommand;
    /// <summary>A contagem regressiva esconde o rodapé inteiro.</summary>
    [ObservableProperty] private bool _showFooter = true;
}

public sealed partial class WizardStep : ObservableObject
{
    public required int Number { get; init; }
    public required string Title { get; init; }
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isDone;
}

/// <summary>Espera sem ação do usuário ("Verificando rede...").</summary>
public sealed partial class WaitPageViewModel : ObservableObject
{
    [ObservableProperty] private string _message = "Preparando...";
}

public sealed record ReleaseOption(WindowsReleaseInfo Value, string Label);

/// <summary>Etapa 1 "Sistema": origem da imagem, versão/idioma (download) e edição.</summary>
public sealed partial class SystemPageViewModel : ObservableObject
{
    public required IReadOnlyList<ReleaseOption> Releases { get; init; }
    public required bool HasLocalImage { get; init; }
    public string? LocalImageName { get; init; }
    public required string LocalImageSubtitle { get; init; }
    public required bool HasLocalEditionList { get; init; }
    public string? LocalDefaultEditionText { get; init; }
    public bool RestrictToMediaImage { get; init; }
    public string? MediaLanguageText { get; init; }
    public bool IsSingleFixedLocalChoice { get; init; }
    public bool ShowSourceSelector => !RestrictToMediaImage;
    public bool HasMediaLanguageText => !string.IsNullOrWhiteSpace(MediaLanguageText);
    public bool ShowLocalEditionSelector => HasLocalEditionList && !IsSingleFixedLocalChoice;
    public bool ShowLocalFixedEdition => !HasLocalEditionList || IsSingleFixedLocalChoice;

    public required ICommand SelectDownloadCommand { get; init; }
    public required ICommand SelectLocalCommand { get; init; }
    public required ICommand RetryLoadCommand { get; init; }

    public ObservableCollection<string> Languages { get; } = [];
    public ObservableCollection<OptionItem> DownloadEditions { get; } = [];
    public ObservableCollection<OptionItem> LocalEditions { get; } = [];

    /// <summary>Motivo de uma escolha anterior não ter sido aceita; vazio quando não há.</summary>
    [ObservableProperty] private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalSelected))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadEditions))]
    [NotifyPropertyChangedFor(nameof(ShowNoDownloadEditions))]
    private bool _isDownloadSelected = true;

    public bool IsLocalSelected => !IsDownloadSelected;

    [ObservableProperty] private ReleaseOption? _selectedRelease;
    [ObservableProperty] private string? _selectedLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanguageEnabled))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadEditions))]
    [NotifyPropertyChangedFor(nameof(ShowNoDownloadEditions))]
    private bool _isLoading;

    [ObservableProperty] private string _loadStatus = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadError))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadEditions))]
    [NotifyPropertyChangedFor(nameof(ShowNoDownloadEditions))]
    private string? _loadError;

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanguageEnabled))]
    private bool _hasLanguages;

    public bool IsLanguageEnabled => !IsLoading && HasLanguages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoDownloadEditions))]
    private bool _hasDownloadEditions;

    public bool ShowDownloadEditions => IsDownloadSelected && !IsLoading && !HasLoadError;

    public bool ShowNoDownloadEditions => ShowDownloadEditions && !HasDownloadEditions;
}

/// <summary>Opção exclusiva (radio). <see cref="SelectCommand"/> marca esta e desmarca as irmãs.</summary>
public sealed partial class OptionItem : ObservableObject
{
    public required string Label { get; init; }
    public required string Value { get; init; }
    public required ICommand SelectCommand { get; init; }
    [ObservableProperty] private bool _isSelected;
}

/// <summary>Etapa 2 "Disco": cartões de disco e "O que apagar".</summary>
public sealed partial class DiskPageViewModel : ObservableObject
{
    public required IReadOnlyList<string> Chips { get; init; }
    public ObservableCollection<DiskItem> Disks { get; } = [];
    public ObservableCollection<OptionItem> WipeOptions { get; } = [];
    public required ICommand RefreshCommand { get; init; }
    /// <summary>Motivo de uma escolha recusada; vazio quando não há.</summary>
    [ObservableProperty] private string? _error;
}

public sealed partial class DiskItem : ObservableObject
{
    public required int Number { get; init; }
    public required string Title { get; init; }       // "Disco 0 · Samsung 980 PRO"
    public required string TypeTag { get; init; }     // "NVMe", "SSD SATA", "HD", "USB"
    public required string Serial { get; init; }      // "S/N: ..."
    public required string Size { get; init; }        // "1 TB"
    public required string Partitions { get; init; }  // "3 partições"
    public required bool IsBlocked { get; init; }
    public string? BlockedReason { get; init; }
    public string? Warning { get; init; }
    public required ICommand SelectCommand { get; init; }
    [ObservableProperty] private bool _isSelected;
}

public sealed record Field(string Label, string Value, bool IsDanger = false);

/// <summary>Etapa 3 "Extras": backup FFU, arquivo de resposta, $OEM$, drivers e ação final.</summary>
public sealed partial class ExtrasPageViewModel : ObservableObject
{
    public required bool ShowFfuBackup { get; init; }
    public required bool IsFfuBackupEnabled { get; init; }
    public required bool IsFfuBackupAlreadyDone { get; init; }
    public required bool ShowAnswerFile { get; init; }
    public string AnswerFileLabel { get; init; } = "";
    public required bool ShowOem { get; init; }
    public required bool ShowDrivers { get; init; }

    public ObservableCollection<OptionItem> FinalActions { get; } = [];

    [ObservableProperty] private bool _ffuBackup;
    [ObservableProperty] private bool _answerFile;
    [ObservableProperty] private bool _oem;
    [ObservableProperty] private bool _drivers;
}

/// <summary>Etapa 4 "Revisão": duas colunas de campos, aviso e o campo APAGAR.</summary>
public sealed partial class ReviewPageViewModel : ObservableObject
{
    public required IReadOnlyList<Field> LeftFields { get; init; }
    public required IReadOnlyList<Field> RightFields { get; init; }
    [ObservableProperty] private string _confirmText = "";
}

public enum StageState { Pending, Running, Done, Skipped, Failed }

public sealed partial class StageItem : ObservableObject
{
    private string _title = "";

    public required string Key { get; init; }
    public required string Title { get => _title; set => SetProperty(ref _title, value); }
    [ObservableProperty] private StageState _state;
    [ObservableProperty] private string _stateText = "Aguardando";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private string? _detailLeft;   // "3,35 GB de 5,40 GB"
    [ObservableProperty] private string? _detailCenter; // "48,6 MB/s"
    [ObservableProperty] private string? _detailRight;  // "Tempo restante: 00:43"
}

/// <summary>Andamento (autônomo e etapa 5 do interativo): etapas, cartão lateral e registro recolhível.</summary>
public sealed partial class ProgressPageViewModel : ObservableObject
{
    public ObservableCollection<StageItem> Stages { get; } = [];
    public ObservableCollection<Field> Summary { get; } = [];  // cartão "Destino e configuração"
    public ObservableCollection<string> Log { get; } = [];     // linhas "19:23:12  Baixando..."
    [ObservableProperty] private bool _isLogExpanded = true;
    [ObservableProperty] private string _lastLogLine = "";
    [ObservableProperty] private bool _isUninterruptible;
}

/// <summary>Contagem regressiva antes de apagar (autônomo).</summary>
public sealed partial class CountdownPageViewModel : ObservableObject
{
    public required int TotalSeconds { get; init; }
    public required string Headline { get; init; }   // "O Disco 0 será apagado"
    public required string DiskLine { get; init; }   // "Samsung 980 PRO · NVMe · 1 TB"
    public required string Serial { get; init; }     // "S/N: ..."
    public required ICommand CancelCommand { get; init; }
    [ObservableProperty] private int _secondsLeft;
    [ObservableProperty] private double _sweepAngle = 360;  // graus do anel
}

public sealed record LogTargetVolume(string Root, string Label);

/// <summary>Fim: sucesso ou erro, com detalhes técnicos, estado do disco e exportação do log.</summary>
public sealed partial class ResultPageViewModel : ObservableObject
{
    public required bool Succeeded { get; init; }
    public required string Title { get; init; }
    public required string Message { get; init; }
    public string? TechnicalMessage { get; init; }
    public string? DiskState { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string? WarningsText => Warnings.Count > 0 ? string.Join(Environment.NewLine, Warnings) : null;
    public string? LogPath { get; init; }
    public bool HasTechnicalDetails =>
        !string.IsNullOrWhiteSpace(TechnicalMessage)
        || !string.IsNullOrWhiteSpace(WarningsText)
        || !string.IsNullOrWhiteSpace(LogPath);
    public IReadOnlyList<LogTargetVolume> LogVolumes { get; init; } = [];
    public bool CanSaveLog => !string.IsNullOrWhiteSpace(LogPath) && LogVolumes.Count > 0;
    public ICommand? SaveLogCommand { get; init; }
    [ObservableProperty] private LogTargetVolume? _selectedLogVolume;
    [ObservableProperty] private string? _logSaveMessage;
    [ObservableProperty] private bool _logSaveIsError;
    [ObservableProperty] private string? _actionError;
}
