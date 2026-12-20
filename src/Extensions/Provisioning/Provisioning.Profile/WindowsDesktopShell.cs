using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary><c>SystemParametersInfo</c> para imagem única e <c>IDesktopWallpaper</c> para apresentação (COM source-generated).</summary>
public sealed partial class WindowsDesktopShell : IDesktopShell
{
    private const uint SpiSetDeskWallpaper = 0x0014;
    private const uint UpdateIniAndNotify = 0x01 | 0x02;
    private const uint WmSettingChange = 0x001A;
    private const nint Broadcast = 0xFFFF;
    private const uint AbortIfHung = 0x0002;
    private const uint ClsctxAll = 0x17;
    private const uint ShuffleImages = 0x01;
    private const uint AbmSetState = 0x0A;
    private const nint AbsAutoHide = 0x01;
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;
    private const nint AbsAlwaysOnTop = 0x02;

    private static readonly Guid DesktopWallpaperClass = new("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD");

    public OperationResult SetWallpaper(string imagePath) =>
        SystemParametersInfo(SpiSetDeskWallpaper, 0, imagePath, UpdateIniAndNotify)
            ? OperationResult.Ok()
            : OperationResult.Fail(OperationErrorCode.Unknown, "o Windows recusou o papel de parede.", Marshal.GetLastPInvokeError());

    public OperationResult SetSlideshow(string folder, WallpaperFit fit, TimeSpan interval, bool shuffle)
    {
        try
        {
            var wallpaper = Create();
            Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, 0, out var idList, 0, out _));
            try
            {
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists(1, [idList], out var items));
                try
                {
                    wallpaper.SetSlideshow(items);
                }
                finally
                {
                    Marshal.Release(items);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(idList);
            }

            wallpaper.SetSlideshowOptions(shuffle ? ShuffleImages : 0, (uint)interval.TotalMilliseconds);
            wallpaper.SetPosition(Position(fit));
            return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException or FileNotFoundException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown,
                "não foi possível configurar a apresentação de slides (a área de trabalho está disponível?).", ex.HResult);
        }
    }

    public void NotifyThemeChanged() =>
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "ImmersiveColorSet", AbortIfHung, 2000, out _);

    public void NotifyTaskbarChanged() =>
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "TraySettings", AbortIfHung, 2000, out _);

    public void RefreshExplorer()
    {
        SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "ShellState", AbortIfHung, 2000, out _);
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "TraySettings", AbortIfHung, 2000, out _);
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "ImmersiveColorSet", AbortIfHung, 2000, out _);
        SendMessageTimeout(Broadcast, WmSettingChange, 0, "Policy", AbortIfHung, 2000, out _);
    }

    public OperationResult SetTaskbarAutoHide(bool autoHide)
    {
        var window = FindWindow("Shell_TrayWnd", null);
        if (window == 0)
            return OperationResult.Fail(OperationErrorCode.Unknown, "a barra de tarefas não está disponível.");

        var data = new AppBarData
        {
            Size = (uint)Marshal.SizeOf<AppBarData>(),
            Window = window,
            Param = autoHide ? AbsAutoHide : AbsAlwaysOnTop,
        };
        SHAppBarMessage(AbmSetState, ref data);
        return OperationResult.Ok();
    }

    /// <summary>DESKTOP_WALLPAPER_POSITION.</summary>
    private static int Position(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Center => 0,
        WallpaperFit.Tile => 1,
        WallpaperFit.Stretch => 2,
        WallpaperFit.Fit => 3,
        WallpaperFit.Span => 5,
        _ => 4,
    };

    internal static IDesktopWallpaper Create()
    {
        var iid = typeof(IDesktopWallpaper).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(in DesktopWallpaperClass, 0, ClsctxAll, in iid, out var pointer));
        try
        {
            return (IDesktopWallpaper)new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.None);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, string value, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string className, string? windowName);

    [LibraryImport("shell32.dll")]
    private static partial nuint SHAppBarMessage(uint message, ref AppBarData data);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(uint eventId, uint flags, nint item1, nint item2);

    /// <summary>APPBARDATA.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint CallbackMessage;
        public uint Edge;
        public int Left, Top, Right, Bottom;
        public nint Param;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint bindContext, out nint idList, uint attributesIn, out uint attributesOut);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateShellItemArrayFromIDLists(uint count, [In] nint[] idLists, out nint array);
}

/// <summary>Os métodos seguem a ordem da vtable; os não usados só ocupam o lugar.</summary>
[GeneratedComInterface]
[Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
internal partial interface IDesktopWallpaper
{
    void SetWallpaper(nint monitorId, nint wallpaper);
    void GetWallpaper(nint monitorId, out nint wallpaper);
    void GetMonitorDevicePathAt(uint index, out nint monitorId);
    void GetMonitorDevicePathCount(out uint count);
    void GetMonitorRect(nint monitorId, nint rect);
    void SetBackgroundColor(uint color);
    void GetBackgroundColor(out uint color);
    void SetPosition(int position);
    void GetPosition(out int position);
    void SetSlideshow(nint items);
    void GetSlideshow(out nint items);
    void SetSlideshowOptions(uint options, uint slideshowTick);
}
