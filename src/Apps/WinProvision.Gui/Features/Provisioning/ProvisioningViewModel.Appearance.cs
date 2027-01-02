using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Miniatura de uma imagem do perfil; <c>Path</c> é nulo quando a imagem é remota ou não existe.</summary>
public sealed record WallpaperThumb(string Name, string? Path, bool IsCurrent, IRelayCommand Select, IRelayCommand Remove);

public sealed record AccentSwatch(string Hex, bool IsSelected, IRelayCommand Select);

/// <summary>Aba 2: papel de parede, tema e os valores que o <see cref="DesktopPreviewCanvas"/> desenha.</summary>
public sealed partial class ProvisioningViewModel
{
    private const string WindowsAccent = "#0078D4";
    private static readonly string[] AccentPalette = [WindowsAccent, "#1F4E8C", "#9A4FBF", "#00897B", "#D86C0C", "#E03434"];

    // Todas as imagens da sessão: no modo Único o perfil grava só a atual, sem descartar as outras.
    private List<WallpaperItem> _images = [];
    private bool _isSlideshow;
    private int _slide;

    public ObservableCollection<WallpaperThumb> Thumbs { get; } = [];

    public ObservableCollection<AccentSwatch> Accents { get; } = [];

    private WallpaperSection? Wall => SelectedProfile.Profile.Appearance.Wallpaper;

    private ThemeSection? Theme => SelectedProfile.Profile.Appearance.Theme;

    public bool IsSlideshow
    {
        get => _isSlideshow;
        set
        {
            if (value == _isSlideshow)
                return;
            _isSlideshow = value;
            if (!value && _images.Count > 1)
            {
                _images = [_images[_slide]];
                _slide = 0;
            }
            SaveWallpaper();
        }
    }

    public bool IsSingle
    {
        get => !_isSlideshow;
        set
        {
            if (value)
                IsSlideshow = false;
            else
                OnPropertyChanged();
        }
    }

    public bool HasSlides => _isSlideshow && _images.Count > 1;

    public bool HasImages => _images.Count > 0;

    public string SlideLabel => _images.Count == 0 ? "" : $"{_slide + 1} / {_images.Count}";

    public string? PreviewImagePath => _images.Count == 0 ? null : LocalPath(_images[_slide]);

    public string PreviewCaption => _images.Count == 0 ? Localizer.T("No image selected")
        : PreviewImagePath is null ? ImageName(_images[_slide]) : "";

    public decimal? IntervalMinutes
    {
        get => Wall?.SlideshowIntervalMinutes ?? WallpaperSection.DefaultIntervalMinutes;
        set
        {
            if (value is null || value == IntervalMinutes)
                return;
            EnsureWallpaper().SlideshowIntervalMinutes = (int)Math.Clamp(value.Value, 1, 10080);
            SaveWallpaper();
        }
    }

    public bool Shuffle
    {
        get => Wall?.Shuffle ?? false;
        set
        {
            if (value == Shuffle)
                return;
            EnsureWallpaper().Shuffle = value;
            SaveWallpaper();
        }
    }

    /// <summary>Índice na ordem de <see cref="WallpaperFit"/>.</summary>
    public int FitIndex
    {
        get => (int)(Wall?.Fit ?? WallpaperFit.Fill);
        set
        {
            if (value < 0 || value == FitIndex)
                return;
            EnsureWallpaper().Fit = (WallpaperFit)value;
            SaveWallpaper();
        }
    }

    public WallpaperFit Fit => (WallpaperFit)FitIndex;

    public bool LockChanges
    {
        get => Wall?.LockChanges ?? false;
        set
        {
            if (value == LockChanges)
                return;
            EnsureWallpaper().LockChanges = value;
            SaveWallpaper();
        }
    }

    public bool IsSystemDark { get => Theme?.SystemMode == ThemeMode.Dark; set => SetSystem(ThemeMode.Dark, value); }

    public bool IsSystemLight { get => Theme?.SystemMode == ThemeMode.Light; set => SetSystem(ThemeMode.Light, value); }

    public bool IsAppsDark { get => Theme?.AppsMode == ThemeMode.Dark; set => SetApps(ThemeMode.Dark, value); }

    public bool IsAppsLight { get => Theme?.AppsMode == ThemeMode.Light; set => SetApps(ThemeMode.Light, value); }

