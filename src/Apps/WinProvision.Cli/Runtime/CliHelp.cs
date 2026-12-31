namespace WinProvision.Cli.Runtime;

/// <summary>Texto de ajuda. A sintaxe segue docs/uso/cli/referencia-cli.md.</summary>
public static class CliHelp
{
    private const string CommandPrefix = "  winprovision ";

    /// <summary>
    /// Ajuda de um verbo, recortada de <see cref="DetailedText"/>. Uma seção de um verbo só sai inteira; numa seção
    /// compartilhada saem o título e as linhas do verbo. Sem seção, devolve a visão curta <see cref="Text"/>.
    /// </summary>
    public static string For(string verb)
    {
        if (string.IsNullOrEmpty(verb))
            return Text;

        var output = new List<string>();
        foreach (var block in DetailedText.ReplaceLineEndings("\n").Split("\n\n"))
        {
            var lines = block.Split('\n');
            var verbs = lines.Where(line => line.StartsWith(CommandPrefix, StringComparison.Ordinal)).Select(VerbOf).ToList();
            if (!verbs.Contains(verb))
                continue;

            if (verbs.All(candidate => candidate == verb))
            {
                output.AddRange(lines);
                continue;
            }

            output.Add(lines[0]);
            var keep = false;
            foreach (var line in lines.Skip(1))
            {
                // Linhas mais recuadas continuam o comando anterior.
                if (line.StartsWith(CommandPrefix, StringComparison.Ordinal))
                    keep = VerbOf(line) == verb;
                else if (!line.StartsWith("   ", StringComparison.Ordinal))
                    keep = false;

                if (keep)
                    output.Add(line);
            }
        }

        return output.Count == 0 ? Text : string.Join(Environment.NewLine, output) + Environment.NewLine;
    }

    private static string VerbOf(string line) => line[CommandPrefix.Length..].Split(' ', 2)[0];

    /// <summary>Visão curta exibida por <c>winprovision --help</c>.</summary>
    public const string Text = """
        winprovision — gerenciador de pacotes e provisionamento para Windows

        Pacotes:
          winprovision search <consulta>      Busca pacotes nos gerenciadores
          winprovision show <id>              Mostra detalhes ou versões de um pacote
          winprovision list                   Lista pacotes instalados (alias: installed)
          winprovision updates                Verifica atualizações disponíveis
          winprovision install <id>           Instala um pacote
          winprovision upgrade [<id>|--all]   Atualiza um ou todos os pacotes (alias: update)
          winprovision uninstall <id>         Desinstala um pacote (com opção de sobras)

        Fontes e pacotes offline:
          winprovision source                 Gerencia fontes (list, add, remove, reset)
          winprovision pkg-index <pasta>      Gera o index.json de uma pasta HTTPS
          winprovision offline                Exporta ou instala pacotes sem internet
          winprovision collection <ação>      Aplica ou exporta a pasta WinProvision\App\
          winprovision export <arquivo>       Exporta lista de pacotes (.json/.ubundle)
          winprovision import <arquivo>       Instala pacotes de um arquivo exportado

        Provisionamento e Office:
          winprovision apply <perfil>         Aplica perfil declarativo
          winprovision profile validate       Valida um arquivo de perfil declarativo
          winprovision office                 Instala, baixa, exporta XML ou remove o Office
          winprovision unattend               Planeja, gera ou valida autounattend.xml

        Sistema e manutenção:
          winprovision config                 Consulta ou altera configurações locais
          winprovision schedule               Gerencia tarefas no Agendador do Windows
          winprovision backup                 Backup local ou em Gists secretos do GitHub
          winprovision lan                    Compartilha e recebe arquivos na rede local
          winprovision self-update            Verifica ou instala atualização do app
          winprovision doctor                 Diagnostica ferramentas, catálogo e ambiente
          winprovision health                 Verifica a saúde dos gerenciadores
          winprovision app                    Consulta o aplicativo aberto (API local)
          winprovision logs                   Lista, lê, limpa ou exporta logs
          winprovision bootstrap              Prepara os gerenciadores e ferramentas
          winprovision error <código>         Traduz códigos de erro hexadecimais ou decimais
          winprovision completion powershell  Gera autocompletar para o PowerShell
          winprovision --version              Mostra a versão do winprovision

        Use 'winprovision <comando> --help' para ver opções e exemplos.
        Sem --source, install e upgrade usam packages.defaultSource (padrão: winget); uninstall usa winget.

        """;

