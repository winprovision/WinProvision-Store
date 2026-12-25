namespace WinProvision.Cli.Output;

/// <summary>Saída humana: colunas alinhadas e, nas listagens de pacotes, um resumo no fim. Texto puro, sem ANSI.</summary>
public static class CliConsoleRenderer
{
    public static void Write(TextWriter output, TextWriter error, CliEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(envelope);

        var listing = envelope.Command is "search" or "list" or "updates";
        var succeeded = envelope.ExitCode == ExitCodes.Success;

        // Agrupa por tipo: itens de formatos diferentes não dividem as mesmas larguras.
        foreach (var group in envelope.Items.GroupBy(item => item.Kind))
            WriteColumns(output, group.Select(item => group.Key == "package" ? PackageCells(item) : ItemCells(item)).ToList());

        if (envelope.Message is { Length: > 0 } message)
            (succeeded ? output : error).WriteLine(message);

        var label = succeeded ? "aviso" : "erro";
        foreach (var failure in envelope.Failures)
            error.WriteLine($"{label}: {failure.Provider}: {failure.Message} ({failure.ErrorCode})");

        if (listing)
        {
            var count = envelope.Items.Count(item => item.Kind == "package");
            output.WriteLine(CliOperationReport.Summary(
                CliOperationReport.Count(count, "pacote", "pacotes"), envelope.ExitCode));
        }
    }

    private static string[] PackageCells(CliItem item) =>
    [
        item.Id ?? string.Empty,
        item.Name ?? string.Empty,
        CliOperationReport.Versions(new CliOperationTarget(item.Id ?? string.Empty, item.Version, item.Available)),
        item.Provider ?? string.Empty,
    ];

    private static string[] ItemCells(CliItem item) =>
    [
        item.Id ?? string.Empty,
        item.Name ?? string.Empty,
        item.Version ?? string.Empty,
        item.Available ?? string.Empty,
        item.Status ?? string.Empty,
        item.Detail ?? string.Empty,
    ];

    /// <summary>Alinha as linhas, omitindo as colunas vazias em todas elas. A última coluna não é preenchida.</summary>
    private static void WriteColumns(TextWriter output, List<string[]> rows)
    {
        var columns = Enumerable.Range(0, rows[0].Length)
            .Where(column => rows.Any(row => row[column].Length > 0))
            .ToList();
        var widths = columns.Select(column => rows.Max(row => row[column].Length)).ToList();

        foreach (var row in rows)
        {
            var cells = columns.Select((column, index) => row[column].PadRight(widths[index]));
            output.WriteLine(string.Join("  ", cells).TrimEnd());
        }
    }
}
