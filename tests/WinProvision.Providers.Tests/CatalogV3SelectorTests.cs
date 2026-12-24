using System.Runtime.InteropServices;
using WinProvision.Contracts.Packages;
using WinProvision.Providers.WinProvisionCatalog.Installer;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3SelectorTests
{
    [Fact]
    public void EmptyInstallersReturnsNoInstallers()
    {
        var request = new InstallerSelectionRequest("x64");

        var result = CatalogInstallerSelector.Select([], request);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Selected);
        Assert.Equal(-1, result.Index);
        Assert.Equal(InstallerSelectionFailure.NoInstallers, result.Failure);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Fact]
    public void UnknownSystemArchitectureReturnsNoCompatibleArchitecture()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64"),
            Candidate(1, arch: "neutral")
        };

        var result = CatalogInstallerSelector.Select(installers, new InstallerSelectionRequest("riscv64"));

        Assert.False(result.IsSuccess);
        Assert.Equal(InstallerSelectionFailure.NoCompatibleArchitecture, result.Failure);
    }

    [Theory]
    [MemberData(nameof(ArchitecturePreferenceCases))]
    public void SelectsHighestPriorityCompatibleArchitecture(
        string systemArch,
        string[] candidateArchsInManifestOrder,
        int expectedSelectedIndex)
    {
        var installers = candidateArchsInManifestOrder
            .Select((arch, idx) => Candidate(idx, arch: arch))
            .ToArray();

        var result = CatalogInstallerSelector.Select(installers, new InstallerSelectionRequest(systemArch));

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Equal(expectedSelectedIndex, result.Index);
        Assert.Equal(installers[expectedSelectedIndex], result.Selected);
    }

    public static TheoryData<string, string[], int> ArchitecturePreferenceCases() => new()
    {
        // x64: x64 > neutral > x86 (arm64/arm ignorados)
        { "x64", ["arm64", "x86", "neutral", "x64"], 3 },
        { "x64", ["arm64", "x86", "neutral"], 2 },
        { "x64", ["arm64", "arm", "x86"], 2 },

        // arm64: arm64 > neutral > x64 > x86 > arm
        { "arm64", ["arm", "x86", "x64", "neutral", "arm64"], 4 },
        { "arm64", ["arm", "x86", "x64", "neutral"], 3 },
        { "arm64", ["arm", "x86", "x64"], 2 },
        { "arm64", ["arm", "x86"], 1 },
        { "arm64", ["arm"], 0 },

        // x86: x86 > neutral (x64/arm64/arm ignorados)
        { "x86", ["x64", "arm64", "neutral", "x86"], 3 },
        { "x86", ["x64", "neutral"], 1 },

        // arm: arm > neutral (x64/arm64/x86 ignorados)
        { "arm", ["x64", "x86", "neutral", "arm"], 3 },
        { "arm", ["x64", "neutral"], 1 },

        // aliases normalizados
        { "AMD64", ["i386", "aarch64", "amd64"], 2 }
    };

    [Theory]
    [MemberData(nameof(IncompatibleArchitectureCases))]
    public void IncompatibleArchitecturesReturnNoCompatibleArchitecture(
        string systemArch,
        string[] candidateArchs)
    {
        var installers = candidateArchs
            .Select((arch, idx) => Candidate(idx, arch: arch))
            .ToArray();

        var result = CatalogInstallerSelector.Select(installers, new InstallerSelectionRequest(systemArch));

        Assert.False(result.IsSuccess);
        Assert.Equal(InstallerSelectionFailure.NoCompatibleArchitecture, result.Failure);
    }

    public static TheoryData<string, string[]> IncompatibleArchitectureCases() => new()
    {
        { "x64", ["arm64", "arm", "unknown"] },
        { "x86", ["x64", "arm64", "arm"] },
        { "arm", ["x64", "arm64", "x86"] },
        { "arm64", ["unknown", ""] }
    };

    [Fact]
    public void Arm64DisablesX64EmulationWhenRequested()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64"),
            Candidate(1, arch: "x86")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("arm64", AllowX64OnArm64: false));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Index);

        var onlyX64 = new[] { Candidate(0, arch: "x64") };
        var failResult = CatalogInstallerSelector.Select(
            onlyX64,
            new InstallerSelectionRequest("arm64", AllowX64OnArm64: false));

        Assert.False(failResult.IsSuccess);
        Assert.Equal(InstallerSelectionFailure.NoCompatibleArchitecture, failResult.Failure);
    }

    [Theory]
    [MemberData(nameof(ScopeMatchCases))]
    public void ScopeFilterNeverRelaxesRequestedScope(
        PackageScope requestedScope,
        string?[] candidateScopes,
        bool expectSuccess,
        int expectedIndex)
    {
        var installers = candidateScopes
            .Select((scope, idx) => Candidate(idx, arch: "x64", scope: scope))
            .ToArray();

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: requestedScope));

        if (expectSuccess)
        {
            Assert.True(result.IsSuccess, result.Reason);
            Assert.Equal(expectedIndex, result.Index);
        }
        else
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(InstallerSelectionFailure.NoMatchingScope, result.Failure);
        }
    }

    public static TheoryData<PackageScope, string?[], bool, int> ScopeMatchCases() => new()
    {
        // Machine só aceita "machine"; nunca relaxa para "user" ou null
        { PackageScope.Machine, ["user", null, "machine"], true, 2 },
        { PackageScope.Machine, ["user", null], false, -1 },
        { PackageScope.Machine, ["user"], false, -1 },
        { PackageScope.Machine, [null], false, -1 },

        // User só aceita "user"; nunca relaxa para "machine" ou null
        { PackageScope.User, ["machine", null, "user"], true, 2 },
        { PackageScope.User, ["machine", null], false, -1 },
        { PackageScope.User, ["machine"], false, -1 },
        { PackageScope.User, [null], false, -1 },

        // Default aceita qualquer escopo mantendo a ordem do manifesto
        { PackageScope.Default, ["user", "machine"], true, 0 },
        { PackageScope.Default, [null, "machine"], true, 0 },
        { PackageScope.Default, ["machine", "user"], true, 0 }
    };

    [Theory]
    [MemberData(nameof(LocalePreferenceCases))]
    public void SelectsBestMatchingLocale(
        string[] preferredLocales,
        string?[] candidateLocales,
        int expectedIndex)
    {
        var installers = candidateLocales
            .Select((locale, idx) => Candidate(idx, arch: "x64", locale: locale))
            .ToArray();

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", PreferredLocales: preferredLocales));

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Equal(expectedIndex, result.Index);
    }

    public static TheoryData<string[], string?[], int> LocalePreferenceCases() => new()
    {
        // exato pt-BR > pt > pt-PT > null > en-US > en > en-GB > outros
        { ["pt-BR"], ["ja-JP", "en-US", null, "pt-PT", "pt", "pt-BR"], 5 },
        { ["pt-BR"], ["ja-JP", "en-US", null, "pt-PT", "pt"], 4 },
        { ["pt-BR"], ["ja-JP", "en-US", null, "pt-PT"], 3 },
        { ["pt-BR"], ["ja-JP", "en-US", null], 2 },
        { ["pt-BR"], ["ja-JP", "en-GB", "en", "en-US"], 3 },
        { ["pt-BR"], ["ja-JP", "en-GB", "en"], 2 },
        { ["pt-BR"], ["ja-JP", "en-GB"], 1 },

        // Lista ordenada de preferência
        { ["pt-BR", "en-US"], ["fr-FR", "en-US", "pt-PT"], 2 },
        { ["pt-BR", "es-ES"], ["fr-FR", null, "es-ES"], 2 },
        { ["pt-BR", "pt-PT"], ["pt-AO", "pt-PT"], 1 },

        // Sem preferência explícita: neutro > en-US > en > outros
        { [], ["fr-FR", "en-US", null], 2 },
        { [], ["fr-FR", "en-US"], 1 }
    };

    [Fact]
    public void ArchitectureTakesPrecedenceOverLocale()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x86", locale: "pt-BR"),
            Candidate(1, arch: "x64", locale: "en-US")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", PreferredLocales: ["pt-BR"]));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void SkipsNotInstallableAndSelectsInstallableAlternative()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64", locale: "pt-BR", installable: false, uninstallableReason: "exe sem silentArgs"),
            Candidate(1, arch: "x86", locale: "en-US", installable: true)
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", PreferredLocales: ["pt-BR"]));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void AllNotInstallableReturnsNotInstallableWithPreservedReason()
    {
        const string expectedReason = "exe installer has no silent switches in manifest";
        var installers = new[]
        {
            Candidate(0, arch: "x64", scope: "machine", installable: false, uninstallableReason: expectedReason),
            Candidate(1, arch: "x86", scope: "machine", installable: false, uninstallableReason: "override blocked")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: PackageScope.Machine));

        Assert.False(result.IsSuccess);
        Assert.Equal(InstallerSelectionFailure.NotInstallable, result.Failure);
        Assert.Contains(expectedReason, result.Reason, StringComparison.Ordinal);
        Assert.Contains("override blocked", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowElevationFalseFiltersRequiredAndPrefersProhibited()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64", scope: "user", elevation: "required"),
            Candidate(1, arch: "x64", scope: "user", elevation: "unknown"),
            Candidate(2, arch: "x64", scope: "user", elevation: "self"),
            Candidate(3, arch: "x64", scope: "user", elevation: "prohibited")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: PackageScope.User, AllowElevation: false));

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Index);
    }

    [Fact]
    public void AllowElevationFalseWhenOnlyRequiredExistsReturnsElevationRequired()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64", scope: "user", elevation: "required"),
            Candidate(1, arch: "neutral", scope: "user", elevation: "required")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: PackageScope.User, AllowElevation: false));

        Assert.False(result.IsSuccess);
        Assert.Equal(InstallerSelectionFailure.ElevationRequired, result.Failure);
        Assert.Contains("elevação", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("machine", "unknown", false)]
    [InlineData(null, "unknown", false)]
    [InlineData("user", "unknown", true)]
    [InlineData(null, "self", true)]
    [InlineData("machine", "prohibited", true)]
    public void WithoutElevationOnlyRunsWhatDoesNotNeedIt(string? scope, string elevation, bool expected)
    {
        var result = CatalogInstallerSelector.Select(
            new[] { Candidate(0, arch: "x64", scope: scope, elevation: elevation) },
            new InstallerSelectionRequest("x64", AllowElevation: false));

        Assert.Equal(expected, result.IsSuccess);
    }

    [Fact]
    public void MachineContextSkipsUserScopeAndElevationProhibited()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64", scope: "user"),
            Candidate(1, arch: "x64", elevation: "prohibited"),
            Candidate(2, arch: "x64", scope: "machine")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", MachineContext: true));
        var userOnly = CatalogInstallerSelector.Select(
            installers[..2],
            new InstallerSelectionRequest("x64", MachineContext: true));

        Assert.Equal(2, result.Index);
        Assert.Equal(InstallerSelectionFailure.UnsuitableContext, userOnly.Failure);
    }

    [Fact]
    public void AllowElevationTrueAllowsRequiredWithoutBiasAgainstManifestOrder()
    {
        var installers = new[]
        {
            Candidate(0, arch: "x64", scope: "machine", elevation: "required"),
            Candidate(1, arch: "x64", scope: "machine", elevation: "prohibited")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: PackageScope.Machine, AllowElevation: true));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Index);
    }

    [Fact]
    public void TieBreaksByOriginalManifestIndex()
    {
        var installers = new[]
        {
            Candidate(5, arch: "x64", scope: "machine", locale: "en-US"),
            Candidate(2, arch: "x64", scope: "machine", locale: "en-US"),
            Candidate(9, arch: "x64", scope: "machine", locale: "en-US")
        };

        var result = CatalogInstallerSelector.Select(
            installers,
            new InstallerSelectionRequest("x64", RequestedScope: PackageScope.Machine, PreferredLocales: ["en-US"]));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Index);
        Assert.Equal(installers[1], result.Selected);
    }

    [Fact]
    public void SelectionIsPureDeterministicAndDoesNotMutateInput()
    {
        var installers = new List<CatalogInstallerCandidate>
        {
            Candidate(0, arch: "x86", scope: "machine", locale: "en-US"),
            Candidate(1, arch: "x64", scope: "machine", locale: "pt-BR"),
            Candidate(2, arch: "x64", scope: "user", locale: "pt-BR")
        };
        var snapshot = installers.ToArray();
        var request = new InstallerSelectionRequest(
            InstallerSelectionRequest.FromRuntimeArchitecture(Architecture.X64),
            PackageScope.Machine,
            ["pt-BR", "en-US"]);

        var first = CatalogInstallerSelector.Select(installers, request);
        var second = CatalogInstallerSelector.Select(installers, request);

        Assert.Equal(first, second);
        Assert.True(first.IsSuccess);
        Assert.Equal(1, first.Index);
        Assert.Equal(snapshot, installers);
    }

    private static CatalogInstallerCandidate Candidate(
        int index,
        string arch = "x64",
        string? scope = "machine",
        string? locale = null,
        string type = "inno",
        bool installable = true,
        string? uninstallableReason = null,
        string elevation = "unknown") =>
        new()
        {
            Index = index,
            Architecture = arch,
            Scope = scope,
            Locale = locale,
            Type = type,
            Installable = installable,
            UninstallableReason = uninstallableReason,
            Elevation = elevation,
            Url = $"https://example.invalid/installer-{index}.exe",
            Sha256 = new string('a', 64)
        };
}
