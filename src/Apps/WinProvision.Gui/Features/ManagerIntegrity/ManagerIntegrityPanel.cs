// Porte adaptado de UniGetUI.Avalonia/Views/Pages/ManagerHealthPage — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.ManagerIntegrity;

/// <summary>Lista de cartões de integridade, atualizada a cada listagem enquanto está na tela.</summary>
public sealed class ManagerIntegrityPanel : StackPanel
{
    private readonly ManagerIntegrityViewModel _model;
    private bool _queued;

    public ManagerIntegrityPanel(ManagerIntegrityViewModel model)
    {
        _model = model;
        Spacing = 8;
        Build();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model.Changed += QueueBuild;
        Build();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _model.Changed -= QueueBuild;
        base.OnDetachedFromVisualTree(e);
    }

    private void QueueBuild()
    {
        if (_queued)
            return;

        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            Build();
        }, DispatcherPriority.Background);
    }

    private void Build()
    {
        var items = _model.Items();
        Children.Clear();
        Children.Add(new TextBlock { Text = _model.Summary(items), Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        Children.Add(new Button { Content = Localizer.T("Check again"), Command = _model.CheckAgainCommand });
        foreach (var item in items)
            Children.Add(Card(item));
    }

    private static Border Card(ManagerIntegrityItem item)
    {
        var title = new TextBlock { Text = item.Manager.DisplayName, FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { title, new StatusBadge { Text = item.State, Severity = item.Severity } },
                },
                new SelectableTextBlock { Text = item.Description, TextWrapping = TextWrapping.Wrap },
            },
        };
        foreach (var line in item.Listings)
            body.Children.Add(new SelectableTextBlock { Text = line, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        if (item.CanRepair)
        {
            body.Children.Add(new Button
            {
                Content = string.Format(Localizer.T("Install or repair {0}"), item.Manager.DisplayName),
                Command = item.Manager.RepairCommand,
            });
        }

        var card = new Border { Child = body, Padding = new Thickness(16, 12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("AppBorderBrush"));
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("SettingsCardBackground"));
        AutomationProperties.SetName(card, $"{item.Manager.DisplayName}, {item.State}");
        return card;
    }
}
