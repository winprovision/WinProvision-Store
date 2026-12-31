// Tabelas adaptadas de unattend-generator (resource/Bloatware.json, DesktopIcon.json, StartFolder.json,
// KeyboardIdentifier.json). Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
// Arquivo gerado a partir dos JSON de referência.
namespace WinProvision.Providers.Provisioning.Unattend;

public static class UnattendAppCatalog
{
    public static IReadOnlyList<UnattendDesktopIcon> DesktopIcons { get; } =
    [
        new("Music", "Music", "{1cf1260c-4dd0-4ebb-811f-33c572699fde}"),
        new("ThisPC", "This PC", "{20d04fe0-3aea-1069-a2d8-08002b30309d}"),
        new("Downloads", "Downloads", "{374de290-123f-4565-9164-39c4925e467b}"),
        new("Pictures", "Pictures", "{3add1653-eb32-4cb0-bbd7-dfa0abb5acca}"),
        new("ControlPanel", "Control Panel", "{5399e694-6ce5-4d6c-8fce-1d8870fdcba0}"),
        new("UserFiles", "User's Files", "{59031a47-3f72-44a7-89c5-5595fe6b30ee}"),
        new("RecycleBin", "Recycle bin", "{645ff040-5081-101b-9f08-00aa002f954e}"),
        new("Videos", "Videos", "{a0953c92-50dc-43bf-be83-3742fed03c9c}"),
        new("Documents", "Documents", "{a8cdff1c-4878-43be-b5fd-f8091c1c60d0}"),
        new("Desktop", "Desktop", "{b4bfcc3a-db2c-424c-b029-7fe99a87c641}"),
        new("Gallery", "Gallery", "{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}"),
        new("Network", "Network", "{f02c1a0d-be21-4350-88b0-7367fc96ef3c}"),
        new("Home", "Home", "{f874310e-b6b7-47dc-bc84-b9e6b38f5903}"),
    ];

    public static IReadOnlyList<UnattendStartFolder> StartFolders { get; } =
    [
        new("Settings", "Settings", "hghzUqpRQ0Kfeyd2WEZZ1A=="),
        new("FileExplorer", "File Explorer", "vCSKFAzWiUKggG7Zu6JIgg=="),
        new("Documents", "Documents", "ztU0LVr6Q0WC8iLm6vd3PA=="),
        new("Downloads", "Downloads", "L7Nn496JVUO/zmHzexipNw=="),
        new("Music", "Music", "IAYLsFF/MkyqHjTMVH9zFQ=="),
        new("Pictures", "Pictures", "oAc/OArogEywWobbhF28TQ=="),
        new("Videos", "Videos", "xaWzQoZ99EKApJP6ynqItQ=="),
        new("Network", "Network", "RIF1/g0IrkKL2jTtl7ZjlA=="),
        new("PersonalFolder", "Personal Folder", "SrC9dEr5aE+L1kOYBx2ovA=="),
    ];
}
