using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace WinProvision.Gui.Features.Account;

public partial class AccountView : UserControl
{
    private readonly DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };
    private AccountViewModel? _model;

    public AccountView()
    {
        InitializeComponent();
        _countdown.Tick += (_, _) => _model?.Tick();
        CopyButton.Click += async (_, _) =>
        {
            if (_model is not { UserCode: { } code } model || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
                return;

            await clipboard.SetTextAsync(code);
            model.IsCodeCopied = true;
            await Task.Delay(TimeSpan.FromSeconds(2));
            model.IsCodeCopied = false;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null)
            _model.PropertyChanged -= Model_PropertyChanged;
        _model = DataContext as AccountViewModel;
        if (_model is not null)
            _model.PropertyChanged += Model_PropertyChanged;
    }

    // Relógio e animação só existem enquanto há um código à espera.
    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AccountViewModel.IsAwaiting))
            return;

        _countdown.IsEnabled = _model!.IsAwaiting;
        Spinner.Classes.Set("spinner", _model.IsAwaiting);
    }
}
