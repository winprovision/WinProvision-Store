using WinProvision.Engine.Base.Parsing;
using Xunit;

namespace WinProvision.Engine.Tests;

public sealed class BoxDrawingTableParserTests
{
    private static int[] FirstColumnAnchor(IReadOnlyList<string> headers) => [0];

    [Fact]
    public void ParsesSimpleTable()
    {
        string[] lines =
        [
            "┌──────────┬─────────┐",
            "│ Name     │ Id      │",
            "├──────────┼─────────┤",
            "│ App One  │ 9ABC123 │",
            "├──────────┼─────────┤",
            "│ App Two  │ 9DEF456 │",
            "└──────────┴─────────┘",
        ];

        var table = BoxDrawingTableParser.Parse(lines, FirstColumnAnchor);
        Assert.NotNull(table);
        Assert.Equal(["Name", "Id"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("App One", BoxDrawingTableParser.Cell(table.Rows[0], 0));
        Assert.Equal("9ABC123", BoxDrawingTableParser.Cell(table.Rows[0], 1));
        Assert.Equal("App Two", BoxDrawingTableParser.Cell(table.Rows[1], 0));
        Assert.Equal("9DEF456", BoxDrawingTableParser.Cell(table.Rows[1], 1));
        Assert.Equal(string.Empty, BoxDrawingTableParser.Cell(table.Rows[0], 99));
        Assert.Equal(1, BoxDrawingTableParser.FindColumn(table.Headers, "id"));
        Assert.Equal([0], BoxDrawingTableParser.FindAnchorColumns(table.Headers, "NAME"));
    }

    [Fact]
    public void MergesWrappedCellLinesAndMidWordBreaks()
    {
        string[] lines =
        [
            "┌────────┬──────────┐",
            "│ Id     │ Name     │",
            "├────────┼──────────┤",
            "│ 9ABC12 │ SuperLon │",
            "│        │ gAppName │",
            "│        │ Edition  │",
            "└────────┴──────────┘",
        ];

        var table = BoxDrawingTableParser.Parse(lines, headers => BoxDrawingTableParser.FindAnchorColumns(headers, "Id"));
        Assert.NotNull(table);
        Assert.Single(table.Rows);
        Assert.Equal("9ABC12", table.Rows[0][0]);
        Assert.Equal("SuperLongAppName Edition", table.Rows[0][1]);
    }

    [Fact]
    public void StripsAnsiColorsAndIgnoresTextBeforeAndAfter()
    {
        string[] lines =
        [
            "Searching Microsoft Store...",
            "\x1B[32m┌──────┬──────┐\x1B[0m",
            "\x1B[1m│ Name │ Id   │\x1B[0m",
            "├──────┼──────┤",
            "│ \x1B[36mDemo\x1B[0m │ \x1B[33m9XYZ\x1B[0m │",
            "└──────┴──────┘",
            "Done.",
        ];

        var table = BoxDrawingTableParser.Parse(lines, FirstColumnAnchor);
        Assert.NotNull(table);
        Assert.Single(table.Rows);
        Assert.Equal("Demo", table.Rows[0][0]);
        Assert.Equal("9XYZ", table.Rows[0][1]);
    }

    [Fact]
    public void ReturnsNullForEmptyOrHeaderOnlyTableWithoutBody()
    {
        Assert.Null(BoxDrawingTableParser.Parse([], FirstColumnAnchor));

        string[] noBody =
        [
            "┌──────┬──────┐",
            "│ Name │ Id   │",
            "└──────┴──────┘",
        ];
        Assert.Null(BoxDrawingTableParser.Parse(noBody, FirstColumnAnchor));

        string[] separatorBeforeHeader =
        [
            "┌──────┬──────┐",
            "├──────┼──────┤",
            "└──────┴──────┘",
        ];
        Assert.Null(BoxDrawingTableParser.Parse(separatorBeforeHeader, FirstColumnAnchor));
    }

    [Fact]
    public void HandlesTruncatedTableAndMismatchedColumnCounts()
    {
        string[] lines =
        [
            "┌──────┬──────┐",
            "│ Name │ Id   │",
            "├──────┼──────┤",
            "│ Good │ 1234 │",
            "├──────┼──────┤",
            "│ OnlyOneColumn │",
            "│ A │ B │ C │",
        ];

        var table = BoxDrawingTableParser.Parse(lines, FirstColumnAnchor);
        Assert.NotNull(table);
        Assert.Single(table.Rows);
        Assert.Equal("Good", table.Rows[0][0]);
    }

    [Fact]
    public void HandlesWideEastAsianCharactersInMidWordBreak()
    {
        string[] lines =
        [
            "┌──────┬──────┐",
            "│ Id   │ Name │",
            "├──────┼──────┤",
            "│ 9AAA │ 日本語 │",
            "│      │ アプリ │",
            "└──────┴──────┘",
        ];

        var table = BoxDrawingTableParser.Parse(lines, FirstColumnAnchor);
        Assert.NotNull(table);
        Assert.Single(table.Rows);
        Assert.Equal("日本語アプリ", table.Rows[0][1]);
    }
}
