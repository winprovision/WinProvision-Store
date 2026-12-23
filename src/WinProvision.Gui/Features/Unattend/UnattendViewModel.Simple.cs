using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>
/// BLOCO-311: os poucos controles da Etapa Instalação. Cada um é uma visão simples do mesmo <see cref="UnattendPlan"/>
/// que as opções avançadas editam; nada é guardado à parte.
/// </summary>
public sealed partial class UnattendViewModel
{
    /// <summary>Automático: nenhuma pergunta sobre o disco.</summary>
    public bool PartitionAutomatic
    {
        get => !PartitionAsk;
        set => SetPartitionAsk(!value);
    }

    /// <summary>Perguntar: o script pede o disco no PE. Um XML importado sem script continua usando o Setup.</summary>
    public bool PartitionAsk
    {
        get => IsInteractivePe || (IsGeneratedScript && _plan.DiskAndPe.AskTargetDisk);
        set => SetPartitionAsk(value);
    }

    private void SetPartitionAsk(bool ask)
    {
        if (ask == PartitionAsk)
            return;

        Disk(d => d with { PeMode = UnattendPeMode.GeneratedScript, AskTargetDisk = ask }, nameof(PeMode));
        RaisePartitionMode();
    }

    /// <summary>Mesma escolha, na aba avançada do script automático.</summary>
    public bool AskTargetDisk
    {
        get => _plan.DiskAndPe.AskTargetDisk;
        set
        {
            if (value == AskTargetDisk)
                return;

            Disk(d => d with { AskTargetDisk = value });
            RaisePartitionMode();
        }
    }

    public bool UsesFixedDisk => !(IsGeneratedScript && AskTargetDisk);

    /// <summary>"Somente disco vazio" só existe no script gerado com disco fixo.</summary>
    public bool ShowsEmptyDiskGuard => IsGeneratedScript && UsesFixedDisk;

    // ---- Resumos curtos dos expansores da etapa Disco e WinPE ----

    public string PeSummary
    {
        get
        {
            var disk = _plan.DiskAndPe;
            var parts = new List<string> { PeMode?.Label ?? "" };
            if (HasPartitionOptions)
            {
                parts.Add($"EFI {disk.SystemPartitionMb} MB");
                parts.Add(RecoveryPartition ? $"WinRE {disk.RecoveryPartitionMb} MB" : Localizer.T("No recovery partition"));
                parts.Add(Localizer.T(disk.CompactOs ? "Compact OS on" : "Compact OS off"));
            }

            return string.Join(" · ", parts);
        }
    }

    public string DiskFilterSummary
    {
        get
        {
            var disk = _plan.DiskAndPe;
            var parts = new List<string>();
            if (disk.OnlySataNvmeScsi)
                parts.Add(Localizer.T("Only SATA/NVMe/SCSI disks"));
            if (disk.OnlyFixedDisk)
                parts.Add(Localizer.T("Only internal (fixed) disks"));
            if (disk.CustomDiskpartScript.Trim().Length > 0)
                parts.Add(Localizer.T("Own diskpart script"));
            return parts.Count > 0 ? string.Join(" · ", parts) : Localizer.T("No extra filters");
        }
    }

