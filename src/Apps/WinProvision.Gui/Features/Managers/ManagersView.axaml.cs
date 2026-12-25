// Porte adaptado de UniGetUI.Avalonia (ManagersHomepage, PackageManagerPage, SourceManagerCard) — Copyright (c) 2025
// Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-45).
using System.Globalization;
using WinProvision.Platform.Localization;
using WinProvision.Gui.Shared;
using WinProvision.Gui.Shared.Search;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Gui.Features.ManagerIntegrity;
using WinProvision.Gui.Features.Settings;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Shared.Controls.Settings;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;

namespace WinProvision.Gui.Features.Managers;

/// <summary>Página Gerenciadores: lista com chave e estado, e uma página de preferências por gerenciador.</summary>
public partial class ManagersView : UserControl
{
    private ViewSearch.Panels? _search;

    public ISearchBoxPage Search => _search ??= new ViewSearch.Panels(Localizer.T("Search managers"), () => [Body]);

    private ManagerHealthRow? _open;
    private Action? _refreshOpen;
    private bool _integrityOpen;

    /// <summary>Integridade dos gerenciadores; nulo esconde a entrada na página.</summary>
    public ManagerIntegrityViewModel? Integrity { get; set; }

    public ManagersView()
    {
        InitializeComponent();
        BackButton.Click += (_, _) =>
        {
            if (_open is null && !_integrityOpen)
                BackRequested?.Invoke();
            else
                ShowHome();
        };
        DataContextChanged += (_, _) => ShowHome();
    }

    /// <summary>Voltar a partir da lista de gerenciadores.</summary>
    public event Action? BackRequested;

    private ManagersViewModel? Model => DataContext as ManagersViewModel;

    /// <summary>Lista de gerenciadores (chamada também ao entrar na página).</summary>
    public void ShowHome()
    {
        if (Model is not { } model)
            return;

        _open = null;
        _refreshOpen = null;
        _integrityOpen = false;
        TitleText.Text = Localizer.T("Package manager preferences (managers)");
        Body.Children.Clear();

        for (var i = 0; i < model.Managers.Count; i++)
        {
            var row = model.Managers[i];
            var badge = new StatusBadge { HorizontalAlignment = HorizontalAlignment.Right };
            var toggle = new ToggleSwitch
            {
                OnContent = "",
                OffContent = "",
                IsChecked = row.IsEnabled,
                HorizontalAlignment = HorizontalAlignment.Right,
            };

            void Apply()
            {
                (badge.Text, badge.Severity) = row.Badge;
                AutomationProperties.SetName(toggle, $"{row.DisplayName}, {badge.Text}");
            }

            Apply();
            row.PropertyChanged += (_, _) => Apply();
            toggle.IsCheckedChanged += (_, _) =>
            {
                model.SetEnabled(row, toggle.IsChecked == true);
                Apply();
            };

            var card = Card(row.DisplayName, Description(row.ProviderId),
                new StackPanel { Spacing = 4, Children = { toggle, badge } }, i, model.Managers.Count);
            card.HeaderIcon = ProviderIcons.PathFor(row.ProviderId) is null
                ? Icon("icon:object.archive", 24)
                : new ProviderIcon { ProviderId = row.ProviderId, Width = 24, Height = 24 };
            card.IsClickEnabled = true;
            card.Click += (_, _) => Open(row);
            Body.Children.Add(card);
        }

        if (Integrity is not null)
        {
            var integrity = Card(Localizer.T("Manager health"),
                Localizer.T("History of each manager's listings, with failures and repair."), null, 0, 1);
            integrity.HeaderIcon = Icon("icon:object.code", 24);
            integrity.IsClickEnabled = true;
            integrity.Click += (_, _) => OpenIntegrity();
            Body.Children.Add(integrity);
        }

        _search?.Refresh();
    }

    private void OpenIntegrity()
    {
        if (Integrity is not { } integrity)
            return;

        _integrityOpen = true;
        TitleText.Text = Localizer.T("Manager health");
        Body.Children.Clear();
        Body.Children.Add(new ManagerIntegrityPanel(integrity));
        _search?.Refresh();
    }

