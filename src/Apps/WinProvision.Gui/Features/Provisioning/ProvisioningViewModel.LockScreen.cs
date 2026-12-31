using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Tela de bloqueio do perfil. A imagem fica isolada das dicas para poder sair sem afetar o resto.</summary>
public sealed partial class ProvisioningViewModel
{
    private LockScreenSection? LockScreen => SelectedProfile.Profile.Appearance.LockScreen;

    public bool DisableLockScreenTips
    {
        get => LockScreen?.DisableTips == true;
        set
        {
            if (value != DisableLockScreenTips)
                EditLockScreen(section => section.DisableTips = value ? true : null);
        }
    }

    /// <summary>Uma seção vazia (<c>lockScreen: {}</c>) não altera nada.</summary>
    private static bool ChangesLockScreen(AppearanceSection appearance) =>
        appearance.LockScreen is { Image: not null } or { DisableTips: true };

    // ---- Imagem ----

    public bool HasLockScreenImage => LockScreen?.Image is not null;

    public string LockScreenImageName => LockScreen?.Image is { } image ? ImageName(image) : Localizer.T("Not configured");

    [RelayCommand]
    private async Task AddLockScreenFileAsync()
    {
        if (PickOpen is null || await PickOpen(["*.jpg", "*.jpeg", "*.png", "*.bmp"]) is not { Length: > 0 } path)
            return;

        AddLockScreenFile(path);
    }

    public void AddLockScreenFile(string path)
    {
        WallpaperItem? item = null;
        if (Try(() => item = _library.ImportImage(SelectedProfile, path)))
            SetLockScreenImage(item!);
    }

    [RelayCommand]
    private async Task AddRemoteLockScreenImageAsync()
    {
        if (Prompt is null
            || await Prompt(Localizer.T("Remote image"), Localizer.T("Repository file (owner/repo/path[@ref])"), "") is not { } text
            || string.IsNullOrWhiteSpace(text))
            return;

        SetLockScreenImage(new WallpaperItem { RemoteRef = text.Trim() });
    }

    [RelayCommand]
    private void RemoveLockScreenImage() => EditLockScreen(section => section.Image = null);

    private void SetLockScreenImage(WallpaperItem item)
    {
        // O backend decide se a referência é aceitável.
        var probe = ProvisioningLibrary.NewProfile("probe");
        probe.Appearance.LockScreen = new LockScreenSection { Image = item };
        var errors = ProvisioningProfileValidator.Validate(probe);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        EditLockScreen(section => section.Image = item);
    }

    // ---- Comum ----

    private void EditLockScreen(Action<LockScreenSection> change)
    {
        var appearance = SelectedProfile.Profile.Appearance;
        var section = appearance.LockScreen ?? new LockScreenSection();
        change(section);
        appearance.LockScreen = section is { Image: null, DisableTips: null } ? null : section;
        Edited();
        RaiseLockScreen();
    }

    private void RaiseLockScreen()
    {
        OnPropertyChanged(nameof(DisableLockScreenTips));
        OnPropertyChanged(nameof(HasLockScreenImage));
        OnPropertyChanged(nameof(LockScreenImageName));
    }
}
