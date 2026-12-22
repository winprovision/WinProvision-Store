// Adaptado de unattend-generator (modifier/Disk.cs, CommandBuilder e EchoProcessor).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;
using System.Text;

namespace WinProvision.Providers.Provisioning.Unattend;

public sealed class UnattendException(string message) : Exception(message);

/// <summary>Gera o <c>pe.cmd</c> que substitui o Setup no Windows PE: diskpart, DISM e bcdboot.</summary>
public static class UnattendWinPeScriptBuilder
{
    public const string PeScriptPath = @"X:\pe.cmd";

    /// <summary>Limite de <c>RunSynchronousCommand/Path</c> usado ao recriar o script dentro do PE.</summary>
    public const int MaxCommandLength = 255;


    /// <summary>Passos do diskpart. <paramref name="target"/> é o índice do disco ou <c>%TARGET_DISK%</c>.</summary>
    public static IReadOnlyList<string> BuildDiskpartScript(UnattendDiskSection disk, UnattendPartitionLayout layout, string target)
    {
        ArgumentNullException.ThrowIfNull(disk);
        var recovery = disk.Recovery == UnattendRecoveryMode.Partition;
        var mbr = layout == UnattendPartitionLayout.Mbr;
        var lines = new List<string> { $"SELECT DISK={target}", "CLEAN" };

        if (mbr)
        {
            lines.Add(Invariant($"CREATE PARTITION PRIMARY SIZE={disk.SystemPartitionMb}"));
            lines.Add("FORMAT QUICK FS=NTFS LABEL=\"System\"");
            lines.Add("ASSIGN LETTER=S");
            lines.Add("ACTIVE");
        }
        else
        {
            lines.Add("CONVERT GPT");
            lines.Add(Invariant($"CREATE PARTITION EFI SIZE={disk.SystemPartitionMb}"));
            lines.Add("FORMAT QUICK FS=FAT32 LABEL=\"System\"");
            lines.Add("ASSIGN LETTER=S");
            lines.Add("CREATE PARTITION MSR SIZE=16");
        }

        lines.Add("CREATE PARTITION PRIMARY");
        if (recovery)
            lines.Add(Invariant($"SHRINK MINIMUM={disk.RecoveryPartitionMb}"));
        lines.Add("FORMAT QUICK FS=NTFS LABEL=\"Windows\"");
        lines.Add("ASSIGN LETTER=W");

        if (recovery)
        {
            lines.Add("CREATE PARTITION PRIMARY");
            lines.Add("FORMAT QUICK FS=NTFS LABEL=\"Recovery\"");
            lines.Add("ASSIGN LETTER=R");
            if (mbr)
            {
                lines.Add("SET ID=27");
            }
            else
            {
                lines.Add("SET ID=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"");
                lines.Add("GPT ATTRIBUTES=0x8000000000000001");
            }
        }

        return lines;
    }

    /// <summary>Há filtro de segurança que exige inspecionar o disco via diskpart antes de apagá-lo.</summary>
    public static bool NeedsTargetDiskScript(UnattendDiskSection disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk.RequireEmptyDisk || disk.OnlySataNvmeScsi || disk.OnlyFixedDisk;
    }

    /// <summary>Linhas do <c>pe.cmd</c> para o modo de script automático, etapa por etapa.</summary>
    public static IReadOnlyList<string> Build(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var script = new UnattendPeScript();
        UnattendPeMediaStage.Append(script, plan);
        UnattendPeDiskStage.Append(script, plan);
        UnattendPeInstallStage.Append(script, plan);
        UnattendPeFinishStage.Append(script, plan);
        return script.ToLines();
    }

    /// <summary>Comando único que localiza e executa um script <c>pe.cmd</c> externo na raiz da ISO ou pendrive.</summary>
    public static string BuildExternalRunnerCommand(string fileName = "pe.cmd") =>
        $"cmd.exe /c \"for %d in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do @if exist %d:\\{fileName} call %d:\\{fileName}\"";

    /// <summary>Gera o conteúdo UTF-8 (sem BOM, CRLF) do script <c>pe.cmd</c> para gravação externa na ISO ou pendrive.</summary>
    public static byte[] BuildScriptBytes(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var lines = plan.DiskAndPe.PeMode == UnattendPeMode.CustomScript
            ? SplitLines(plan.DiskAndPe.CustomPeScript)
            : Build(plan);
        var content = string.Join("\r\n", lines) + "\r\n";
        return new UTF8Encoding(false).GetBytes(content);
    }

    /// <summary>
    /// Comandos <c>echo</c> que recriam o script em <see cref="PeScriptPath"/>, cada um dentro do limite de
    /// <c>Path</c>, seguidos do comando que o executa.
    /// </summary>
    public static IReadOnlyList<string> ToRunCommands(IEnumerable<string> script)
    {
        const string prefix = $"cmd.exe /c >>{PeScriptPath} (";
        var commands = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0)
                commands.Add($"{prefix}{current})");
            current.Clear();
        }

        foreach (var segment in Echo(script, escape: true))
        {
            if (prefix.Length + segment.Length + 1 > MaxCommandLength)
                throw new UnattendException($"A line is too long for the Windows PE script, add line breaks: '{segment[..80]}…'");

            if (current.Length > 0 && prefix.Length + current.Length + 1 + segment.Length + 1 > MaxCommandLength)
                Flush();
            if (current.Length > 0)
                current.Append('&');
            current.Append(segment);
        }

        Flush();
        commands.Add($"cmd.exe /c \"{PeScriptPath}\"");
        return commands;
    }

    internal static IEnumerable<string> Echo(IEnumerable<string> lines, bool escape)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            var sb = new StringBuilder("echo:");
            foreach (var c in line)
            {
                if (escape && c is '^' or '&' or '<' or '>' or '|' or '%' or ')' or '"')
                    sb.Append('^');
                sb.Append(c);
            }

            yield return sb.ToString();
        }
    }

    internal static List<string> SplitLines(string text) => [.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')];

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
