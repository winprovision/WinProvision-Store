using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using WinProvision.Core.WindowsApi;

namespace WinProvision.Gui.Shell.Taskbar;

/// <summary>Espelha o painel de operações no ícone da janela na barra de tarefas.</summary>
public sealed class TaskbarProgressPresenter
{
    private readonly Window _window;
    private readonly TaskbarProgress _taskbar = new();
    private readonly TaskbarBatch _batch = new();
    private readonly HashSet<OperationItemViewModel> _watched = [];
    private MainWindowViewModel? _model;
    private TaskbarStatus _status;

    private TaskbarProgressPresenter(Window window)
    {
        _window = window;
        window.DataContextChanged += (_, _) => Watch(window.DataContext as MainWindowViewModel);
        // O botão da barra de tarefas é recriado quando a janela volta da bandeja: reaplica.
        window.Activated += (_, _) => Apply();
        Watch(window.DataContext as MainWindowViewModel);
    }

    public static void Attach(Window window) => _ = new TaskbarProgressPresenter(window);

    private void Watch(MainWindowViewModel? model)
    {
        if (ReferenceEquals(model, _model))
            return;

        if (_model is not null)
            _model.Operations.CollectionChanged -= OnOperationsChanged;
        _model = model;
        if (_model is not null)
            _model.Operations.CollectionChanged += OnOperationsChanged;
        OnOperationsChanged(null, null);
    }

    private void OnOperationsChanged(object? sender, NotifyCollectionChangedEventArgs? args)
    {
        IReadOnlyList<OperationItemViewModel> current = _model is null ? [] : _model.Operations;
        foreach (var item in _watched.Where(item => !current.Contains(item)).ToList())
        {
            item.PropertyChanged -= OnItemChanged;
            _watched.Remove(item);
        }

        foreach (var item in current)
        {
            if (_watched.Add(item))
                item.PropertyChanged += OnItemChanged;
        }

        Refresh();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs args) => Refresh();

    private void Refresh()
    {
        var status = _batch.Update(_model is null ? [] : _model.Operations.Select(item => new TaskbarOperation(
            item.Run, item.IsRunning, item.IsFinished, item.IsFailed, item.Run.Percentage)).ToList());
        if (status == _status)
            return;

        _status = status;
        Apply();
    }

    private void Apply()
    {
        if (_window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
            _taskbar.Set(handle.Handle, _status.State, _status.Percentage);
    }
}
