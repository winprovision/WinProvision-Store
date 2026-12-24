using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Gui.Features.Office;
using WinProvision.Gui.Shared.Models;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aplicativo do Office na lista de chips; ligado, ele entra na instalação.</summary>
public sealed partial class OfficeAppChip(string name, bool isOn, IRelayCommand toggle) : ObservableObject
{
    public string Name { get; } = name;
    public bool IsOn { get; } = isOn;
    public IRelayCommand Toggle { get; } = toggle;

    [ObservableProperty] private Bitmap? _icon;

    public bool HasIcon => Icon is not null;

    partial void OnIconChanged(Bitmap? value) => OnPropertyChanged(nameof(HasIcon));
}

/// <summary>
/// BLOCO-314: seção <c>software.office</c> do schema v2. Uma fonte por vez: o <c>configuration.xml</c> guardado
/// (com SHA-256) OU os parâmetros declarativos. A validação continua sendo do backend.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    private static readonly string[] OfficeChannels = ["", "Current", "MonthlyEnterprise", "SemiAnnual", "PerpetualVL2024", "PerpetualVL2021"];
    private static readonly string[] OfficeLanguages = ["pt-br", "en-us", "MatchOS"];
    private static readonly string[] OfficeChipApps = ["Word", "Excel", "PowerPoint", "Outlook", "OneNote", "Access", "Publisher"];

    // Quem desliga o Office ou troca de fonte pode voltar sem perder o que tinha configurado.
    private readonly Dictionary<string, OfficeSection> _officeStash = [];

    private OfficeSection? Office => SelectedProfile.Profile.Software.Office;

    public ObservableCollection<OfficeAppChip> OfficeApps { get; } = [];

    /// <summary>Abre o diálogo "Configurar Microsoft Office"; verdadeiro quando o usuário salva.</summary>
    public Func<Task<bool>>? ShowOffice { get; set; }

    /// <summary>Ex.: <c>Microsoft 365 Apps para empresas · 64 bits · Word, Excel</c>.</summary>
    public string OfficeSummary
    {
        get
        {
            if (Office is not { } office)
                return Localizer.T("Not included in this profile");
            if (office.ConfigurationFile is not null)
                return OfficeFileText;

            var product = OfficeCatalog.Products.FirstOrDefault(p => string.Equals(p.ProductId, office.ProductId, StringComparison.OrdinalIgnoreCase));
            var apps = OfficeChipApps.Where(app => office.ExcludedApps?.Contains(app, StringComparer.OrdinalIgnoreCase) != true);
            return string.Join(" · ", product?.DisplayName ?? office.ProductId,
                Localizer.T(office.Architecture == OfficeArchitecture.X86 ? "32 bits" : "64 bits"), string.Join(", ", apps));
        }
    }

    /// <summary>O diálogo grava ao vivo; cancelar devolve a seção como estava.</summary>
    [RelayCommand]
    private async Task ConfigureOfficeAsync()
    {
        if (ShowOffice is null)
            return;

        var entry = SelectedProfile;
        var before = Copy(Office);
        OfficeEnabled = true;
        if (!await ShowOffice() && SelectedProfile == entry)
        {
            entry.Profile.Software.Office = before;
            OfficeChanged();
        }
    }

    private static OfficeSection? Copy(OfficeSection? office) => office is null ? null : new OfficeSection
    {
        ConfigurationFile = office.ConfigurationFile,
        ProductId = office.ProductId,
        Channel = office.Channel,
        Languages = office.Languages?.ToList(),
        Architecture = office.Architecture,
        ExcludedApps = office.ExcludedApps?.ToList(),
    };

    /// <summary>Grava o <c>configuration.xml</c> que a CLI entregaria ao ODT.</summary>
    [RelayCommand]
    private async Task ExportOfficeXmlAsync()
    {
        if (Office is not { } office || PickSave is null || await PickSave("configuration.xml") is not { Length: > 0 } target)
            return;

        string? xml = null;
        if (office.ConfigurationFile is { } file)
        {
            if (file.RelativePath is { } relative && ProvisioningProfileValidator.IsSafeRelativePath(relative))
                Try(() => xml = File.ReadAllText(Path.GetFullPath(relative, _library.Directory)));
        }
        else if (office.ProductId is { Length: > 0 } product)
        {
            var built = OfficeConfigurationBuilder.Build(new OfficeDeploymentPlan(
                product,
                office.Languages is { Count: > 0 } languages ? languages : ["MatchOS"],
                office.ExcludedApps ?? [],
                office.Channel ?? OfficeCatalog.DefaultChannel(product),
                office.Architecture == OfficeArchitecture.X86 ? "32" : "64"));
            xml = built.Value;
            if (xml is null)
                StatusMessage = built.Message ?? "";
        }

        if (xml is not null && Try(() => File.WriteAllText(target, xml)))
            StatusMessage = $"{Localizer.T("File saved:")} {target}";
    }

    public IReadOnlyList<string> OfficeProducts { get; } = [.. OfficeCatalog.Products.Select(p => p.DisplayName)];

    public bool OfficeEnabled
    {
        get => Office is not null;
        set
        {
            if (value == OfficeEnabled)
                return;

            if (!value)
            {
                _officeStash[SelectedProfile.Key] = Office!;
                SelectedProfile.Profile.Software.Office = null;
            }
            else
            {
                SelectedProfile.Profile.Software.Office = _officeStash.GetValueOrDefault(SelectedProfile.Key)
                    ?? new OfficeSection { ProductId = OfficeCatalog.Products[0].ProductId };
            }

            OfficeChanged();
        }
    }

    public bool OfficeUsesFile => Office?.ConfigurationFile is not null;

    public bool OfficeUsesHere => Office is not null && !OfficeUsesFile;

    public bool ShowOfficeFile => OfficeEnabled && OfficeUsesFile;

    public bool ShowOfficeHere => OfficeEnabled && OfficeUsesHere;

    /// <summary>Nome do arquivo guardado e o início do SHA-256 que o backend confere antes de executar.</summary>
    public string OfficeFileText
    {
        get
        {
            if (Office?.ConfigurationFile is not { } file)
                return "";

            var name = (file.RelativePath ?? file.RemoteRef ?? "").Split('/', '\\')[^1];
            var hash = file.Sha256 is { Length: > 12 } sha ? sha[..12] + "…" : file.Sha256 ?? "";
            return $"{name}  •  SHA-256 {hash}";
        }
    }

    public int OfficeProductIndex
    {
        get => Math.Max(-1, FindIndex(OfficeCatalog.Products.Select(p => p.ProductId), Office?.ProductId));
        set
        {
            if (value < 0 || value == OfficeProductIndex || Office is not { ConfigurationFile: null })
                return;
            Office.ProductId = OfficeCatalog.Products[value].ProductId;
            OfficeChanged();
        }
    }

    /// <summary>0 automático (canal padrão do produto); depois a ordem de <see cref="OfficeChannels"/>.</summary>
    public int OfficeChannelIndex
    {
        get => Office?.Channel is null ? 0 : Math.Max(0, FindIndex(OfficeChannels, Office.Channel));
        set
        {
            if (value < 0 || value == OfficeChannelIndex || Office is not { ConfigurationFile: null })
                return;
            Office.Channel = value == 0 ? null : OfficeChannels[value];
            OfficeChanged();
        }
    }

    public int OfficeLanguageIndex
    {
        get => Office?.Languages is { Count: > 0 } languages ? Math.Max(0, FindIndex(OfficeLanguages, languages[0])) : 2;
        set
        {
            if (value < 0 || value == OfficeLanguageIndex || Office is not { ConfigurationFile: null })
                return;
            Office.Languages = [OfficeLanguages[value]];
            OfficeChanged();
        }
    }

    /// <summary>0 = 64 bits, 1 = 32 bits.</summary>
    public int OfficeArchitectureIndex
    {
        get => Office?.Architecture == OfficeArchitecture.X86 ? 1 : 0;
        set
        {
            if (value < 0 || value == OfficeArchitectureIndex || Office is not { ConfigurationFile: null })
                return;
            Office.Architecture = value == 1 ? OfficeArchitecture.X86 : OfficeArchitecture.X64;
            OfficeChanged();
        }
    }

    private static int FindIndex(IEnumerable<string> items, string? value) =>
        items.ToList().FindIndex(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private async Task UseOfficeFileAsync()
    {
        if (Office is null)
            return;

        // Sem um arquivo escolhido não há fonte válida: a seleção só muda quando há o que referenciar.
        if (Office.ConfigurationFile is null)
        {
            if (PickOpen is null || await PickOpen(["*.xml"]) is not { Length: > 0 } path)
            {
                RaiseOffice();
                return;
            }

            await ChooseOfficeFileAsync(path);
            return;
        }

        RaiseOffice();
    }

    /// <summary>Escolhe outro <c>configuration.xml</c> para substituir o guardado.</summary>
    [RelayCommand]
    private async Task ReplaceOfficeFileAsync()
    {
        if (Office is null || PickOpen is null || await PickOpen(["*.xml"]) is not { Length: > 0 } path)
            return;

        await ChooseOfficeFileAsync(path);
    }

    /// <summary>Copia o arquivo para a pasta do perfil e troca a fonte do Office para ele.</summary>
    public Task ChooseOfficeFileAsync(string path)
    {
        ProfileFileRef? file = null;
        if (Try(() => file = _library.ImportOfficeConfiguration(SelectedProfile, path)) && Office is { } current)
        {
            if (current.ConfigurationFile is null)
                _officeStash[SelectedProfile.Key] = current;
            SelectedProfile.Profile.Software.Office = new OfficeSection { ConfigurationFile = file };
            OfficeChanged();
        }

        return Task.CompletedTask;
    }

    [RelayCommand]
    private void UseOfficeHere()
    {
        if (Office is null)
            return;

        if (Office.ConfigurationFile is not null)
        {
            // O arquivo fica na pasta do perfil; só deixa de ser a fonte.
            SelectedProfile.Profile.Software.Office =
                _officeStash.GetValueOrDefault(SelectedProfile.Key) is { ConfigurationFile: null } saved
                    ? saved
                    : new OfficeSection { ProductId = OfficeCatalog.Products[0].ProductId };
            OfficeChanged();
            return;
        }

        RaiseOffice();
    }

    private void ToggleOfficeApp(string app)
    {
        if (Office is not { ConfigurationFile: null } office)
            return;

        var excluded = office.ExcludedApps?.ToList() ?? [];
        if (!excluded.Remove(app))
            excluded.Add(app);
        office.ExcludedApps = excluded.Count == 0 ? null : excluded;
        OfficeChanged();
    }

    private void OfficeChanged()
    {
        Edited();
        RaiseOffice();
    }

    private void RaiseOffice()
    {
        OfficeApps.Clear();
        var excluded = Office?.ExcludedApps ?? [];
        foreach (var app in OfficeChipApps)
        {
            var name = app;
            var chip = new OfficeAppChip(name, !excluded.Contains(name, StringComparer.OrdinalIgnoreCase), new RelayCommand(() => ToggleOfficeApp(name)));
            OfficeApps.Add(chip);
            _ = LoadOfficeAppIconAsync(chip, name);
        }

        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(OfficeEnabled), nameof(OfficeUsesFile), nameof(OfficeUsesHere), nameof(ShowOfficeFile), nameof(ShowOfficeHere),
                nameof(OfficeFileText), nameof(OfficeProductIndex), nameof(OfficeChannelIndex), nameof(OfficeLanguageIndex),
                nameof(OfficeArchitectureIndex), nameof(OfficeSummary),
            ])
            OnPropertyChanged(name);
    }

    private static async Task LoadOfficeAppIconAsync(OfficeAppChip chip, string app)
    {
        if (PackageIcons.Current is { } icons && OfficeViewModel.IconFile(app) is { } file)
            chip.Icon = await icons.LoadFileAsync(file);
    }

    /// <summary>Lê um bundle (winget export ou .ubundle) e acrescenta os pacotes ao perfil.</summary>
    [RelayCommand]
    private async Task ImportCollectionAsync()
    {
        if (IsBusy || PickOpen is null || await PickOpen(["*.json", "*.ubundle"]) is not { Length: > 0 } path)
            return;

        await ImportCollectionFileAsync(path);
    }

    public async Task ImportCollectionFileAsync(string path)
    {
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = string.Format(Localizer.T("Could not save: {0}"), ex.Message);
            return;
        }

        var parsed = WinProvision.Engine.Base.Bundles.PackageBundleCodec.Parse(bytes);
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            StatusMessage = parsed.Message ?? Localizer.T("Invalid profile.");
            return;
        }

        var added = 0;
        foreach (var entry in parsed.Value.Entries)
        {
            var provider = entry.ProviderId switch
            {
                "winget" => "winget",
                "chocolatey" or "choco" => "choco",
                "msstore" or "store" => "store",
                _ => null,
            };
            if (provider is null || string.IsNullOrWhiteSpace(entry.PackageId))
                continue;

            var before = SelectedProfile.Profile.Software.Packages.Count;
            AddPackage(new ProfilePackage { Provider = provider, Id = entry.PackageId, DisplayName = string.IsNullOrWhiteSpace(entry.Name) ? null : entry.Name });
            added += SelectedProfile.Profile.Software.Packages.Count - before;
        }

        StatusMessage = string.Format(Localizer.T("{0} apps added from the collection."), added);
    }
}
