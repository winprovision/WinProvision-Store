using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Ipc;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Bundles;

public sealed partial class CollectionProgressRow : ObservableObject
{
    public required string Key { get; init; }
    public required string Name { get; init; }

    [ObservableProperty]
    private string _status = "";

    /// <summary>Motivo, só quando o item falhou.</summary>
    [ObservableProperty]
    private string? _detail;

    internal string Code { get; set; } = "";

    internal bool Warning { get; set; }
}

/// <summary>Janela de andamento de <c>winprovision collection apply</c>: só mostra, não comanda.</summary>
public sealed partial class CollectionProgressViewModel : ObservableObject
{
    public ObservableCollection<CollectionProgressRow> Items { get; } = [];

    [ObservableProperty]
    private string _current = Localizer.T("Preparing the package collection...");

    [ObservableProperty]
    private bool _isRunning = true;

    public void Handle(CollectionProgressMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        switch (message.Kind)
        {
            case CollectionProgressChannel.Working when message.WaitingForNetwork == true:
                Current = Localizer.T("Waiting for the internet connection...");
                break;
            case CollectionProgressChannel.Working:
                Current = string.Format(Localizer.T(message.Group == AppCollectionGroup.Settings ? "Applying {0}..." : "Installing {0}..."),
                    message.Name);
                break;
            case CollectionProgressChannel.Item when message.Key is { } key:
                var row = Items.FirstOrDefault(item => item.Key == key);
                if (row is null)
                    Items.Add(row = new CollectionProgressRow { Key = key, Name = message.Name ?? key });
                row.Code = message.Status ?? "";
                row.Warning = message.Warning == true;
                row.Status = Localizer.T(row.Code switch
                {
                    _ when row.Warning => "Warning",
                    AppCollectionItemStatus.Installed => message.Group == AppCollectionGroup.Settings ? "Applied" : "Installed",
                    AppCollectionItemStatus.Skipped => "Skipped",
                    _ => "Failed",
                });
                row.Detail = row.Code == AppCollectionItemStatus.Failed || row.Warning ? message.Message : null;
                break;
            case CollectionProgressChannel.Done:
                IsRunning = false;
                Current = string.Format(Localizer.T("Finished: {0} installed, {1} skipped, {2} failed."),
                    Count(AppCollectionItemStatus.Installed), Count(AppCollectionItemStatus.Skipped), Count(AppCollectionItemStatus.Failed));
                if (Items.Count(item => item.Warning) is > 0 and var warnings)
                    Current += " " + string.Format(Localizer.T("{0} with warnings."), warnings);
                if (message.Resume)
                    Current += " " + Localizer.T("It will be tried again at the next sign-in or when the network connects.");
                break;
        }
    }

    /// <summary>O canal fechou: sem a mensagem de fim, a aplicação parou no meio.</summary>
    public void Disconnected()
    {
        if (!IsRunning)
            return;

        IsRunning = false;
        Current = Localizer.T("The installation stopped before finishing. See the log.");
    }

    private int Count(string code) => Items.Count(item => item.Code == code);
}
