using Avalonia.Data.Converters;
using Avalonia.Media;

namespace WinProvision.PeUi;

/// <summary>Conversores tipados sem reflexão (compatíveis com NativeAOT).</summary>
internal static class PeUiConverters
{
    public static readonly IValueConverter IsRunning =
        new FuncValueConverter<StageState, bool>(s => s == StageState.Running);

    public static readonly IValueConverter IsDone =
        new FuncValueConverter<StageState, bool>(s => s == StageState.Done);

    public static readonly IValueConverter IsSkipped =
        new FuncValueConverter<StageState, bool>(s => s == StageState.Skipped);

    public static readonly IValueConverter IsFailed =
        new FuncValueConverter<StageState, bool>(s => s == StageState.Failed);

    public static readonly IValueConverter IsPending =
        new FuncValueConverter<StageState, bool>(s => s == StageState.Pending);

    public static readonly IValueConverter StageStateBrush =
        new FuncValueConverter<StageState, IBrush>(s => s switch
        {
            StageState.Done => Brushes.Done,
            StageState.Running => Brushes.TextPrimary,
            StageState.Failed => Brushes.DangerText,
            _ => Brushes.TextMuted,
        });

    public static readonly IValueConverter DangerValueBrush =
        new FuncValueConverter<bool, IBrush>(isDanger =>
            isDanger ? Brushes.DangerText : Brushes.TextPrimary);

    public static readonly IValueConverter HasText =
        new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s));

    private static class Brushes
    {
        public static readonly SolidColorBrush Done = new(Color.Parse("#3EC97A"));
        public static readonly SolidColorBrush TextPrimary = new(Color.Parse("#F0F0F0"));
        public static readonly SolidColorBrush TextMuted = new(Color.Parse("#8E8E8E"));
        public static readonly SolidColorBrush DangerText = new(Color.Parse("#EE6D65"));
    }
}
