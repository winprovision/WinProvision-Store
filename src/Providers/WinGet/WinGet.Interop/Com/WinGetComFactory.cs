// Ativação da API COM do WinGet (BLOCO-382). CLSIDs/IIDs e estratégias de ativação conforme o contrato usado pelo
// UniGetUI (MIT, Copyright (c) Martí Climent) e pelo winget-cli (MIT, Copyright (c) Microsoft Corporation).
using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using WinProvision.Core.Tools;
using WinRT;

namespace WinProvision.Providers.WinGet.Interop.Com;

/// <summary>Cria os objetos da API COM do WinGet.</summary>
public interface IWinGetComFactory
{
    PackageManager CreatePackageManager();
    FindPackagesOptions CreateFindPackagesOptions();
    PackageMatchFilter CreatePackageMatchFilter();
    CreateCompositePackageCatalogOptions CreateCompositeOptions();
    InstallOptions CreateInstallOptions();
    UninstallOptions CreateUninstallOptions();
}

/// <summary>
/// Sem elevação, ativa o servidor COM do App Installer. Em processo elevado ou SYSTEM, carrega o motor do WinGet
/// no próprio processo a partir de <c>Tools/winget-com</c>, com SHA-256 conferido antes da carga.
/// </summary>
public sealed unsafe partial class WinGetComFactory : IWinGetComFactory
{
    public const string ToolName = "winget-com";

    private const string EngineFileName = "WindowsPackageManager.dll";
    private const uint LocalServer = 0x4;
    private const uint AllowLowerTrustRegistration = 0x4000000;

    private static readonly Dictionary<string, string> EngineHashes = new(StringComparer.Ordinal)
    {
        ["win-x64"] = "0fb0f8eee1214ae3c17abe740ea32964a7da8b01f829ffa66dec241b9fb3b384",
        ["win-arm64"] = "03490f00437f024afd762df1eb91ce4ce05ad1480ea537ab52a1554103193051"
    };

    private readonly IToolLocator _tools;
    private readonly Func<bool> _inProcess;
    private readonly Lazy<nint> _module;

    /// <param name="tools">Resolve e confere o binário in-process.</param>
    /// <param name="inProcess">Verdadeiro quando o processo atual é administrador ou SYSTEM.</param>
    public WinGetComFactory(IToolLocator tools, Func<bool> inProcess)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _inProcess = inProcess ?? throw new ArgumentNullException(nameof(inProcess));
        _module = new Lazy<nint>(LoadModule);
    }

    public PackageManager CreatePackageManager() => Create<PackageManager>(
        new("C53A4F16-787E-42A4-B304-29EFFB4BF597"), new("2DDE4456-64D9-4673-8F7E-A4F19A2E6CC3"),
        new("B375E3B9-F2E0-5C93-87A7-B67497F7E593"));

    public FindPackagesOptions CreateFindPackagesOptions() => Create<FindPackagesOptions>(
        new("572DED96-9C60-4526-8F92-EE7D91D38C1A"), new("96B9A53A-9228-4DA0-B013-BB1B2031AB3D"),
        new("A5270EDD-7DA7-57A3-BACE-F2593553561F"));

    public PackageMatchFilter CreatePackageMatchFilter() => Create<PackageMatchFilter>(
        new("D02C9DAF-99DC-429C-B503-4E504E4AB000"), new("57DC8962-7343-42CD-B91C-04F6A25DB1D0"),
        new("D981ECA3-4DE5-5AD7-967A-698C7D60FC3B"));

    public CreateCompositePackageCatalogOptions CreateCompositeOptions() => Create<CreateCompositePackageCatalogOptions>(
        new("526534B8-7E46-47C8-8416-B1685C327D37"), new("768318A6-2EB5-400D-84D0-DF3534C30F5D"),
        new("21ABAA76-089D-51C5-A745-C85EEFE70116"));

    public InstallOptions CreateInstallOptions() => Create<InstallOptions>(
        new("1095F097-EB96-453B-B4E6-1613637F3B14"), new("E2AF3BA8-8A88-4766-9DDA-AE4013ADE286"),
        new("6EE9DB69-AB48-5E72-A474-33A924CD23B3"));

    public UninstallOptions CreateUninstallOptions() => Create<UninstallOptions>(
        new("E1D9A11E-9F85-4D87-9C17-2B93143ADB8D"), new("869CB959-EB54-425C-A1E4-1A1C291C64E9"),
        new("3EBC67F0-8339-594B-8A42-F90B69D02BBE"));

    private T Create<T>(Guid serverClsid, Guid inProcessClsid, Guid iid) =>
        _inProcess() ? CreateInProcess<T>(inProcessClsid, iid) : CreateOutOfProcess<T>(serverClsid, iid);

    private static T CreateOutOfProcess<T>(Guid clsid, Guid iid)
    {
        // "Lower trust" é o que funciona na maioria das máquinas; o registro empacotado puro fica de reserva.
        var hr = CoCreateInstance(&clsid, 0, LocalServer | AllowLowerTrustRegistration, &iid, out var instance);
        if (hr < 0)
            hr = CoCreateInstance(&clsid, 0, LocalServer, &iid, out instance);

        Marshal.ThrowExceptionForHR(hr);
        try
        {
            return MarshalGeneric<T>.FromAbi(instance);
        }
        finally
        {
            Marshal.Release(instance);
        }
    }

    private T CreateInProcess<T>(Guid clsid, Guid iid)
    {
        var getFactory = (delegate* unmanaged[Stdcall]<Guid*, Guid*, nint*, int>)NativeLibrary.GetExport(_module.Value, "DllGetClassObject");
        Guid classFactory = new("00000001-0000-0000-C000-000000000046");
        nint factory = 0, instance = 0;
        try
        {
            Marshal.ThrowExceptionForHR(getFactory(&clsid, &classFactory, &factory));
            var create = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)factory)[3];
            Marshal.ThrowExceptionForHR(create(factory, 0, &iid, &instance));
            return MarshalGeneric<T>.FromAbi(instance);
        }
        finally
        {
            if (instance != 0)
                Marshal.Release(instance);
            if (factory != 0)
                Marshal.Release(factory);
        }
    }

    private nint LoadModule()
    {
        var tool = _tools.ResolveAsync(ToolName).GetAwaiter().GetResult();
        if (tool.Value is null)
            throw new InvalidOperationException(tool.Message ?? "Motor COM do WinGet indisponível em Tools/winget-com.");

        var shim = tool.Value.ExecutablePath;
        var engine = Path.Combine(Path.GetDirectoryName(shim)!, EngineFileName);
        var rid = ToolRegistry.DetectRuntimeId();
        var actual = FileHashing.Sha256FileAsync(engine, CancellationToken.None).GetAwaiter().GetResult();
        if (!EngineHashes.TryGetValue(rid, out var expected) || !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SHA-256 divergente em {EngineFileName}; o motor COM não será carregado.");

        // A dependência é carregada por caminho absoluto antes de o import do shim ser resolvido.
        _ = NativeLibrary.Load(engine);
        return NativeLibrary.Load(shim);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, out nint instance);
}
