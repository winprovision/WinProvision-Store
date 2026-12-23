using System.Collections.ObjectModel;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Linha das listas de Recursos avançados.</summary>
public sealed record AdvancedRow(string Text, IRelayCommand Remove);

/// <summary>Associação comum pré-definida para evitar digitar ProgID manualmente.</summary>
public sealed record AssociationPreset(string Extension, string ApplicationName, string ProgId)
{
    public string Label => $"{Extension} → {ApplicationName}";
    public override string ToString() => Label;
}

/// <summary>Recursos avançados da aba Geral: sem item ou campo preenchido, o perfil não altera nada.</summary>
public sealed partial class ProvisioningViewModel
{
    private const int CustomTerminalIndex = 5;
    private static readonly string[] TerminalPresets = ["PowerShell", "WindowsPowerShell", "Cmd", "Wsl"];

    private static readonly string[] TerminalColorSchemePresets =
        ["Campbell", "Campbell Powershell", "One Half Dark", "One Half Light", "Solarized Dark", "Solarized Light", "Tango Dark", "Tango Light", "Vintage"];
    private static readonly string[] TerminalFontPresets =
        ["Cascadia Mono", "Cascadia Code", "Consolas", "JetBrains Mono", "Fira Code", "MesloLGS NF"];
    private static readonly int[] TerminalFontSizePresets = [10, 11, 12, 13, 14, 16, 18];

    private int _terminalIndex;
    private string _terminalCustom = "";
    private string _terminalScheme = "";
    private string _terminalFont = "";
    private decimal? _terminalFontSize;
    private bool _customTerminalScheme;
    private bool _customTerminalFont;
    private bool _customTerminalFontSize;

    [ObservableProperty] private string _newVariableName = "";
    [ObservableProperty] private string _newVariableValue = "";
    [ObservableProperty] private int _newVariableScopeIndex;
    [ObservableProperty] private string _variableWarning = "";

    [ObservableProperty] private string _newExtension = "";
    [ObservableProperty] private string _newProgId = "";
    [ObservableProperty] private AssociationPreset? _selectedAssociationPreset;
    [ObservableProperty] private string _associationWarning = "";

    public IReadOnlyList<AssociationPreset> AssociationPresets { get; } =
    [
        new(".pdf", "Microsoft Edge", "MSEdgePDF"),
        new(".pdf", "Google Chrome", "ChromeHTML"),
        new(".pdf", "Mozilla Firefox", "FirefoxHTML"),
        new(".txt", "Bloco de Notas", "txtfilelegacy"),
        new(".txt", "Notepad++", "Notepad++_file"),
        new(".txt", "VS Code", "VSCode.txt"),
        new(".log", "Notepad++", "Notepad++_file"),
        new(".json", "VS Code", "VSCode.json"),
        new(".xml", "VS Code", "VSCode.xml"),
        new(".md", "VS Code", "VSCode.md"),
        new(".yml", "VS Code", "VSCode.yml"),
        new(".zip", "7-Zip", "7-Zip.zip"),
        new(".7z", "7-Zip", "7-Zip.7z"),
        new(".rar", "7-Zip", "7-Zip.rar"),
        new(".mp4", "VLC Media Player", "VLC.mp4"),
        new(".mkv", "VLC Media Player", "VLC.mkv"),
        new(".mp3", "VLC Media Player", "VLC.mp3"),
    ];

    [ObservableProperty] private string _newDriveLetter = "Z:";
    [ObservableProperty] private string _newDrivePath = "";
    [ObservableProperty] private bool _newDrivePersistent = true;
    [ObservableProperty] private string _driveWarning = "";

