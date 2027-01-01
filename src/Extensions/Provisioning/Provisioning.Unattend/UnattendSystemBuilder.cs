// Comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Criptografia do dispositivo, nomes 8.3 e arquivo de paginação.</summary>
internal static class UnattendSystemBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var s = c.Plan.System;
        if (s.PreventDeviceEncryption)
            c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", 1);

        if (s.Disable8Dot3Names)
        {
            c.System.Add("fsutil.exe 8dot3name set C: 1;");
            c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisable8dot3NameCreation", 1);
            c.System.Add("fsutil.exe 8dot3name strip /s /f C:\\;");
        }

        if (s.PagingFile != UnattendPagingFileMode.Automatic)
        {
            var data = s.PagingFile == UnattendPagingFileMode.Custom
                ? Invariant($" /d \"C:\\pagefile.sys {s.PagingInitialMb} {s.PagingMaximumMb}\"")
                : "";
            c.System.Add($"reg.exe add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Memory Management\" /v PagingFiles /t REG_MULTI_SZ{data} /f;");
        }
    }
}
