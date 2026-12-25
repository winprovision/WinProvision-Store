using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Shared.Controls.Settings;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Linha do provisionamento: ícone, título e subtítulo à esquerda; o filho do XAML fica à direita.</summary>
public sealed class SettingsRow : SettingsCard
{
    public SettingsRow() => RightAlignWrappedContent = true;

    [Content]
    public object? Action
    {
        get => Content;
        set => Content = value;
    }
}

/// <summary>Cabeçalho de um expansor com o mesmo desenho da <see cref="SettingsRow"/>.</summary>
public sealed class RowHeader : UserControl
{
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<RowHeader, string?>(nameof(Icon));
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<RowHeader, string?>(nameof(Title));
    public static readonly StyledProperty<string?> SubtitleProperty = AvaloniaProperty.Register<RowHeader, string?>(nameof(Subtitle));

    private readonly SvgIcon _icon = new() { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _subtitle = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

    public RowHeader()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _subtitle } };
        Grid.SetColumn(text, 1);
        Content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 14,
            MinHeight = 44,
            Children = { _icon, text },
        };
    }

    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string? Subtitle { get => GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty)
            _icon.Path = Icon;
        else if (change.Property == TitleProperty)
            _title.Text = Title;
        else if (change.Property == SubtitleProperty)
            _subtitle.Text = Subtitle;
    }
}

/// <summary>Ícone Fluent no tamanho das linhas, para os cartões montados à mão.</summary>
public sealed class RowIcon : SvgIcon
{
    public RowIcon()
    {
        Width = 22;
        Height = 22;
        VerticalAlignment = VerticalAlignment.Center;
    }
}

/// <summary>Triângulo âmbar dos avisos.</summary>
public sealed class WarningIcon : SvgIcon
{
    public WarningIcon()
    {
        Path = "icon:status.warning-filled";
        Width = 18;
        Height = 18;
        Foreground = new SolidColorBrush(Color.Parse("#E0A030"));
        VerticalAlignment = VerticalAlignment.Center;
    }
}
