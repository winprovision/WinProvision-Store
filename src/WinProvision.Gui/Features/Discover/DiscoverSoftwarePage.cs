// Estrutura inspirada em UniGetUI.Avalonia.Views.SoftwarePages.DiscoverSoftwarePage — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-32c).
// Sem categorias nem catálogo: a página busca no MultiProviderOrchestrator e instala a seleção.
// Detalhes e opções de instalação abrem em diálogos próprios (BLOCO-34); o painel lateral usa a mesma PackageDetailsView.
// BLOCO-32-FIX: toolbar completa, busca central quando vazia e painel de detalhes, como no UniGetUI.
using WinProvision.Platform.Localization;
using WinProvision.Contracts.Packages;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using WinProvision.Gui.Features.Manual;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Gui.Features.Bundles;
using WinProvision.Gui.Shared;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Gui.Shared.Models;

namespace WinProvision.Gui.Features.Discover;

public sealed class DiscoverSoftwarePage : AbstractPackagesPage
{
    private readonly DiscoverPackagesService _service;
    private HashSet<string>? _selectedProviders;
    private string? _copyLink;

    public DiscoverSoftwarePage(DiscoverPackagesService service) : base(CreateData(service))
    {
        _service = service;
    }

    /// <summary>Disparado depois de cada instalação, para o shell atualizar a barra de operações.</summary>
    public event Action? OperationFinished;

    private static PackagesPageData CreateData(DiscoverPackagesService service) => new()
    {
        PageName = "DiscoverPackages",
        PageTitle = Localizer.T("Discover packages"),
        IconName = "icon:nav.discover",
        DisableAutomaticPackageLoadOnStart = true,
        DisableFilterOnQueryChange = true,
        MegaQueryBlockEnabled = true,
        StreamRows = service.SearchByPriorityAsync,
        NoPackages_BackgroundText = Localizer.T("Search for packages to get started"),
        NoPackages_SubtitleText_Base = Localizer.T("Results from all providers appear here"),
        MainSubtitle_StillLoading = Localizer.T("Searching providers"),
        Loading_ImageName = "caca.png",
        NoMatches_BackgroundText = Localizer.T("No packages found for this search"),
    };

    protected override PageRecipe CreateRecipe() => new()
    {
        MainButton = new("icon:action.download", Localizer.T("Install selection"), () => InstallSelectionAsync())
        {
            // Mesmos itens e ordem do UniGetUI.
            Menu =
            [
                new(Localizer.T("Install as administrator"), () => InstallSelectionAsync(o => o with { RunElevated = true })),
                new(Localizer.T("Skip integrity checks"), () => InstallSelectionAsync(o => o with { SkipHashCheck = true })),
                new(Localizer.T("Interactive installation"), () => InstallSelectionAsync(o => o with { Silent = false })),
                MainMenuItem.Separator,
                new(Localizer.T("Download selected installers"), () => DownloadInstallersAsync(CheckedRows())),
            ],
        },
        // "Todas as origens" fica antes de "Recarregar" (ordem do UniGetUI).
        LeadingToolbar =
        [
            new("icon:object.library", Localizer.T("All sources")) { OpenMenu = ShowSourcesMenu },
            ToolbarItem.Separator,
        ],
        Toolbar =
        [
            ToolbarItem.Separator,
            new("icon:action.options", Localizer.T("Installation options"))
                { Run = () => _ = ShowOptionsAsync(SelectedItem), CanExecute = () => HasSelectedItem },
            ToolbarItem.Separator,
            new("icon:object.terminal", Localizer.T("Manual installation"))
                { Run = () => _ = ManualOperations.LaunchAsync(this, SelectedItem, ManualOperationKind.Install), CanExecute = () => HasSelectedItem },
            ToolbarItem.Separator,
            new("icon:status.info", Localizer.T("Package details"))
                { Run = () => _ = ShowDetailsAsync(), CanExecute = () => HasSelectedItem, ShowLabel = false },
            ToolbarItem.Separator,
            new("icon:action.create-collection", Localizer.T("Add selection to collection"))
                { Run = () => AddToBundleRequested?.Invoke(CheckedRows()), CanExecute = () => HasCheckedPackages },
        ],
        // Mesmos itens e ordem do UniGetUI.
        RowMenu =
        [
            new(Localizer.T("Install"), "icon:action.download", () => InstallAsync(Focused())),
            RowMenuItem.Separator,
            new(Localizer.T("Installation options"), "icon:action.options", () => ShowOptionsAsync(SelectedItem)),
            new(Localizer.T("Manual installation"), "icon:object.terminal",
                () => ManualOperations.LaunchAsync(this, SelectedItem, ManualOperationKind.Install)),
            RowMenuItem.Separator,
            new(Localizer.T("Install as administrator"), "icon:status.shield", () => InstallFocusedAsync(o => o with { RunElevated = true })),
            new(Localizer.T("Interactive installation"), "icon:action.interactive", () => InstallFocusedAsync(o => o with { Silent = false })),
            new(Localizer.T("Skip hash check"), "icon:status.shield-error", () => InstallFocusedAsync(o => o with { SkipHashCheck = true })),
            new(Localizer.T("Download installer"), "icon:action.download", () => DownloadInstallersAsync(Focused())),
            RowMenuItem.Separator,
            new(Localizer.T("Package details"), "icon:status.info", ShowDetailsAsync),
            new(Localizer.T("Copy link"), "icon:object.link", CopyLinkAsync) { IsEnabledAsync = LoadCopyLinkAsync },
        ],
        RowAction = package => InstallAsync([package]),
        HasDetailsPane = true,
        Details = DetailsActions,
        Options = ShowOptionsAsync,
    };