    /// <summary>Abre as preferências de um gerenciador pelo id do provedor.</summary>
    public void OpenManager(string providerId)
    {
        if (Model?.Managers.FirstOrDefault(row => row.ProviderId == providerId) is { } found)
            Open(found);
    }

    private void Open(ManagerHealthRow row)
    {
        if (Model is not { } model)
            return;

        _integrityOpen = false;
        _open = row;
        model.SelectedManager = row;
        var id = row.ProviderId;
        var name = row.DisplayName;
        TitleText.Text = string.Format(Localizer.T("Settings for {0}"), name);
        Body.Children.Clear();

        var extras = new StackPanel { IsEnabled = row.IsEnabled };
        var enable = Toggle(string.Format(Localizer.T("Enable {0}"), name), row.IsEnabled, value =>
        {
            if (value == row.IsEnabled)
                return;

            model.SetEnabled(row, value);
            extras.IsEnabled = value;
            _refreshOpen?.Invoke();
        });
        Body.Children.Add(enable);

        // Estado
        Body.Children.Add(Heading(string.Format(Localizer.T("Status of {0}"), name)));
        var statusTitle = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var statusMessage = new SelectableTextBlock { Opacity = 0.85, TextWrapping = TextWrapping.Wrap };
        var badge = new StatusBadge();
        var repair = new Button { Content = string.Format(Localizer.T("Install or repair {0}"), name), Command = row.RepairCommand };
        var statusCard = Card(string.Empty, null, badge, 0, 2);
        statusCard.Header = new StackPanel { Spacing = 4, Children = { statusTitle, statusMessage, repair } };
        Body.Children.Add(statusCard);

        var pathText = new SelectableTextBlock { FontFamily = new FontFamily("Cascadia Mono,Consolas"), TextWrapping = TextWrapping.Wrap };
        var copy = IconButton("icon:action.copy", Localizer.T("Copy path"));
        copy.Click += async (_, _) =>
        {
            if (row.Info.ExecutablePath is { } path && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(path);
        };
        var pathCard = Card(Localizer.T("Current executable file:"), null, copy, 1, 2);
        pathCard.Description = pathText;
        Body.Children.Add(pathCard);
        AddCustomPathCard(model, row, name);

        _refreshOpen = () =>
        {
            (badge.Text, badge.Severity) = row.Badge;
            (statusTitle.Text, statusMessage.Text) = badge.Text switch
            {
                _ when badge.Text == Localizer.T("Disabled") => (string.Format(Localizer.T("{0} is disabled"), name), string.Format(Localizer.T("Enable it to install packages for {0}."), name)),
                _ when badge.Text == Localizer.T("Ready") => (string.Format(Localizer.T("{0} is enabled and ready to use"), name), string.Format(Localizer.T("{0} version: {1}"), name, row.Info.Version)),
                _ when badge.Text == Localizer.T("Failed") => (string.Format(Localizer.T("Could not load {0}"), name), row.StatusText + " " + Localizer.T("See the logs for more details.")),
                _ when badge.Text == Localizer.T("Not found") => (string.Format(Localizer.T("{0} was not found!"), name), string.Format(Localizer.T("You may need to install {0} to use it in WinProvision Store."), name)),
                _ => (Localizer.T("Please wait..."), string.Empty),
            };
            statusMessage.IsVisible = !string.IsNullOrEmpty(statusMessage.Text);
            repair.IsVisible = badge.Text == Localizer.T("Failed") || badge.Text == Localizer.T("Not found");
            pathText.Text = row.Info.ExecutablePath ?? string.Format(Localizer.T("The {0} executable was not found"), name);
        };
        _refreshOpen();
        row.PropertyChanged += (_, _) =>
        {
            if (ReferenceEquals(_open, row))
                _refreshOpen?.Invoke();
        };

        extras.Children.Add(Heading(string.Format(Localizer.T("Default installation options for {0} packages (managers)"), name)));
        AddInstallDefaults(extras, id);

        extras.Children.Add(Heading(string.Format(Localizer.T("Settings for {0}"), name)));
        if (id != ProviderIds.MicrosoftStore)
            extras.Children.Add(SourcesCard(model, id, name));

        extras.Children.Add(Toggle(string.Format(Localizer.T("Ignore {0} packages when notifying updates"), name),
            ManagerPreferencesStore.Get(id).IgnoreNotifications,
            value => ManagerPreferencesStore.Update(id, p => p with { IgnoreNotifications = value })));

        if (id == ProviderIds.WinGet)
            AddWinGetOptions(extras, model, row);

        extras.Children.Add(Heading(Localizer.T("Update security")));
        AddMinimumAgeCards(extras, model, id, name);
        Body.Children.Add(extras);

        Body.Children.Add(Heading(Localizer.T("Related settings")));
        var logs = Card(string.Format(Localizer.T("View {0} logs (managers)"), name), null, null, 0, 1);
        logs.HeaderIcon = Icon("icon:object.code", 24);
        logs.IsClickEnabled = true;
        logs.Click += (_, _) => model.OpenLogs();
        Body.Children.Add(logs);
        _search?.Refresh();
    }

    /// <summary>Idade mínima própria do gerenciador, que vale no lugar da global. Sem data de lançamento, fica desativada.</summary>
    private static void AddMinimumAgeCards(StackPanel panel, ManagersViewModel model, string id, string name)
    {
        var support = model.GetReleaseDateSupport(id);
        var choices = ManagersViewModel.MinimumAgeChoices;
        var age = new ComboCard
        {
            Text = Localizer.T("Minimum age of updates"),
            Description = support switch
            {
                ReleaseDateSupport.No => string.Format(Localizer.T("{0} does not report package release dates, so this option has no effect"), name),
                ReleaseDateSupport.Partial => string.Format(Localizer.T("{0} reports the release date of only some packages; the minimum age applies only to them"), name),
                _ => Localizer.T("Overrides the global minimum age for this manager"),
            },
            ItemsSource = choices,
            SelectedItem = choices[0],
            IsEnabled = support != ReleaseDateSupport.No,
        };
        var days = new TextCard { Text = Localizer.T("Custom minimum age (days)"), Placeholder = Localizer.T("From 0 to 365"), IsVisible = false, IsEnabled = support != ReleaseDateSupport.No };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, IsVisible = false };
        panel.Children.Add(age);
        panel.Children.Add(days);
        panel.Children.Add(note);

        var loading = true;
        async Task Save()
        {
            if (loading || age.SelectedItem is not SettingsChoice choice)
                return;

            days.IsVisible = choice.Value == "custom";
            var error = await model.SetMinimumUpdateAgeAsync(id, choice.Value, days.Value);
            note.Text = error ?? Localizer.T("Minimum age saved.");
            note.IsVisible = true;
        }

        _ = LoadAsync();
        async Task LoadAsync()
        {
            var (saved, savedDays) = await model.GetMinimumUpdateAgeAsync(id);
            age.SelectedItem = choices.FirstOrDefault(choice => choice.Value == saved) ?? choices[0];
            days.Value = savedDays;
            days.IsVisible = saved == "custom";
            loading = false;
        }

        age.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboCard.SelectedItemProperty)
                _ = Save();
        };
        days.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextCard.ValueProperty)
                _ = Save();
        };
    }

    private static void AddInstallDefaults(StackPanel panel, string id)
    {
        InstallOptions Current() => ManagerPreferencesStore.Get(id).InstallDefaults ?? InstallOptions.Default;
        void Save(Func<InstallOptions, InstallOptions> change)
        {
            var next = change(Current());
            ManagerPreferencesStore.Update(id, p => p with { InstallDefaults = next == InstallOptions.Default ? null : next });
        }

        panel.Children.Add(Toggle(Localizer.T("Interactive installation"), !Current().Silent, v => Save(o => o with { Silent = !v })));
        panel.Children.Add(Toggle(Localizer.T("Force installation"), Current().Force, v => Save(o => o with { Force = v })));

        string[] scopes = [Localizer.T("Default"), Localizer.T("Current user"), Localizer.T("Entire machine")];
        var scope = new ComboCard
        {
            Text = Localizer.T("Installation scope"),
            ItemsSource = scopes,
            SelectedItem = scopes[Current().Scope switch { PackageScope.User => 1, PackageScope.Machine => 2, _ => 0 }],
        };
        scope.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboCard.SelectedItemProperty && Array.IndexOf(scopes, scope.SelectedItem) is var i and >= 0)
                Save(o => o with { Scope = i switch { 1 => PackageScope.User, 2 => PackageScope.Machine, _ => PackageScope.Default } });
        };
        panel.Children.Add(scope);

        var arguments = new TextCard { Text = Localizer.T("Custom arguments"), Value = Current().CustomArguments };
        arguments.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextCard.ValueProperty)
                Save(o => o with { CustomArguments = string.IsNullOrWhiteSpace(arguments.Value) ? null : arguments.Value.Trim() });
        };
        panel.Children.Add(arguments);
    }

    /// <summary>Caminho personalizado do executável; só aparece quando a permissão dos Direitos de administrador está ligada.</summary>
    private void AddCustomPathCard(ManagersViewModel model, ManagerHealthRow row, string name)
    {
        if (row.ProviderId is ProviderIds.MicrosoftStore or ProviderIds.InstallerPackages)
            return;

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, IsVisible = false };
        var card = new TextCard { Text = string.Format(Localizer.T("Custom executable path for {0}"), name), Placeholder = "C:\\...\\executável.exe", IsVisible = false };
        var pick = new ButtonCard { Text = string.Format(Localizer.T("Choose the {0} executable"), name), ButtonText = Localizer.T("Select"), IsVisible = false };
        var reset = new ButtonCard { Text = Localizer.T("Back to the default executable"), ButtonText = Localizer.T("Restore"), IsVisible = false };
        Body.Children.Add(card);
        Body.Children.Add(pick);
        Body.Children.Add(reset);
        Body.Children.Add(note);

        async Task Apply(string? path)
        {
            var error = await model.SetCustomPathAsync(row.ProviderId, path);
            note.Text = error ?? (string.IsNullOrEmpty(path) ? Localizer.T("Using the default executable.") : Localizer.T("Path saved."));
            note.IsVisible = true;
            await Load();
        }

        async Task Load()
        {
            var (allowed, current) = await model.GetCustomPathAsync(row.ProviderId);
            card.IsVisible = pick.IsVisible = reset.IsVisible = allowed;
            if (allowed && card.Value != current)
                card.Value = current;
        }

        card.PropertyChanged += async (_, e) =>
        {
            if (e.Property == TextCard.ValueProperty && card.IsVisible)
            {
                var (_, saved) = await model.GetCustomPathAsync(row.ProviderId);
                if ((card.Value ?? string.Empty) != saved)
                    await Apply(card.Value);
            }
        };
        pick.ButtonClick += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
                return;

            var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = string.Format(Localizer.T("Choose the {0} executable"), name),
                AllowMultiple = false,
                FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(Localizer.T("Executables")) { Patterns = ["*.exe"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
                await Apply(path);
        };
        reset.ButtonClick += async (_, _) => await Apply(null);
        _ = Load();
    }

    private static void AddWinGetOptions(StackPanel panel, ManagersViewModel model, ManagerHealthRow row)
    {
        string[] tools = [Localizer.T("Default"), "Pinget"];
        var tool = new ComboCard
        {
            Text = Localizer.T("WinGet command-line tool"),
            ItemsSource = tools,
            SelectedItem = tools[ManagerPreferencesStore.Get(row.ProviderId).UsePinget ? 1 : 0],
        };
        tool.PropertyChanged += async (_, e) =>
        {
            if (e.Property != ComboCard.SelectedItemProperty)
                return;

            ManagerPreferencesStore.Update(row.ProviderId, p => p with { UsePinget = Equals(tool.SelectedItem, "Pinget") });
            await model.RefreshAsync();
            model.NotifyManagersChanged();
        };
        panel.Children.Add(tool);
        // Mesmas três opções do UniGetUI. Padrão: API COM primeiro e WinGet CLI em caso de falha.
        string?[] policies = [null, "Enabled", "Disabled"];
        string[] labels = [Localizer.T("Default"), Localizer.T("Enabled"), Localizer.T("Disabled")];
        var comApi = new ComboCard
        {
            Text = Localizer.T("WinGet COM API"),
            ItemsSource = labels,
            SelectedItem = labels[Math.Max(0, Array.IndexOf(policies, ManagerPreferencesStore.Get(row.ProviderId).ComApi))],
        };
        comApi.PropertyChanged += async (_, e) =>
        {
            if (e.Property != ComboCard.SelectedItemProperty)
                return;

            var index = Array.IndexOf(labels, comApi.SelectedItem as string);
            ManagerPreferencesStore.Update(row.ProviderId, p => p with { ComApi = policies[Math.Max(0, index)] });
            await model.RefreshAsync();
            model.NotifyManagersChanged();
        };
        panel.Children.Add(comApi);
        panel.Children.Add(new ButtonCard
        {
            Text = Localizer.T("Reset WinGet (may help if no package is listed)"),
            ButtonText = Localizer.T("Reset"),
            Command = row.RepairCommand,
        });
        var saved = ManagerPreferencesStore.Get(row.ProviderId);
        panel.Children.Add(Toggle(Localizer.T("Force the install location when updating packages with a custom location"), saved.ForceLocationOnUpdate,
            value => ManagerPreferencesStore.Update(row.ProviderId, p => p with { ForceLocationOnUpdate = value })));
        panel.Children.Add(Toggle(Localizer.T("Download the full package manifest together with the installer"), saved.DownloadFullManifest,
            value => ManagerPreferencesStore.Update(row.ProviderId, p => p with { DownloadFullManifest = value })));

        var attempts = new TextCard
        {
            Text = Localizer.T("Stop offering an update that never applies after this number of attempts"),
            Placeholder = StuckUpgradeStore.DefaultThreshold.ToString(CultureInfo.InvariantCulture),
            Value = saved.StuckUpgradeThreshold?.ToString(CultureInfo.InvariantCulture) ?? "",
        };
        attempts.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextCard.ValueProperty)
                return;

            // Vazio volta ao padrão; o que não for um número de 1 a 99 desfaz a digitação.
            var current = ManagerPreferencesStore.Get(row.ProviderId).StuckUpgradeThreshold;
            var text = attempts.Value?.Trim() ?? "";
            int? chosen = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 99 ? number : null;
            if (chosen is null && text.Length > 0)
            {
                attempts.Value = current?.ToString(CultureInfo.InvariantCulture) ?? "";
                return;
            }

            if (chosen == current)
                return;
            ManagerPreferencesStore.Update(row.ProviderId, p => p with { StuckUpgradeThreshold = chosen });
            model.NotifyManagersChanged();
        };
        panel.Children.Add(attempts);
    }

    private static SettingsCard SourcesCard(ManagersViewModel model, string id, string name)
    {
        var list = new ItemsControl
        {
            ItemsSource = model.Sources,
            ItemTemplate = new FuncDataTemplate<SourceRow>((source, _) =>
            {
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,Auto,Auto"), MinHeight = 32 };
                if (source is null)
                    return grid;

                var delete = IconButton("icon:action.delete", Localizer.T("Remove source"));
                delete.Click += async (_, _) => await model.RemoveSourceAsync(source);
                grid.Children.Add(new TextBlock { Text = source.Name, VerticalAlignment = VerticalAlignment.Center });
                var address = new SelectableTextBlock { Text = source.Url, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(address, 1);
                grid.Children.Add(address);
                if (id == ProviderIds.InstallerPackages)
                {
                    var unsigned = new CheckBox { Content = Localizer.T("Allow unsigned installers"), IsChecked = source.IsTrusted, Margin = new Thickness(8, 0) };
                    ToolTip.SetTip(unsigned, Localizer.T("Only for sources you control: Windows cannot tell who made an unsigned installer."));
                    unsigned.IsCheckedChanged += async (_, _) => await model.SetSourceTrustedAsync(source, unsigned.IsChecked == true);
                    Grid.SetColumn(unsigned, 2);
                    grid.Children.Add(unsigned);
                }

                Grid.SetColumn(delete, 3);
                grid.Children.Add(delete);
                return grid;
            }),
        };

        (string Name, string Url)[] known = id == ProviderIds.WinGet
            ? [("winget", "https://cdn.winget.microsoft.com/cache"), ("msstore", "https://storeedgefd.dsp.mp.microsoft.com/v9.0")]
            : id == ProviderIds.InstallerPackages ? []
            : id == ProviderIds.Chocolatey ? [("chocolatey", "https://community.chocolatey.org/api/v2/")]
            : [("PoshTestGallery", "https://www.poshtestgallery.com/api/v2")];
        var sourceName = new TextBox { PlaceholderText = Localizer.T("Source name") };
        var sourceUrl = new TextBox { PlaceholderText = Localizer.T(id == ProviderIds.InstallerPackages ? "Folder with .exe and .msi files, or the https address of a feed" : "Source URL") };
        var choice = new ComboBox
        {
            ItemsSource = new[] { "Outra" }.Concat(known.Select(k => k.Name)).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsVisible = known.Length > 0,
        };
        choice.SelectionChanged += (_, _) =>
        {
            var index = choice.SelectedIndex - 1;
            (sourceName.Text, sourceUrl.Text) = index >= 0 ? (known[index].Name, known[index].Url) : (string.Empty, string.Empty);
            sourceName.IsEnabled = sourceUrl.IsEnabled = index < 0;
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var confirm = new Button { Content = Localizer.T("Add"), Classes = { "accent" } };
        var cancel = new Button { Content = Localizer.T("Cancel") };
        var form = new StackPanel
        {
            Spacing = 8,
            IsVisible = false,
            Children =
            {
                choice, sourceName, sourceUrl, error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, confirm } },
            },
        };
        var addButton = new Button { Content = Localizer.T("Add source") };
        var reload = IconButton("icon:action.refresh", Localizer.T("Reload sources (managers)"));
        reload.Command = model.LoadSourcesCommand;
        addButton.Click += (_, _) => form.IsVisible = true;
        cancel.Click += (_, _) =>
        {
            form.IsVisible = false;
            choice.SelectedIndex = 0;
        };
        confirm.Click += async (_, _) =>
        {
            var newName = sourceName.Text?.Trim() ?? string.Empty;
            var address = sourceUrl.Text?.Trim() ?? string.Empty;
            error.Text = newName.Length == 0 ? Localizer.T("Enter a name for the new source (managers)")
                : !Uri.TryCreate(address, UriKind.Absolute, out _) ? Localizer.T("Enter the full source URL, including the protocol (for example https://)")
                : null;
            error.IsVisible = error.Text is not null;
            if (error.IsVisible)
                return;

            form.IsVisible = false;
            choice.SelectedIndex = 0;
            await model.AddSourceAsync(newName, address);
        };

        _ = model.LoadSourcesAsync();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { addButton, reload } };
        var card = Card(string.Format(Localizer.T("Manage {0} sources (managers)"), name), null, header, 0, 1);
        card.Description = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { list, form } };
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    private static SettingsCard Card(string header, string? description, Control? content, int index, int count)
    {
        var top = index == 0 ? 8 : 0;
        var bottom = index == count - 1 ? 8 : 0;
        var card = new SettingsCard
        {
            Header = header,
            Content = content,
            CornerRadius = new CornerRadius(top, top, bottom, bottom),
            BorderThickness = new Thickness(1, index == 0 ? 1 : 0, 1, 1),
        };
        if (description is not null)
            card.Description = description;
        return card;
    }

    private static ToggleCard Toggle(string text, bool value, Action<bool> changed)
    {
        var card = new ToggleCard { Text = text, IsChecked = value };
        card.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleCard.IsCheckedProperty)
                changed(card.IsChecked);
        };
        return card;
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Thickness(28, 24, 4, 8) };

    private static SvgIcon Icon(string name, double size) => new() { Path = name, Width = size, Height = size };

    private static Button IconButton(string icon, string label)
    {
        var button = new Button { Content = Icon(icon, 16), Padding = new Thickness(6), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        return button;
    }

    private static string Description(string id) => id switch
    {
        ProviderIds.WinGet => Localizer.T("Official Microsoft package manager, with well-known libraries and programs."),
        ProviderIds.MicrosoftStore => Localizer.T("Apps from the official Windows store."),
        ProviderIds.Chocolatey => Localizer.T("The classic package manager for Windows."),
        ProviderIds.WindowsPowerShell => Localizer.T("Modules and scripts from the PowerShell Gallery for Windows PowerShell 5.x."),
        ProviderIds.PowerShell7 => Localizer.T("Modules and scripts from the PowerShell Gallery for PowerShell 7.x."),
        ProviderIds.InstallerPackages => Localizer.T("Your own .exe and .msi installers, published in a folder or on an https server. Add a source to see its packages."),
        _ => id,
    };
}
