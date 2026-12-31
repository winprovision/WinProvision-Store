using System.Text;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-439: exportação para outro computador e avisos da página Provisionamento.</summary>
public sealed class ProvisioningExportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-export-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string At(params string[] parts) => Path.Combine([_root, .. parts]);

    private ProvisioningViewModel Create(ProfileApply? apply = null)
    {
        var vm = new ProvisioningViewModel(apply ?? ((_, _, _) => throw new NotSupportedException()),
            new GitHubProfileClient(new HttpClient(), null!), At("profiles"), new ProvisioningLog(At("provisioning.log")));
        vm.Unattend.PickSave = (name, _) => Task.FromResult<string?>(At(name));
        return vm;
    }

    private async Task ImportProfileWithImageAsync(ProvisioningViewModel vm, string name)
    {
        Directory.CreateDirectory(At("source"));
        await File.WriteAllBytesAsync(At("source", "fundo.png"), [1]);
        var json = """{"schemaVersion":3,"metadata":{"name":"NAME"},"appearance":{"wallpaper":{"mode":"Single","items":[{"relativePath":"fundo.png"}]}}}""";
        await File.WriteAllTextAsync(At("source", name + ".json"), json.Replace("NAME", name, StringComparison.Ordinal));
        await vm.ImportFileAsync(At("source", name + ".json"));
    }

    private static async Task NewProfileAsync(ProvisioningViewModel vm, string name)
    {
        vm.Prompt = (_, _, _) => Task.FromResult<string?>(name);
        await vm.NewProfileCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task XmlOnlyAppliesTheAppFolder()
    {
        var vm = Create();
        var plan = vm.Unattend.Plan;

        await vm.ExportAutounattendCommand.ExecuteAsync(null);

        var profile = Convert.ToBase64String(Encoding.UTF8.GetBytes(ProvisioningProfileSerializer.Serialize(vm.SelectedProfile.Profile)));
        var text = await File.ReadAllTextAsync(At("autounattend.xml"));
        Assert.Contains("collection apply $folder", text, StringComparison.Ordinal);
        Assert.DoesNotContain(profile, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, text, StringComparison.OrdinalIgnoreCase);

        Assert.Same(plan, vm.Unattend.Plan);
        Assert.Contains(@"WinProvision\App", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportedJsonTakesTheImagesAndImportBringsThemBack()
    {
        var vm = Create();
        await ImportProfileWithImageAsync(vm, "Origem");
        var key = vm.SelectedProfile.Key;
        Directory.CreateDirectory(At("out"));
        vm.PickSave = _ => Task.FromResult<string?>(At("out", "p.json"));
        await vm.ExportJsonCommand.ExecuteAsync(null);

        await vm.ImportFileAsync(At("out", "p.json"));

        var image = Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.StartsWith(vm.SelectedProfile.Key + ".assets/", image.RelativePath, StringComparison.Ordinal);
        Assert.True(File.Exists(At("profiles", image.RelativePath!)));

        Directory.Delete(At("out", key + ".assets"), recursive: true);
        await vm.ImportFileAsync(At("out", "p.json"));
        Assert.Contains("não encontrad", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComputerNameBelongsToEachProfile()
    {
        var vm = Create();
        var first = vm.SelectedProfile;
        vm.ComputerName = "PC-A";

        await NewProfileAsync(vm, "Outro");
        Assert.Equal("", vm.ComputerName);
        Assert.Equal("", vm.Unattend.Plan.General.ComputerName);

        vm.SelectedProfile = first;
        Assert.Equal("PC-A", vm.ComputerName);
        Assert.Equal("PC-A", vm.Unattend.Plan.General.ComputerName);

        vm.Unattend.LoadPlan(new UnattendPlan { General = new() { ComputerName = "PC-XML" } });
        Assert.Equal("PC-XML", vm.SelectedProfile.Profile.System.ComputerName);
    }

    [Fact]
    public async Task ARunningProfileCanBeCancelled()
    {
        var log = new ProvisioningLog(At("provisioning.log"));
        var started = new TaskCompletionSource();
        var vm = Create(async (profile, _, token) =>
        {
            log.Write($"Início: {profile.Profile.Metadata!.Name}.");
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                log.Write("Cancelado pelo usuário.");
            }

            throw new InvalidOperationException();
        });
        vm.Confirm = (_, _, _) => Task.FromResult(true);
        Assert.False(vm.CanCancelApply);

        var run = vm.ApplyCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(vm.CanCancelApply);
        vm.CancelApplyCommand.Execute(null);
        await run;

        Assert.False(vm.IsBusy);
        Assert.False(vm.CanCancelApply);
        Assert.Contains("Perfil cancelado", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Cancelado", Assert.Single(vm.Runs).Status);
    }

    [Fact]
    public async Task WarningsAreNotReportedAsSuccess()
    {
        var log = new ProvisioningLog(At("provisioning.log"));
        var vm = Create((profile, _, _) =>
        {
            log.Write($"Início: {profile.Profile.Metadata!.Name}.");
            log.Write("terminal: Skipped (aviso) - Terminal não encontrado");
            log.Write("Fim.");
            return Task.FromResult(new ProvisioningReport(false,
                [new("terminal", ProvisioningStepStatus.Skipped, "Terminal não encontrado", 1) { Warning = true }]));
        });
        vm.Confirm = (_, _, _) => Task.FromResult(true);

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("Terminal não encontrado", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Concluído com avisos", Assert.Single(vm.Runs).Status);
    }

    private static bool Erase(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
        return true;
    }

    [Fact]
    public async Task DeletingAProfileAsksFirstAndRemovesItsFiles()
    {
        var vm = Create();
        vm.Recycle = Erase;
        await ImportProfileWithImageAsync(vm, "Guardado");
        var kept = vm.SelectedProfile;
        await ImportProfileWithImageAsync(vm, "Novo");
        var entry = vm.SelectedProfile;
        Assert.True(Directory.Exists(At("profiles", entry.Key + ".assets")));

        vm.Confirm = (_, _, _) => Task.FromResult(false);
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.Cards.Single(card => card.Entry == entry).Delete).ExecuteAsync(null);
        Assert.True(File.Exists(entry.Path));

        vm.Confirm = (_, message, _) => Task.FromResult(message.Contains("\"Novo\"", StringComparison.Ordinal));
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.Cards.Single(card => card.Entry == entry).Delete).ExecuteAsync(null);

        Assert.False(File.Exists(entry.Path));
        Assert.False(Directory.Exists(At("profiles", entry.Key + ".assets")));
        Assert.DoesNotContain(vm.Profiles, item => item.Key == entry.Key);
        Assert.Contains("excluído", vm.StatusMessage, StringComparison.Ordinal);
        Assert.True(File.Exists(kept.Path));
        Assert.True(Directory.Exists(At("profiles", kept.Key + ".assets")));
    }

    [Fact]
    public void TheListIsNeverEmptyAfterDeletingEverything()
    {
        var library = new ProvisioningLibrary(At("profiles"));
        foreach (var entry in library.Entries.ToList())
            library.Delete(entry, Erase);

        var reopened = new ProvisioningLibrary(At("profiles"));

        Assert.Equal("Novo perfil", Assert.Single(reopened.Entries).Name);
    }

    [Fact]
    public void AFailedDeletionLosesNothing()
    {
        var library = new ProvisioningLibrary(At("profiles"));
        var entry = library.Entries[0];
        library.Save(entry);

        Assert.Throws<IOException>(() => library.Delete(entry, _ => false));

        Assert.True(File.Exists(entry.Path));
        Assert.Contains(new ProvisioningLibrary(At("profiles")).Entries, item => item.Key == entry.Key);
    }

    [Fact]
    public void FilesStillUsedByAnotherProfileAreKept()
    {
        var library = new ProvisioningLibrary(At("profiles"));
        var entry = library.Entries[0];
        library.Save(entry);
        Directory.CreateDirectory(At("profiles", entry.Key + ".assets"));
        File.WriteAllText(At("profiles", "outro.json"), $"{{\"a\":\"{entry.Key}.assets/a.jpg\"}}");

        library.Delete(entry, Erase);

        Assert.True(Directory.Exists(At("profiles", entry.Key + ".assets")));
    }

    private ProvisioningViewModel Open(UnattendPlanFile file) => new((_, _, _) => throw new NotSupportedException(),
        new GitHubProfileClient(new HttpClient(), null!), At("profiles"), new ProvisioningLog(At("provisioning.log")),
        unattend: new UnattendViewModel(file));

    [Fact]
    public void InstallationChoicesSurviveClosingTheAppAndAreEncrypted()
    {
        var file = new UnattendPlanFile(At("plano.dat"));
        var vm = Open(file);
        vm.ComputerName = "PC-SALA";
        vm.Unattend.Disable8Dot3 = true;
        vm.Unattend.WifiSsid = "Rede secreta";
        vm.Unattend.WifiPassword = "senha-do-wifi";
        file.Flush();

        var again = Open(new UnattendPlanFile(At("plano.dat")));

        Assert.True(again.Unattend.Disable8Dot3);
        Assert.Equal("senha-do-wifi", again.Unattend.WifiPassword);
        Assert.Equal("PC-SALA", again.SelectedProfile.Profile.System.ComputerName);
        Assert.Null(again.Unattend.SelectedPreset);
        var raw = Encoding.UTF8.GetString(File.ReadAllBytes(At("plano.dat")));
        Assert.DoesNotContain("senha-do-wifi", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Rede", raw, StringComparison.Ordinal);

        // O nome é do perfil: o plano salvo não o leva para outro.
        again.ComputerName = "";
        Assert.Equal("", Open(new UnattendPlanFile(At("plano.dat"))).Unattend.ComputerName);

        File.WriteAllText(At("plano.dat"), "estragado");
        Assert.False(Open(new UnattendPlanFile(At("plano.dat"))).Unattend.Disable8Dot3);
    }
}
