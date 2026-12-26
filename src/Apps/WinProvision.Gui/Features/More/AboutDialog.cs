// Porte de UniGetUI.Avalonia.Views.DialogPages.AboutWindow e Pages.AboutPages (About, ThirdPartyLicenses)
// — Copyright (c) 2025 Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI.
// Como no original: janela com abas "Sobre" e Localizer.T("Third-party licenses"); aviso de isenção, versão e links úteis.
// Colaboradores e tradutores não se aplicam (sem traduções comunitárias nesta etapa).
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinProvision.Core.Diagnostics;
using WinProvision.Platform.Localization;
using WinProvision.Gui.Shared.Dialogs;

namespace WinProvision.Gui.Features.More;

public static class AboutDialog
{
    private const string Repository = "https://github.com/winprovision/WinProvision-Store";
    private const string Website = "https://winprovisionstore.com.br";

    private static readonly (string Name, string License, string Url)[] Components =
    [
        // Código portado e adaptado
        ("UniGetUI", "MIT — Martí Climent / Devolutions", "https://github.com/Devolutions/UniGetUI"),
        ("Windows Package Manager (winget-cli)", "MIT — Microsoft Corporation", "https://github.com/microsoft/winget-cli"),
        ("LocalSend (protocolo v2)", "Apache-2.0 — LocalSend", "https://github.com/localsend/protocol"),
        ("unattend-generator", "MIT — Christoph Schneegans", "https://github.com/cschneegans/unattend-generator"),
        ("Devolutions.AgentSkills (UniGetUI.AgentSkills 0.1.0)", "MIT — Vercel, Inc. / Devolutions", "https://github.com/Devolutions/UniGetUI"),

        // Bibliotecas NuGet
        ("Avalonia (Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter 12.2.2)", "MIT — AvaloniaUI", "https://github.com/AvaloniaUI/Avalonia"),
        ("Avalonia.Controls.DataGrid (12.1.2)", "MIT — AvaloniaUI", "https://github.com/AvaloniaUI/Avalonia.Controls.DataGrid"),
        ("CommunityToolkit.Mvvm (8.4.2)", "MIT — .NET Foundation / Microsoft", "https://github.com/CommunityToolkit/dotnet"),
        ("YamlDotNet (18.1.2)", "MIT — Antoine Aubry e colaboradores", "https://github.com/aaubry/YamlDotNet"),
        ("Microsoft.WindowsPackageManager.ComInterop (1.29.380)", "MIT — Microsoft Corporation", "https://github.com/microsoft/winget-cli"),
        ("Microsoft.Windows.CsWinRT (2.3.1)", "MIT — Microsoft Corporation", "https://github.com/microsoft/CsWinRT"),
        ("Microsoft.Windows.CsWin32 (0.3.183, build-time)", "MIT — Microsoft Corporation", "https://github.com/microsoft/CsWin32"),

        // Ferramentas isoladas em Tools/
        ("gsudo (WinProvision Elevator 2.6.1.2)", "MIT — Gerardo Grignoli / WinProvision", "https://github.com/winprovision-services/gsudo"),
        ("winget-interop (Microsoft.WinGet.Client 1.29.380)", "MIT — Microsoft Corporation", "https://www.powershellgallery.com/packages/Microsoft.WinGet.Client/1.29.380"),
        ("winget-com (Microsoft.WindowsPackageManager.InProcCom 1.29.380)", "MIT — Microsoft Corporation", "https://www.nuget.org/packages/Microsoft.WindowsPackageManager.InProcCom/1.29.380"),
        ("pinget (0.15.0)", "MIT — Devolutions", "https://github.com/Devolutions/pinget"),
        ("aria2 (1.37.0)", "GPL-2.0-or-later — aria2", "https://github.com/aria2/aria2/releases/tag/release-1.37.0"),
        ("7-Zip Extra / 7zr (24.09)", "LGPL-2.1+ / BSD — Igor Pavlov", "https://www.7-zip.org/"),

        // Ícones e assets
        ("Microsoft Fluent UI System Icons (@fluentui/svg-icons 1.1.341)", "MIT — Microsoft Corporation", "https://github.com/microsoft/fluentui-system-icons"),
        ("GitHub Octicons (mark-github)", "MIT — GitHub Inc.", "https://github.com/primer/octicons"),

        // Instalador (build-time)
        ("WiX Toolset (Sdk, UI.wixext, Util.wixext 5.0.2)", "MS-RL — .NET Foundation / WiX Toolset", "https://github.com/wixtoolset/wix"),
        ("WixToolset.BootstrapperApplicationApi (5.0.2, redistribuído no instalador Setup.exe)", "MS-RL — .NET Foundation / WiX Toolset", "https://github.com/wixtoolset/wix"),
    ];

    public static Task ShowAsync(Control anchor) =>
        ModalDialog.ShowAsync<bool>(anchor, Localizer.T("About WinProvision Store"), close =>
        {
            var tabs = new TabControl
            {
                Margin = new Thickness(8, 0, 8, 8),
                Items =
                {
                    new TabItem { Header = Localizer.T("About"), Content = AboutTab() },
                    new TabItem { Header = Localizer.T("Release notes"), Content = ReleaseNotesTab() },
                    new TabItem { Header = Localizer.T("Third-party licenses"), Content = LicensesTab() },
                },
            };
            var closeButton = ModalDialog.Button(Localizer.T("Close"), () => close(false));
            ModalDialog.FocusWhenShown(closeButton);
            return ModalDialog.Confirmation(tabs, closeButton, null);
        }, ModalDialog.OptionsWidth, 640);