    public IReadOnlyList<string> DriveLetters { get; } = [.. Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:")];

    public ObservableCollection<AdvancedRow> Variables { get; } = [];

    public ObservableCollection<AdvancedRow> Associations { get; } = [];

    public ObservableCollection<AdvancedRow> Drives { get; } = [];

    /// <summary>0 não alterar; PowerShell, Windows PowerShell, Prompt de Comando, WSL e outro.</summary>
    public int TerminalProfileIndex
    {
        get => _terminalIndex;
        set => EditTerminal(ref _terminalIndex, value < 0 ? _terminalIndex : value, nameof(TerminalProfileIndex), nameof(IsCustomTerminalProfile));
    }

    public bool IsCustomTerminalProfile => _terminalIndex == CustomTerminalIndex;

    public string TerminalCustomProfile
    {
        get => _terminalCustom;
        set => EditTerminal(ref _terminalCustom, value ?? "", nameof(TerminalCustomProfile));
    }

    public IReadOnlyList<string> TerminalSchemeOptions { get; } =
        [Localizer.T("Keep current"), .. TerminalColorSchemePresets, Localizer.T("Custom")];

    public IReadOnlyList<string> TerminalFontOptions { get; } =
        [Localizer.T("Keep current"), .. TerminalFontPresets, Localizer.T("Custom")];

    public IReadOnlyList<string> TerminalFontSizeOptions { get; } =
        [Localizer.T("Keep current"), .. TerminalFontSizePresets.Select(s => s.ToString(System.Globalization.CultureInfo.InvariantCulture)), Localizer.T("Custom")];

    public int TerminalSchemePresetIndex
    {
        get
        {
            if (_customTerminalScheme)
                return TerminalSchemeOptions.Count - 1;
            if (string.IsNullOrWhiteSpace(_terminalScheme))
                return 0;
            var match = Array.FindIndex(TerminalColorSchemePresets, s => s.Equals(_terminalScheme, StringComparison.OrdinalIgnoreCase));
            return match >= 0 ? match + 1 : TerminalSchemeOptions.Count - 1;
        }
        set
        {
            if (value < 0 || value >= TerminalSchemeOptions.Count)
                return;
            var customIndex = TerminalSchemeOptions.Count - 1;
            _customTerminalScheme = value == customIndex;
            if (value == 0)
                TerminalColorScheme = "";
            else if (!_customTerminalScheme)
                TerminalColorScheme = TerminalColorSchemePresets[value - 1];
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomTerminalScheme));
        }
    }

    public bool IsCustomTerminalScheme => _customTerminalScheme ||
        (!string.IsNullOrWhiteSpace(_terminalScheme) && !TerminalColorSchemePresets.Contains(_terminalScheme, StringComparer.OrdinalIgnoreCase));

    public int TerminalFontPresetIndex
    {
        get
        {
            if (_customTerminalFont)
                return TerminalFontOptions.Count - 1;
            if (string.IsNullOrWhiteSpace(_terminalFont))
                return 0;
            var match = Array.FindIndex(TerminalFontPresets, f => f.Equals(_terminalFont, StringComparison.OrdinalIgnoreCase));
            return match >= 0 ? match + 1 : TerminalFontOptions.Count - 1;
        }
        set
        {
            if (value < 0 || value >= TerminalFontOptions.Count)
                return;
            var customIndex = TerminalFontOptions.Count - 1;
            _customTerminalFont = value == customIndex;
            if (value == 0)
                TerminalFontFace = "";
            else if (!_customTerminalFont)
                TerminalFontFace = TerminalFontPresets[value - 1];
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomTerminalFont));
        }
    }

    public bool IsCustomTerminalFont => _customTerminalFont ||
        (!string.IsNullOrWhiteSpace(_terminalFont) && !TerminalFontPresets.Contains(_terminalFont, StringComparer.OrdinalIgnoreCase));

    public int TerminalFontSizePresetIndex
    {
        get
        {
            if (_customTerminalFontSize)
                return TerminalFontSizeOptions.Count - 1;
            if (_terminalFontSize is not { } size)
                return 0;
            var match = Array.IndexOf(TerminalFontSizePresets, (int)size);
            return match >= 0 ? match + 1 : TerminalFontSizeOptions.Count - 1;
        }
        set
        {
            if (value < 0 || value >= TerminalFontSizeOptions.Count)
                return;
            var customIndex = TerminalFontSizeOptions.Count - 1;
            _customTerminalFontSize = value == customIndex;
            if (value == 0)
                TerminalFontSize = null;
            else if (!_customTerminalFontSize)
                TerminalFontSize = TerminalFontSizePresets[value - 1];
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomTerminalFontSize));
        }
    }

    public bool IsCustomTerminalFontSize => _customTerminalFontSize ||
        (_terminalFontSize is { } size && !TerminalFontSizePresets.Contains((int)size));

    public string TerminalColorScheme
    {
        get => _terminalScheme;
        set => EditTerminal(ref _terminalScheme, value ?? "", nameof(TerminalColorScheme));
    }

    public string TerminalFontFace
    {
        get => _terminalFont;
        set => EditTerminal(ref _terminalFont, value ?? "", nameof(TerminalFontFace));
    }

    public decimal? TerminalFontSize
    {
        get => _terminalFontSize;
        set => EditTerminal(ref _terminalFontSize,
            value is { } size ? Math.Clamp(Math.Round(size), ProvisioningProfileValidator.MinFontSize, ProvisioningProfileValidator.MaxFontSize) : null,
            nameof(TerminalFontSize));
    }

    private void EditTerminal<T>(ref T field, T value, params string[] changed)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;

        var section = new TerminalSection
        {
            DefaultProfile = _terminalIndex switch
            {
                0 => null,
                CustomTerminalIndex => Text(_terminalCustom),
                _ => TerminalPresets[_terminalIndex - 1],
            },
            ColorScheme = Text(_terminalScheme),
            FontFace = Text(_terminalFont),
            FontSize = (int?)_terminalFontSize,
        };
        SelectedProfile.Profile.System.Terminal =
            section is { DefaultProfile: null, ColorScheme: null, FontFace: null, FontSize: null } ? null : section;
        Edited();
        foreach (var name in changed)
            OnPropertyChanged(name);

        static string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    [RelayCommand]
    private void AddVariable()
    {
        var item = new EnvironmentVariableItem
        {
            Name = NewVariableName.Trim(),
            Value = NewVariableValue,
            Scope = NewVariableScopeIndex == 1 ? EnvironmentScope.Machine : EnvironmentScope.User,
        };
        if (!IsValid(new() { System = { EnvironmentVariables = [item] } }))
        {
            VariableWarning = Localizer.T("Enter a name without '=' and a value. The Path variable is not accepted.");
            return;
        }

        var list = SelectedProfile.Profile.System.EnvironmentVariables ??= [];
        list.RemoveAll(v => v.Scope == item.Scope && string.Equals(v.Name, item.Name, StringComparison.OrdinalIgnoreCase));
        list.Add(item);
        NewVariableName = NewVariableValue = VariableWarning = "";
        SaveAdvancedLists();
    }

    [RelayCommand]
    private void AddAssociationPreset()
    {
        if (SelectedAssociationPreset is not { } preset)
            return;

        var item = new FileAssociationItem
        {
            Extension = preset.Extension,
            ProgId = preset.ProgId,
            ApplicationName = preset.ApplicationName,
        };
        if (!IsValid(new() { System = { FileAssociations = [item] } }))
        {
            AssociationWarning = Localizer.T("Enter an extension such as .txt and the ProgID of the program.");
            return;
        }

        Put(item);
        AssociationWarning = "";
        SaveAdvancedLists();
    }

    [RelayCommand]
    private void AddAssociation()
    {
        var item = new FileAssociationItem
        {
            Extension = ProvisioningProfileValidator.NormalizeExtension(NewExtension),
            ProgId = NewProgId.Trim(),
        };
        if (!IsValid(new() { System = { FileAssociations = [item] } }))
        {
            AssociationWarning = Localizer.T("Enter an extension such as .txt and the ProgID of the program.");
            return;
        }

        Put(item);
        NewExtension = NewProgId = AssociationWarning = "";
        SaveAdvancedLists();
    }

    private void Put(FileAssociationItem item)
    {
        var list = SelectedProfile.Profile.System.FileAssociations ??= [];
        list.RemoveAll(a => string.Equals(a.Extension, item.Extension, StringComparison.OrdinalIgnoreCase));
        list.Add(item);
    }

    [RelayCommand]
    private async Task ImportAssociationsAsync()
    {
        if (IsBusy || PickOpen is null || await PickOpen(["*.xml"]) is not { Length: > 0 } path)
            return;

        ImportAssociationsFile(path);
    }

    /// <summary>XML de <c>DISM /Export-DefaultAppAssociations</c>; os itens passam a fazer parte do perfil.</summary>
    public void ImportAssociationsFile(string path)
    {
        try
        {
            var (items, skipped) = DefaultAssociationsXml.Read(path);
            var valid = items.Where(item => IsValid(new() { System = { FileAssociations = [item] } })).ToList();
            foreach (var item in valid)
                Put(item);
            AssociationWarning = string.Format(Localizer.T("{0} association(s) imported, {1} skipped (protocols or incomplete entries)."),
                valid.Count, skipped + items.Count - valid.Count);
            SaveAdvancedLists();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            AssociationWarning = Localizer.T("This file is not a default associations XML exported by DISM.");
        }
    }

    [RelayCommand]
    private void AddDrive()
    {
        var item = new NetworkDriveItem { Letter = NewDriveLetter, Path = NewDrivePath.Trim(), Persistent = NewDrivePersistent };
        if (!IsValid(new() { System = { NetworkDrives = [item] } }))
        {
            DriveWarning = Localizer.T(@"Enter a path such as \\server\share.");
            return;
        }

        var list = SelectedProfile.Profile.System.NetworkDrives ??= [];
        list.RemoveAll(d => string.Equals(d.Letter, item.Letter, StringComparison.OrdinalIgnoreCase));
        list.Add(item);
        NewDrivePath = DriveWarning = "";
        SaveAdvancedLists();
    }

    private static bool IsValid(ProvisioningProfile probe)
    {
        probe.SchemaVersion = ProvisioningProfile.CurrentSchemaVersion;
        return ProvisioningProfileValidator.Validate(probe).Count == 0;
    }

    private void SaveAdvancedLists()
    {
        var profile = SelectedProfile.Profile;
        if (profile.System.EnvironmentVariables is { Count: 0 })
            profile.System.EnvironmentVariables = null;
        if (profile.System.FileAssociations is { Count: 0 })
            profile.System.FileAssociations = null;
        if (profile.System.NetworkDrives is { Count: 0 })
            profile.System.NetworkDrives = null;
        Edited();
        BuildAdvancedRows();
    }

    private void BuildAdvancedRows()
    {
        var profile = SelectedProfile.Profile;
        Fill(Variables, profile.System.EnvironmentVariables, v =>
            $"{v.Name} = {v.Value}  ({Localizer.T(v.Scope == EnvironmentScope.Machine ? "All users" : "Current user")})");
        Fill(Associations, profile.System.FileAssociations, a => $"{a.Extension} → {a.ApplicationName ?? a.ProgId}");
        Fill(Drives, profile.System.NetworkDrives, d =>
            $"{d.Letter} → {d.Path}{(d.Persistent ? $"  ({Localizer.T("Reconnect at sign-in")})" : "")}");

        void Fill<T>(ObservableCollection<AdvancedRow> rows, List<T>? items, Func<T, string> text)
        {
            rows.Clear();
            foreach (var item in items ?? [])
            {
                rows.Add(new(text(item), new RelayCommand(() =>
                {
                    items!.Remove(item);
                    SaveAdvancedLists();
                })));
            }
        }
    }

    private void ShowAdvanced()
    {
        var terminal = SelectedProfile.Profile.System.Terminal;
        var preset = Array.FindIndex(TerminalPresets, p => p.Equals(terminal?.DefaultProfile, StringComparison.OrdinalIgnoreCase));
        _terminalIndex = terminal?.DefaultProfile is null ? 0 : preset >= 0 ? preset + 1 : CustomTerminalIndex;
        _terminalCustom = _terminalIndex == CustomTerminalIndex ? terminal!.DefaultProfile! : "";
        _terminalScheme = terminal?.ColorScheme ?? "";
        _terminalFont = terminal?.FontFace ?? "";
        _terminalFontSize = terminal?.FontSize;
        _customTerminalScheme = !string.IsNullOrWhiteSpace(_terminalScheme) && !TerminalColorSchemePresets.Contains(_terminalScheme, StringComparer.OrdinalIgnoreCase);
        _customTerminalFont = !string.IsNullOrWhiteSpace(_terminalFont) && !TerminalFontPresets.Contains(_terminalFont, StringComparer.OrdinalIgnoreCase);
        _customTerminalFontSize = _terminalFontSize is { } sz && !TerminalFontSizePresets.Contains((int)sz);

        NewVariableName = NewVariableValue = NewExtension = NewProgId = NewDrivePath = "";
        VariableWarning = AssociationWarning = DriveWarning = "";
        BuildAdvancedRows();

        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(TerminalProfileIndex), nameof(IsCustomTerminalProfile), nameof(TerminalCustomProfile),
                nameof(TerminalColorScheme), nameof(TerminalFontFace), nameof(TerminalFontSize),
                nameof(TerminalSchemePresetIndex), nameof(IsCustomTerminalScheme),
                nameof(TerminalFontPresetIndex), nameof(IsCustomTerminalFont),
                nameof(TerminalFontSizePresetIndex), nameof(IsCustomTerminalFontSize),
            ])
            OnPropertyChanged(name);
    }
}
