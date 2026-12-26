using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Gera scripts <c>diskpart</c> exclusivamente a partir de números, letras e rótulos ASCII validados (nunca texto livre
/// e nunca <c>SELECT PARTITION &lt;n&gt;</c> / <c>DELETE</c> por número). Nesta etapa suporta somente GPT/UEFI.
/// </summary>
public static partial class WinPeDiskpartScriptBuilder
{
    public const int MsrPartitionMb = 16;
    public const int MinSystemPartitionMb = 100;
    public const int MaxSystemPartitionMb = 4096;
    public const int MinRecoveryPartitionMb = 300;
    public const int MaxRecoveryPartitionMb = 20000;
    public const int MinStagePartitionMb = 512;

    public const string SystemVolumeLabel = "System";
    public const string WindowsVolumeLabel = "Windows";
    public const string RecoveryVolumeLabel = "Recovery";
    public const string StageVolumeLabel = WinPeStageState.DefaultStageLabel;

    public const string GptRecoveryTypeGuid = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";
    public const string GptRecoveryAttributes = "0x8000000000000001";

    public const char DefaultSystemLetter = 'S';
    public const char DefaultWindowsLetter = 'W';
    public const char DefaultStageLetter = 'T';
    public const char DefaultRecoveryLetter = 'R';

    private static readonly SearchValues<char> InvalidSecondaryLabelChars = SearchValues.Create("\\/:*?\"<>|'`$;&");

    [GeneratedRegex(@"(\d+)\s*(?:MB|MiB)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShrinkQueryMaxPattern();

    /// <summary>Gera script para consultar o espaço máximo redutível (<c>SHRINK QUERYMAX</c>) por letra de volume.</summary>
    public static OperationResult<string> BuildQueryShrinkMaxScript(char volumeLetter)
    {
        if (!TryNormalizeDriveLetter(volumeLetter, out var normalized))
            return Fail($"Letra de volume inválida para SHRINK QUERYMAX: '{volumeLetter}'.");

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT VOLUME {normalized}"));
        AppendLine(sb, "SHRINK QUERYMAX");
        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    /// <summary>Extrai o valor em MB retornado por <c>SHRINK QUERYMAX</c> independente de idioma (pt-BR/en-US).</summary>
    public static bool TryParseShrinkQueryMaxMb(string? diskpartOutput, out int maxShrinkMb)
    {
        maxShrinkMb = 0;
        if (string.IsNullOrWhiteSpace(diskpartOutput))
            return false;

        foreach (var line in diskpartOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = ShrinkQueryMaxPattern().Match(line);
            if (match.Success
                && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                && parsed >= 0)
            {
                maxShrinkMb = parsed;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reduz um volume NTFS existente (selecionado por letra de volume validada contra o GUID planejado)
    /// e cria a partição temporária <c>WP_STAGE</c> no espaço liberado, sem apagar nenhuma partição.
    /// </summary>
    public static OperationResult<string> BuildShrinkAndCreateStageScript(
        int diskNumber,
        char sourceVolumeLetter,
        int shrinkMb,
        char stageLetter = DefaultStageLetter)
    {
        if (diskNumber < 0)
            return Fail("Número de disco inválido.");
        if (!TryNormalizeDriveLetter(sourceVolumeLetter, out var normSource))
            return Fail($"Letra de volume inválida para SHRINK: '{sourceVolumeLetter}'.");
        if (shrinkMb < MinStagePartitionMb)
            return Fail($"Tamanho da partição WP_STAGE inválido: {shrinkMb} MB (mínimo {MinStagePartitionMb} MB).");
        if (!TryNormalizeDriveLetter(stageLetter, out var normStage))
            return Fail($"Letra de unidade inválida para WP_STAGE: '{stageLetter}'.");
        if (normSource == normStage)
            return Fail("A letra do volume reduzido não pode ser igual à letra de WP_STAGE.");

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT DISK {diskNumber}"));
        AppendLine(sb, FormattableString.Invariant($"SELECT VOLUME {normSource}"));
        AppendLine(sb, FormattableString.Invariant($"SHRINK DESIRED={shrinkMb} MINIMUM={shrinkMb}"));
        AppendLine(sb, "CREATE PARTITION PRIMARY");
        AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{StageVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normStage}"));
        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    /// <summary>
    /// Cria o layout GPT (EFI, MSR 16 MB, Windows) no espaço livre antes de <c>WP_STAGE</c>,
    /// após a exclusão seletiva por GUID GPT já ter sido confirmada via <see cref="IWinPeGptLayoutEditor"/>.
    /// Não contém <c>CLEAN</c> nem <c>DELETE PARTITION</c>.
    /// </summary>
    public static OperationResult<string> BuildCreateGptOsLayoutPreservingStageScript(
        int diskNumber,
        int systemPartitionMb,
        char systemLetter = DefaultSystemLetter,
        char windowsLetter = DefaultWindowsLetter)
    {
        if (diskNumber < 0)
            return Fail("Número de disco inválido.");
        if (systemPartitionMb is < MinSystemPartitionMb or > MaxSystemPartitionMb)
            return Fail($"Tamanho da partição EFI fora do intervalo ({MinSystemPartitionMb}..{MaxSystemPartitionMb} MB): {systemPartitionMb}.");
        if (!TryNormalizeDriveLetter(systemLetter, out var normSystem))
            return Fail($"Letra de unidade inválida para EFI: '{systemLetter}'.");
        if (!TryNormalizeDriveLetter(windowsLetter, out var normWindows))
            return Fail($"Letra de unidade inválida para Windows: '{windowsLetter}'.");
        if (normSystem == normWindows)
            return Fail("As letras de unidade de EFI e Windows não podem ser iguais.");

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT DISK {diskNumber}"));
        AppendLine(sb, FormattableString.Invariant($"CREATE PARTITION EFI SIZE={systemPartitionMb}"));
        AppendLine(sb, $"FORMAT QUICK FS=FAT32 LABEL=\"{SystemVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normSystem}"));
        AppendLine(sb, FormattableString.Invariant($"CREATE PARTITION MSR SIZE={MsrPartitionMb}"));
        AppendLine(sb, "CREATE PARTITION PRIMARY");
        AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{WindowsVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normWindows}"));
        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    /// <summary>
    /// Executa <c>CLEAN</c>, <c>CONVERT GPT</c> e cria o layout GPT completo (EFI, MSR 16 MB, Windows e Recovery opcional).
    /// Usado em <c>wipeThenDownload</c>, <c>localMedia</c> e disco vazio.
    /// </summary>
    public static OperationResult<string> BuildCleanAndCreateGptOsLayoutScript(
        int diskNumber,
        int systemPartitionMb,
        int? recoveryPartitionMb,
        char systemLetter = DefaultSystemLetter,
        char windowsLetter = DefaultWindowsLetter,
        char? recoveryLetter = DefaultRecoveryLetter)
    {
        if (diskNumber < 0)
            return Fail("Número de disco inválido.");
        if (systemPartitionMb is < MinSystemPartitionMb or > MaxSystemPartitionMb)
            return Fail($"Tamanho da partição EFI fora do intervalo ({MinSystemPartitionMb}..{MaxSystemPartitionMb} MB): {systemPartitionMb}.");
        if (!TryNormalizeDriveLetter(systemLetter, out var normSystem))
            return Fail($"Letra de unidade inválida para EFI: '{systemLetter}'.");
        if (!TryNormalizeDriveLetter(windowsLetter, out var normWindows))
            return Fail($"Letra de unidade inválida para Windows: '{windowsLetter}'.");
        if (normSystem == normWindows)
            return Fail("As letras de unidade de EFI e Windows não podem ser iguais.");

        char? normRecovery = null;
        if (recoveryPartitionMb.HasValue)
        {
            if (recoveryPartitionMb.Value is < MinRecoveryPartitionMb or > MaxRecoveryPartitionMb)
            {
                return Fail(
                    $"Tamanho da partição Recovery fora do intervalo ({MinRecoveryPartitionMb}..{MaxRecoveryPartitionMb} MB): {recoveryPartitionMb.Value}.");
            }

            if (!recoveryLetter.HasValue || !TryNormalizeDriveLetter(recoveryLetter.Value, out var r))
                return Fail($"Letra de unidade inválida para Recovery: '{recoveryLetter}'.");

            if (r == normSystem || r == normWindows)
                return Fail("A letra da partição Recovery não pode colidir com EFI ou Windows.");

            normRecovery = r;
        }

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT DISK {diskNumber}"));
        AppendLine(sb, "CLEAN");
        AppendLine(sb, "CONVERT GPT");
        AppendLine(sb, FormattableString.Invariant($"CREATE PARTITION EFI SIZE={systemPartitionMb}"));
        AppendLine(sb, $"FORMAT QUICK FS=FAT32 LABEL=\"{SystemVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normSystem}"));
        AppendLine(sb, FormattableString.Invariant($"CREATE PARTITION MSR SIZE={MsrPartitionMb}"));
        AppendLine(sb, "CREATE PARTITION PRIMARY");
        if (recoveryPartitionMb.HasValue)
        {
            AppendLine(sb, FormattableString.Invariant($"SHRINK DESIRED={recoveryPartitionMb.Value} MINIMUM={recoveryPartitionMb.Value}"));
        }

        AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{WindowsVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normWindows}"));

        if (recoveryPartitionMb.HasValue && normRecovery.HasValue)
        {
            AppendLine(sb, "CREATE PARTITION PRIMARY");
            AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{RecoveryVolumeLabel}\"");
            AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normRecovery.Value}"));
            AppendLine(sb, $"SET ID=\"{GptRecoveryTypeGuid}\"");
            AppendLine(sb, $"GPT ATTRIBUTES={GptRecoveryAttributes}");
        }

        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    /// <summary>
    /// Remove a partição temporária <c>WP_STAGE</c> (por volume), estende a partição Windows para ocupar todo o espaço livre
    /// e, quando configurado, cria a partição <c>Recovery</c> no final do disco.
    /// Deve ser executado somente após a aplicação da imagem ser concluída com sucesso.
    /// </summary>
    public static OperationResult<string> BuildRemoveStageExtendAndCreateRecoveryScript(
        int diskNumber,
        char stageLetter,
        char windowsLetter,
        int? recoveryPartitionMb,
        char? recoveryLetter = DefaultRecoveryLetter)
    {
        if (diskNumber < 0)
            return Fail("Número de disco inválido.");
        if (!TryNormalizeDriveLetter(stageLetter, out var normStage))
            return Fail($"Letra de unidade inválida para WP_STAGE: '{stageLetter}'.");
        if (!TryNormalizeDriveLetter(windowsLetter, out var normWindows))
            return Fail($"Letra de unidade inválida para Windows: '{windowsLetter}'.");
        if (normStage == normWindows)
            return Fail("As letras de WP_STAGE e Windows não podem ser iguais.");

        char? normRecovery = null;
        if (recoveryPartitionMb.HasValue)
        {
            if (recoveryPartitionMb.Value is < MinRecoveryPartitionMb or > MaxRecoveryPartitionMb)
            {
                return Fail(
                    $"Tamanho da partição Recovery fora do intervalo ({MinRecoveryPartitionMb}..{MaxRecoveryPartitionMb} MB): {recoveryPartitionMb.Value}.");
            }

            if (!recoveryLetter.HasValue || !TryNormalizeDriveLetter(recoveryLetter.Value, out var r))
                return Fail($"Letra de unidade inválida para Recovery: '{recoveryLetter}'.");

            if (r == normWindows || r == normStage)
                return Fail("A letra da partição Recovery não pode colidir com Windows ou WP_STAGE.");

            normRecovery = r;
        }

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT DISK {diskNumber}"));
        AppendLine(sb, FormattableString.Invariant($"SELECT VOLUME {normStage}"));
        AppendLine(sb, "DELETE PARTITION OVERRIDE");
        AppendLine(sb, FormattableString.Invariant($"SELECT VOLUME {normWindows}"));
        AppendLine(sb, "EXTEND");

        if (recoveryPartitionMb.HasValue && normRecovery.HasValue)
        {
            AppendLine(sb, FormattableString.Invariant($"SHRINK DESIRED={recoveryPartitionMb.Value} MINIMUM={recoveryPartitionMb.Value}"));
            AppendLine(sb, "CREATE PARTITION PRIMARY");
            AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{RecoveryVolumeLabel}\"");
            AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normRecovery.Value}"));
            AppendLine(sb, $"SET ID=\"{GptRecoveryTypeGuid}\"");
            AppendLine(sb, $"GPT ATTRIBUTES={GptRecoveryAttributes}");
        }

        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    /// <summary>
    /// Limpa um disco interno secundário, converte para GPT e cria uma única partição primária NTFS com rótulo ASCII validado.
    /// </summary>
    public static OperationResult<string> BuildCleanAndCreateGptSecondaryDataScript(
        int diskNumber,
        string label,
        char? assignLetter = null)
    {
        if (diskNumber < 0)
            return Fail("Número de disco secundário inválido.");
        if (!IsValidSecondaryVolumeLabel(label))
            return Fail($"Rótulo NTFS inválido (exige ASCII imprimível sem caracteres proibidos): '{label}'.");

        char? normLetter = null;
        if (assignLetter.HasValue)
        {
            if (!TryNormalizeDriveLetter(assignLetter.Value, out var letter))
                return Fail($"Letra de unidade inválida para disco secundário: '{assignLetter.Value}'.");
            normLetter = letter;
        }

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"SELECT DISK {diskNumber}"));
        AppendLine(sb, "CLEAN");
        AppendLine(sb, "CONVERT GPT");
        AppendLine(sb, "CREATE PARTITION PRIMARY");
        AppendLine(sb, $"FORMAT QUICK FS=NTFS LABEL=\"{label}\"");
        if (normLetter.HasValue)
            AppendLine(sb, FormattableString.Invariant($"ASSIGN LETTER={normLetter.Value}"));
        AppendLine(sb, "EXIT");
        return OperationResults.Ok(sb.ToString());
    }

    public static bool TryNormalizeDriveLetter(char letter, out char normalized)
    {
        var upper = char.ToUpperInvariant(letter);
        if (upper is >= 'A' and <= 'Z' && upper != 'X')
        {
            normalized = upper;
            return true;
        }

        normalized = '\0';
        return false;
    }

    /// <summary>Aceita somente caracteres ASCII imprimíveis (0x20..0x7E) sem caracteres proibidos em rótulos NTFS/diskpart.</summary>
    public static bool IsValidSecondaryVolumeLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 32 || label.Trim() != label)
            return false;

        if (label.AsSpan().ContainsAny(InvalidSecondaryLabelChars))
            return false;

        foreach (var ch in label)
        {
            if (ch is < '\x20' or > '\x7E')
                return false;
        }

        return true;
    }

    public static string BuildSecondaryLabel(string prefix, int oneBasedIndex)
    {
        var cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "Data" : prefix.Trim();
        return oneBasedIndex <= 1
            ? cleanPrefix
            : FormattableString.Invariant($"{cleanPrefix}-{oneBasedIndex}");
    }

    private static void AppendLine(StringBuilder sb, string line)
    {
        sb.Append(line);
        sb.Append("\r\n");
    }

    private static OperationResult<string> Fail(string message) =>
        OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, message);
}
