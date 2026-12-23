using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml;
using Microsoft.Win32;

namespace WinProvision.Platform.Icons;

/// <summary>Resultado resumido de uma execução periódica do coletor local de ícones.</summary>
public sealed record LocalIconCollectionResult(
    bool Ran,
    int Extracted,
    int Skipped,
    int Failed,
    long TotalBytes);

/// <summary>
/// Coleta periodicamente os ícones dos aplicativos instalados no Windows (Win32 e AppX/MSIX),
/// normalizando-os para PNG 128×128 em <see cref="LocalIconStore"/>.
/// Opera de forma sequencial (pico de RAM de ~1 ícone por vez) e ignora execuções fora da janela periódica.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class LocalIconCollector(LocalIconStore store) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    private static readonly (RegistryKey Hive, string SubKey)[] UninstallRoots =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];

    private const string AppModelPackagesKey =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <summary>
    /// Executa a coleta local apenas se o intervalo desde a última varredura tiver vencido
    /// (ou se <paramref name="force"/> for verdadeiro).
    /// </summary>
    public async Task<LocalIconCollectionResult> CollectIfDueAsync(
        TimeSpan? interval = null,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (!force && !store.IsDue(interval))
            return new LocalIconCollectionResult(Ran: false, 0, 0, 0, store.TotalBytes);

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return new LocalIconCollectionResult(Ran: false, 0, 0, 0, store.TotalBytes);

        try
        {
            if (!force && !store.IsDue(interval))
                return new LocalIconCollectionResult(Ran: false, 0, 0, 0, store.TotalBytes);

            return await Task.Run(() => RunCollection(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private LocalIconCollectionResult RunCollection(CancellationToken cancellationToken)
    {
        var extracted = 0;
        var skipped = 0;
        var failed = 0;

        // Evita extrair o mesmo executável várias vezes em uma mesma varredura.
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, subKey) in UninstallRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectFromUninstallRoot(hive, subKey, seenSources, ref extracted, ref skipped, ref failed, cancellationToken);
        }

        CollectFromAppModel(seenSources, ref extracted, ref skipped, ref failed, cancellationToken);

        if (!cancellationToken.IsCancellationRequested)
            store.MarkCollectedAndSave();

        return new LocalIconCollectionResult(Ran: true, extracted, skipped, failed, store.TotalBytes);
    }

    private void CollectFromUninstallRoot(
        RegistryKey hive,
        string subKey,
        HashSet<string> seenSources,
        ref int extracted,
        ref int skipped,
        ref int failed,
        CancellationToken cancellationToken)
    {
        using var root = OpenReadOnly(hive, subKey);
        if (root is null)
            return;

        foreach (var name in root.GetSubKeyNames())
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var appKey = OpenReadOnly(root, name);
            if (appKey is null)
                continue;

            var displayName = appKey.GetValue("DisplayName") as string;
            if (string.IsNullOrWhiteSpace(displayName))
                continue;

            var systemComponent = appKey.GetValue("SystemComponent");
            if (systemComponent is int sc && sc == 1)
                continue;

            var displayIcon = appKey.GetValue("DisplayIcon") as string;
            var installLocation = appKey.GetValue("InstallLocation") as string;
            var (sourcePath, iconIndex) = ResolveWin32IconSource(displayIcon, installLocation);
            if (sourcePath is null || !File.Exists(sourcePath))
            {
                skipped++;
                continue;
            }

            var dedupKey = $"{sourcePath}|{iconIndex}";
            if (!seenSources.Add(dedupKey))
            {
                skipped++;
                continue;
            }

            var keys = new List<string>(3)
            {
                $"name:{displayName}",
                $"id:{name}",
            };

            if (ExtractAndNormalize(sourcePath, iconIndex) is { } pngBytes)
            {
                if (store.StorePng(keys, pngBytes, LocalIconNormalizer.DefaultSize))
                    extracted++;
                else
                    failed++;
            }
            else
            {
                failed++;
            }
        }
    }

    private void CollectFromAppModel(
        HashSet<string> seenSources,
        ref int extracted,
        ref int skipped,
        ref int failed,
        CancellationToken cancellationToken)
    {
        using var root = OpenReadOnly(Registry.CurrentUser, AppModelPackagesKey);
        if (root is null)
            return;

        foreach (var fullName in root.GetSubKeyNames())
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var pkgKey = OpenReadOnly(root, fullName);
            if (pkgKey is null)
                continue;

            var installFolder = pkgKey.GetValue("PackageRootFolder") as string;
            if (string.IsNullOrWhiteSpace(installFolder) || !Directory.Exists(installFolder))
                continue;

            var manifestPath = Path.Combine(installFolder, "AppxManifest.xml");
            if (!File.Exists(manifestPath))
                continue;

            var (displayName, logoRelative) = ReadAppxManifestInfo(manifestPath);
            if (string.IsNullOrWhiteSpace(logoRelative))
            {
                skipped++;
                continue;
            }

            var logoPath = ResolveBestAppxLogoPath(installFolder, logoRelative);
            if (logoPath is null || !seenSources.Add(logoPath))
            {
                skipped++;
                continue;
            }

            var familyName = pkgKey.GetValue("PackageID") as string ?? fullName;
            var shortName = ExtractPackageShortName(fullName);
            var keys = new List<string>(4)
            {
                $"id:{familyName}",
                $"id:{fullName}",
            };
            if (!string.IsNullOrWhiteSpace(shortName))
                keys.Add($"name:{shortName}");
            if (!string.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                keys.Add($"name:{displayName}");

            if (ExtractAndNormalize(logoPath, 0) is { } pngBytes)
            {
                if (store.StorePng(keys, pngBytes, LocalIconNormalizer.DefaultSize))
                    extracted++;
                else
                    failed++;
            }
            else
            {
                failed++;
            }
        }
    }

    internal static (string? Path, int IconIndex) ParseDisplayIcon(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
            return (null, 0);

        var raw = Environment.ExpandEnvironmentVariables(displayIcon.Trim());
        var iconIndex = 0;

        // Formato comum: "C:\Path\App.exe",0 ou C:\Path\App.exe,-102
        if (raw.StartsWith('"'))
        {
            var endQuote = raw.IndexOf('"', 1);
            if (endQuote > 1)
            {
                var pathPart = raw[1..endQuote].Trim();
                var rest = raw[(endQuote + 1)..].Trim();
                if (rest.StartsWith(','))
                    _ = int.TryParse(rest[1..].Trim(), out iconIndex);
                return (pathPart, iconIndex);
            }
        }

        var comma = raw.LastIndexOf(',');
        if (comma > 2 && int.TryParse(raw[(comma + 1)..].Trim(), out var parsed))
        {
            raw = raw[..comma].Trim();
            iconIndex = parsed;
        }

        raw = raw.Trim('"');
        return (raw.Length > 0 ? raw : null, iconIndex);
    }

    private static (string? Path, int IconIndex) ResolveWin32IconSource(string? displayIcon, string? installLocation)
    {
        var (parsedPath, index) = ParseDisplayIcon(displayIcon);
        if (!string.IsNullOrWhiteSpace(parsedPath) && File.Exists(parsedPath))
            return (parsedPath, index);

        if (string.IsNullOrWhiteSpace(installLocation))
            return (null, 0);

        var folder = Environment.ExpandEnvironmentVariables(installLocation.Trim().Trim('"'));
        if (!Directory.Exists(folder))
            return (null, 0);

        // Fallback leve: procura o primeiro executável no nível raiz (sem varrer subpastas recursivamente).
        try
        {
            foreach (var exe in Directory.EnumerateFiles(folder, "*.exe", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(exe);
                if (fileName.Contains("unins", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("setup", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("update", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("crash", StringComparison.OrdinalIgnoreCase))
                    continue;

                return (exe, 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return (null, 0);
    }

    private static (string? DisplayName, string? LogoRelative) ReadAppxManifestInfo(string manifestPath)
    {
        string? displayName = null;
        string? square44 = null;
        string? square150 = null;
        string? appLogo = null;

        try
        {
            using var reader = XmlReader.Create(manifestPath, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            });

            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;

                if (reader.LocalName == "DisplayName" && displayName is null)
                {
                    displayName = reader.ReadElementContentAsString();
                }
                else if (reader.LocalName == "Logo" && appLogo is null)
                {
                    appLogo = reader.ReadElementContentAsString();
                }
                else if (reader.LocalName == "VisualElements")
                {
                    square44 ??= reader.GetAttribute("Square44x44Logo");
                    square150 ??= reader.GetAttribute("Square150x150Logo");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
        }

        return (displayName, square150 ?? square44 ?? appLogo);
    }

    private static string? ResolveBestAppxLogoPath(string installFolder, string relativeLogo)
    {
        var normalized = relativeLogo.Replace('/', Path.DirectorySeparatorChar);
        var full = Path.Combine(installFolder, normalized);
        var dir = Path.GetDirectoryName(full);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return null;

        var stem = Path.GetFileNameWithoutExtension(full);
        var ext = Path.GetExtension(full);
        if (string.IsNullOrEmpty(ext))
            ext = ".png";

        string? bestPath = null;
        var bestScore = -1;

        try
        {
            foreach (var candidate in Directory.EnumerateFiles(dir, stem + "*" + ext, SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(candidate);
                if (fileName.Contains("contrast-white", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("contrast-black", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("altform-lightunplated", StringComparison.OrdinalIgnoreCase))
                    continue;

                var score = ScoreAppxAssetName(fileName);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPath = candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return bestPath ?? (File.Exists(full) ? full : null);
    }

    private static int ScoreAppxAssetName(string fileName)
    {
        // Prefere maior resolução sem contraste forçado.
        if (fileName.Contains("targetsize-256", StringComparison.OrdinalIgnoreCase)) return 400;
        if (fileName.Contains("scale-400", StringComparison.OrdinalIgnoreCase)) return 380;
        if (fileName.Contains("targetsize-96", StringComparison.OrdinalIgnoreCase)) return 320;
        if (fileName.Contains("scale-200", StringComparison.OrdinalIgnoreCase)) return 300;
        if (fileName.Contains("targetsize-64", StringComparison.OrdinalIgnoreCase)) return 260;
        if (fileName.Contains("scale-150", StringComparison.OrdinalIgnoreCase)) return 240;
        if (fileName.Contains("scale-125", StringComparison.OrdinalIgnoreCase)) return 220;
        if (fileName.Contains("scale-100", StringComparison.OrdinalIgnoreCase)) return 200;
        if (fileName.Contains("unplated", StringComparison.OrdinalIgnoreCase)) return 180;
        return 100;
    }

    private static string? ExtractPackageShortName(string fullName)
    {
        var underscore = fullName.IndexOf('_', StringComparison.Ordinal);
        var raw = underscore > 0 ? fullName[..underscore] : fullName;
        var dot = raw.LastIndexOf('.');
        return dot >= 0 && dot + 1 < raw.Length ? raw[(dot + 1)..] : raw;
    }

    private static RegistryKey? OpenReadOnly(RegistryKey parent, string name)
    {
        try
        {
            return parent.OpenSubKey(name, writable: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static byte[]? ExtractAndNormalize(string filePath, int iconIndex)
    {
        // Caminho rápido para .ico que já contém um PNG em alta resolução (>= 96px).
        if (iconIndex == 0 && filePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = new FileInfo(filePath);
                if (info.Length is > 0 and <= 2 * 1024 * 1024)
                {
                    var icoBytes = File.ReadAllBytes(filePath);
                    if (LocalIconNormalizer.TryExtractBestPngFromIco(icoBytes) is { } embeddedPng)
                        return embeddedPng;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        const int targetSize = LocalIconNormalizer.DefaultSize;
        var bgra = iconIndex != 0
            ? ExtractIndexedIconBgra(filePath, iconIndex, targetSize, out var width, out var height)
            : ExtractShellItemImageBgra(filePath, targetSize, out width, out height);

        if (bgra is null || width <= 0 || height <= 0)
            return null;

        try
        {
            var rgba = LocalIconNormalizer.BgraPremultipliedToRgba(bgra.AsSpan(0, width * height * 4), width * height);
            var normalized = LocalIconNormalizer.NormalizeRgba(rgba, width, height, targetSize);
            return LocalIconNormalizer.EncodePng(normalized, targetSize, targetSize);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bgra);
        }
    }

    private static unsafe byte[]? ExtractShellItemImageBgra(string path, int size, out int width, out int height)
    {
        width = 0;
        height = 0;

        var iid = ShellItemImageFactoryIid;
        var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, in iid, out var factoryPtr);
        if (hr != 0 || factoryPtr == IntPtr.Zero)
            return null;

        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var vtable = *(IntPtr**)factoryPtr;
            // IShellItemImageFactory::GetImage é o slot 3 (após QueryInterface, AddRef, Release).
            var getImage = (delegate* unmanaged[Stdcall]<IntPtr, NativeSize, int, IntPtr*, int>)vtable[3];
            const int siigbfResizeToFit = 0x00;
            const int siigbfBiggerSizeOk = 0x01;
            hr = getImage(factoryPtr, new NativeSize(size, size), siigbfResizeToFit | siigbfBiggerSizeOk, &hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
                return null;

            return ReadBitmapBgra(hBitmap, out width, out height);
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);

            var vtable = *(IntPtr**)factoryPtr;
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtable[2];
            release(factoryPtr);
        }
    }

    private static unsafe byte[]? ExtractIndexedIconBgra(string path, int iconIndex, int size, out int width, out int height)
    {
        width = 0;
        height = 0;

        IntPtr hIcon = IntPtr.Zero;
        uint iconId = 0;
        var extracted = PrivateExtractIconsW(path, iconIndex, size, size, &hIcon, &iconId, 1, 0);
        if (extracted == 0 || hIcon == IntPtr.Zero)
            return null;

        IntPtr hdc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hdc = GetDC(IntPtr.Zero);
            memDc = CreateCompatibleDC(hdc);
            if (memDc == IntPtr.Zero)
                return null;

            var bmi = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = size,
                Height = -size, // top-down
                Planes = 1,
                BitCount = 32,
                Compression = 0, // BI_RGB
            };

            void* bits = null;
            hBitmap = CreateDIBSection(memDc, in bmi, 0, &bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits is null)
                return null;

            oldBitmap = SelectObject(memDc, hBitmap);
            var byteCount = size * size * 4;
            new Span<byte>(bits, byteCount).Clear();

            const uint diNormal = 0x0003;
            if (!DrawIconEx(memDc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, diNormal))
                return null;

            var rented = ArrayPool<byte>.Shared.Rent(byteCount);
            new ReadOnlySpan<byte>(bits, byteCount).CopyTo(rented.AsSpan(0, byteCount));
            width = size;
            height = size;
            return rented;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            if (hdc != IntPtr.Zero)
                _ = ReleaseDC(IntPtr.Zero, hdc);
            DestroyIcon(hIcon);
        }
    }

    private static unsafe byte[]? ReadBitmapBgra(IntPtr hBitmap, out int width, out int height)
    {
        width = 0;
        height = 0;

        NativeBitmap bm = default;
        if (GetObjectW(hBitmap, sizeof(NativeBitmap), &bm) == 0 || bm.Width <= 0 || bm.Height <= 0)
            return null;

        width = bm.Width;
        height = bm.Height;
        var byteCount = width * height * 4;
        var rented = ArrayPool<byte>.Shared.Rent(byteCount);

        var hdc = GetDC(IntPtr.Zero);
        try
        {
            var bmi = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = width,
                Height = -height, // top-down
                Planes = 1,
                BitCount = 32,
                Compression = 0, // BI_RGB
            };

            fixed (byte* dest = rented)
            {
                var lines = GetDIBits(hdc, hBitmap, 0, (uint)height, dest, in bmi, 0);
                if (lines == 0)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                    width = 0;
                    height = 0;
                    return null;
                }
            }

            return rented;
        }
        finally
        {
            if (hdc != IntPtr.Zero)
                _ = ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static readonly Guid ShellItemImageFactoryIid = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int cx, int cy)
    {
        public readonly int Cx = cx;
        public readonly int Cy = cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, in Guid riid, out IntPtr ppv);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint PrivateExtractIconsW(
        string lpszFile, int nIconIndex, int cxIcon, int cyIcon, IntPtr* phicon, uint* piconid, uint nIcons, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DrawIconEx(
        IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetObjectW(IntPtr h, int c, void* pv);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial IntPtr CreateDIBSection(IntPtr hdc, in BitmapInfoHeader pbmi, uint usage, void** ppvBits, IntPtr hSection, uint offset);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, void* lpvBits, in BitmapInfoHeader lpbmi, uint usage);
}
