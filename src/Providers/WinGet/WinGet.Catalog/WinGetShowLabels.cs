// Rótulos do "winget show" em cada idioma do WinGet (recursos ShowLabel* de winget.resw).
// Copyright (c) Microsoft Corporation — MIT License. Origem: https://github.com/microsoft/winget-cli/tree/master/Localization/Resources
namespace WinProvision.Providers.WinGet.Catalog;

/// <summary>
/// O WinGet escreve no idioma do Windows e não tem opção para fixar outro: cada rótulo leva ao mesmo nome interno.
/// </summary>
internal static class WinGetShowLabels
{
    private static readonly Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        // en-US
        ["Version"] = "version", ["Publisher"] = "publisher", ["Author"] = "author",
        ["Description"] = "description", ["Homepage"] = "homepage", ["License"] = "license",
        ["License Url"] = "licenseUrl", ["Release Notes"] = "notes", ["Release Notes Url"] = "notesUrl",
        ["Tags"] = "tags", ["Installer Type"] = "installerType", ["Installer Url"] = "installerUrl",
        ["Installer SHA256"] = "installerSha256", ["Release Date"] = "releaseDate", ["Dependencies"] = "dependencies",
        // pt-BR
        ["Versão"] = "version", ["Fornecedor"] = "publisher", ["Autor"] = "author",
        ["Descrição"] = "description", ["Página inicial"] = "homepage", ["Licença"] = "license",
        ["URL da licença"] = "licenseUrl", ["Notas de Versão"] = "notes", ["URL de Notas de Versão"] = "notesUrl",
        ["Marcas"] = "tags", ["Tipo de instalador"] = "installerType", ["URL do instalador"] = "installerUrl",
        ["Instalador SHA256"] = "installerSha256", ["Data do Lançamento"] = "releaseDate", ["Dependências"] = "dependencies",
        ["Editor"] = "publisher",
        // de-DE
        ["Herausgeber"] = "publisher", ["Beschreibung"] = "description", ["Startseite"] = "homepage",
        ["Lizenz"] = "license", ["Lizenz-URL"] = "licenseUrl", ["Versionshinweise"] = "notes",
        ["URL der Versionshinweise"] = "notesUrl", ["Markierungen"] = "tags", ["Installertyp"] = "installerType",
        ["Installer-URL"] = "installerUrl", ["Sha256-Installer"] = "installerSha256", ["Freigabedatum"] = "releaseDate",
        ["Abhängigkeiten"] = "dependencies",
        // es-ES
        ["Versión"] = "version", ["Descripción"] = "description", ["Página principal"] = "homepage",
        ["Licencia"] = "license", ["Dirección URL de la licencia"] = "licenseUrl", ["Notas de la versión"] = "notes",
        ["Dirección URL de notas de la versión"] = "notesUrl", ["Etiquetas"] = "tags", ["Dirección URL del instalador"] = "installerUrl",
        ["Fecha de lanzamiento"] = "releaseDate", ["Dependencias"] = "dependencies",
        // fr-FR
        ["Auteur"] = "author", ["Page d’accueil"] = "homepage", ["Licence"] = "license",
        ["URL de la licence"] = "licenseUrl", ["Notes de publication"] = "notes", ["URL des notes de publication"] = "notesUrl",
        ["Mots-clés"] = "tags", ["Type du programme d’installation"] = "installerType", ["URL du programme d’installation"] = "installerUrl",
        ["SHA256 du programme d’installation"] = "installerSha256", ["Date de version"] = "releaseDate", ["Dépendances"] = "dependencies",
        // it-IT
        ["Versione"] = "version", ["Editore"] = "publisher", ["Autore"] = "author",
        ["Descrizione"] = "description", ["Home page"] = "homepage", ["Licenza"] = "license",
        ["URL licenza"] = "licenseUrl", ["Note sulla versione"] = "notes", ["URL note sulla versione"] = "notesUrl",
        ["Tag"] = "tags", ["Tipo di programma di installazione"] = "installerType", ["URL del programma di installazione"] = "installerUrl",
        ["SHA256 del programma di installazione"] = "installerSha256", ["Data di rilascio"] = "releaseDate", ["Dipendenze"] = "dependencies",
        // ja-JP
        ["バージョン"] = "version", ["公開元"] = "publisher", ["作成者"] = "author",
        ["説明"] = "description", ["ホーム ページ"] = "homepage", ["ライセンス"] = "license",
        ["ライセンス URL"] = "licenseUrl", ["リリース ノート"] = "notes", ["リリース ノート URL"] = "notesUrl",
        ["タグ"] = "tags", ["インストーラーの種類"] = "installerType", ["インストーラーの URL"] = "installerUrl",
        ["インストーラーの SHA256"] = "installerSha256", ["リリース日"] = "releaseDate", ["依存関係"] = "dependencies",
        // ko-KR
        ["버전"] = "version", ["게시자"] = "publisher", ["만든 이"] = "author",
        ["설명"] = "description", ["홈페이지"] = "homepage", ["라이선스"] = "license",
        ["라이선스 URL"] = "licenseUrl", ["릴리스 정보"] = "notes", ["릴리스 정보 URL"] = "notesUrl",
        ["태그"] = "tags", ["설치 관리자 유형"] = "installerType", ["설치 관리자 URL"] = "installerUrl",
        ["설치 관리자 SHA256"] = "installerSha256", ["릴리스 날짜"] = "releaseDate", ["종속성"] = "dependencies",
        // ru-RU
        ["Версия"] = "version", ["Издатель"] = "publisher", ["Автор"] = "author",
        ["Описание"] = "description", ["Домашняя страница"] = "homepage", ["Лицензия"] = "license",
        ["URL-адрес лицензии"] = "licenseUrl", ["Заметки о выпуске"] = "notes", ["URL-адрес заметок о выпуске"] = "notesUrl",
        ["Теги"] = "tags", ["Тип установщика"] = "installerType", ["URL-адрес установщика"] = "installerUrl",
        ["SHA256 установщика"] = "installerSha256", ["Дата выпуска"] = "releaseDate", ["Зависимости"] = "dependencies",
        // zh-CN
        ["版本"] = "version", ["发布者"] = "publisher", ["作者"] = "author",
        ["描述"] = "description", ["主页"] = "homepage", ["许可证"] = "license",
        ["许可证 URL"] = "licenseUrl", ["发行说明"] = "notes", ["发行说明 URL"] = "notesUrl",
        ["标记"] = "tags", ["安装程序类型"] = "installerType", ["安装程序 URL"] = "installerUrl",
        ["安装程序 SHA256"] = "installerSha256", ["发布日期"] = "releaseDate", ["依赖项"] = "dependencies",
        // zh-TW
        ["發行者"] = "publisher", ["首頁"] = "homepage", ["授權"] = "license",
        ["授權 URL"] = "licenseUrl", ["版本資訊"] = "notes", ["版本資訊 Url"] = "notesUrl",
        ["標記"] = "tags", ["安裝程式類型"] = "installerType", ["安裝程式 URL"] = "installerUrl",
        ["安裝程式 SHA256"] = "installerSha256", ["發行日期"] = "releaseDate", ["相依性"] = "dependencies",
    };

    /// <summary>Campo de um rótulo, com ou sem dois-pontos; nulo quando não interessa.</summary>
    public static string? FieldOf(string label) => Fields.GetValueOrDefault(label.Trim().TrimEnd(':', '\uFF1A').TrimEnd());

    /// <summary>Se a linha termina em dois-pontos (o chinês usa o de largura inteira).</summary>
    public static bool EndsWithColon(string line) => line.EndsWith(':') || line.EndsWith('\uFF1A');

    /// <summary>Posição do primeiro dois-pontos seguido de espaço, ou -1.</summary>
    public static int SeparatorIndex(string line)
    {
        for (var i = 0; i + 1 < line.Length; i++)
        {
            if (line[i] is ':' or '\uFF1A' && line[i + 1] == ' ')
                return i;
        }

        return -1;
    }
}
