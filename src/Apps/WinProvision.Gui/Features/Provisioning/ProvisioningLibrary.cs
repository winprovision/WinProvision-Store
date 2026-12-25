using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>O que a tela guarda ao lado do <c>profile.json</c>, cujo schema não admite campos extras.</summary>
public sealed class ProfileLink
{
    public string? GistId { get; set; }

    /// <summary>SHA-256 do JSON na última publicação ou leitura do Gist.</summary>
    public string? SyncedSha256 { get; set; }

    /// <summary>Pacotes desligados na aba Aplicativos: ficam fora do perfil, mas não se perdem.</summary>
    public List<ProfilePackage> DisabledPackages { get; set; } = [];

    /// <summary>Perfil embutido que a pessoa excluiu: não volta a aparecer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; set; }
}

[JsonSerializable(typeof(Dictionary<string, ProfileLink>))]
internal sealed partial class ProfileLinkJsonContext : JsonSerializerContext
{
}

public enum ProfileSyncState { Local, Synced, Pending }

/// <summary>Um perfil da biblioteca.</summary>
public sealed class ProfileEntry(string key, ProvisioningProfile profile, string path, ProfileLink link)
{
    public string Key { get; } = key;

    public ProvisioningProfile Profile { get; } = profile;

    public string Path { get; } = path;

    public ProfileLink Link { get; } = link;

    public string Name => string.IsNullOrWhiteSpace(Profile.Metadata?.Name) ? Key : Profile.Metadata.Name;

    public bool IsDefault => Key == ProvisioningLibrary.DefaultKey;

    public ProfileSyncState Sync => Link.GistId is null ? ProfileSyncState.Local
        : Link.SyncedSha256 == ProvisioningLibrary.Hash(Profile) ? ProfileSyncState.Synced
        : ProfileSyncState.Pending;

    public override string ToString() => Name;
}

/// <summary>Perfis (<c>&lt;chave&gt;.json</c>) numa pasta; os embutidos só vão para o disco quando editados ou usados.</summary>
public sealed class ProvisioningLibrary
{
    public const string DefaultKey = "pos-formatacao";
    private const string LinksFile = "library.state";

    private readonly Dictionary<string, ProfileLink> _links;
    private readonly List<ProfileEntry> _entries = [];

