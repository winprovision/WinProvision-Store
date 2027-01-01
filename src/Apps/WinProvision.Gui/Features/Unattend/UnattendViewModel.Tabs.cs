// Sistema e scripts da etapa Instalação.
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>Caixa de seleção de uma lista (ajuste, efeito, ícone ou aplicativo).</summary>
public sealed partial class UnattendToggle(string id, string label, bool isChecked, Action<string, bool> changed) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Id { get; } = id;
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                changed(Id, value);
        }
    }
}

public sealed partial class UnattendViewModel
{
    private void Windows(Func<UnattendSystemSection, UnattendSystemSection> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Set(p => p with { System = change(p.System) }, property);

    private void Software(Func<UnattendScriptsSection, UnattendScriptsSection> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Set(p => p with { AppsAndScripts = change(p.AppsAndScripts) }, property);

    public IReadOnlyList<UnattendChoice> ExpressModes { get; } = Choices(
        (UnattendExpressSettings.DisableAll, "Disable all"), (UnattendExpressSettings.EnableAll, "Enable all"),
        (UnattendExpressSettings.Interactive, "Choose during Setup"));

    public UnattendChoice? Express
    {
        get => Find(ExpressModes, _plan.System.ExpressSettings);
        set { if (value is not null) Windows(s => s with { ExpressSettings = (UnattendExpressSettings)value.Value }); }
    }

    // ---- Scripts ----

    private string _scriptText = "";
    private UnattendChoice? _scriptStage;

    public IReadOnlyList<UnattendChoice> ScriptStages { get; } = Choices(
        (UnattendScriptStage.System, "System"), (UnattendScriptStage.DefaultUser, "Default user"),
        (UnattendScriptStage.FirstLogon, "First logon"), (UnattendScriptStage.UserOnce, "Once per user"));
    public IReadOnlyList<UnattendChoice> ScriptTypes { get; } = Choices(
        (UnattendScriptType.Ps1, "PowerShell (.ps1)"), (UnattendScriptType.Cmd, ".cmd"));

    /// <summary>O editor mostra um script por etapa e tipo; vazio remove o script.</summary>
    public UnattendChoice? ScriptStage
    {
        get => _scriptStage ?? ScriptStages[2];
        set
        {
            if (value is null || value == _scriptStage)
                return;
            _scriptStage = value;
            OnPropertyChanged();
            ShowScript();
        }
    }

    private UnattendChoice? _scriptType;

    public UnattendChoice? ScriptType
    {
        get => _scriptType ?? ScriptTypes[0];
        set
        {
            if (value is null || value == _scriptType)
                return;
            _scriptType = value;
            OnPropertyChanged();
            ShowScript();
        }
    }

    private UnattendScript? CurrentScript() => _plan.AppsAndScripts.Scripts.FirstOrDefault(IsEdited);

    private bool IsEdited(UnattendScript script) =>
        script.Stage == (UnattendScriptStage)ScriptStage!.Value && script.Type == (UnattendScriptType)ScriptType!.Value;

    private void ShowScript()
    {
        _scriptText = CurrentScript()?.Content ?? "";
        OnPropertyChanged(nameof(ScriptText));
    }

    public string ScriptText
    {
        get => _scriptText;
        set
        {
            var text = value ?? "";
            var current = CurrentScript();
            if (text == (current?.Content ?? ""))
                return;

            _scriptText = text;
            var edited = text.Trim().Length == 0
                ? null
                : new UnattendScript((UnattendScriptStage)ScriptStage!.Value, (UnattendScriptType)ScriptType!.Value, text);
            Software(a => a with
            {
                Scripts = current is null
                    ? (edited is null ? a.Scripts : [.. a.Scripts, edited])
                    : [.. a.Scripts.Select(s => ReferenceEquals(s, current) ? edited : s).OfType<UnattendScript>()],
            });
        }
    }

    public bool RestartExplorer { get => _plan.AppsAndScripts.RestartExplorer; set => Software(a => a with { RestartExplorer = value }); }
}
