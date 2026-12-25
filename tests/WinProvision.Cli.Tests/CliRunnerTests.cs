using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Settings;
using WinProvision.Platform.Settings;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using WinProvision.Platform.Leftovers;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Providers.Provisioning.AppxCleanup;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Providers.Provisioning.Orchestrator;
using WinProvision.Providers.Provisioning.SystemTweaks;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CliRunnerTests
{
    private static readonly PackageSearchResult GitResult = new(
        new PackageIdentity("winget", "Git.Git"), "Git", "2.45.0");

    [Fact]
    public async Task SearchReturnsJsonEnvelopeWithItems()
    {
        var harness = Build(new FakeProvider("winget", [GitResult]));

        var code = await harness.Runner.RunAsync(["search", "git", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("\"command\":\"search\"", harness.Output.ToString());
        Assert.Contains("\"id\":\"Git.Git\"", harness.Output.ToString());
    }

    [Fact]
    public async Task SearchWithNoMatchesFailsWithExitOne()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["search", "nada"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("Buscando nada", harness.Error.ToString());
        Assert.Contains("Nenhum pacote encontrado.", harness.Error.ToString());
    }

    [Fact]
    public async Task ExactSearchFiltersByNameOrId()
    {
        var harness = Build(new FakeProvider("winget", [GitResult]));

        var code = await harness.Runner.RunAsync(["search", "Git", "--exact", "--json"]);
        var miss = await harness.Runner.RunAsync(["search", "Gi", "--exact", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal(ExitCodes.Failure, miss);
    }

    [Fact]
    public async Task ListWithEmptyInstalledSucceeds()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["list"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Nenhum pacote instalado encontrado.", harness.Output.ToString());
    }

    [Fact]
    public async Task InstallOnUnregisteredSourceFailsCleanly()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["install", "Some.App", "--source", "msstore", "--json"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("\"exitCode\":1", harness.Output.ToString());
        Assert.Contains("ProviderUnavailable", harness.Output.ToString());
    }

    [Fact]
    public async Task InstallSucceedsThroughOrchestrator()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["install", "Git.Git", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("\"status\":\"success\"", harness.Output.ToString());
    }

    [Fact]
    public async Task UnknownCommandIsUsageError()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["frobnicate"]);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("Erro:", harness.Error.ToString());
    }

    [Fact]
    public async Task HelpPrintsUsageAndSucceeds()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["--help"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("winprovision search", harness.Output.ToString());
    }

    [Fact]
    public async Task KnownErrorCodeTranslates()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["error", "0x8A150014"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("NoApplicationsFound", harness.Output.ToString());
    }

    [Fact]
    public async Task UnknownErrorCodeFails()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["error", "0x12345678"]);

        Assert.Equal(ExitCodes.Failure, code);
    }

    [Fact]
    public async Task SourceAddIsDelegatedToTheProviderThatSupportsSources()
    {
        var provider = new FakeProvider("winget", []);
        var harness = Build(provider);

        var code = await harness.Runner.RunAsync(["source", "add", "--name", "x", "--url", "https://example.invalid", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("add:x", provider.SourceCalls);
    }

    [Fact]
    public async Task ShowVersionsListsEveryVersionTheProviderOffers()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["show", "Some.App", "--versions", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("2.0.0", harness.Output.ToString());
        Assert.Contains("1.0.0", harness.Output.ToString());
    }

    [Theory]
    [InlineData("--source", "msstore")]
    [InlineData("--source", "all")]
    public async Task ShowFindsAStoreProductThatTheSearchDoesNotReturn(string option, string source)
    {
        var harness = Build(new FakeProvider("msstore", [])
        {
            Versions = [],
            Details = new PackageDetails(new PackageIdentity("msstore", "9NHL4NSC67WM"), "Notepads App", ""),
        });

        var code = await harness.Runner.RunAsync(["show", "9NHL4NSC67WM", option, source, "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Notepads App", harness.Output.ToString());
    }

    [Fact]
    public async Task ShowStillFailsForAStoreProductThatDoesNotExist()
    {
        var harness = Build(new FakeProvider("msstore", []) { Versions = [] });

        Assert.Equal(ExitCodes.Failure, await harness.Runner.RunAsync(["show", "9NHL4NSC67WZ", "--source", "msstore", "--json"]));
    }

    [Fact]
    public async Task UpgradeAllForwardsIncludeUnknownToTheProvider()
    {
        var provider = new FakeProvider("winget", []);
        var harness = Build(provider);

        await harness.Runner.RunAsync(["upgrade", "--all", "--include-unknown", "--json"]);

        Assert.True(provider.LastIncludeUnknown);
    }

    [Fact]
    public async Task InstallForwardsForceToTheProvider()
    {
        var provider = new FakeProvider("winget", []);
        var harness = Build(provider);

        await harness.Runner.RunAsync(["install", "Some.App", "--force", "--json"]);

        Assert.True(provider.LastInstall?.Force);
    }

    [Fact]
    public async Task SourceListShowsRegisteredProviders()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["source", "list"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("winget", harness.Output.ToString());
    }

    [Fact]
    public async Task DoctorFailsWhenToolsFolderIsMissing()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["doctor"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("ausente", harness.Output.ToString());
        Assert.Contains("Diagnosticando ambiente", harness.Error.ToString());
    }

    [Fact]
    public async Task DoctorValidatesEachRequiredToolIndividually()
    {
        // Tools/ inexistente: cada ferramenta obrigatória precisa aparecer como item próprio, não agregada.
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["doctor", "--json"]);

        Assert.Equal(ExitCodes.Failure, code);
        var output = harness.Output.ToString();
        foreach (var tool in ToolCatalog.Required)
            Assert.Contains($"\"{tool}\"", output);
        Assert.Equal(ToolCatalog.Required.Count, output.Split("\"kind\":\"tool\"").Length - 1);
    }

    [Fact]
    public async Task ApplyWithoutProvisioningEngineFails()
    {
        var profile = Path.Combine(Path.GetTempPath(), $"wp-cli-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(profile, "{\"schemaVersion\":1}");
        try
        {
            var harness = Build(new FakeProvider("winget", []));

            var code = await harness.Runner.RunAsync(["apply", profile, "--phase", "setup-complete"]);

            Assert.Equal(ExitCodes.Failure, code);
            Assert.Contains("indisponível", harness.Error.ToString());
        }
        finally
        {
            File.Delete(profile);
        }
    }

    [Fact]
    public async Task ApplyMalformedProfileIsUsageError()
    {
        var profile = Path.Combine(Path.GetTempPath(), $"wp-cli-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(profile, "{ isto não é json");
        try
        {
            var harness = Build(new FakeProvider("winget", []));

            var code = await harness.Runner.RunAsync(["apply", profile, "--phase", "interactive"]);

            Assert.Equal(ExitCodes.Usage, code);
        }
        finally
        {
            File.Delete(profile);
        }
    }

    /// <summary>A fase first-logon ignora itens de máquina: isso não pode sair como sucesso completo.</summary>
    [Fact]
    public async Task ApplyWithSkippedItemsReportsPartial()
    {
        var profile = Path.Combine(Path.GetTempPath(), $"wp-cli-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(profile,
            """{"schemaVersion":1,"tweaks":[{"id":"hklm-item","scope":"Machine","subKey":"SOFTWARE\\WinProvisionTest","valueName":"V","value":1}]}""");
        try
        {
            var registry = new WindowsRegistryService();
            var processes = new ProcessRunner();
            var provisioning = new ProvisioningOrchestrator(
                new SystemTweakEngine(registry),
                new AppxCleanupService(processes),
                new OfficeInstaller(new NoDownloads(), processes, Path.GetTempPath()),
                registry);
            var harness = Build(provisioning, new FakeProvider("winget", []));

            var code = await harness.Runner.RunAsync(["apply", profile, "--phase", "first-logon"]);

            Assert.Equal(ExitCodes.Partial, code);
            Assert.Contains("PARCIAL", harness.Error.ToString());
            Assert.Contains("hklm-item", harness.Error.ToString());
        }
        finally
        {
            File.Delete(profile);
        }
    }

    private static ProvisioningOrchestrator NewProvisioning()
    {
        var registry = new WindowsRegistryService();
        var processes = new ProcessRunner();
        return new ProvisioningOrchestrator(
            new SystemTweakEngine(registry),
            new AppxCleanupService(processes),
            new OfficeInstaller(new NoDownloads(), processes, Path.GetTempPath()),
            registry);
    }

    private static async Task<(int Code, Harness Harness)> ApplyJsonAsync(string json, params string[] extraArguments)
    {
        var profile = Path.Combine(Path.GetTempPath(), $"wp-cli-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(profile, json);
        try
        {
            var harness = Build(NewProvisioning(), new FakeProvider("winget", []));
            var code = await harness.Runner.RunAsync(["apply", profile, .. extraArguments]);
            return (code, harness);
        }
        finally
        {
            File.Delete(profile);
        }
    }

    /// <summary>Uma receita sem itens (ou um arquivo de outro formato lido como receita) não pode sair com exit 0 sem aplicar nada.</summary>
    [Theory]
    [InlineData("""{"schemaVersion":1}""", "--phase", "interactive")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"appearance":{"theme":{"appsMode":"Dark"}}}""", "--phase", "first-logon")]
    public async Task ApplyEmptyRecipeIsUsageError(string json, params string[] extra)
    {
        var (code, harness) = await ApplyJsonAsync(json, extra);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("nada para aplicar", harness.Error.ToString());
    }

    [Fact]
    public async Task ApplyDeclarativeProfileRejectsPhase()
    {
        var (code, harness) = await ApplyJsonAsync("""{"schemaVersion":2}""", "--phase", "interactive");

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("declarativo", harness.Error.ToString());
    }

    [Fact]
    public async Task ApplyRecipeWithoutPhaseRejectsDryRun()
    {
        var (code, harness) = await ApplyJsonAsync("""{"schemaVersion":1,"tweaks":[]}""", "--dry-run");

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("schemaVersion 1", harness.Error.ToString());
    }

    /// <summary>schemaVersion 2 sem --phase segue para o perfil declarativo (aqui sem o serviço, por isso o erro é de indisponibilidade).</summary>
    [Fact]
    public async Task ApplyDeclarativeProfileGoesToTheProfileEngine()
    {
        var (code, harness) = await ApplyJsonAsync("""{"schemaVersion":2}""");

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("indisponível", harness.Error.ToString());
        Assert.DoesNotContain("nada para aplicar", harness.Error.ToString());
    }

    private static InstalledPackage Upgradable(string id, string from, string to) =>
        new(new PackageIdentity("winget", id), id, from, to);

    [Fact]
    public async Task UpgradeAllWritesOneAlignedLinePerPackageAndASummary()
    {
        var harness = Build(new FakeProvider("winget", [])
        {
            Upgrades = [Upgradable("7zip.7zip", "24.08", "24.09"), Upgradable("Git.Git", "2.47.0", "2.47.1")],
        });

        var code = await harness.Runner.RunAsync(["upgrade", "--all"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal(
            [
                "Atualizando 2 pacotes",
                "",
                "  OK 7zip.7zip   24.08 -> 24.09",
                "  OK Git.Git     2.47.0 -> 2.47.1",
                "",
                "2 atualizados.",
            ],
            harness.Output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        Assert.Contains("1 de 2  7zip.7zip", harness.Error.ToString());
        Assert.Contains("2 de 2  Git.Git", harness.Error.ToString());
    }

    [Fact]
    public async Task UpgradeAllMarksFailuresAndCountsThem()
    {
        var harness = Build(new FakeProvider("winget", [])
        {
            Upgrades = [Upgradable("Git.Git", "1", "2")],
            FailingUpgrade = "Git.Git",
        });

        var code = await harness.Runner.RunAsync(["upgrade", "--all"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("  X Git.Git   1 -> 2  Falhou", harness.Output.ToString());
        Assert.Contains("1 falha.", harness.Output.ToString());
        Assert.Contains("instalador falhou", harness.Error.ToString());
        Assert.DoesNotContain("Unknown", harness.Error.ToString());
        Assert.DoesNotContain("Exit code", harness.Output.ToString());
    }

    [Fact]
    public async Task UpgradeAllDoesNotSayNoUpdatesWhenAllQueriesFail()
    {
        var harness = Build(new FakeProvider("winget", []) { FailUpgradesQuery = true });

        var code = await harness.Runner.RunAsync(["upgrade", "--all"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.DoesNotContain("Nenhuma atualização disponível.", harness.Output.ToString());
        Assert.Contains("incompleta", harness.Error.ToString());
    }

    [Fact]
    public async Task UpgradeAllWarnsAboutIncompleteCheckWhenOneProviderFails()
    {
        var harness = Build(
            new FakeProvider("winget", []) { Upgrades = [Upgradable("Git.Git", "1", "2")] },
            new FakeProvider("choco", []) { FailUpgradesQuery = true });

        var code = await harness.Runner.RunAsync(["upgrade", "--all"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("incompleta", harness.Error.ToString());
        Assert.Contains("  OK Git.Git", harness.Output.ToString());
    }

    [Fact]
    public async Task UpgradeAllAbortsCleanlyWhenCancelledMidway()
    {
        using var cts = new CancellationTokenSource();
        var harness = Build(new FakeProvider("winget", [])
        {
            Upgrades = [Upgradable("7zip.7zip", "1", "2"), Upgradable("Git.Git", "3", "4")],
            OnUpgrade = id =>
            {
                if (id == "Git.Git")
                    throw new OperationCanceledException(cts.Token);
            },
        });
        cts.Cancel();

        var code = await harness.Runner.RunAsync(["upgrade", "--all"], cts.Token);

        Assert.Equal(ExitCodes.Cancelled, code);
        Assert.Contains("Operação cancelada.", harness.Error.ToString());
    }

    [Theory]
    [InlineData("all")]
    [InlineData("winget")]
    public async Task UpgradeAllHoldsBackStuckUpgradesWithAnySource(string source)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wp-stuck-{Guid.NewGuid():N}.json");
        try
        {
            var harness = Build(new FakeProvider("winget", [])
            {
                Upgrades = [Upgradable("Git.Git", "1", "2"), Upgradable("7zip.7zip", "3", "4")],
            });
            var stuck = new StuckUpgradeStore(path, threshold: 1);
            stuck.RecordUpgradeSuccess(new PackageIdentity("winget", "Git.Git"), "1", "2");
            harness.Packages.StuckUpgrades = stuck;

            await harness.Runner.RunAsync(["upgrade", "--all", "--source", source]);

            var output = harness.Output.ToString();
            var error = harness.Error.ToString();
            Assert.Contains("Atualizando 1 pacote", output);
            Assert.Contains("1 atualização retida por repetir sem avanço de versão.", error);
            Assert.Contains("  OK 7zip.7zip", output);
            Assert.DoesNotContain("Git.Git", output);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("install", "1 instalado")]
    [InlineData("upgrade", "1 atualizado")]
    [InlineData("uninstall", "1 desinstalado")]
    public async Task SinglePackageOperationsUseTheSameFormat(string verb, string counted)
    {
        var harness = Build(new FakeProvider("winget", []));

        await harness.Runner.RunAsync([verb, "Git.Git"]);

        Assert.Contains("  OK Git.Git", harness.Output.ToString());
        Assert.Contains($"{counted}.", harness.Output.ToString());
        Assert.DoesNotContain("Exit code", harness.Output.ToString());
    }

    [Fact]
    public async Task SearchClearsInteractiveProgressBeforeWritingResult()
    {
        var registry = new ProviderRegistry();
        registry.Register("winget", () => new FakeProvider("winget", [GitResult]));
        var orchestrator = new MultiProviderOrchestrator(registry);
        var toolsRoot = Path.Combine(Path.GetTempPath(), $"wp-tools-missing-{Guid.NewGuid():N}");
        var services = new CliServices(
            registry, orchestrator, new FakeEngines(),
            Provisioning: null, Environment: new ExecutionEnvironment(),
            ToolsRoot: toolsRoot, Tools: new ToolRegistry(toolsRoot, "win-x64"),
            LogDirectory: null, ExecutablePath: "winprovision.exe");

        var shared = new StringWriter();
        var interactive = TerminalCapabilities.From(
            stdoutRedirected: false, stderrRedirected: false, noColor: null,
            vtEnabledOut: true, vtEnabledErr: true, unicode: true, width: 100);
        var runner = new CliRunner(services, shared, shared, interactive);

        var code = await runner.RunAsync(["search", "git"]);

        Assert.Equal(ExitCodes.Success, code);
        var combined = shared.ToString();
        Assert.Contains("Buscando git", combined);
        var cursorRestored = combined.IndexOf("\x1b[?25h", StringComparison.Ordinal);
        var resultStarts = combined.IndexOf("Git.Git", StringComparison.Ordinal);
        Assert.True(cursorRestored >= 0, $"Expected cursor restore in: {combined}");
        Assert.True(resultStarts > cursorRestored, $"Expected result after cursor restore. combined={combined}");
        var afterResult = combined[resultStarts..].ReplaceLineEndings("\n");
        Assert.DoesNotContain("\r", afterResult);
        Assert.DoesNotContain("\x1b[2K", afterResult);
        Assert.DoesNotContain("\x1b[?25", afterResult);
    }

    [Fact]
    public async Task UninstallWithLeftoversHumanOutputUsesSingleNaturalSummary()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wp-leftover-human-{Guid.NewGuid():N}.json");
        try
        {
            var leftovers = new FakeLeftovers(new PendingLeftoverStore(path, () => DateTimeOffset.UnixEpoch), fails: false);
            var provider = new FakeProvider("winget", [])
            {
                Installed = [new InstalledPackage(new PackageIdentity("winget", "Git.Git"), "Git", "2.45.0")],
            };
            var harness = Build(null, leftovers, provider);

            var code = await harness.Runner.RunAsync(["uninstall", "Git.Git", "--leftovers", "list"]);

            Assert.Equal(ExitCodes.Success, code);
            var output = harness.Output.ToString();
            Assert.DoesNotContain("uninstall concluído:", output);
            Assert.Contains("1 desinstalado. Sobras: 1.", output);
            Assert.Single(output.ReplaceLineEndings("\n").Split('\n'), line => line.Contains("1 desinstalado"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SearchHelpIncludesExamplesAndPerManagerLimitExplanation()
    {
        var harness = Build(new FakeProvider("winget", []));

        var code = await harness.Runner.RunAsync(["search", "--help"]);

        Assert.Equal(ExitCodes.Success, code);
        var output = harness.Output.ToString();
        Assert.Contains("Ex.:", output);
        Assert.Contains("por gerenciador", output);
    }

    [Fact]
    public async Task InstallReportsProgressToStderrWithoutPollutingStdout()
    {
        var harness = Build(new FakeProvider("winget", [])
        {
            OnInstall = progress => progress?.Report(new OperationProgress("download", 50, "raw tool line")),
        });

        var code = await harness.Runner.RunAsync(["install", "Git.Git"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Baixando", harness.Error.ToString());
        Assert.DoesNotContain("raw tool line", harness.Error.ToString());
        Assert.DoesNotContain("Baixando", harness.Output.ToString());
    }

    [Theory]
    [InlineData("remove", false, false, ExitCodes.Success, 0)]
    [InlineData("remove", true, false, ExitCodes.Failure, 1)] // a sobra que falhou fica para depois
    [InlineData("list", true, false, ExitCodes.Success, 0)]
    [InlineData("remove", true, true, ExitCodes.RebootRequired, 1)] // nada é removido antes do reinício
    public async Task UninstallReportsLeftoversThatCouldNotBeRemoved(string mode, bool fails, bool reboot, int expected, int pending)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var boot = DateTimeOffset.UtcNow;
            var leftovers = new FakeLeftovers(new PendingLeftoverStore(path, () => boot), fails);
            var provider = new FakeProvider("winget", [])
            {
                Installed = [new InstalledPackage(new PackageIdentity("winget", "Git.Git"), "Git", "1.0")],
                UninstallResult = reboot ? OperationResult.RebootRequired() : OperationResult.Ok(),
            };
            var harness = Build(null, leftovers, provider);

            var code = await harness.Runner.RunAsync(["uninstall", "Git.Git", "--leftovers", mode, "--json"]);

            Assert.Equal(expected, code);
            Assert.Contains($"\"exitCode\":{expected}", harness.Output.ToString());
            Assert.Equal(mode == "remove" && !reboot, leftovers.Removing);
            boot = boot.AddHours(1);
            Assert.Equal(pending, leftovers.Pending.Due().Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(new[] { "install", "Git.Git", "--json" }, "choco", PackageScope.Machine)]
    [InlineData(new[] { "install", "Git.Git", "--source", "winget", "--scope", "user", "--json" }, "winget", PackageScope.User)]
    public async Task InstallUsesDefaultSourceAndScopeFromSettingsOnlyWhenNotInformed(string[] args, string source, PackageScope scope)
    {
        var file = Path.Combine(Path.GetTempPath(), $"wp-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonSettingsStore(file);
            var settings = new AppSettings();
            await store.SaveAsync(settings with { Packages = settings.Packages with { DefaultSource = "choco", DefaultScope = "machine" } });
            var winget = new FakeProvider("winget", []);
            var choco = new FakeProvider("chocolatey", []);
            var harness = BuildWithSettings(store, winget, choco);

            var code = await harness.Runner.RunAsync(args);

            Assert.Equal(ExitCodes.Success, code);
            var used = source == "winget" ? winget : choco;
            Assert.Equal(scope, used.LastInstall?.Scope);
            Assert.Null((used == winget ? choco : winget).LastInstall);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("updates")]
    [InlineData("updates", "--json")]
    public async Task UpdatesWithFailedQueryDoesNotClaimThereIsNothingToUpdate(params string[] args)
    {
        var harness = Build(new FakeProvider("winget", []) { FailUpgradesQuery = true });

        var code = await harness.Runner.RunAsync(args);

        var text = harness.Output.ToString() + harness.Error;
        Assert.Equal(ExitCodes.Failure, code);
        Assert.DoesNotContain("Nenhuma atualiza", text);
        Assert.Contains("incompleta", args.Length > 1 ? System.Text.RegularExpressions.Regex.Unescape(text) : text);
    }

    [Fact]
    public async Task UpdatesForwardsIncludeUnknownToTheProvider()
    {
        var provider = new FakeProvider("winget", []);
        var harness = Build(provider);

        var code = await harness.Runner.RunAsync(["updates", "--include-unknown", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.True(provider.LastIncludeUnknown);
    }

    [Fact]
    public async Task ShowPrintsDetailsOnlyInHumanOutput()
    {
        var details = new PackageDetails(GitResult.Identity, "Git", "2.45.0", Publisher: "Editora Exemplo",
            Description: "Controle de versão.");
        var harness = Build(new FakeProvider("winget", [GitResult]) { Details = details });

        var code = await harness.Runner.RunAsync(["show", "Git.Git"]);
        var human = harness.Output.ToString();
        await harness.Runner.RunAsync(["show", "Git.Git", "--json"]);
        var json = harness.Output.ToString()[human.Length..];

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Editor: Editora Exemplo", human);
        Assert.Contains("Descrição: Controle de versão.", human);
        Assert.DoesNotContain("Editora Exemplo", json);
    }

    private sealed class FakeLeftovers(PendingLeftoverStore pending, bool fails) : ILeftoverService
    {
        private static readonly Leftover Item = new(LeftoverKind.Folder, @"C:\PF\Git", true, "Pasta de instalação");

        public bool Removing { get; private set; }

        public PendingLeftoverStore Pending => pending;

        public bool CanResume(PendingLeftover entry) => true;

        public Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LeftoverSnapshot(name, Item.Target, [Item]));

        public Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot.Items);

        public Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
            CancellationToken cancellationToken = default)
        {
            Removing = true;
            return Task.FromResult<IReadOnlyList<LeftoverRemoval>>(
                [.. chosen.Select(item => new LeftoverRemoval(item, !fails, fails ? "em uso" : null))]);
        }
    }

    private static Harness Build(params IPackageProvider[] providers) => Build(null, providers);

    private static Harness Build(ProvisioningOrchestrator? provisioning, params IPackageProvider[] providers) =>
        Build(provisioning, null, providers);

    private static Harness BuildWithSettings(ISettingsStore settings, params IPackageProvider[] providers) =>
        Build(null, null, providers, settings);

    private static Harness Build(ProvisioningOrchestrator? provisioning, ILeftoverService? leftovers, params IPackageProvider[] providers) =>
        Build(provisioning, leftovers, providers, null);

    private static Harness Build(ProvisioningOrchestrator? provisioning, ILeftoverService? leftovers, IPackageProvider[] providers,
        ISettingsStore? settings)
    {
        var registry = new ProviderRegistry();
        foreach (var provider in providers)
            registry.Register(provider.ProviderId, () => provider);

        var orchestrator = new MultiProviderOrchestrator(registry);
        var toolsRoot = Path.Combine(Path.GetTempPath(), $"wp-tools-missing-{Guid.NewGuid():N}");
        var services = new CliServices(
            registry,
            orchestrator,
            new FakeEngines(),
            Provisioning: provisioning,
            Environment: new ExecutionEnvironment(),
            ToolsRoot: toolsRoot,
            Tools: new ToolRegistry(toolsRoot, "win-x64"),
            LogDirectory: null,
            ExecutablePath: "winprovision.exe",
            Leftovers: leftovers,
            Settings: settings);

        var output = new StringWriter();
        var error = new StringWriter();
        return new Harness(new CliRunner(services, output, error), output, error, orchestrator);
    }

    private sealed record Harness(CliRunner Runner, StringWriter Output, StringWriter Error, MultiProviderOrchestrator Packages);

    private sealed class NoDownloads : WinProvision.Contracts.Download.IDownloadService
    {
        public Task<OperationResult> DownloadAsync(WinProvision.Contracts.Download.DownloadRequest request,
            IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeEngines : ICliEngines
    {
        public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResult.Ok());
    }

    private sealed class FakeProvider(string providerId, IReadOnlyList<PackageSearchResult> catalog)
        : IPackageProvider, IPackageSourceProvider, IPackageDetailsProvider
    {
        public string ProviderId { get; } = providerId;

        public List<string> SourceCalls { get; } = [];

        public bool LastIncludeUnknown { get; private set; }

        public InstallRequest? LastInstall { get; private set; }

        public IReadOnlyList<string> Versions { get; init; } = ["2.0.0", "1.0.0"];

        public PackageDetails? Details { get; init; }

        public IReadOnlyList<InstalledPackage> Upgrades { get; init; } = [];

        public string? FailingUpgrade { get; init; }

        public bool FailUpgradesQuery { get; init; }

        public Action<IProgress<OperationProgress>?>? OnInstall { get; init; }

        public Action<string>? OnUpgrade { get; init; }

        public Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(Versions));

        public Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(Details is null
                ? OperationResults.Fail<PackageDetails>(OperationErrorCode.PackageNotFound, "não encontrado.")
                : OperationResults.Ok(Details));

        public Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSource>>([]));

        public Task<OperationResult> AddSourceAsync(string name, string url, CancellationToken cancellationToken = default)
        {
            SourceCalls.Add($"add:{name}");
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> RemoveSourceAsync(string name, CancellationToken cancellationToken = default)
        {
            SourceCalls.Add($"remove:{name}");
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> ResetSourcesAsync(CancellationToken cancellationToken = default)
        {
            SourceCalls.Add("reset");
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(catalog));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(Installed));

        public IReadOnlyList<InstalledPackage> Installed { get; init; } = [];

        public OperationResult UninstallResult { get; init; } = OperationResult.Ok();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default)
        {
            LastIncludeUnknown = includeUnknown;
            return Task.FromResult(FailUpgradesQuery
                ? OperationResults.Fail<IReadOnlyList<InstalledPackage>>(OperationErrorCode.NetworkUnavailable, "sem rede")
                : OperationResults.Ok(Upgrades));
        }

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            LastInstall = request;
            OnInstall?.Invoke(progress);
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            OnUpgrade?.Invoke(request.Identity.PackageId);
            return Task.FromResult(request.Identity.PackageId == FailingUpgrade
                ? OperationResult.Fail(OperationErrorCode.Unknown, "instalador falhou")
                : OperationResult.Ok());
        }

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(UninstallResult);
    }
}
