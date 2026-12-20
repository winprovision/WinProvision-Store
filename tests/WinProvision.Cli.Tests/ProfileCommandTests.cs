using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class ProfileCommandTests
{
    [Theory]
    [InlineData("""{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":"Git.Git"}]}}""", ExitCodes.Success)]
    [InlineData("""{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":""}]}}""", ExitCodes.Usage)]
    public async Task ProfileValidateReportsTheResult(string json, int expected)
    {
        var file = Path.Combine(Path.GetTempPath(), $"wp-profile-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, json);
        try
        {
            var output = new StringWriter();
            var runner = new CliRunner(null!, output, new StringWriter());

            var code = await runner.RunAsync(["profile", "validate", file, "--json"]);

            Assert.Equal(expected, code);
            Assert.Contains("\"command\":\"profile validate\"", output.ToString());
        }
        finally
        {
            File.Delete(file);
        }
    }
}