    public ProvisioningLibrary(string directory)
    {
        Directory = System.IO.Path.GetFullPath(directory);
        _links = ReadLinks();

        if (System.IO.Directory.Exists(Directory))
        {
            foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (new FileInfo(path).Length <= ProvisioningProfileSerializer.MaxBytes
                        && ProvisioningProfileSerializer.Parse(File.ReadAllText(path)).Value is { } profile)
                        Add(System.IO.Path.GetFileNameWithoutExtension(path), profile);
                    else
                        Unreadable++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Unreadable++;
                }
            }
        }

        foreach (var (key, profile) in BuiltIns())
        {
            // Um arquivo ilegível de mesmo nome não é substituído: o embutido simplesmente não aparece.
            if (Find(key) is null && !File.Exists(PathOf(key)) && _links.GetValueOrDefault(key) is not { Hidden: true })
                Add(key, profile);
        }

        if (_entries.Count == 0)
            Add(UniqueKey("perfil"), NewProfile(Localizer.T("New profile")));

        _entries.Sort((a, b) => a.IsDefault == b.IsDefault ? string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) : a.IsDefault ? -1 : 1);
    }

    public string Directory { get; }

    public IReadOnlyList<ProfileEntry> Entries => _entries;

    /// <summary>Arquivos da pasta que não são perfis válidos; ficam intocados.</summary>
    public int Unreadable { get; }

    public static string Hash(ProvisioningProfile profile) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ProvisioningProfileSerializer.Serialize(profile))));

    public static ProvisioningProfile NewProfile(string name) => new()
    {
        SchemaVersion = ProvisioningProfile.CurrentSchemaVersion,
        Metadata = new ProfileMetadata { Name = name },
    };

    public ProfileEntry? Find(string key) => _entries.Find(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public ProfileEntry Add(string key, ProvisioningProfile profile)
    {
        if (!_links.TryGetValue(key, out var link))
            _links[key] = link = new ProfileLink();
        var entry = new ProfileEntry(key, profile, PathOf(key), link);
        _entries.Add(entry);
        return entry;
    }

    public string UniqueKey(string name)
    {
        var slug = new string([.. name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
        if (slug.Length is 0 or > 60)
            slug = "perfil";
        var key = slug;
        for (var i = 2; Find(key) is not null || File.Exists(PathOf(key)); i++)
            key = $"{slug}-{i}";
        return key;
    }

    /// <summary>Grava o perfil e o estado. Lança <see cref="IOException"/> ou <see cref="UnauthorizedAccessException"/>.</summary>
    public void Save(ProfileEntry entry)
    {
        System.IO.Directory.CreateDirectory(Directory);
        Write(entry.Path, ProvisioningProfileSerializer.Serialize(entry.Profile));
        SaveLinks();
    }

    /// <summary>
    /// Exclui o perfil e a pasta de arquivos dele. O perfil vai primeiro: se falhar, nada se perde. A pasta fica se outro
    /// arquivo de perfil ainda a citar. Lança <see cref="IOException"/> ou <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    public void Delete(ProfileEntry entry, Func<string, bool> recycle)
    {
        if (File.Exists(entry.Path) && !recycle(entry.Path))
            throw new IOException(string.Format(Localizer.T("{0} could not be moved to the Recycle Bin."), System.IO.Path.GetFileName(entry.Path)));

        _entries.Remove(entry);
        if (BuiltIns().Any(item => item.Key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase)))
            _links[entry.Key] = new ProfileLink { Hidden = true };
        else
            _links.Remove(entry.Key);
        SaveLinks();

        var assets = System.IO.Path.Combine(Directory, $"{entry.Key}.assets");
        if (System.IO.Directory.Exists(assets) && !System.IO.Directory.EnumerateFiles(Directory, "*.json")
                .Any(path => File.ReadAllText(path).Contains($"{entry.Key}.assets/", StringComparison.OrdinalIgnoreCase)))
            recycle(assets);
    }

    public void SaveLinks()
    {
        System.IO.Directory.CreateDirectory(Directory);
        Write(System.IO.Path.Combine(Directory, LinksFile),
            JsonSerializer.Serialize(_links, ProfileLinkJsonContext.Default.DictionaryStringProfileLink));
    }

    /// <summary>Copia uma imagem para a pasta do perfil e devolve a referência relativa.</summary>
    public WallpaperItem ImportImage(ProfileEntry entry, string source) => new() { RelativePath = CopyAsset(entry, source) };

    /// <summary>
    /// Copia o <c>configuration.xml</c> do Office para a pasta do perfil e devolve a referência já com o SHA-256 que o
    /// backend exige antes de executar o arquivo.
    /// </summary>
    public ProfileFileRef ImportOfficeConfiguration(ProfileEntry entry, string source)
    {
        var relative = CopyAsset(entry, source);
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(System.IO.Path.Combine(Directory, relative))));
        return new ProfileFileRef { RelativePath = relative, Sha256 = hash };
    }

    private string CopyAsset(ProfileEntry entry, string source)
    {
        var folder = $"{entry.Key}.assets";
        var name = System.IO.Path.GetFileNameWithoutExtension(source);
        var extension = System.IO.Path.GetExtension(source);
        var target = name + extension;
        for (var i = 2; File.Exists(System.IO.Path.Combine(Directory, folder, target)); i++)
            target = $"{name}-{i}{extension}";
        var destination = System.IO.Path.Combine(Directory, folder, target);
        Retry(destination, () =>
        {
            // O nome é novo: sobrescrever só repõe uma tentativa anterior incompleta.
            MakeWritable(destination);
            File.Copy(source, destination, overwrite: true);
            // A cópia herda o "somente leitura" da origem (CD, pendrive), o que travaria edições futuras.
            MakeWritable(destination);
        });
        return $"{folder}/{target}";
    }

    private string PathOf(string key) => System.IO.Path.Combine(Directory, key + ".json");

    /// <summary>Chave em <see cref="Exception.Data"/> com o arquivo que não pôde ser gravado, para o log.</summary>
    public const string PathDataKey = "path";

    private static void Write(string path, string content) => Retry(path, () =>
    {
        var partial = path + ".partial";
        MakeWritable(partial);
        File.WriteAllText(partial, content);
        MakeWritable(path);
        File.Move(partial, path, overwrite: true);
    });

    /// <summary>
    /// A sincronização, o antivírus ou o indexador podem estar com o arquivo aberto por um instante; o Windows
    /// responde "acesso negado" à substituição. Espera no máximo 750 ms.
    /// </summary>
    private static void Retry(string path, Action write)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                write();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 6)
                {
                    ex.Data[PathDataKey] = path;
                    throw;
                }

                Thread.Sleep(50 * attempt);
            }
        }
    }

    private static void MakeWritable(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.IsReadOnly)
            file.IsReadOnly = false;
    }

    private Dictionary<string, ProfileLink> ReadLinks()
    {
        var path = System.IO.Path.Combine(Directory, LinksFile);
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize(File.ReadAllText(path), ProfileLinkJsonContext.Default.DictionaryStringProfileLink) is { } read)
                return new(read, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Sem o estado, os perfis continuam utilizáveis.
        }

        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<(string Key, ProvisioningProfile Profile)> BuiltIns()
    {
        yield return (DefaultKey, Built(Localizer.T("Essential post-format setup"), ThemeMode.Dark,
            "7zip.7zip", "Google.Chrome", "VideoLAN.VLC", "Microsoft.PowerToys", "Mozilla.Firefox",
            "Notepad++.Notepad++", "Adobe.Acrobat.Reader.64-bit", "Microsoft.WindowsTerminal", "ShareX.ShareX"));
        yield return ("dev-fullstack", Built("Dev Fullstack (.NET 10 + Git + VS Code)", ThemeMode.Dark,
            "Microsoft.DotNet.SDK.10", "Git.Git", "Microsoft.VisualStudioCode", "Microsoft.WindowsTerminal",
            "Microsoft.PowerShell", "GitHub.cli", "OpenJS.NodeJS.LTS", "Python.Python.3.13",
            "Docker.DockerDesktop", "Postman.Postman", "DBeaver.DBeaver.Community", "Microsoft.Azure.StorageExplorer",
            "JanDeDobbeleer.OhMyPosh", "7zip.7zip"));
        yield return ("escritorio", Built(Localizer.T("Office"), ThemeMode.SystemDefault,
            "7zip.7zip", "Google.Chrome", "Adobe.Acrobat.Reader.64-bit", "Microsoft.Teams", "Zoom.Zoom",
            "Notepad++.Notepad++"));
    }

    private static ProvisioningProfile Built(string name, ThemeMode theme, params string[] ids)
    {
        var profile = NewProfile(name);
        if (theme != ThemeMode.SystemDefault)
            profile.Appearance.Theme = new ThemeSection { AppsMode = theme, SystemMode = theme };
        profile.Software.Packages = [.. ids.Select(id => new ProfilePackage { Provider = "winget", Id = id })];
        return profile;
    }
}
