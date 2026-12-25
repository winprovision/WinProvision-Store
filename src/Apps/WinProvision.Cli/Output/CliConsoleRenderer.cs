namespace WinProvision.Cli.Output;

/// <summary>Saída humana: colunas alinhadas, falhas legíveis e resumo simples, respeitando <see cref="TerminalCapabilities"/>.</summary>
public static class CliConsoleRenderer
{
    public static void Write(TextWriter output, TextWriter error, CliEnvelope envelope) =>
        Write(new CliWriter(output, error, TerminalCapabilities.Plain), envelope);

    public static void Write(CliWriter writer, CliEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(envelope);

        var listing = envelope.Command is "search" or "list" or "updates";
        var succeeded = envelope.ExitCode == ExitCodes.Success;

        if (envelope.Items.Count > 0 && SectionTitle(envelope.Command) is { } title)
        {
            writer.Title(title);
            writer.BlankLine();
        }

        // Agrupa por tipo: itens de formatos diferentes não dividem as mesmas larguras.
        foreach (var group in envelope.Items.GroupBy(item => item.Kind))
        {
            WriteColumns(writer.Stdout,
                group.Select(item => group.Key == "package" ? PackageCells(item, writer.OutSymbols) : ItemCells(item)).ToList());
        }

        if (envelope.Message is { Length: > 0 } message)
        {
            if (succeeded)
                writer.Stdout.WriteLine(message);
            else
                writer.Error(message);
        }

        foreach (var failure in envelope.Failures)
            CliMessages.WriteFailure(writer, failure, isWarning: succeeded);

        if (listing)
        {
            var count = envelope.Items.Count(item => item.Kind == "package");
            writer.Summary(CliMessages.ListingSummary(count));
        }
    }

    private static string[] PackageCells(CliItem item, CliSymbols symbols) =>
    [
        item.Id ?? string.Empty,
        item.Name ?? string.Empty,
        CliOperationReport.Versions(new CliOperationTarget(item.Id ?? string.Empty, item.Version, item.Available), symbols),
        item.Provider ?? string.Empty,
    ];

    private static string[] ItemCells(CliItem item) =>
    [
        item.Id ?? string.Empty,
        item.Name ?? string.Empty,
        item.Version ?? string.Empty,
        item.Available ?? string.Empty,
        HumanStatus(item.Status),
        CliTranslations.Detail(item.Kind, item.Detail ?? string.Empty),
    ];

    private static string? SectionTitle(string command) => command switch
    {
        "doctor" => "Diagnóstico do ambiente",
        "health" => "Saúde dos gerenciadores",
        "config list" => "Configurações",
        "schedule list" or "schedule status" => "Tarefas agendadas",
        "source list" => "Fontes configuradas",
        "logs list" => "Arquivos de log",
        _ => null,
    };

    /// <summary>Traduz estados internos conhecidos apenas na saída humana (o JSON mantém os valores originais).</summary>
    public static string HumanStatus(string? status) => status switch
    {
        null => string.Empty,
        "missing" => "ausente",
        "ready" => "pronto",
        "empty" => "vazio",
        "signature-invalid" => "assinatura inválida",
        "corrupt" => "corrompido",
        "unavailable" => "indisponível",
        "fail" => "falha",
        "warn" => "aviso",
        "disabled" => "desativado",
        "needs_reboot" => "reiniciar",
        "requires_elevation" => "administrador",
        "cancelled" => "cancelado",
        "partial" => "parcial",
        "failed" => "falha",
        "success" => "concluído",
        "sent" => "enviado",
        "verified" => "verificado",
        "stopped" => "parado",
        "seed" => "compartilhando",
        "receive" => "recebendo",
        "present" => "presente",
        "absent" => "ausente",
        "available" => "disponível",
        "logged-in" => "conectado",
        "logged-out" => "desconectado",
        "directory" => "pasta",
        "saved" => "salvo",
        "remote" => "na nuvem",
        "enabled" => "ativado",
        "leftover" => "sobra",
        "suggestion" => "sugestão",
        "removed" => "removido",
        "update-available" => "atualização disponível",
        "up-to-date" => "atualizado",
        "needs_attention" => "atenção",
        "Applied" => "aplicado",
        "Skipped" => "ignorado",
        "Failed" => "falha",
        "Warning" => "aviso",
        _ => status,
    };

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