    /// <summary>Referência completa por comando, recortada por <see cref="For(string)"/>.</summary>
    public const string DetailedText = """
        winprovision — gerenciador de pacotes e provisionamento (winget / store.exe / Chocolatey)

        Pacotes:
          winprovision search <consulta> [--source winget|msstore|choco|winps|pwsh|installer|all] [--exact] [--limit <n>] [--json]
                       --limit <n> vale por gerenciador (padrão: 25, máximo: 1000).
                       Ex.: winprovision search git --source winget --limit 10
          winprovision show <id> [--source <src>] [--versions] [--json]
                       Ex.: winprovision show Git.Git --versions
          winprovision list [--source <src>] [--query <filtro>] [--json]          (alias: installed)
                       Ex.: winprovision list --source winget --query git
          winprovision updates [--source <src>] [--include-unknown] [--include-suppressed] [--json]
                       Ex.: winprovision updates --source winget
          winprovision install <id> [--source <src>] [--version <v>] [--scope user|machine]
                       [--silent|--interactive] [--override <args>] [--force] [--json]
                       Ex.: winprovision install Git.Git --scope machine
          winprovision upgrade [<id>|--all] [--source <src>] [--include-unknown] [--silent] [--json]   (alias: update)
                       Ex.: winprovision upgrade --all
          winprovision uninstall <id> [--source <src>] [--scope user|machine] [--silent]
                                  [--leftovers list|remove] [--json]
                       Ex.: winprovision uninstall Git.Git --leftovers list

        Fontes e bundles:
          winprovision source list [--provider winget|choco|winps|pwsh|installer] [--json]
          winprovision source add --name <nome> --url <url> [--provider winget|choco|winps|pwsh|installer]
          winprovision source remove --name <nome> [--provider winget|choco|winps|pwsh|installer]
          winprovision source reset [--provider winget|choco|winps|pwsh|installer] [--force]
          winprovision source add --provider installer --name <nome> --url <pasta|https://...> [--allow-unsigned]
          winprovision pkg-index <pasta> [--json]   (gera o index.json para publicar a pasta por https)
          winprovision offline export <colecao.ubundle> <saida.zip> [--json]   (instaladores para uso sem internet)
          winprovision offline install <arquivo.zip|pasta> [--yes] [--allow-unsigned] [--phase first-logon] [--json]   (instala sem internet)
          winprovision export <caminho.json|.ubundle> [--source <src>] [--include-versions]
          winprovision import <caminho.json|.ubundle> [--ignore-unavailable] [--ignore-versions]
          winprovision collection apply <pasta> [--new-users] [--allow-unsigned] [--yes] [--silent] [--setup-screen] [--relaunched] [--wait-for-admin] [--json]
                       Aplica profile.json (Configurações), depois collection.zip (offline) ou collection.ubundle (online)
                       e por fim office.xml, todos opcionais, com 2 novas tentativas por item, gravando result.json.
                       Só instala numa conta de administrador; em outra, avisa e fica para o logon de um administrador
                       (--wait-for-admin só registra essa retomada). Pede para não suspender enquanto roda.
                       --new-users aplica os ajustes de usuário também às contas criadas depois (perfil Default).
          winprovision collection export <saida> --msi <arq.msi> [--collection <arq>] [--profile <perfil.json|pasta>] [--office <office.xml>] [--offline] [--json]
                       Monta WinProvision\App\ com o MSI, a coleção (online ou ZIP offline), o perfil com as imagens
                       e office.xml. Exige --collection ou --profile.

        Configurações (settings.json em %LOCALAPPDATA%\WinProvision):
          winprovision config list [--json]
          winprovision config get <chave> [--json]
          winprovision config set <chave> <valor>
          winprovision config reset
          winprovision config export <caminho.json>
          winprovision config import <caminho.json>

        Agendamento (Agendador de Tarefas do Windows, sem processo residente):
          winprovision schedule list [--json]
          winprovision schedule enable <tarefa> [--interval <horas>] [--json]
          winprovision schedule disable <tarefa> [--json]
          winprovision schedule status [<tarefa>] [--json]
          winprovision schedule run <tarefa> [--background] [--json]
          Tarefas: CheckUpdates, AutoUpdatePackages, SelfUpdate, CloudBackup, CleanupCache, LocalBackup.

        Atualização do WinProvision (URL de releases em WINPROVISION_RELEASE_API ou config update.releaseApiUrl; SHA-256 obrigatório):
          winprovision self-update [--check|--apply] [--json]

        Backup local e em até 3 Gists secretos (o login do GitHub fica no DPAPI):
          winprovision backup local push|list|status [--json]
          winprovision backup gist login|logout|list|status [--json]
          winprovision backup gist push [--slot <1-3> | --name <nome>] [--json]
          winprovision backup gist pull|delete --slot <1-3> [--json]
          O login abre o navegador (OAuth do GitHub).

        Distribuição LAN (protocolo LocalSend v2; envio e pull conferidos por SHA-256):
          winprovision lan peers [--json]                       (descobre peers por cerca de 3 s)
          winprovision lan serve [--dir <pasta>] [--port 53317] [--pin <pin>]   (Ctrl+C encerra)
          winprovision lan send <arquivo|pasta> --to <peer|ip[:porta]> [--pin <pin>] [--json]
          winprovision lan pull <arquivo|sha256> --from <peer|ip[:porta]> [--out <pasta>] [--pin <pin>] [--json]
          Cache LAN antes da internet nos downloads: winprovision config set lan.enabled true (desligado por padrão).

        Office (Office Deployment Tool oficial da Microsoft):
          winprovision office install --product <id> [opções] [--json]
          winprovision office install --config <arquivo.xml> [--json]
          winprovision office download --product <id> --out <pasta> [opções] [--json]
          winprovision office download --config <arquivo.xml> [--out <pasta>] [--json]
          winprovision office odt status|install [--json]
          winprovision office uninstall [--aggressive] [--json]   (--aggressive: limpeza completa com o GetHelpCmd da Microsoft)
          winprovision office export-xml --product <id> --out <arquivo.xml> [opções]
          Opções: [--arch 64|32] [--channel <c>] [--lang pt-br,en-us,MatchOS] [--exclude <app1,app2>] [--remove-msi] [--no-updates]
                  [--add-product <id1,id2>] [--version 16.0.x.y] [--migrate-arch] [--display none|full] [--force-shutdown] [--pin-taskbar]
                  [--logging standard|off] [--log-path <pasta>] [--shared-licensing] [--auto-activate]
                  [--update-path <caminho>] [--target-version 16.0.x.y]
          Produtos: O365ProPlusRetail, ProPlus2024Volume, ProPlus2021Volume, HomeBusiness2024Retail, VisioPro2024Volume, ProjectPro2024Volume.
          Apps: Word, Excel, PowerPoint, Outlook, OneNote, Access, Publisher, Teams, OneDrive.
          install e download usam o ODT instalado (ou o instalam pelo WinGet); --odt-url <https> --odt-sha256 <hash> (ou as variáveis WINPROVISION_ODT_*) fixa a origem.

        Arquivo de resposta do Windows (autounattend.xml):
          winprovision unattend presets [--json]
          winprovision unattend plan <origem> --out <plano.json> [sobrescritas] [--json]
          winprovision unattend generate <origem> --out <pasta|arquivo.xml> [sobrescritas] [--not-autounattend] [--json]
            origem: --preset <default|corporate|vm> | --plan <plano.json>
            sobrescritas: --edition <id> --computer-name <nome> --language <pt-BR> --bypass-win11
          winprovision unattend validate <arquivo.xml> [--json]

        Diagnóstico e motores:
          winprovision doctor [--json]
                       Ex.: winprovision doctor
          winprovision health [--check] [--json]
                       Ex.: winprovision health --check
          winprovision app status|updates|show [--json]        (aplicativo aberto; exige a API em segundo plano ligada)
          winprovision logs list [--json]
          winprovision logs tail [--source app|interactive|setup-complete|first-logon|scheduler|winget|msstore|chocolatey|winps|pwsh|installer|download] [--level debug|info|warning|error] [--lines <n>] [--json]
                       Ex.: winprovision logs tail --level error --lines 50
          winprovision logs clear [--source <log>]
          winprovision logs export <caminho.zip> [--json]
          winprovision bootstrap [all|winget|msstore|choco|winps|pwsh|tools] [--force]
          winprovision error <código-hex-ou-decimal>

        Perfil declarativo (tema, papel de parede e ajustes do sistema):
          winprovision apply <arquivo.json|pasta|gist:ID|URL do Gist> [--dry-run] [--new-users] [--json]
                       --new-users aplica os ajustes de usuário também às contas criadas depois (perfil Default).
          winprovision profile validate <arquivo.json> [--json]

        Geral:
          winprovision --version | -v [--json]
          winprovision <comando> --help
          winprovision completion powershell          (autocompletar; no $PROFILE:
                       winprovision completion powershell | Out-String | Invoke-Expression)

        Códigos de saída: 0 sucesso · 3010 sucesso com reinicialização · 1 falha · 2 sintaxe/argumento · 4 perfil aplicado em parte · 5 permissão · 130 cancelado.

        Sem --source, install e upgrade usam packages.defaultSource (padrão: winget); uninstall usa winget.

        """;
}
