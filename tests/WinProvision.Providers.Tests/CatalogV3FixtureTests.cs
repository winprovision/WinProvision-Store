using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3FixtureTests
{
    private static string FixtureRoot => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "CatalogV3");

    [Fact]
    public void FixturesAndTestPublicKeyAreCopiedToOutput()
    {
        var validDir = Path.Combine(FixtureRoot, "valid");
        var invalidDir = Path.Combine(FixtureRoot, "invalid");
        var publicKeyPath = Path.Combine(FixtureRoot, "keys", "test-only-public.pem");

        Assert.True(Directory.Exists(validDir));
        Assert.True(Directory.Exists(invalidDir));
        Assert.True(File.Exists(publicKeyPath));

        var expectedValid = new[]
        {
            "root.json",
            "search.json",
            "state.json",
            "override.json",
            "curated.json",
            "product.inno.json",
            "product.curated.json",
            "version.msi.json",
            "version.inno.json",
            "version.nsis.json",
            "version.exe-no-switch.json",
            "version.zip-nested.json",
            "version.portable.json",
            "version.msix.json",
            "version.with-dependency.json",
        };

        foreach (var file in expectedValid)
        {
            var fullPath = Path.Combine(validDir, file);
            Assert.True(File.Exists(fullPath), $"Fixture ausente: {file}");
            using var doc = JsonDocument.Parse(File.ReadAllBytes(fullPath));
            Assert.NotEqual(JsonValueKind.Undefined, doc.RootElement.ValueKind);
        }

        Assert.NotEmpty(Directory.GetFiles(invalidDir, "*.json"));

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(File.ReadAllText(publicKeyPath));
        Assert.Equal(256, ecdsa.KeySize);
    }
}
