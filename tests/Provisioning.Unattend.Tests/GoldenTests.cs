using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

/// <summary>Retrato do XML de cada predefinição. Para atualizar: <c>UPDATE_GOLDEN=1 dotnet test</c>.</summary>
public sealed partial class GoldenTests
{
    [GeneratedRegex(@"\s*<Plan [^>]*>.*?</Plan>", RegexOptions.Singleline)]
    private static partial Regex StoredPlan();

    public static TheoryData<string, UnattendArchitecture> Cases()
    {
        var data = new TheoryData<string, UnattendArchitecture>();
        foreach (var preset in new[] { UnattendPresets.Default, UnattendPresets.Clean, UnattendPresets.VirtualMachine })
        {
            foreach (var architecture in Enum.GetValues<UnattendArchitecture>())
                data.Add(preset, architecture);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSnapshot(string id, UnattendArchitecture architecture)
    {
        var plan = Preset(id);
        var xml = UnattendXmlBuilder.Build(plan with { General = plan.General with { Architecture = architecture } });
        var actual = StoredPlan().Replace(xml, "").ReplaceLineEndings("\n");

        var file = Path.Combine(Folder(), "Golden", $"{id}.xml");
        if (architecture == UnattendArchitecture.Amd64 && Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, actual);
        }

        // x86 e arm64 só podem diferir do amd64 na arquitetura dos componentes.
        var expected = File.ReadAllText(file).ReplaceLineEndings("\n")
            .Replace("processorArchitecture=\"amd64\"", $"processorArchitecture=\"{architecture.ToString().ToLowerInvariant()}\"", StringComparison.Ordinal);
        Assert.Equal(expected, actual);
    }

    private static string Folder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
