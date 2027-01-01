using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Security;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

public sealed class WinPeProvisioningAnswerFileServiceTests
{
    [Fact]
    public void BuildFromPlan_OmitsWindowsPePassAndKeepsSpecializeAndOobe()
    {
        var plan = new UnattendPlan
        {
            General = new UnattendGeneralSection
            {
                ComputerName = "ESTACAO-01",
                BypassWindows11Requirements = true,
            },
            AccountsAndNetwork = new UnattendAccountsSection
            {
                Mode = UnattendAccountMode.LocalAccounts,
                Accounts = [new UnattendAccount { Name = "Fulano", Administrator = true }],
            },
        };

        var result = WinPeProvisioningAnswerFileService.BuildFromPlan(plan);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);

        var xml = Encoding.UTF8.GetString(result.Value);
        var doc = XDocument.Parse(xml);

        // Nenhuma passagem windowsPE (nem DiskConfiguration, nem ImageInstall, nem RunSynchronousCommand em windowsPE).
        var windowsPePasses = doc.Descendants()
            .Where(e => e.Name.LocalName == "settings" && string.Equals((string?)e.Attribute("pass"), "windowsPE", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(windowsPePasses);

        // Specialize e oobeSystem preservados.
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "ComputerName" && e.Value == "ESTACAO-01");
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "settings" && (string?)e.Attribute("pass") == "oobeSystem");
    }

    [Fact]
    public async Task BuildFromSavedPlanAsync_ReadsProtectedPlanAndBuildsXmlWithoutWindowsPe()
    {
        var plan = new UnattendPlan
        {
            General = new UnattendGeneralSection { ComputerName = "SALVO-01" },
        };
        var rawJsonBytes = Encoding.UTF8.GetBytes(UnattendPlanStore.ToFullJson(plan));
        var protector = new FakeDataProtector();
        var protectedBytes = protector.Protect(rawJsonBytes).Value!;

        var service = new WinPeProvisioningAnswerFileService(
            @"C:\Users\Fulano\AppData\Local\WinProvision\unattend-plan.dat",
            protector,
            fileExists: _ => true,
            fileLength: _ => protectedBytes.Length,
            readAllBytes: _ => protectedBytes);

        var result = await service.BuildFromSavedPlanAsync();

        Assert.True(result.IsSuccess, result.Message);
        var xml = Encoding.UTF8.GetString(result.Value!);
        Assert.DoesNotContain("pass=\"windowsPE\"", xml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<ComputerName>SALVO-01</ComputerName>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void UnattendPlanStore_FromJson_WithMissingFieldsInSectionsAndAccountItems_PreservesDefaults()
    {
        // Com 'init' no source generator, os campos ausentes em itens de listas (como Accounts) viravam false/null.
        const string partialJson =
            """
            {
              "General": {
                "ComputerName": "PC-TESTE"
              },
              "AccountsAndNetwork": {
                "Mode": "LocalAccounts",
                "Accounts": [
                  { "Name": "Fulano" }
                ]
              }
            }
            """;

        var plan = UnattendPlanStore.FromJson(partialJson);

        Assert.NotNull(plan);
        Assert.Equal("PC-TESTE", plan.General.ComputerName);
        Assert.Equal("pt-BR", plan.General.DisplayLanguage);
        Assert.True(plan.General.HidePowerShellWindows);
        Assert.True(plan.AccountsAndNetwork.ObscurePasswords);

        var account = Assert.Single(plan.AccountsAndNetwork.Accounts);
        Assert.Equal("Fulano", account.Name);
        Assert.True(account.Administrator);
        Assert.NotNull(account.DisplayName);
        Assert.Equal(string.Empty, account.DisplayName);
        Assert.NotNull(account.Password);
        Assert.Equal(string.Empty, account.Password);
    }

    [Fact]
    public void UnattendPlanStore_FromJson_IgnoresWhatLeftTheProduct()
    {
        const string oldJson =
            """
            {
              "AccountsAndNetwork": { "Mode": "LocalAccounts", "AutoLogon": "None", "DisableCoreIsolation": true,
                "Accounts": [ { "Name": "Fulano" } ] },
              "Appearance": { "Theme": "Dark" },
              "System": { "Tweaks": [ "PreventDeviceEncryption" ], "NumLock": "On" },
              "AppsAndScripts": { "RemovedApps": [ "x" ], "AppLockerPolicyXml": "<AppLockerPolicy/>",
                "ExtraComponents": [ { "Name": "a", "Pass": "specialize", "Xml": "<b/>" } ],
                "Scripts": [ { "Stage": "FirstLogon", "Type": "Ps1",
                  "Content": "# WinProvision zero-touch\nwinprovision.exe collection apply *>&1 | Out-File -FilePath $log -Append;" } ] }
            }
            """;

        var plan = UnattendPlanStore.FromJson(oldJson);

        Assert.NotNull(plan);
        Assert.Equal(UnattendAutoLogonMode.FirstAdministrator, plan.AccountsAndNetwork.AutoLogon);
        Assert.Empty(plan.AppsAndScripts.Scripts);
        Assert.True(UnattendValidator.Validate(plan).IsValid);
    }

    [Fact]
    public void UnattendPlanStore_FromJson_KeepsTheRestOfAScriptThatHadTheOldTrigger()
    {
        const string oldJson =
            """
            { "AppsAndScripts": { "Scripts": [ { "Stage": "FirstLogon", "Type": "Ps1",
              "Content": "Write-Output 'antes';\r\n# WinProvision zero-touch\r\nx | Out-File -FilePath $log -Append;" } ] } }
            """;

        var script = Assert.Single(UnattendPlanStore.FromJson(oldJson)!.AppsAndScripts.Scripts);

        Assert.Equal("Write-Output 'antes';", script.Content);
    }

    [Fact]
    public void UnattendPlan_DirectSourceGeneratedDeserialization_WithEmptyJson_PreservesDefaults()
    {
        // Regressão direta para o bug de 'init' com System.Text.Json source generator.
        var plan = JsonSerializer.Deserialize("{}", UnattendJsonContext.Default.UnattendPlan);

        Assert.NotNull(plan);
        Assert.Equal("pt-BR", plan.General.DisplayLanguage);
        Assert.Equal("E. South America Standard Time", plan.General.TimeZone);
        Assert.True(plan.General.HidePowerShellWindows);
        Assert.True(plan.AccountsAndNetwork.ObscurePasswords);
        Assert.Equal(UnattendExpressSettings.DisableAll, plan.System.ExpressSettings);
    }

    private sealed class FakeDataProtector : IDataProtector
    {
        public OperationResult<byte[]> Protect(byte[] plainBytes) =>
            OperationResults.Ok(plainBytes.Reverse().ToArray());

        public OperationResult<byte[]> Unprotect(byte[] protectedBytes) =>
            OperationResults.Ok(protectedBytes.Reverse().ToArray());
    }
}
