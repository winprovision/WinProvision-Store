using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class PasswordTests
{
    // Valores que o Windows SIM grava para PlainText=false (senha + nome do elemento, UTF-16LE).
    [Theory]
    [InlineData("", "Password", "UABhAHMAcwB3AG8AcgBkAA==")]
    [InlineData("", "AdministratorPassword", "QQBkAG0AaQBuAGkAcwB0AHIAYQB0AG8AcgBQAGEAcwBzAHcAbwByAGQA")]
    [InlineData("1", "Password", "MQBQAGEAcwBzAHcAbwByAGQA")]
    public void MatchesTheMicrosoftEncoding(string password, string element, string expected)
    {
        Assert.Equal(expected, UnattendPasswordEncoder.Encode(password, element));
        Assert.Equal(password, UnattendPasswordEncoder.Decode(expected, element));
    }

    [Fact]
    public void EveryPasswordElementIsObscuredWithItsOwnSuffix()
    {
        var plan = Everything() with
        {
            AccountsAndNetwork = new()
            {
                Mode = UnattendAccountMode.LocalAccounts,
                AutoLogon = UnattendAutoLogonMode.BuiltinAdministrator,
                BuiltinAdministratorPassword = "Root#1",
                Accounts = [new() { Name = "Admin", Password = "senha ção" }],
            },
        };
        var doc = Build(plan);

        string Value(System.Xml.Linq.XElement e)
        {
            Assert.Equal("false", e.Element(U + "PlainText")!.Value);
            return Encoding.Unicode.GetString(Convert.FromBase64String(e.Element(U + "Value")!.Value));
        }

        Assert.Equal("Root#1AdministratorPassword", Value(doc.Descendants(U + "AdministratorPassword").Single()));
        Assert.Equal("senha çãoPassword", Value(doc.Descendants(U + "LocalAccount").Single().Element(U + "Password")!));
        Assert.Equal("Root#1Password", Value(doc.Descendants(U + "AutoLogon").Single().Element(U + "Password")!));
        Assert.DoesNotContain("Root#1", UnattendXmlBuilder.Build(plan));
    }

    [Fact]
    public void PasswordsNeverShowInToString()
    {
        var account = new UnattendAccount { Name = "Admin", Password = "segredo-123" };
        var wifi = new UnattendWifi { Ssid = "rede", Password = "segredo-123" };
        var section = new UnattendAccountsSection { Accounts = [account], Wifi = wifi, BuiltinAdministratorPassword = "segredo-123" };

        Assert.DoesNotContain("segredo", $"{account} {wifi} {section} {new UnattendPlan { AccountsAndNetwork = section }}");
    }
}
