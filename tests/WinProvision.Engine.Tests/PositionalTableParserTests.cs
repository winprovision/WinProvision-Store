using WinProvision.Engine.Base.Parsing;
using Xunit;

namespace WinProvision.Engine.Tests;

public sealed class PositionalTableParserTests
{
    [Fact]
    public void LocalizedHeadersProduceTheSameCellsAsEnglish()
    {
        const string english = """
            Name            Id           Version
            ---------------------------------------
            Git             Git.Git      2.47.1
            """;
        const string portuguese = """
            Nome            Id           Versão
            ---------------------------------------
            Git             Git.Git      2.47.1
            """;

        var en = PositionalTableParser.Parse(english);
        var pt = PositionalTableParser.Parse(portuguese);

        Assert.Equal(["Name", "Id", "Version"], en.Headers);
        Assert.Equal(["Nome", "Id", "Versão"], pt.Headers);
        Assert.Equal(en.Rows[0], pt.Rows[0]);
        Assert.Equal(["Git", "Git.Git", "2.47.1"], pt.Rows[0]);
    }

    [Fact]
    public void EmptyMiddleCellIsKeptAsEmptyString()
    {
        const string output = """
            Name        Id          Available   Source
            ------------------------------------------
            Git         Git.Git                 winget
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Equal(["Git", "Git.Git", string.Empty, "winget"], table.Rows[0]);
    }

    [Fact]
    public void RowThatFillsEveryColumnIsKeptAndProseIsNot()
    {
        // Saída real do "winget upgrade": a primeira linha tem a maior célula de cada coluna.
        const string output = """
            Nome                                          ID                              Versão            Disponível      Origem
            ----------------------------------------------------------------------------------------------------------------------
            Microsoft .NET Framework 4.8.1 Targeting Pack Microsoft.WindowsSDK.10.0.28000 < 10.0.28000.1721 10.0.28000.3231 winget
            Microsoft .NET SDK 10.0.404 (x64)             Microsoft.DotNet.SDK.10         10.0.404          10.0.405        winget
            2 atualizações disponíveis.
            1 pacotes têm números de versão que não podem ser determinados. Use --include-unknown para ver todos os resultados.
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["Microsoft .NET Framework 4.8.1 Targeting Pack", "Microsoft.WindowsSDK.10.0.28000",
            "< 10.0.28000.1721", "10.0.28000.3231", "winget"], table.Rows[0]);
    }

    [Fact]
    public void TextWithoutSeparatorYieldsNoTable()
    {
        var table = PositionalTableParser.Parse("No installed package found matching input criteria.");

        Assert.Empty(table.Headers);
        Assert.Empty(table.Rows);
    }

    [Fact]
    public void ProseFooterAfterTableIsNotReturnedAsRow()
    {
        const string output = """
            Name        Id          Version
            ---------------------------------
            Git         Git.Git     2.47.1

            2 upgrades available.
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Single(table.Rows);
        Assert.Equal(["Git", "Git.Git", "2.47.1"], table.Rows[0]);
    }

    [Fact]
    public void SingleSpaceInHeaderSplitsColumnsWhenTheRowsConfirmIt()
    {
        // Saída real do "winget search": o nome mais longo é menor que o cabeçalho "Nome".
        const string output = """
            Nome ID      Versão   Origem
            -----------------------------
            Git  Git.Git 2.56.1.2 winget
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Equal(["Nome", "ID", "Versão", "Origem"], table.Headers);
        Assert.Equal(["Git", "Git.Git", "2.56.1.2", "winget"], Assert.Single(table.Rows));
    }

    [Fact]
    public void RowWithOnlySingleSpacesIsKeptWhenHeaderColumnsTouch()
    {
        const string output = """
            Nome ID      Versão Origem
            --------------------------
            Gitx Git.Git 2.47.1 winget
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Equal(["Gitx", "Git.Git", "2.47.1", "winget"], Assert.Single(table.Rows));
    }

    [Fact]
    public void HeaderWithTwoWordsStaysOneColumn()
    {
        const string output = """
            Name    Latest Version  Source
            ------------------------------
            Git     2.47.1          winget
            Code    1.0             winget
            """;

        var table = PositionalTableParser.Parse(output);

        Assert.Equal(["Name", "Latest Version", "Source"], table.Headers);
    }
}
