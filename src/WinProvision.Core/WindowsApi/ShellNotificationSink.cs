// EXCEÇÃO documentada a NativeMethods.txt: Shell_NotifyIconW e NOTIFYICONDATAW são declarados manualmente aqui porque
// o CsWin32 não gera essas APIs para AnyCPU (PInvoke005: NOTIFYICONDATAW depende do tamanho do ponteiro).
// Layout conforme shellapi.h (Windows 10+): 976 bytes em 64 bits (x64 e ARM64). Ver THIRD-PARTY-NOTICES.md.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WinProvision.Contracts.Notifications;
using WinProvision.Contracts.Operations;

namespace WinProvision.Core.WindowsApi;

/// <summary>
/// Exibe balão nativo via <c>Shell_NotifyIconW</c>: cria um ícone de bandeja com <c>NIF_INFO</c> sem janela própria,
/// aguarda <paramref name="visibleFor"/> e remove o ícone. Não há loop de mensagens nem processo residente.
/// Envios são serializados, pois o ícone usa um único identificador.
/// </summary>
public sealed partial class ShellNotificationSink(TimeSpan visibleFor) : IUserNotificationSink, IDisposable
{
    private const uint NimAdd = 0;
    private const uint NimDelete = 2;
    private const uint NifIcon = 0x2;
    private const uint NifTip = 0x4;
    private const uint NifInfo = 0x10;
    private const nint IdiApplication = 32512;
    private const uint NiifInfo = 0x1;
    private const uint NiifWarning = 0x2;
    private const uint NiifError = 0x3;
    private const uint NiifNoSound = 0x10;
    private const uint IconId = 1;
    private const int TipCapacity = 128;
    private const int InfoCapacity = 256;
    private const int TitleCapacity = 64;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<OperationResult> ShowAsync(AppNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Add(notification, out var error))
                return OperationResult.Fail(OperationErrorCode.Unknown, error);

            // Se o app fechar com o balão na tela, o finally abaixo não roda: o ícone sai no encerramento do processo.
            EventHandler onExit = (_, _) => Remove();
            AppDomain.CurrentDomain.ProcessExit += onExit;
            try
            {
                await Task.Delay(visibleFor, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                AppDomain.CurrentDomain.ProcessExit -= onExit;
                if (!Remove())
                    Trace.TraceWarning("Shell_NotifyIconW(NIM_DELETE) falhou; o ícone de notificação pode ter ficado na bandeja.");
            }

            return OperationResult.Ok();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Tamanho esperado de <c>NOTIFYICONDATAW</c> (usado em <c>cbSize</c>). Exposto para teste de layout.</summary>
    internal static int StructSize => Unsafe.SizeOf<NotifyIconDataW>();

    /// <summary>Ícone de balão correspondente à severidade (<c>dwInfoFlags</c>).</summary>
    internal static uint MapFlags(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Error => NiifError,
        NotificationSeverity.Warning => NiifWarning,
        _ => NiifInfo,
    };

    internal static bool Add(AppNotification notification, out string error)
    {
        // Um ícone órfão (processo encerrado à força) ocuparia o mesmo identificador e faria NIM_ADD falhar.
        Remove();

        var data = new NotifyIconDataW
        {
            cbSize = (uint)StructSize,
            uID = IconId,
            // Com hWnd nulo, NIM_ADD falha com E_FAIL neste Windows; a janela da área de trabalho foi a que funcionou (smoke real).
            hWnd = GetDesktopWindow(),
            uFlags = NifIcon | NifTip | NifInfo,
            hIcon = LoadAppIcon(),
            dwInfoFlags = MapFlags(notification.Severity)
                | (notification.Category == NotificationCategory.OperationProgress ? NiifNoSound : 0),
        };

        WriteFixed(ref data.szTip, TipCapacity, "WinProvision Store");
        WriteFixed(ref data.szInfoTitle, TitleCapacity, notification.Title);
        WriteFixed(ref data.szInfo, InfoCapacity, notification.Body);

        if (ShellNotifyIconW(NimAdd, ref data))
        {
            error = string.Empty;
            return true;
        }

        error = $"Shell_NotifyIconW(NIM_ADD) falhou com código {Marshal.GetLastPInvokeError()}.";
        return false;
    }

    /// <summary>
    /// Remove o ícone. O shell o identifica pelo par janela + <c>uID</c>: sem a mesma janela do NIM_ADD a remoção falha,
    /// e o ícone sobrevive ao processo, porque a área de trabalho nunca é destruída.
    /// </summary>
    internal static bool Remove()
    {
        var data = new NotifyIconDataW
        {
            cbSize = (uint)StructSize,
            uID = IconId,
            hWnd = GetDesktopWindow(),
        };

        return ShellNotifyIconW(NimDelete, ref data);
    }

    /// <summary>Ícone do executável (o SDK do .NET o grava com o mesmo id de IDI_APPLICATION) ou, sem ele, o genérico do Windows.</summary>
    private static nint LoadAppIcon()
    {
        var icon = LoadIconW(GetModuleHandleW(0), IdiApplication);
        return icon != 0 ? icon : LoadIconW(0, IdiApplication);
    }

    /// <summary>Copia <paramref name="text"/> para um buffer WCHAR fixo, truncando e terminando em nulo.</summary>
    private static void WriteFixed<TBuffer>(ref TBuffer buffer, int capacity, string text) where TBuffer : struct
    {
        var target = MemoryMarshal.CreateSpan(ref Unsafe.As<TBuffer, ushort>(ref buffer), capacity);
        target.Clear();
        var source = MemoryMarshal.Cast<char, ushort>(text.AsSpan(0, Math.Min(text.Length, capacity - 1)));
        source.CopyTo(target);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetDesktopWindow")]
    private static partial nint GetDesktopWindow();

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandleW(nint moduleName);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW", SetLastError = true)]
    private static partial nint LoadIconW(nint instance, nint iconName);

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIconW(uint message, ref NotifyIconDataW data);

    [InlineArray(TipCapacity)]
    private struct TipBuffer
    {
        private ushort _element;
    }

    [InlineArray(InfoCapacity)]
    private struct InfoBuffer
    {
        private ushort _element;
    }

    [InlineArray(TitleCapacity)]
    private struct TitleBuffer
    {
        private ushort _element;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconDataW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        public TipBuffer szTip;
        public uint dwState;
        public uint dwStateMask;
        public InfoBuffer szInfo;
        public uint uTimeoutOrVersion;
        public TitleBuffer szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }
}