    private static Control AboutTab()
    {
        var version = typeof(AboutDialog).Assembly.GetName().Version?.ToString(3);
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(16, 8) };
        panel.Children.Add(Heading(Localizer.T("About WinProvision Store")));
        panel.Children.Add(new TextBlock
        {
            Text = Localizer.T("WinProvision Store is an app that makes it easier to manage your programs, gathering your command-line package managers into a single graphical interface."),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new SelectableTextBlock
        {
            Text = string.Format(Localizer.T("You installed WinProvision Store version {0}"), version),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 10),
        });
        panel.Children.Add(Disclaimer());
        var links = Heading(Localizer.T("Useful links"));
        links.Margin = new Thickness(0, 10, 0, 4);
        panel.Children.Add(links);
        panel.Children.Add(Link(Localizer.T("Homepage of WinProvision Store"), Website));
        panel.Children.Add(Link(Localizer.T("Report a problem or suggest a feature"), Repository + "/issues/new/choose"));
        panel.Children.Add(Link(Localizer.T("WinProvision Store repository"), Repository));
        return Scroll(panel);
    }

    private static Control ReleaseNotesTab()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(16, 8) };
        panel.Children.Add(Heading(Localizer.T("Release notes")));

        var cached = ReadCachedReleaseNotes();
        if (cached is not null)
        {
            panel.Children.Add(new SelectableTextBlock
            {
                Text = cached.Version,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
            });
            panel.Children.Add(new SelectableTextBlock
            {
                Text = cached.Notes,
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            panel.Children.Add(Body(Localizer.T("No release notes cached locally yet. Check for updates or open the releases page on GitHub.")));
        }

        panel.Children.Add(Link(Localizer.T("View releases on GitHub"), Repository + "/releases"));
        return Scroll(panel);
    }

    private static CachedReleaseNotesDocument? ReadCachedReleaseNotes()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinProvision",
                "update-cache.json");
            if (!File.Exists(path))
                return null;

            using var stream = File.OpenRead(path);
            var doc = JsonSerializer.Deserialize(stream, AboutUpdateCacheJsonContext.Default.CachedReleaseNotesDocument);
            if (doc is null || string.IsNullOrWhiteSpace(doc.Version) || string.IsNullOrWhiteSpace(doc.Notes))
                return null;

            return doc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static Control LicensesTab()
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(16, 8) };
        panel.Children.Add(Heading(Localizer.T("WinProvision Store license")));
        panel.Children.Add(Body(Localizer.T("Using WinProvision Store implies accepting the MIT License.")));
        var third = Heading(Localizer.T("Third-party licenses"));
        third.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(third);
        panel.Children.Add(Body(Localizer.T("WinProvision Store would not exist without the open-source projects below. The full notices are in THIRD-PARTY-NOTICES.md.")));
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(Localizer.T("{0} components"), Components.Length),
            FontSize = 14,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 0, 8),
        });
        foreach (var (name, license, url) in Components)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 32 };
            row.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var licenseText = new TextBlock
            {
                Text = license,
                FontSize = 14,
                MaxWidth = 260,
                Margin = new Thickness(12, 0),
                Opacity = 0.75,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(licenseText, license);
            Grid.SetColumn(licenseText, 1);
            var source = Link(Localizer.T("Source code"), url);
            source.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(source, 2);
            row.Children.Add(licenseText);
            row.Children.Add(source);
            panel.Children.Add(row);
        }

        panel.Children.Add(Link(Localizer.T("Open the full notices file"), Repository + "/blob/main/THIRD-PARTY-NOTICES.md"));
        return Scroll(panel);
    }

    private static Border Disclaimer()
    {
        var icon = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 12, 0),
            Child = new TextBlock
            {
                Text = "!",
                FontWeight = FontWeight.Bold,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        icon.Bind(Border.BackgroundProperty, icon.GetResourceObservable("WarningBannerIconBackground"));
        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = Localizer.T("Notice"), FontSize = 14, FontWeight = FontWeight.SemiBold },
                Body(Localizer.T("WinProvision Store is independent and is not affiliated with any of the supported package managers.")),
            },
        };
        Grid.SetColumn(text, 1);
        var banner = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Margin = new Thickness(0, 6),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, text } },
        };
        banner.Classes.Add("warning-banner");
        return banner;
    }

    private static Button Link(string text, string url)
    {
        var label = new TextBlock { Text = text, FontSize = 14 };
        label.Classes.Add("hyperlink");
        AutomationProperties.SetAccessibilityView(label, AccessibilityView.Raw);
        var button = new Button
        {
            Content = label,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => Open(url);
        return button;
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Segoe UI Variable Display"),
        FontSize = 24,
        FontWeight = FontWeight.Bold,
    };

    private static TextBlock Body(string text) => new() { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap };

    private static ScrollViewer Scroll(Control content) => new()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        MaxHeight = 440,
        Content = content,
    };

    private static void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Error(ex, "abrir-link");
        }
    }
}

internal sealed record CachedReleaseNotesDocument(string? Version, string? Notes);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CachedReleaseNotesDocument))]
internal sealed partial class AboutUpdateCacheJsonContext : JsonSerializerContext;
