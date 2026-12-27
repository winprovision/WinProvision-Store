using System.Globalization;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Implementação em terminal de <see cref="IWinPeInteractiveSession"/>.
/// Lê teclas via <see cref="IWinPeConsole.ReadKey"/> para suportar cancelamento por Esc
/// e nunca prossegue se a entrada padrão estiver redirecionada.
/// </summary>
public sealed class ConsoleWinPeInteractiveSession(IWinPeConsole console) : IWinPeInteractiveSession
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private static readonly IReadOnlyList<(string Id, string Label)> DefaultEditions =
    [
        ("Core", "Home"),
        ("CoreSingleLanguage", "Home Single Language"),
        ("Professional", "Pro"),
        ("ProfessionalEducation", "Professional Education"),
        ("ProfessionalWorkstation", "Professional Workstation"),
        ("Education", "Education"),
    ];

    private readonly IWinPeConsole _console = console ?? throw new ArgumentNullException(nameof(console));

    /// <summary>No terminal só a edição do download é escolhida; origem, versão e idioma ficam os da mídia.</summary>
    public async Task<OperationResult<WinPeSystemChoice>> AskSystemAsync(
        WinPeSystemQuestion question,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);

        if (question.Error is { } error)
            _console.WriteLine(error);

        var choice = question.Default;
        if (choice.Source != WinPeImageSource.DownloadEsd)
        {
            // Sem escolha a fazer: repetir a pergunta depois de um erro giraria sem fim.
            return question.Error is null
                ? OperationResults.Ok(choice)
                : OperationResults.Fail<WinPeSystemChoice>(OperationErrorCode.PackageNotFound, question.Error);
        }

        var edition = await AskEditionAsync(choice.EditionId, cancellationToken).ConfigureAwait(false);
        return edition.IsSuccess && edition.Value is not null
            ? OperationResults.Ok(choice with { EditionId = edition.Value })
            : new OperationResult<WinPeSystemChoice>(edition.Status, default, edition.ErrorCode, edition.Message, edition.NativeExitCode);
    }

    /// <summary>No terminal os extras ficam como a mídia os definiu.</summary>
    public Task<OperationResult<WinPeExtrasAnswer>> AskExtrasAsync(
        WinPeExtrasQuestion question,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        return Task.FromResult(OperationResults.Ok(new WinPeExtrasAnswer(question.Current)));
    }

    public async Task<OperationResult<string>> AskEditionAsync(
        string defaultEditionId,
        CancellationToken cancellationToken = default)
    {
        if (_console.IsInputRedirected)
            return RedirectedError<string>();

        var normalizedDefault = string.IsNullOrWhiteSpace(defaultEditionId)
            ? null
            : defaultEditionId.Trim();

        var options = new List<(string Id, string Label)>(DefaultEditions);
        if (normalizedDefault is not null
            && !options.Any(o => string.Equals(o.Id, normalizedDefault, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add((normalizedDefault, normalizedDefault));
        }

        _console.WriteLine("========================================================================");
        _console.WriteLine(" WinProvision WinPE Interativo — Edição do Windows");
        _console.WriteLine("========================================================================");
        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            var isDefault = normalizedDefault is not null
                && string.Equals(option.Id, normalizedDefault, StringComparison.OrdinalIgnoreCase);
            var label = string.Equals(option.Id, option.Label, StringComparison.OrdinalIgnoreCase)
                ? option.Id
                : $"{option.Id} ({option.Label})";
            var suffix = isDefault ? " [padrão]" : string.Empty;
            _console.WriteLine($"  {i + 1}. {label}{suffix}");
        }

        var prompt = normalizedDefault is not null
            ? $"Escolha o número da edição (Enter = {normalizedDefault}, Esc = cancelar): "
            : "Escolha o número da edição (Esc = cancelar): ";

        while (true)
        {
            var read = await ReadLineAsync(prompt, cancellationToken).ConfigureAwait(false);
            if (!read.IsSuccess)
                return new OperationResult<string>(read.Status, default, read.ErrorCode, read.Message, read.NativeExitCode);

            var input = read.Value ?? string.Empty;
            if (input.Length == 0)
            {
                if (normalizedDefault is not null)
                    return OperationResults.Ok(normalizedDefault);

                _console.WriteLine("Informe o número de uma edição da lista.");
                continue;
            }

            if (int.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var choice)
                && choice >= 1
                && choice <= options.Count)
            {
                return OperationResults.Ok(options[choice - 1].Id);
            }

            _console.WriteLine($"Opção inválida: '{input}'. Digite um número entre 1 e {options.Count}.");
        }
    }

    public async Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(
        WinPeDiskQuestion question,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);

        if (_console.IsInputRedirected)
            return RedirectedError<WinPeDiskAnswer>();

        _console.WriteLine("========================================================================");
        _console.WriteLine(" WinProvision WinPE Interativo — Seleção de Disco");
        _console.WriteLine("========================================================================");
        foreach (var option in question.Disks)
        {
            var line = FormatDiskLine(option.Disk);
            if (option.Selectable)
            {
                _console.WriteLine($"  {line}");
            }
            else
            {
                var reason = string.IsNullOrWhiteSpace(option.BlockedReason)
                    ? "não elegível"
                    : option.BlockedReason.Trim();
                _console.WriteLine($"  {line} [INDISPONÍVEL: {reason}]");
            }

            if (!string.IsNullOrWhiteSpace(option.Warning))
                _console.WriteLine($"    ATENÇÃO: {option.Warning}");
        }

        _console.WriteLine("========================================================================");
        if (!string.IsNullOrWhiteSpace(question.Error))
            _console.WriteLine($" {question.Error}");

        var back = question.CanGoBack ? ", V = voltar" : string.Empty;

        WinPeDiskOption? selectedOption = null;
        while (selectedOption is null)
        {
            var read = await ReadLineAsync(
                $"Digite o número do disco do Windows (A = atualizar{back}, Esc = cancelar): ",
                cancellationToken).ConfigureAwait(false);

            if (!read.IsSuccess)
                return new OperationResult<WinPeDiskAnswer>(read.Status, default, read.ErrorCode, read.Message, read.NativeExitCode);

            var input = (read.Value ?? string.Empty).Trim();
            if (input.Length == 0)
            {
                _console.WriteLine("Não há disco padrão. Digite o número de um disco selecionável.");
                continue;
            }

            if (input.Equals("A", StringComparison.OrdinalIgnoreCase))
                return OperationResults.Ok(new WinPeDiskAnswer(0, question.DefaultWipeScope, WinPeDiskAction.Refresh));

            if (question.CanGoBack && input.Equals("V", StringComparison.OrdinalIgnoreCase))
                return OperationResults.Ok(new WinPeDiskAnswer(0, question.DefaultWipeScope, WinPeDiskAction.Back));

            if (!int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var diskNumber))
            {
                _console.WriteLine($"Número de disco inválido: '{input}'.");
                continue;
            }

            var candidate = question.Disks.FirstOrDefault(d => d.Disk.DiskNumber == diskNumber);
            if (candidate is null)
            {
                _console.WriteLine($"Disco {diskNumber} não encontrado na lista.");
                continue;
            }

            if (!candidate.Selectable)
            {
                var reason = string.IsNullOrWhiteSpace(candidate.BlockedReason)
                    ? "não elegível"
                    : candidate.BlockedReason.Trim();
                _console.WriteLine($"Disco {diskNumber} não pode ser escolhido: {reason}");
                continue;
            }

            selectedOption = candidate;
        }

        var defaultScopeNumber = ScopeToNumber(question.DefaultWipeScope);
        _console.WriteLine("O que deve ser apagado?");
        _console.WriteLine($"  1. Só esse disco (Disco {selectedOption.Disk.DiskNumber}){DefaultMarker(defaultScopeNumber == 1)}");
        _console.WriteLine($"  2. Todos os SSDs{DefaultMarker(defaultScopeNumber == 2)}");
        _console.WriteLine($"  3. Todos os HDs{DefaultMarker(defaultScopeNumber == 3)}");
        _console.WriteLine($"  4. Todos os internos{DefaultMarker(defaultScopeNumber == 4)}");

        while (true)
        {
            var read = await ReadLineAsync(
                $"Escolha uma opção (Enter = {defaultScopeNumber}, Esc = cancelar): ",
                cancellationToken).ConfigureAwait(false);

            if (!read.IsSuccess)
                return new OperationResult<WinPeDiskAnswer>(read.Status, default, read.ErrorCode, read.Message, read.NativeExitCode);

            var input = (read.Value ?? string.Empty).Trim();
            if (input.Length == 0)
                return OperationResults.Ok(new WinPeDiskAnswer(selectedOption.Disk.DiskNumber, question.DefaultWipeScope));

            var scope = input switch
            {
                "1" => (WinPeWipeScope?)WinPeWipeScope.OsDiskOnly,
                "2" => WinPeWipeScope.AllSsd,
                "3" => WinPeWipeScope.AllHdd,
                "4" => WinPeWipeScope.AllInternal,
                _ => null,
            };

            if (scope.HasValue)
                return OperationResults.Ok(new WinPeDiskAnswer(selectedOption.Disk.DiskNumber, scope.Value));

            _console.WriteLine($"Opção inválida: '{input}'. Digite 1, 2, 3 ou 4.");
        }
    }

    public async Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(
        WinPePartitionPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (_console.IsInputRedirected)
        {
            return RedirectedError<WinPeConfirmChoice>();
        }

        _console.WriteLine("========================================================================");
        _console.WriteLine(" CONFIRMAÇÃO FINAL — OS DISCOS ABAIXO SERÃO APAGADOS PERMANENTEMENTE");
        _console.WriteLine("========================================================================");
        _console.WriteLine($" Disco do Windows (SO): {FormatDiskLine(plan.OsDisk)}");
        if (plan.SecondaryDisks.Count > 0)
        {
            _console.WriteLine(" Discos secundários que serão apagados:");
            foreach (var sec in plan.SecondaryDisks)
                _console.WriteLine($"   - {FormatDiskLine(sec)}");
        }
        else
        {
            _console.WriteLine(" Discos secundários que serão apagados: nenhum");
        }

        _console.WriteLine("========================================================================");

        var read = await ReadLineAsync(
            "Digite exatamente APAGAR (maiúsculas) para confirmar, V para voltar ou Esc para cancelar: ",
            cancellationToken).ConfigureAwait(false);

        if (!read.IsSuccess)
            return new OperationResult<WinPeConfirmChoice>(read.Status, default, read.ErrorCode, read.Message, read.NativeExitCode);

        if (string.Equals(read.Value, "APAGAR", StringComparison.Ordinal))
            return OperationResults.Ok(WinPeConfirmChoice.Erase);

        if (string.Equals(read.Value, "V", StringComparison.OrdinalIgnoreCase))
            return OperationResults.Ok(WinPeConfirmChoice.Back);

        _console.WriteLine("Confirmação não corresponde a APAGAR. Operação cancelada sem alterar nenhum disco.");
        return OperationResults.Cancelled<WinPeConfirmChoice>("Apagamento cancelado: confirmação APAGAR não foi digitada exatamente.");
    }

    private async Task<OperationResult<string>> ReadLineAsync(
        string prompt,
        CancellationToken cancellationToken)
    {
        _console.Write(prompt);
        var buffer = new StringBuilder();

        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _console.WriteLine(string.Empty);
                return OperationResults.Cancelled<string>("Operação cancelada pelo usuário.");
            }

            if (_console.IsInputRedirected)
            {
                _console.WriteLine(string.Empty);
                return RedirectedError<string>();
            }

            while (!_console.KeyAvailable)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _console.WriteLine(string.Empty);
                    return OperationResults.Cancelled<string>("Operação cancelada pelo usuário.");
                }

                if (_console.IsInputRedirected)
                {
                    _console.WriteLine(string.Empty);
                    return RedirectedError<string>();
                }

                try
                {
                    await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _console.WriteLine(string.Empty);
                    return OperationResults.Cancelled<string>("Operação cancelada pelo usuário.");
                }
            }

            var key = _console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Escape)
            {
                _console.WriteLine(string.Empty);
                _console.WriteLine("Cancelado pelo usuário.");
                return OperationResults.Cancelled<string>("Operação cancelada pelo usuário.");
            }

            if (key.Key == ConsoleKey.Enter)
            {
                _console.WriteLine(string.Empty);
                return OperationResults.Ok(buffer.ToString());
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                    _console.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
                _console.Write(key.KeyChar.ToString());
            }
        }
    }

    private static OperationResult<T> RedirectedError<T>() =>
        OperationResults.Fail<T>(
            OperationErrorCode.SessionNotInteractive,
            "A entrada do console está redirecionada. O modo interativo exige um terminal real.");

    private static int ScopeToNumber(WinPeWipeScope scope) => scope switch
    {
        WinPeWipeScope.OsDiskOnly => 1,
        WinPeWipeScope.AllSsd => 2,
        WinPeWipeScope.AllHdd => 3,
        WinPeWipeScope.AllInternal => 4,
        _ => 1,
    };

    private static string DefaultMarker(bool isDefault) => isDefault ? " [padrão]" : string.Empty;

    private static string FormatDiskLine(WinPeDiskInfo disk)
    {
        var gib = (disk.SizeBytes / (double)WinPeDiskSelector.BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture);
        var model = string.IsNullOrWhiteSpace(disk.Model) ? "(modelo desconhecido)" : disk.Model.Trim();
        var serial = string.IsNullOrWhiteSpace(disk.SerialNumber) ? "-" : disk.SerialNumber.Trim();
        return $"Disco {disk.DiskNumber} | {disk.BusType}/{disk.MediaKind} | {gib} GiB | {model} | Série: {serial} | Partições: {disk.PartitionCount}";
    }
}
