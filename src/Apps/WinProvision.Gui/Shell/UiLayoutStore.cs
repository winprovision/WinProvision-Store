using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace WinProvision.Gui.Shell;

/// <summary>Dimensões, posição e estado maximizado persistidos da janela principal.</summary>
public sealed class WindowLayoutData
{
    public double Width { get; set; } = 1450;
    public double Height { get; set; } = 900;
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool IsMaximized { get; set; }
}

/// <summary>Layout persistido de uma lista de pacotes (colunas, ordenação, visualização e filtro).</summary>
public sealed class PageLayoutData
{
    public List<string> HiddenColumns { get; set; } = [];
    /// <summary>Colunas opcionais ligadas; elas começam ocultas.</summary>
    public List<string> ShownColumns { get; set; } = [];
    public int? SortFieldIndex { get; set; }
    public bool? SortAscending { get; set; }
    public int? ViewMode { get; set; }
    public double? FilterPaneWidth { get; set; }
}

/// <summary>Última seleção do seletor único de sistema na página Provisionamento.</summary>
public sealed class ProvisioningTargetData
{
    public string OsFamily { get; set; } = "win11";
    public string? Version { get; set; }
    public bool VersionPinned { get; set; }
    public string Edition { get; set; } = "pro";
    public string Architecture { get; set; } = "x64";
}

/// <summary>Documento JSON versionado de layout da interface.</summary>
public sealed class UiLayoutDocument
{
    public int SchemaVersion { get; set; } = 1;
    public WindowLayoutData? Window { get; set; }
    public ProvisioningTargetData? ProvisioningTarget { get; set; }
    public Dictionary<string, PageLayoutData> Pages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(UiLayoutDocument))]
internal sealed partial class UiLayoutJsonContext : JsonSerializerContext;

/// <summary>
/// Persiste o layout da janela e das páginas de pacotes em JSON (100% NativeAOT via source generation).
/// Leitura tolerante a arquivo ausente/corrompido e gravação atômica em UTF-8 sem BOM.
/// </summary>
public sealed class UiLayoutStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly Lock _gate = new();
    private readonly UiLayoutDocument _document;

    public static UiLayoutStore? Current { get; set; }

    public UiLayoutStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _document = Load();
    }

    public WindowLayoutData? GetWindow()
    {
        lock (_gate)
            return _document.Window is { } window ? CloneWindow(window) : null;
    }

    public void SaveWindow(WindowLayoutData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            _document.Window = CloneWindow(data);
            Save();
        }
    }

    public PageLayoutData? GetPage(string pageName)
    {
        if (string.IsNullOrWhiteSpace(pageName))
            return null;

        lock (_gate)
            return _document.Pages.TryGetValue(pageName, out var page) ? ClonePage(page) : null;
    }

    public void SavePage(string pageName, PageLayoutData data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageName);
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            _document.Pages[pageName] = ClonePage(data);
            Save();
        }
    }

    public ProvisioningTargetData? GetProvisioningTarget()
    {
        lock (_gate)
            return _document.ProvisioningTarget is { } target ? CloneTarget(target) : null;
    }

    public void SaveProvisioningTarget(ProvisioningTargetData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            _document.ProvisioningTarget = CloneTarget(data);
            Save();
        }
    }

    private UiLayoutDocument Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path, Utf8NoBom);
                if (JsonSerializer.Deserialize(json, UiLayoutJsonContext.Default.UiLayoutDocument) is { } stored)
                {
                    var pages = new Dictionary<string, PageLayoutData>(StringComparer.OrdinalIgnoreCase);
                    if (stored.Pages is not null)
                    {
                        foreach (var (key, value) in stored.Pages)
                        {
                            if (!string.IsNullOrWhiteSpace(key) && value is not null)
                                pages[key] = ClonePage(value);
                        }
                    }

                    return new UiLayoutDocument
                    {
                        SchemaVersion = stored.SchemaVersion > 0 ? stored.SchemaVersion : 1,
                        Window = stored.Window is not null ? CloneWindow(stored.Window) : null,
                        ProvisioningTarget = stored.ProvisioningTarget is not null ? CloneTarget(stored.ProvisioningTarget) : null,
                        Pages = pages,
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Arquivo ausente ou ilegível equivale a layout padrão.
        }

        return new UiLayoutDocument();
    }

    private void Save()
    {
        var tempPath = _path + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(_document, UiLayoutJsonContext.Default.UiLayoutDocument);
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Falha de gravação não interrompe a sessão da interface.
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignora falha na limpeza do arquivo temporário.
            }
        }
    }

    private static WindowLayoutData CloneWindow(WindowLayoutData source) => new()
    {
        Width = source.Width,
        Height = source.Height,
        X = source.X,
        Y = source.Y,
        IsMaximized = source.IsMaximized,
    };

    private static ProvisioningTargetData CloneTarget(ProvisioningTargetData source) => new()
    {
        OsFamily = string.IsNullOrWhiteSpace(source.OsFamily) ? "win11" : source.OsFamily,
        Version = source.VersionPinned && !string.IsNullOrWhiteSpace(source.Version) ? source.Version : null,
        VersionPinned = source.VersionPinned && !string.IsNullOrWhiteSpace(source.Version),
        Edition = string.IsNullOrWhiteSpace(source.Edition) ? "pro" : source.Edition,
        Architecture = string.IsNullOrWhiteSpace(source.Architecture) ? "x64" : source.Architecture,
    };

    private static PageLayoutData ClonePage(PageLayoutData source) => new()
    {
        HiddenColumns = source.HiddenColumns is null ? [] : [.. source.HiddenColumns],
        ShownColumns = source.ShownColumns is null ? [] : [.. source.ShownColumns],
        SortFieldIndex = source.SortFieldIndex,
        SortAscending = source.SortAscending,
        ViewMode = source.ViewMode,
        FilterPaneWidth = source.FilterPaneWidth,
    };
}

