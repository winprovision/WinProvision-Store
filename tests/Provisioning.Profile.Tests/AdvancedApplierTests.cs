using System.Text.Json.Nodes;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

internal sealed class FakeEnvironment : IEnvironmentStore
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Read(string name, EnvironmentScope scope) => Values.GetValueOrDefault($"{scope}:{name}");
    public void SetUser(string name, string value) => Values[$"User:{name}"] = value;
}

public sealed class AdvancedApplierTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeRegistry _registry = new();
    private readonly FakeElevation _elevation = new();
    private readonly FakeEnvironment _environment = new();

    public void Dispose() => _folder.Dispose();

    private AdvancedFeaturesApplier Applier(IProcessRunner processes) =>
        new(_registry, processes, _elevation, _environment, elevatedSession: false);

    [Fact]
    public void TerminalMergeKeepsUserSettingsAndBacksUpTheOriginalOnce()
    {
        const string original = """
            // meu comentário
            { "copyOnSelect": true,
              "profiles": { "defaults": { "opacity": 80, "font": { "weight": "bold" } },
                            "list": [ { "guid": "{ubuntu}", "source": "Windows.Terminal.Wsl" } ] },
              "schemes": [], }
            """;
        var file = _folder.Write(@"Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json", original);
        var applier = new TerminalSettingsApplier(_folder.Path);

        Assert.True(applier.Apply(new() { DefaultProfile = "Wsl", FontFace = "Consolas", FontSize = 14 }).IsSuccess);

        var root = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.True((bool)root["copyOnSelect"]!);
        Assert.Equal("{ubuntu}", (string?)root["defaultProfile"]);
        var defaults = root["profiles"]!["defaults"]!;
        Assert.Equal(80, (int)defaults["opacity"]!);
        Assert.Equal("bold", (string?)defaults["font"]!["weight"]);
        Assert.Equal("Consolas", (string?)defaults["font"]!["face"]);
        Assert.Equal(14, (int)defaults["font"]!["size"]!);
        Assert.Equal(original, File.ReadAllText(file + ".bak"));

        applier.Apply(new() { ColorScheme = "Campbell" });
        Assert.Equal(original, File.ReadAllText(file + ".bak"));
    }

    [Fact]
    public void TerminalMissingOrBrokenChangesNothing()
    {
        var applier = new TerminalSettingsApplier(_folder.Path);
        Assert.Equal(OperationStatus.PartialSuccess, applier.Apply(new() { DefaultProfile = "Cmd" }).Status);

        var file = _folder.Write(@"Microsoft\Windows Terminal\settings.json", "{ quebrado");
        Assert.False(applier.Apply(new() { DefaultProfile = "Cmd" }).IsSuccess);
        Assert.Equal("{ quebrado", File.ReadAllText(file));
    }

    [Fact]
    public async Task VariablesElevateOnlyForTheMachineAndNeverInlineTheValue()
    {
        var processes = new FakeProcesses();
        await Applier(processes).ApplyVariableAsync(new() { Name = "A", Value = "1", Scope = EnvironmentScope.User });
        Assert.Equal("1", _environment.Values["User:A"]);
        Assert.Equal(0, _elevation.Requests);

        await Applier(processes).ApplyVariableAsync(new() { Name = "B", Value = "x';calc", Scope = EnvironmentScope.Machine });
        Assert.Equal(1, _elevation.Requests);
        Assert.DoesNotContain("calc", Assert.Single(processes.Runs).Arguments[^1], StringComparison.Ordinal);

        _elevation.Deny = true;
        var denied = await Applier(processes).ApplyVariableAsync(new() { Name = "C", Value = "1", Scope = EnvironmentScope.Machine });
        Assert.Equal(OperationErrorCode.ElevationRequired, denied.ErrorCode);
    }

    [Fact]
    public async Task AssociationsAreImportedWithDismAndEmptyListDoesNothing()
    {
        var processes = new FakeProcesses();
        Assert.True((await Applier(processes).ApplyAssociationsAsync([])).IsSuccess);
        Assert.Empty(processes.Runs);

        await Applier(processes).ApplyAssociationsAsync([new() { Extension = ".txt", ProgId = "txtfile" }]);

        var run = Assert.Single(processes.Runs);
        Assert.EndsWith("dism.exe", run.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/Online", run.Arguments[0]);
        Assert.StartsWith("/Import-DefaultAppAssociations:", run.Arguments[1], StringComparison.Ordinal);
        Assert.False(File.Exists(run.Arguments[1].Split(':', 2)[1]));
    }

    [Fact]
    public void AssociationXmlRoundTripsAndSkipsProtocols()
    {
        var xml = DefaultAssociationsXml.Build([new() { Extension = ".txt", ProgId = "txtfile", ApplicationName = "Bloco & Notas" }])
            .Replace("</DefaultAssociations>", "<Association Identifier=\"http\" ProgId=\"x\" ApplicationName=\"x\" /></DefaultAssociations>", StringComparison.Ordinal);

        var (items, skipped) = DefaultAssociationsXml.Read(_folder.Write("a.xml", xml));

        Assert.Equal("Bloco & Notas", Assert.Single(items).ApplicationName);
        Assert.Equal(1, skipped);
    }

    [Fact]
    public async Task DriveIsMappedWithoutPasswordAndBusyLetterIsKept()
    {
        var free = new ScriptedProcesses(2, 0);
        var result = await Applier(free).ApplyDriveAsync(new() { Letter = "z:", Path = @"\\srv\a", Persistent = false, Label = "Dados" });
        Assert.True(result.IsSuccess);
        Assert.Equal(["use", "Z:", @"\\srv\a", "/persistent:no"], free.Runs[1].Arguments);
        Assert.Equal(1, _registry.Writes);

        var busy = new ScriptedProcesses(0) { Output = "Nome remoto   \\\\outro\\b\r\n" };
        Assert.Equal(OperationStatus.PartialSuccess, (await Applier(busy).ApplyDriveAsync(new() { Letter = "Z:", Path = @"\\srv\a" })).Status);
        Assert.Single(busy.Runs);
    }

    private sealed class ScriptedProcesses(params int[] exitCodes) : IProcessRunner
    {
        public List<ProcessRunOptions> Runs { get; } = [];
        public string Output { get; set; } = "";

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Runs.Add(options);
            return Task.FromResult(new ProcessRunResult(exitCodes[Runs.Count - 1], Output, "", false));
        }
    }
}