    // ---- Tema do seletor segmentado (Claro / Escuro / Sistema): vale para o sistema e para os aplicativos ----

    public bool IsThemeLight { get => IsSystemLight && IsAppsLight; set => SetBothThemes(ThemeMode.Light, value); }

    public bool IsThemeDark { get => IsSystemDark && IsAppsDark; set => SetBothThemes(ThemeMode.Dark, value); }

    /// <summary>"Sistema": o perfil não força nem claro nem escuro.</summary>
    public bool IsThemeSystem { get => !IsThemeLight && !IsThemeDark; set => SetBothThemes(ThemeMode.SystemDefault, value); }

    private void SetBothThemes(ThemeMode mode, bool on)
    {
        if (!on)
        {
            RaiseAppearance();
            return;
        }

        var theme = EnsureTheme();
        theme.SystemMode = mode;
        theme.AppsMode = mode;
        SaveTheme();
    }

    /// <summary>0 não alterar, 1 sim, 2 não.</summary>
    public int TransparencyIndex
    {
        get => Index(Theme?.EnableTransparency);
        set
        {
            // O ComboBox passa por -1 enquanto é montado.
            if (value < 0 || value == TransparencyIndex)
                return;
            EnsureTheme().EnableTransparency = Choice(value);
            SaveTheme();
        }
    }

    // ---- Cores do Canvas (tema não definido aparece como escuro) ----

    public string AccentPreview => Theme?.AccentColorHex ?? WindowsAccent;

    public string TaskbarColor => IsSystemLight
        ? IsWindows10Target ? "#EEEEEE" : "#F3F3F3"
        : IsWindows10Target ? "#101010" : "#202020";

    public string TaskbarForeground => IsSystemLight ? "#1A1A1A" : "#FFFFFF";

    public double TaskbarOpacity => Theme?.EnableTransparency == true ? 0.85 : 1;

    public string WindowColor => IsAppsLight ? "#FBFBFB" : "#2B2B2B";

    public string WindowForeground => IsAppsLight ? "#1A1A1A" : "#FFFFFF";

    partial void ShowAppearance()
    {
        _images = [.. Wall?.Items ?? []];
        _isSlideshow = Wall?.Mode == WallpaperMode.Slideshow;
        _slide = 0;
        // Uma escolha em andamento era do perfil anterior.
        _oemRequest++;
        RaiseAppearance();
    }

    [RelayCommand]
    private void NextSlide() => GoToSlide(_slide + 1);

    [RelayCommand]
    private void PreviousSlide() => GoToSlide(_slide - 1);

    private void GoToSlide(int index)
    {
        if (_images.Count == 0)
            return;
        _slide = (index % _images.Count + _images.Count) % _images.Count;
        // No modo Único a imagem escolhida é a que o perfil grava.
        if (!_isSlideshow && Wall is not null)
            SaveWallpaper();
        else
            RaiseAppearance();
    }

    [RelayCommand]
    private async Task AddImageFileAsync()
    {
        if (PickOpen is null || await PickOpen(["*.jpg", "*.jpeg", "*.png", "*.bmp"]) is not { Length: > 0 } path)
            return;

        AddImageFile(path);
    }

    public void AddImageFile(string path)
    {
        WallpaperItem? item = null;
        if (Try(() => item = _library.ImportImage(SelectedProfile, path)))
            AddImage(item!);
    }

    [RelayCommand]
    private async Task AddRemoteImageAsync()
    {
        if (Prompt is null
            || await Prompt(Localizer.T("Remote image"), Localizer.T("Repository file (owner/repo/path[@ref])"), "") is not { } text
            || string.IsNullOrWhiteSpace(text))
            return;

        AddImage(new WallpaperItem { RemoteRef = text.Trim() });
    }

    public void AddImage(WallpaperItem item)
    {
        // O backend decide se a referência é aceitável.
        var probe = ProvisioningLibrary.NewProfile("probe");
        probe.Appearance.Wallpaper = new WallpaperSection { Mode = WallpaperMode.Single, Items = [item] };
        var errors = ProvisioningProfileValidator.Validate(probe);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        EnsureWallpaper();
        if (_isSlideshow)
        {
            _images.Add(item);
            _slide = _images.Count - 1;
        }
        else
        {
            _images = [item];
            _slide = 0;
        }
        SaveWallpaper();
    }