    /// <summary>"Adicionar seleção à coleção".</summary>
    public event Action<IReadOnlyList<PackageRow>>? AddToBundleRequested;

    // O link copiado é a página oficial do pacote informada pelo gerenciador.
    private async Task<bool> LoadCopyLinkAsync(PackageRow package)
    {
        _copyLink = null;
        var details = await _service.GetDetailsAsync(package.Identity, CancellationToken.None);
        var link = Uri.TryCreate(details.Value?.Homepage, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                ? url.AbsoluteUri
                : null;
        // Uma resposta atrasada de outro pacote não pode trocar o link do menu aberto.
        if (SelectedItem is { } selected && ReferenceEquals(selected, package))
            _copyLink = link;
        return link is not null;
    }

    private async Task CopyLinkAsync()
    {
        if (_copyLink is { } link && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(link);
    }

    private Task ShowDetailsAsync() => SelectedItem is { } package
        ? PackageDetailsDialog.ShowAsync(this, package, DetailsActions(package))
        : Task.CompletedTask;

    private PackageDetailsActions DetailsActions(PackageRow package) => new(
        PackageDetailsRole.Install,
        ShowInstallOptions: true,
        RunMainAction: options => InstallWithOptionsAsync(package, options),
        LoadDetails: _service.GetDetailsAsync)
    {
        DownloadInstaller = _service.DownloadInstallerAsync,
    };

    private async Task ShowOptionsAsync(PackageRow? package)
    {
        if (package is null)
            return;

        var choice = await InstallOptionsDialog.ShowAsync(this, package, proceedLabel: Localizer.T("Install"));
        if (choice is { Proceed: true })
            await InstallWithOptionsAsync(package, choice.Options);
    }

    private async Task InstallWithOptionsAsync(PackageRow package, InstallOptions options)
    {
        try
        {
            await _service.InstallAsync(package, options, CancellationToken.None);
        }
        finally
        {
            OperationFinished?.Invoke();
        }
    }

    /// <summary>Instala as linhas marcadas com as mesmas opções, uma por vez.</summary>
    private async Task InstallPackagesWithOptionsAsync(List<PackageRow> packages, Func<InstallOptions, InstallOptions> change)
    {
        if (packages.Count == 0)
            return;

        try
        {
            foreach (var package in packages)
                await _service.InstallAsync(package, change(InstallOptionsStore.Load(package)), CancellationToken.None);
        }
        finally
        {
            OperationFinished?.Invoke();
        }
    }

    private Task InstallSelectionAsync(Func<InstallOptions, InstallOptions>? change = null)
    {
        var packages = CheckedRows();
        return change is null ? InstallAsync(packages) : InstallPackagesWithOptionsAsync(packages, change);
    }

    private Task InstallFocusedAsync(Func<InstallOptions, InstallOptions> change) =>
        SelectedItem is { } package ? InstallWithOptionsAsync(package, change(InstallOptionsStore.Load(package))) : Task.CompletedTask;

    private Task DownloadInstallersAsync(List<PackageRow> packages) =>
        PackageFileActions.DownloadInstallersAsync(this, packages, _service.DownloadInstallerAsync);

    /// <summary>Menu de origens ("Todas as origens"): marcar ou desmarcar cada gerenciador antes ou depois da busca.</summary>
    private void ShowSourcesMenu(Control anchor)
    {
        var vm = ViewModel;
        var available = _service.GetAvailableProviders();
        var selectAll = new MenuItem { Header = Localizer.T("Select all") };
        selectAll.Click += (_, _) =>
        {
            _selectedProviders = null;
            _service.SelectedProviders = null;
            vm.SelectAllSources();
        };
        var clear = new MenuItem { Header = Localizer.T("Clear selection") };
        clear.Click += (_, _) =>
        {
            _selectedProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _service.SelectedProviders = Array.Empty<string>();
            vm.ClearSourceSelection();
        };

        var menu = new MenuFlyout { Items = { selectAll, clear } };
        if (available.Count == 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = Localizer.T("Search to list the sources"), IsEnabled = false });
        }
        else
        {
            menu.Items.Add(new Separator());
            foreach (var providerId in available)
            {
                var capturedId = providerId;
                var item = new MenuItem
                {
                    Header = ProviderDisplayNames.For(capturedId),
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = _selectedProviders is null || _selectedProviders.Contains(capturedId),
                };
                item.Click += (_, _) =>
                {
                    _selectedProviders ??= new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
                    var isNowChecked = !_selectedProviders.Remove(capturedId);
                    if (isNowChecked)
                        _selectedProviders.Add(capturedId);

                    if (available.All(_selectedProviders.Contains))
                    {
                        _selectedProviders = null;
                        _service.SelectedProviders = null;
                    }
                    else
                    {
                        _service.SelectedProviders = _selectedProviders.ToArray();
                    }

                    foreach (var node in vm.SourceNodes)
                    {
                        if (string.Equals(node.ProviderId, capturedId, StringComparison.OrdinalIgnoreCase))
                            vm.SetSourceNodeSelected(node, isNowChecked);
                    }
                };
                menu.Items.Add(item);
            }
        }

        menu.ShowAt(anchor);
    }

    private async Task InstallAsync(List<PackageRow> packages)
    {
        if (packages.Count == 0)
            return;

        try
        {
            // O orquestrador já serializa as operações de mutação; o resultado de cada uma fica no histórico da barra.
            await _service.InstallAsync(packages, CancellationToken.None);
        }
        finally
        {
            OperationFinished?.Invoke();
        }
    }
}