/// <summary>Resultado validado de tamanho, posição e estado da janela para as áreas de trabalho disponíveis.</summary>
public sealed record WindowPlacementResult(double Width, double Height, PixelPoint? Position, bool IsMaximized);

/// <summary>Cálculo puro de contenção e restauração da janela dentro das áreas de trabalho visíveis.</summary>
public static class WindowPlacementMath
{
    private const int MinVisibleWidth = 100;
    private const int MinVisibleHeight = 60;

    public static WindowPlacementResult ClampToWorkAreas(
        WindowLayoutData? saved,
        IReadOnlyList<PixelRect> workAreas,
        double defaultWidth = 1450,
        double defaultHeight = 900,
        double minWidth = 800,
        double minHeight = 560)
    {
        if (saved is null)
            return new WindowPlacementResult(defaultWidth, defaultHeight, null, false);

        var width = double.IsFinite(saved.Width) && saved.Width > 0 ? saved.Width : defaultWidth;
        var height = double.IsFinite(saved.Height) && saved.Height > 0 ? saved.Height : defaultHeight;
        width = Math.Max(width, minWidth);
        height = Math.Max(height, minHeight);

        PixelPoint? position = null;

        if (workAreas is { Count: > 0 })
        {
            var maxAreaWidth = 0;
            var maxAreaHeight = 0;
            foreach (var area in workAreas)
            {
                if (area.Width > maxAreaWidth)
                    maxAreaWidth = area.Width;
                if (area.Height > maxAreaHeight)
                    maxAreaHeight = area.Height;
            }

            if (maxAreaWidth > 0)
            {
                var effectiveMinWidth = Math.Min(minWidth, maxAreaWidth);
                width = Math.Clamp(width, effectiveMinWidth, maxAreaWidth);
            }

            if (maxAreaHeight > 0)
            {
                var effectiveMinHeight = Math.Min(minHeight, maxAreaHeight);
                height = Math.Clamp(height, effectiveMinHeight, maxAreaHeight);
            }

            if (saved.X is { } x && saved.Y is { } y)
            {
                var rectWidth = (int)Math.Round(width);
                var rectHeight = (int)Math.Round(height);
                var rect = new PixelRect(x, y, rectWidth, rectHeight);

                if (IntersectsAnyWorkArea(rect, workAreas))
                    position = new PixelPoint(x, y);
            }
        }
        else if (saved.X is { } sx && saved.Y is { } sy)
        {
            position = new PixelPoint(sx, sy);
        }

        return new WindowPlacementResult(width, height, position, saved.IsMaximized);
    }

    private static bool IntersectsAnyWorkArea(PixelRect rect, IReadOnlyList<PixelRect> workAreas)
    {
        foreach (var area in workAreas)
        {
            var intersectLeft = Math.Max(rect.X, area.X);
            var intersectTop = Math.Max(rect.Y, area.Y);
            var intersectRight = Math.Min(rect.X + rect.Width, area.X + area.Width);
            var intersectBottom = Math.Min(rect.Y + rect.Height, area.Y + area.Height);

            var intersectWidth = intersectRight - intersectLeft;
            var intersectHeight = intersectBottom - intersectTop;

            var requiredWidth = Math.Min(MinVisibleWidth, Math.Min(area.Width, rect.Width));
            var requiredHeight = Math.Min(MinVisibleHeight, Math.Min(area.Height, rect.Height));

            if (requiredWidth > 0 && requiredHeight > 0
                && intersectWidth >= requiredWidth && intersectHeight >= requiredHeight)
                return true;
        }

        return false;
    }
}
