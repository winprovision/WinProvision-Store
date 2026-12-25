using System.Globalization;
using System.Xml.Linq;

namespace WinProvision.Extensions.OfflinePackage;

/// <summary>
/// Tarefa agendada sem elevação para o primeiro logon (BLOCO-468). O Windows executa elevado o <c>RunOnce</c> da máquina
/// quando a conta é administradora, e um instalador por usuário não deve herdar isso. A tarefa roda com o token comum do
/// usuário que a criou e o próprio Windows a apaga depois de expirar.
/// </summary>
public static class FirstLogonTask
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <param name="now">Hora local. O gatilho já nasce no passado, então a tarefa só roda quando disparada.</param>
    public static XDocument Definition(string executablePath, string arguments, DateTime now)
    {
        static string Local(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return new XDocument(
            new XElement(Ns + "Task",
                new XAttribute("version", "1.4"),
                new XElement(Ns + "Triggers",
                    new XElement(Ns + "TimeTrigger",
                        new XElement(Ns + "StartBoundary", Local(now.AddMinutes(-1))),
                        new XElement(Ns + "EndBoundary", Local(now.AddHours(3))),
                        new XElement(Ns + "Enabled", "true"))),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "ExecutionTimeLimit", "PT2H"),
                    new XElement(Ns + "DeleteExpiredTaskAfter", "PT0S")),
                new XElement(Ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(Ns + "Exec",
                        new XElement(Ns + "Command", executablePath),
                        new XElement(Ns + "Arguments", arguments)))));
    }

    /// <summary>Os argumentos da execução sem elevação; <c>--relaunched</c> impede que ela tente de novo.</summary>
    public static string Arguments(string packagePath, bool allowUnsigned) =>
        $"offline install \"{Path.TrimEndingDirectorySeparator(packagePath)}\" --phase first-logon --yes --relaunched"
        + (allowUnsigned ? " --allow-unsigned" : "");
}
