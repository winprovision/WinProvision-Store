using System.Text.RegularExpressions;

namespace WinProvision.Engine.Base.Parsing;

/// <summary>A fixed-width table printed by a CLI: its header cells and its data rows, in column order.</summary>
public sealed record ParsedTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public static ParsedTable Empty { get; } = new([], []);
}

/// <summary>
/// Locale-independent parser for tables printed by CLI package managers. Columns are derived from the
/// spacing of the header line (cells are separated by two or more spaces, or by one when the rows confirm the
/// column boundary), so localized header names
/// (e.g. "Versão", "Correspondência") parse exactly like the English ones. The table starts at the first
/// line that is a dashed separator and is preceded by a non-blank header line; blank lines after it are skipped.
/// Rows are sliced by the header offsets; the last cell receives the rest of the line.
/// </summary>
public static partial class PositionalTableParser
{
    public static ParsedTable Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var reader = new StringReader(output);
        return Parse(ReadLines(reader));
    }

    public static ParsedTable Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var all = lines as IReadOnlyList<string> ?? lines.ToList();
        for (var index = 1; index < all.Count; index++)
        {
            if (IsBlank(all[index - 1]) || !IsSeparator(all[index]))
                continue;

            var cells = HeaderCells(all[index - 1], all, index + 1);
            var starts = cells.Select(cell => cell.Start).ToArray();
            var rows = new List<IReadOnlyList<string>>();
            foreach (var line in all.Skip(index + 1))
            {
                if (IsRow(line, starts))
                    rows.Add(SliceRow(line, starts));
            }

            return new ParsedTable(cells.Select(cell => cell.Text).ToList(), rows);
        }

        return ParsedTable.Empty;
    }

    // Footers such as "2 upgrades available." are prose with single spaces. A data row shows cell gaps or,
    // when every cell fills its column, has a cell starting exactly under each header.
    private static bool IsRow(string line, int[] starts) =>
        !IsBlank(line) && (MultiCellPattern().IsMatch(line) || FillsEveryColumn(line, starts));

    /// <summary>
    /// A column as wide as its header is printed with a single space before the next one ("Nome ID"). Such a word
    /// starts a column only when the rows of the table confirm it: none crosses the boundary and one has text there.
    /// </summary>
    private static List<(string Text, int Start)> HeaderCells(string header, IReadOnlyList<string> lines, int firstRow)
    {
        var words = WordPattern().Matches(header).Select(m => m.Index).ToArray();
        var wordStarts = words.ToArray();
        var rows = lines.Skip(firstRow)
            .TakeWhile(line => !IsBlank(line) && !IsSeparator(line))
            .Where(line => IsRow(line, wordStarts))
            .ToList();

        var cells = new List<(string Text, int Start)>();
        foreach (Match cell in CellPattern().Matches(header))
        {
            var start = cell.Index;
            foreach (var word in words.Where(word => word > cell.Index && word < cell.Index + cell.Length))
            {
                if (!IsColumnStart(word, words, rows))
                    continue;

                cells.Add((header[start..word].TrimEnd(), start));
                start = word;
            }

            cells.Add((header[start..(cell.Index + cell.Length)], start));
        }

        return cells;
    }

    private static bool IsColumnStart(int position, int[] words, List<string> rows)
    {
        var next = words.FirstOrDefault(word => word > position, int.MaxValue);
        var hasText = false;
        foreach (var row in rows)
        {
            if (row.Length <= position)
                continue;
            if (row[position - 1] != ' ')
                return false;
            if (row[position] != ' ')
                hasText = true;
            else if (!IsBlank(row[position..Math.Min(next, row.Length)]))
                return false;
        }

        return hasText;
    }

    private static IEnumerable<string> ReadLines(TextReader reader)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
            yield return line;
    }

    private static string[] SliceRow(string line, int[] starts)
    {
        var cells = new string[starts.Length];
        for (int i = 0; i < starts.Length; i++)
        {
            int start = starts[i];
            if (start >= line.Length)
            {
                cells[i] = string.Empty;
                continue;
            }

            int end = i + 1 < starts.Length ? Math.Min(starts[i + 1], line.Length) : line.Length;
            cells[i] = line.Substring(start, end - start).Trim();
        }

        return cells;
    }

    /// <summary>The row with the widest cells has single spaces only. The last cell may be missing, never two of them.</summary>
    private static bool FillsEveryColumn(string line, int[] starts)
    {
        if (starts.Length < 3 || line.Length <= starts[^2])
            return false;

        foreach (var start in starts.AsSpan(1))
        {
            if (start < line.Length && (line[start - 1] != ' ' || line[start] == ' '))
                return false;
        }

        return true;
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static bool IsSeparator(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 3)
            return false;

        foreach (var ch in trimmed)
        {
            if (ch != '-')
                return false;
        }

        return true;
    }

    [GeneratedRegex(@"\S+")]
    private static partial Regex WordPattern();

    /// <summary>A cell is a run of words separated by single spaces; two or more spaces end the cell.</summary>
    [GeneratedRegex(@"\S+(?: \S+)*")]
    private static partial Regex CellPattern();

    /// <summary>Two non-blank text runs separated by two or more spaces: the visible shape of a table row.</summary>
    [GeneratedRegex(@"\S {2,}\S")]
    private static partial Regex MultiCellPattern();
}