    public string DriversPagingSummary
    {
        get
        {
            var count = _plan.DiskAndPe.DriverPaths.Count;
            var drivers = count == 0
                ? Localizer.T("No extra drivers")
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localizer.T("{0} driver folder(s)"), count);
            return $"{drivers} · {PagingMode?.Label}";
        }
    }

    private void RaisePartitionMode()
    {
        foreach (var name in new[]
                 {
                     nameof(PartitionAutomatic), nameof(PartitionAsk), nameof(PeMode), nameof(IsInteractivePe),
                     nameof(IsNativePe), nameof(IsGeneratedScript), nameof(IsCustomScript), nameof(HasPartitionOptions),
                     nameof(AskTargetDisk), nameof(UsesFixedDisk), nameof(HasPeScript), nameof(ShowsEmptyDiskGuard),
                 })
            OnPropertyChanged(name);
    }

    /// <summary>Impede a criptografia automática de dispositivo (BitLocker) no Windows 11 24H2+.</summary>
    public bool PreventDeviceEncryption
    {
        get => _plan.System.Tweaks.Contains("PreventDeviceEncryption");
        set
        {
            if (value == PreventDeviceEncryption)
                return;

            Windows(s => s with { Tweaks = With(s.Tweaks, "PreventDeviceEncryption", value) }, nameof(Tweaks));
            RebuildTweaks();
            OnPropertyChanged();
        }
    }

    /// <summary>Pular as telas de configuração expressa do OOBE (o Setup não pergunta nada).</summary>
    public bool SkipOobeScreens
    {
        get => _plan.System.ExpressSettings != UnattendExpressSettings.Interactive;
        set
        {
            if (value == SkipOobeScreens)
                return;

            Set(p => p with
            {
                System = p.System with { ExpressSettings = value ? UnattendExpressSettings.DisableAll : UnattendExpressSettings.Interactive },
            });
            OnPropertyChanged(nameof(Express));
        }
    }

    /// <summary>Nome da primeira conta local; digitar um nome liga o modo de contas locais.</summary>
    public string LocalAccountName
    {
        get => _plan.AccountsAndNetwork.Accounts.Count > 0 ? _plan.AccountsAndNetwork.Accounts[0].Name : "";
        set
        {
            var name = value?.Trim() ?? "";
            if (name == LocalAccountName)
                return;

            Account(a =>
            {
                var accounts = a.Accounts.ToList();
                if (accounts.Count == 0)
                    accounts.Add(new UnattendAccount { Name = name, DisplayName = name });
                else
                    accounts[0] = accounts[0] with { Name = name, DisplayName = accounts[0].DisplayName.Length == 0 || accounts[0].DisplayName == accounts[0].Name ? name : accounts[0].DisplayName };
                return a with { Mode = UnattendAccountMode.LocalAccounts, Accounts = accounts };
            });
            OnPropertyChanged(nameof(AccountMode));
            OnPropertyChanged(nameof(HasLocalAccounts));
            RebuildAccounts();
        }
    }

    /// <summary>Entra sozinho na primeira conta administradora no primeiro boot.</summary>
    public bool AutoLogonFirstAccount
    {
        get => _plan.AccountsAndNetwork.AutoLogon != UnattendAutoLogonMode.None;
        set
        {
            if (value == AutoLogonFirstAccount)
                return;

            Account(a => a with { AutoLogon = value ? UnattendAutoLogonMode.FirstAdministrator : UnattendAutoLogonMode.None });
            OnPropertyChanged(nameof(AutoLogon));
            OnPropertyChanged(nameof(IsBuiltinAdministrator));
            RebuildAccounts();
        }
    }

    /// <summary>Remove os aplicativos que o catálogo marca como recomendados.</summary>
    public bool RemoveRecommendedApps
    {
        get
        {
            var recommended = RecommendedAppIds;
            return recommended.Count > 0 && recommended.All(_plan.AppsAndScripts.RemovedApps.Contains);
        }
        set
        {
            if (value == RemoveRecommendedApps)
                return;

            var recommended = RecommendedAppIds;
            SelectApps(value
                ? [.. _plan.AppsAndScripts.RemovedApps.Union(recommended)]
                : [.. _plan.AppsAndScripts.RemovedApps.Where(id => !recommended.Contains(id))]);
            OnPropertyChanged();
        }
    }

    private static HashSet<string> RecommendedAppIds { get; } =
        [.. UnattendAppCatalog.Bloatware.Where(a => a.Recommended).Select(a => a.Id)];

    private string? _winProvisionSource;

    /// <summary>
    /// Faz o FirstLogon do WinProvision apontar para o perfil indicado. O snippet que o preset ou uma exportação anterior
    /// deixou (sem perfil ou com outro) é trocado no lugar; o que o usuário escreveu em volta fica como está.
    /// </summary>
    public void UseWinProvisionProfile(string source)
    {
        var current = UnattendFirstLogonBuilder.BuildWinProvisionSnippet(source);
        var previous = new[] { UnattendFirstLogonBuilder.BuildWinProvisionSnippet(), _winProvisionSource is null ? null : UnattendFirstLogonBuilder.BuildWinProvisionSnippet(_winProvisionSource) }
            .OfType<string>()
            .Where(snippet => snippet != current)
            .ToList();

        var scripts = _plan.AppsAndScripts.Scripts
            .Select(script => script.Stage == UnattendScriptStage.FirstLogon && script.Type == UnattendScriptType.Ps1
                ? script with { Content = previous.Aggregate(script.Content, (text, old) => text.Replace(old, current, StringComparison.Ordinal)) }
                : script)
            .ToList();
        if (!scripts.SequenceEqual(_plan.AppsAndScripts.Scripts))
            Software(a => a with { Scripts = scripts }, nameof(Plan));

        _winProvisionSource = source;
        InsertWinProvision(source);
    }

    // ---- BLOCO-358: pré-definições de tamanho de partições EFI e WinRE ----

    private static readonly int[] EfiSizes = [100, 260, 300, 512, 1024];
    private static readonly int[] RecoverySizes = [500, 750, 1000, 1500, 2048];
    private const int CustomSizeValue = -1;

    private IReadOnlyList<UnattendChoice>? _efiSizeChoices;
    private IReadOnlyList<UnattendChoice>? _recoverySizeChoices;
    private bool _customEfi;
    private bool _customRecovery;

    public IReadOnlyList<UnattendChoice> SystemPartitionPresets => _efiSizeChoices ??=
    [
        new(100, "100 MB"),
        new(260, "260 MB"),
        new(300, WinProvision.Platform.Localization.Localizer.T("300 MB (recommended)")),
        new(512, "512 MB"),
        new(1024, "1024 MB"),
        new(CustomSizeValue, WinProvision.Platform.Localization.Localizer.T("Custom")),
    ];

    public IReadOnlyList<UnattendChoice> RecoveryPartitionPresets => _recoverySizeChoices ??=
    [
        new(500, "500 MB"),
        new(750, "750 MB"),
        new(1000, WinProvision.Platform.Localization.Localizer.T("1000 MB (recommended)")),
        new(1500, "1500 MB"),
        new(2048, "2048 MB"),
        new(CustomSizeValue, WinProvision.Platform.Localization.Localizer.T("Custom")),
    ];

    public UnattendChoice? SystemPartitionPreset
    {
        get => _customEfi || !EfiSizes.Contains(_plan.DiskAndPe.SystemPartitionMb)
            ? SystemPartitionPresets[^1]
            : Find(SystemPartitionPresets, _plan.DiskAndPe.SystemPartitionMb);
        set
        {
            if (value is null)
                return;
            var mb = (int)value.Value;
            _customEfi = mb == CustomSizeValue;
            if (!_customEfi && mb != _plan.DiskAndPe.SystemPartitionMb)
                Disk(d => d with { SystemPartitionMb = mb }, nameof(SystemPartitionMb));
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomSystemPartition));
        }
    }

    public bool IsCustomSystemPartition => _customEfi || !EfiSizes.Contains(_plan.DiskAndPe.SystemPartitionMb);

    public UnattendChoice? RecoveryPartitionPreset
    {
        get => _customRecovery || !RecoverySizes.Contains(_plan.DiskAndPe.RecoveryPartitionMb)
            ? RecoveryPartitionPresets[^1]
            : Find(RecoveryPartitionPresets, _plan.DiskAndPe.RecoveryPartitionMb);
        set
        {
            if (value is null)
                return;
            var mb = (int)value.Value;
            _customRecovery = mb == CustomSizeValue;
            if (!_customRecovery && mb != _plan.DiskAndPe.RecoveryPartitionMb)
                Disk(d => d with { RecoveryPartitionMb = mb }, nameof(RecoveryPartitionMb));
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomRecoveryPartition));
        }
    }

    public bool IsCustomRecoveryPartition => _customRecovery || !RecoverySizes.Contains(_plan.DiskAndPe.RecoveryPartitionMb);
}
