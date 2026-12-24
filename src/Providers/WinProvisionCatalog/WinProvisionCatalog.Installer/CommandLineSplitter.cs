using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>
/// Divisor seguro de linhas de comando em vetor <c>argv</c> sem invocar <c>cmd.exe</c> nem shell.
/// Respeita aspas duplas e escapes de barra invertida antes de aspas, recusando caracteres de controle perigosos.
/// </summary>
public static class CommandLineSplitter
{
    /// <summary>
    /// Divide <paramref name="commandLine"/> em tokens <c>argv</c>. Lança <see cref="ArgumentException"/> se houver
    /// aspas não fechadas ou caracteres de controle proibidos (<c>\0</c>, <c>\r</c>, <c>\n</c>).
    /// </summary>
    public static IReadOnlyList<string> Split(string? commandLine)
    {
        if (!TrySplit(commandLine, out var tokens, out var error))
            throw new ArgumentException(error, nameof(commandLine));

        return tokens;
    }

    /// <summary>
    /// Tenta dividir <paramref name="commandLine"/> em tokens <c>argv</c>.
    /// </summary>
    public static bool TrySplit(
        string? commandLine,
        out IReadOnlyList<string> tokens,
        [NotNullWhen(false)] out string? error)
    {
        tokens = [];
        error = null;

        if (string.IsNullOrWhiteSpace(commandLine))
            return true;

        var list = new List<string>();
        var i = 0;
        var length = commandLine.Length;

        while (i < length)
        {
            while (i < length && IsSeparatorWhitespace(commandLine[i]))
                i++;

            if (i >= length)
                break;

            var current = new StringBuilder();
            var inQuotes = false;

            while (i < length)
            {
                var ch = commandLine[i];

                if (IsForbiddenControlChar(ch))
                {
                    error = "A linha de comando contém caracteres de controle inválidos.";
                    return false;
                }

                if (ch == '\\')
                {
                    var backslashCount = 0;
                    while (i < length && commandLine[i] == '\\')
                    {
                        backslashCount++;
                        i++;
                    }

                    if (i < length && commandLine[i] == '"')
                    {
                        current.Append('\\', backslashCount / 2);
                        if (backslashCount % 2 == 1)
                        {
                            current.Append('"');
                        }
                        else
                        {
                            inQuotes = !inQuotes;
                        }

                        i++;
                    }
                    else
                    {
                        current.Append('\\', backslashCount);
                    }

                    continue;
                }

                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    i++;
                    continue;
                }

                if (!inQuotes && IsSeparatorWhitespace(ch))
                    break;

                current.Append(ch);
                i++;
            }

            if (inQuotes)
            {
                error = "A linha de comando contém aspas duplas não fechadas.";
                return false;
            }

            list.Add(current.ToString());
        }

        tokens = list;
        return true;
    }

    /// <summary>
    /// Combina <paramref name="silentArgs"/>, <paramref name="customArgs"/> e <paramref name="profileCustomArgs"/>
    /// exatamente nessa ordem, em uma lista plana de tokens <c>argv</c>.
    /// </summary>
    public static bool TryCombine(
        string? silentArgs,
        string? customArgs,
        string? profileCustomArgs,
        out IReadOnlyList<string> combined,
        [NotNullWhen(false)] out string? error)
    {
        combined = [];

        if (!TrySplit(silentArgs, out var silentTokens, out error))
            return false;

        if (!TrySplit(customArgs, out var customTokens, out error))
            return false;

        if (!TrySplit(profileCustomArgs, out var profileTokens, out error))
            return false;

        if (silentTokens.Count == 0 && customTokens.Count == 0 && profileTokens.Count == 0)
            return true;

        var result = new List<string>(silentTokens.Count + customTokens.Count + profileTokens.Count);
        result.AddRange(silentTokens);
        result.AddRange(customTokens);
        result.AddRange(profileTokens);
        combined = result;
        return true;
    }

    private static bool IsSeparatorWhitespace(char ch) => ch is ' ' or '\t';

    private static bool IsForbiddenControlChar(char ch) =>
        ch is '\0' or '\r' or '\n' || (char.IsControl(ch) && ch != '\t');
}