    private void RemoveImage(WallpaperItem item)
    {
        _images.Remove(item);
        _slide = Math.Clamp(_slide, 0, Math.Max(0, _images.Count - 1));
        SaveWallpaper();
    }

    [RelayCommand]
    private void ToggleAccent(string hex)
    {
        var theme = EnsureTheme();
        theme.AccentColorHex = string.Equals(theme.AccentColorHex, hex, StringComparison.OrdinalIgnoreCase) ? null : hex;
        SaveTheme();
    }

    private void SetSystem(ThemeMode mode, bool on)
    {
        if (on == (Theme?.SystemMode == mode))
        {
            RaiseAppearance();
            return;
        }

        EnsureTheme().SystemMode = on ? mode : ThemeMode.SystemDefault;
        SaveTheme();
    }

    private void SetApps(ThemeMode mode, bool on)
    {
        if (on == (Theme?.AppsMode == mode))
        {
            RaiseAppearance();
            return;
        }

        EnsureTheme().AppsMode = on ? mode : ThemeMode.SystemDefault;
        SaveTheme();
    }

    private WallpaperSection EnsureWallpaper() => SelectedProfile.Profile.Appearance.Wallpaper ??= new WallpaperSection();

    private ThemeSection EnsureTheme() => SelectedProfile.Profile.Appearance.Theme ??= new ThemeSection();

    private void SaveWallpaper()
    {
        var section = EnsureWallpaper();
        section.Mode = _images.Count == 0 ? WallpaperMode.None : _isSlideshow ? WallpaperMode.Slideshow : WallpaperMode.Single;
        section.Items = _images.Count == 0 ? [] : _isSlideshow ? [.. _images] : [_images[_slide]];
        Edited();
        RaiseAppearance();
    }

    private void SaveTheme()
    {
        Edited();
        RaiseAppearance();
    }

    private string? LocalPath(WallpaperItem item)
    {
        if (item.RelativePath is not { } relative || !ProvisioningProfileValidator.IsSafeRelativePath(relative))
            return null;
        var full = Path.GetFullPath(relative, _library.Directory);
        return File.Exists(full) ? full : null;
    }

    private static string ImageName(WallpaperItem item) =>
        item.FileName ?? (item.RelativePath ?? item.RemoteRef ?? "").Split('/', '\\')[^1];

    private void RaiseAppearance()
    {
        Thumbs.Clear();
        for (var i = 0; i < _images.Count; i++)
        {
            var (index, item) = (i, _images[i]);
            Thumbs.Add(new(ImageName(item), LocalPath(item), i == _slide,
                new RelayCommand(() => GoToSlide(index)), new RelayCommand(() => RemoveImage(item))));
        }

        Accents.Clear();
        foreach (var hex in AccentPalette)
            Accents.Add(new(hex, string.Equals(Theme?.AccentColorHex, hex, StringComparison.OrdinalIgnoreCase), new RelayCommand(() => ToggleAccent(hex))));

        MarkSelectedWallpaper();

        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(IsSlideshow), nameof(IsSingle), nameof(HasSlides), nameof(SlideLabel), nameof(PreviewImagePath),
                nameof(PreviewCaption), nameof(IntervalMinutes), nameof(Shuffle), nameof(FitIndex), nameof(Fit), nameof(LockChanges),
                nameof(IsThemeLight), nameof(IsThemeDark), nameof(IsThemeSystem), nameof(IsSystemDark), nameof(IsSystemLight), nameof(IsAppsDark), nameof(IsAppsLight), nameof(TransparencyIndex),
                nameof(AccentPreview), nameof(TaskbarColor), nameof(TaskbarForeground), nameof(TaskbarOpacity),
                nameof(WindowColor), nameof(WindowForeground), nameof(HasImages),
                nameof(AlignmentIndex), nameof(SearchIndex), nameof(TaskViewIndex), nameof(WidgetsIndex), nameof(SecondsIndex),
                nameof(AutoHideIndex),
                nameof(TaskbarAlignmentPreview), nameof(WidgetsAlignment), nameof(WidgetsMargin),
                nameof(ShowPreviewWidgets), nameof(ShowPreviewTaskView), nameof(IsSearchIcon), nameof(IsSearchBox),
                nameof(IsSearchPill), nameof(ClockText), nameof(TaskbarMargin), nameof(PreviewWindowCornerRadius),
            ])
            OnPropertyChanged(name);
    }
}
