using System.Text.RegularExpressions;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

/// <summary>
/// O Windows PE tem só parte das ferramentas do Windows, e os testes rodam num Windows completo: sem esta lista, um
/// programa ausente no PE (como o <c>findstr</c>) passaria em tudo e só falharia na instalação.
/// </summary>
public sealed partial class WinPeToolsTests
{
    /// <summary>
    /// Conferidas em <c>\Windows\System32</c> da imagem 2 do <c>sources\boot.wim</c> (Windows 11 pt-BR, build 26300).
    /// Antes de acrescentar uma, confira no boot.wim: <c>7z l boot.wim 2\Windows\System32\*</c>.
    /// </summary>
    private static readonly string[] Allowed =
        ["bcdboot", "bcdedit", "cmd", "diskpart", "dism", "drvload", "find", "reg", "robocopy", "wpeutil"];

    private static IEnumerable<UnattendPlan> Plans()
    {
        yield return new UnattendPlan();
        var everything = new UnattendPlan
        {
            General = new() { BypassWindows11Requirements = true, DisplayLanguage = "pt-BR", Keyboards = ["0416:00010416"], TimeZone = "E. South America Standard Time" },
            AccountsAndNetwork = new() { VirtIoGuestTools = true },
            DiskAndPe = new()
            {
                AskTargetDisk = true,
                OnlyFixedDisk = true,
                OnlySataNvmeScsi = true,
                CompactOs = true,
                DriverPaths = [@"D:\drivers"],
                PauseBeforePartitioning = true,
                PauseBeforeReboot = true,
            },
            System = new()
            {
                Disable8Dot3Names = true,
                PagingFile = UnattendPagingFileMode.Custom,
            },
        };
        yield return everything;
        yield return everything with { DiskAndPe = everything.DiskAndPe with { AskTargetDisk = false, CustomDiskpartScript = "SELECT DISK=0\nCLEAN\nASSIGN LETTER=S\nASSIGN LETTER=W" } };
    }

    [Fact]
    public void PeScriptRunsExactlyTheAllowedTools()
    {
        var used = Plans().SelectMany(p => Tools(UnattendWinPeScriptBuilder.Build(p))).Distinct().Order(StringComparer.Ordinal);

        // Igualdade nos dois sentidos: ferramenta nova reprova, e a lista não guarda o que ninguém usa.
        Assert.Equal(Allowed, used);
    }

    [Fact]
    public void WindowsPePassOnlyStartsAllowedTools()
    {
        foreach (var plan in Plans())
        {
            var paths = Settings(Build(plan), "windowsPE")!.Descendants(U + "Path").Select(p => p.Value).ToList();

            Assert.NotEmpty(paths);
            Assert.All(paths, path => Assert.Contains(Path.GetFileNameWithoutExtension(path.Split(' ')[0]).ToLowerInvariant(), Allowed));
        }
    }

    [Theory]
    [InlineData("findstr.exe /i x X:\\check.out")]
    [InlineData("type X:\\a | sort")]
    [InlineData("if errorlevel 1 timeout /t 5")]
    [InlineData("for /f %%a in ('powershell -c 1') do echo %%a")]
    public void DetectorSeesToolsMissingFromWindowsPe(string line) =>
        Assert.Contains(Tools([line]), tool => !Allowed.Contains(tool));

    /// <summary>
    /// Programas citados nas linhas: tudo que termina em <c>.exe</c>/<c>.com</c> e toda palavra solta com o nome de
    /// um programa deste Windows. Textos entre aspas, <c>echo</c> e caminhos só testados com <c>if exist</c> não contam,
    /// nem nomes de variáveis (<c>set CHOICE</c>).
    /// </summary>
    private static IEnumerable<string> Tools(IEnumerable<string> script)
    {
        // O PowerShell fica numa subpasta do System32.
        var host = Directory.EnumerateFiles(Environment.SystemDirectory)
            .Concat(Directory.EnumerateFiles(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0")))
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".com")
            .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
            .ToHashSet();

        foreach (var raw in script)
        {
            var line = raw.Trim();
            if (line.StartsWith("echo", StringComparison.OrdinalIgnoreCase))
                continue;
            line = Variable().Replace(IfExist().Replace(Quoted().Replace(line, " "), " "), " ");
            line = RegVerb().Replace(line, "reg.exe");

            foreach (var word in line.Split([' ', '\t', '&', '|', '(', ')', '<', '>', '\'', '@'], StringSplitOptions.RemoveEmptyEntries))
            {
                var name = word[(word.LastIndexOf('\\') + 1)..].ToLowerInvariant();
                if (name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".com", StringComparison.Ordinal))
                    yield return name[..^4];
                else if (!word.Contains('\\') && host.Contains(name))
                    yield return name;
            }
        }
    }

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\bif (not )?exist \S+", RegexOptions.IgnoreCase)]
    private static partial Regex IfExist();

    [GeneratedRegex(@"\bset (/p )?\w+", RegexOptions.IgnoreCase)]
    private static partial Regex Variable();

    /// <summary><c>query</c> também é um programa do Windows; aqui é só o verbo do <c>reg</c>.</summary>
    [GeneratedRegex(@"\breg\.exe query\b", RegexOptions.IgnoreCase)]
    private static partial Regex RegVerb();
}
