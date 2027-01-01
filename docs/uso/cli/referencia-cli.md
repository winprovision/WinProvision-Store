# Referência da CLI (`winprovision`)

O **`winprovision.exe`** é a interface de linha de comando do **WinProvision Store** (versão `2.0.0`), compilada com **NativeAOT** em .NET 10 para inicialização rápida e baixo consumo de memória.

Ela permite pesquisar, instalar, atualizar e desinstalar pacotes em múltiplos provedores, gerenciar fontes, coleções e pacotes offline, configurar o aplicativo, agendar tarefas de manutenção, realizar backups locais e em Gists secretos do GitHub, distribuir instaladores na rede local via protocolo LocalSend v2, implantar o Microsoft Office (ODT), gerar arquivos `autounattend.xml` e aplicar perfis de provisionamento.

> Para automação de instalação do Windows e perfis declarativos, consulte [perfis-de-provisionamento.md](../provisionamento/perfis-de-provisionamento.md) e [instalacao-automatizada-windows.md](../provisionamento/instalacao-automatizada-windows.md). Para implantação do Office, consulte [microsoft-office.md](../provisionamento/microsoft-office.md). Para fontes próprias e pacotes sem internet, consulte [gerenciadores-e-fontes.md](../pacotes/gerenciadores-e-fontes.md) e [pacotes-offline.md](../pacotes/pacotes-offline.md). Para backup, agendador, LAN e extensões, consulte [docs/uso/README.md](../README.md).

---

## Visão geral e convenções

- **Executável**: `winprovision.exe` (instalado em `%ProgramFiles%\WinProvision Store` e registrado automaticamente no `PATH` do sistema).
- **Sintaxe de opções**: aceita tanto `--opcao valor` quanto `--opcao=valor`. Flags booleanas não recebem valor.
- **Consulta incompleta**: se `list` ou `updates` não têm o que mostrar porque algum gerenciador falhou, o resultado é uma falha (código `1`), não uma lista vazia.
- **Fonte padrão**: sem `--source`, `install` e `upgrade` usam a configuração `packages.defaultSource` (padrão: `winget`); `uninstall` usa `winget`. Sem `--scope`, `install` usa `packages.defaultScope` (padrão: `default`).
- **Ajuda contextual**:
  - `winprovision --help` ou `-h`: exibe a ajuda geral.
  - `winprovision <comando> --help`: exibe apenas a ajuda do comando informado (também aceita `winprovision --help <comando>`).
- **Versão**: `winprovision --version` ou `winprovision -v` (aceita `--json`).
- **Saída estruturada (`--json`)**: grava um envelope JSON em uma única linha com os campos `command`, `exitCode`, `status`, `message` (quando presente), `items` e `failures` (em `camelCase`, omitindo campos nulos). Adequado para scripts e integração com pipelines.
- **Cancelamento gracioso**: o primeiro `Ctrl+C` solicita o cancelamento cooperativo da operação atual e informa no `stderr`; o segundo `Ctrl+C` encerra imediatamente com código de saída `130`.
- **Autocompletar no PowerShell**: gera um script `Register-ArgumentCompleter` a partir das tabelas do próprio parser:

```powershell
winprovision completion powershell | Out-String | Invoke-Expression
```

Para habilitar em todas as sessões, adicione a linha acima ao seu `$PROFILE`.

---

## Saída em texto

Sem `--json`, a saída separa **resultado** (`stdout`) de **progresso, avisos e erros** (`stderr`):

- **Cores e símbolos:** em terminal interativo com suporte a ANSI (Windows 10 1809+), usa verde para sucesso, amarelo para aviso, vermelho para erro e cinza para texto secundário. Sem Unicode, usa `OK`, `X`, `#`, `-` e `->`. A variável `NO_COLOR` com valor não vazio desativa cores.
- **Redirecionamento:** quando `stdout` ou `stderr` é redirecionado, cada fluxo é avaliado em separado — sem cores, sem `\r` e sem animação no fluxo redirecionado.
- **Progresso:** em terminal interativo, operações e consultas mostram uma única linha animada no `stderr` (barra com porcentagem e bytes quando o provedor informa, ou indicador giratório com a etapa atual). Quando redirecionado, uma linha simples é emitida apenas na mudança de etapa. Linhas brutas de ferramentas externas são descartadas (o log em arquivo mantém os detalhes completos).

`search`, `list` e `updates` mostram um pacote por linha (id, nome, versões e identificador de `--source`) e terminam com a contagem simples:

```text
7zip.7zip  7-Zip  24.08 → 24.09    winget
Git.Git    Git    2.47.0 → 2.47.1  winget
2 pacotes.
```

`install`, `upgrade` e `uninstall` exibem um título, animam o progresso do pacote atual no `stderr` (com posição `N de M` em lotes) e gravam uma linha fixa no `stdout` somente depois que cada pacote conclui:

```text
Atualizando 2 pacotes

  ✓ 7zip.7zip   24.08 → 24.09
  ✓ Git.Git     2.47.0 → 2.47.1

2 atualizados.
```

Em falha, o motivo e a ação sugerida vão para o `stderr` sem códigos internos nem `Exit code:` (o código de saída continua sendo devolvido pelo processo):

```text
  ✗ Git.Git   Falhou

Erro: Git.Git (WinGet) falhou.
  Motivo: Sem conexão com a internet.
  O que fazer: Verifique a rede e tente de novo.
  Detalhes: winprovision logs tail --level error

1 falha.
```

- Atualizações retidas por repetirem sem avanço de versão são informadas como aviso no `stderr`; `upgrade --all` não as instala, com ou sem `--source`.
- Versões aparecem quando conhecidas: `upgrade --all` mostra atual e nova; `install --version` mostra a pedida.

---

## Valores aceitos para fontes, provedores e logs

| Opção | Valores aceitos | Observações |
| --- | --- | --- |
| `--source` (comandos de pacotes e `export`) | `winget`, `msstore`, `choco`, `winps`, `pwsh`, `installer`, `all` | `install`, `uninstall` e `upgrade <id>` exigem uma fonte específica (não aceitam `all`). |
| `--provider` (`source list\|add\|remove\|reset`) | `winget`, `choco`, `winps`, `pwsh`, `installer` | Identifica o gerenciador alvo da operação de fonte. |
| `--source` (`logs tail` e `logs clear`) | `app`, `interactive`, `setup-complete`, `first-logon`, `scheduler`, `winget`, `msstore`, `chocolatey`, `winps`, `pwsh`, `installer`, `download` | Nome do arquivo `<fonte>.log` em `%ProgramData%\WinProvision\Logs`. |
| `--scope` | `user`, `machine` | Escopo de instalação ou desinstalação. |
| `--phase` | `first-logon` | Em `offline install`, instala só os pacotes por usuário, sem elevação. |
| `--level` (`logs tail`) | `debug`, `info`, `warning`, `error` | Severidade mínima das entradas exibidas. |

---

## Pacotes

Gerenciamento de catálogo, inventário, atualizações e ciclo de vida de aplicativos.

```text
winprovision search <consulta> [--source winget|msstore|choco|winps|pwsh|installer|all] [--exact] [--limit <n>] [--json]
winprovision show <id> [--source <src>] [--versions] [--json]
winprovision list [--source <src>] [--query <filtro>] [--json]          (alias: installed)
winprovision updates [--source <src>] [--include-unknown] [--include-suppressed] [--json]
winprovision install <id> [--source <src>] [--version <v>] [--scope user|machine]
             [--silent|--interactive] [--override <args>] [--force] [--json]
winprovision upgrade [<id>|--all] [--source <src>] [--include-unknown] [--silent] [--json]   (alias: update)
winprovision uninstall <id> [--source <src>] [--scope user|machine] [--silent]
                        [--leftovers list|remove] [--json]
```

**Regras e opções relevantes:**

- `--limit <n>` aceita inteiros entre `1` e `1000` e vale **por gerenciador** (padrão: `25` por gerenciador consultado).
- `--silent` e `--interactive` são mutuamente exclusivos.
- Em `updates`, `--include-suppressed` exibe também atualizações ignoradas, pausadas ou filtradas pelas políticas de idade mínima.
- Em `upgrade`, informe exatamente `<id>` **ou** `--all` (não ambos).
- Em `uninstall`, `--leftovers list` lista sobras detectadas (pastas, atalhos e registros associados) sem removê-las; `--leftovers remove` realiza a limpeza.
  - Se alguma sobra não puder ser removida, o comando termina com código `1`, mesmo com o programa desinstalado; no `--json`, o item vem com `status` igual a `failed`.
  - Se a desinstalação pedir reinício (`3010`), nenhuma sobra é listada nem removida.
  - Com `remove`, o que ficou pendente é oferecido pelo aplicativo na próxima abertura (depois do reinício, quando houver).

**Exemplos:**

```powershell
winprovision search "7-zip" --source winget --limit 5 --json
winprovision install 7zip.7zip --source winget --scope machine --silent
winprovision updates --source all --include-suppressed
winprovision upgrade --all --silent
winprovision uninstall 7zip.7zip --source winget --leftovers list
```

---

## Fontes, coleções e pacotes offline

Gerenciamento de repositórios de pacotes, indexação de fontes locais/HTTPS (`installer`), exportação/importação de coleções (`.ubundle` e JSON do `winget`) e empacotamento para ambientes sem internet. Consulte [docs/desenvolvimento/pacotes/installer-packages.md](../../desenvolvimento/pacotes/installer-packages.md) e [docs/desenvolvimento/pacotes/pacotes-offline.md](../../desenvolvimento/pacotes/pacotes-offline.md) para detalhes do formato de manifesto e validação de integridade.

```text
winprovision source list [--provider winget|choco|winps|pwsh|installer] [--json]
winprovision source add --name <nome> --url <url> [--provider winget|choco|winps|pwsh|installer]
winprovision source add --provider installer --name <nome> --url <pasta|https://...> [--allow-unsigned]
winprovision source remove --name <nome> [--provider winget|choco|winps|pwsh|installer]
winprovision source reset [--provider winget|choco|winps|pwsh|installer] [--force]
winprovision pkg-index <pasta> [--json]
winprovision export <caminho.json|.ubundle> [--source <src>] [--include-versions]
winprovision import <caminho.json|.ubundle> [--ignore-unavailable] [--ignore-versions]
winprovision collection apply <pasta> [--new-users] [--allow-unsigned] [--yes] [--silent] [--setup-screen] [--relaunched] [--wait-for-admin] [--json]
winprovision collection export <saida> --msi <arq.msi> [--collection <arq>] [--profile <perfil.json|pasta>] [--office <office.xml>] [--offline] [--json]
winprovision offline export <colecao.ubundle> <saida.zip> [--json]
winprovision offline install <arquivo.zip|pasta> [--yes] [--allow-unsigned] [--phase first-logon] [--json]
```

**Observações:**

- `--allow-unsigned` em `source add` é permitido exclusivamente com `--provider installer`.
- `pkg-index <pasta>` gera o arquivo `index.json` com metadados e hashes SHA-256 para publicar uma pasta de instaladores via HTTPS.
- `offline export` empacota os instaladores de uma coleção `.ubundle` em um arquivo `.zip` autossuficiente para instalação sem acesso à internet.
- `collection apply` aplica o que houver na pasta, nesta ordem: `profile.json` (Configurações), a coleção (`collection.zip` ou `collection.ubundle`) e o `office.xml`, seguido do `office-2.xml` quando houver. Basta um deles (o `office-2.xml` não vale sozinho). A falha de um item não para os demais, e cada programa, Office ou etapa de configuração tem 2 novas tentativas (não há nova tentativa para elevação recusada, pedido inválido, operação não suportada ou hash que não confere). UAC recusado não é pedido de novo por nenhum instalador.
- As Configurações não esperam a internet; sem ela, o que precisa de rede (programas, Office e a troca de DNS sem adaptador conectado) espera cerca de 5 minutos, sem gastar tentativas, e depois fica para a retomada. A janela mostra que está aguardando (`waitingForNetwork` no canal).
- Com internet confirmada, a troca de DNS que ainda assim não acha adaptador físico com rota termina com aviso, sem ficar pendente.
- Só um `collection apply` roda por vez: um segundo sai com código `1` sem instalar nada, e a retomada que o encontra em andamento registra isso no log e sai sem gastar tentativa. A trava é um arquivo ao lado da pasta de retomada que só administradores conseguem abrir.
- Se a rede voltar enquanto a execução ainda roda, ela consulta a conexão de novo antes das etapas que ficaram esperando e do Office.
- Uma etapa que termina com aviso tem `"warning": true` e o motivo em `message`; sem falhas, o código de saída é `4`, e não há retomada.
- `collection apply` só instala numa conta de administrador, na própria sessão. Numa conta comum, mesmo que o UAC seja confirmado com a senha de outro administrador (os programas por usuário iriam para essa outra conta), nada é instalado: sai um aviso (também em `collection-apply.log`), o código de saída é `5` e a retomada fica registrada para o logon de qualquer administrador. Sem elevação, o comando pede o UAC uma vez só para registrá-la; se não houver quem confirme, é preciso rodá-lo de novo numa conta de administrador. Um processo elevado também não instala quando não dá para confirmar de quem é a sessão: sem usuário na sessão (sessão 0: conta SYSTEM, serviço, WinRM, SSH ou PowerShell Direct) ou quando o nome não é traduzido e difere do da conta do processo. `--wait-for-admin` é a opção interna desse pedido: registra a retomada e não instala nada.
- Enquanto `collection apply` roda, ele pede ao Windows que não suspenda por inatividade (a tela pode apagar). O pedido não vale contra o botão de energia, a tampa ou o menu Iniciar e, em computadores com Modern Standby na bateria, o Windows o encerra 5 minutos depois do tempo de suspensão.
- A retomada tenta no máximo 3 vezes, inclusive quando um processo elevado não pode instalar. Depois disso a tarefa é removida e não dispara mais, mas `result.json`, `collection-apply.log` e a cópia da pasta em `%WINDIR%\Setup\Scripts\WinProvisionCollectionResume\App` ficam. Para tentar de novo, rode `collection apply` como administrador: o que já foi concluído não se repete.
- Na retomada (logon ou rede conectada), o que já foi concluído não se repete; uma pasta só com o perfil retoma sem rede.
- `collection apply --new-users` (desligada por padrão) aplica os ajustes de usuário também às [contas criadas depois](../provisionamento/perfis-de-provisionamento.md#novos-usuários).
- Em `result.json` e no canal da janela de andamento, cada item tem o campo `group`: `preparation`, `settings` ou `programs` (o Office entra em `programs`). As etapas de configuração usam `provider` `settings`.
- `collection export` exige `--collection` ou `--profile`; `--offline` exige `--collection`. O perfil vai com as imagens que ele cita, que precisam estar no disco, ao lado dele (`relativePath`).
- Numa máquina virtual, `collection apply` elevado instala antes dos pacotes as ferramentas de convidado (VirtualBox Guest Additions, VMware Tools, VirtIO Guest Tools ou Parallels Tools), se a imagem delas estiver conectada como CD/DVD. A escolha é conectar a imagem.
- `collection apply` mostra uma janela com o andamento de cada item e o resumo (`WinProvision.Gui.exe --collection-progress`), aberta também na retomada. Fechá-la não cancela nada. Não há janela com `--silent`, `--json` ou em sessão não interativa, e a retomada de uma execução silenciosa continua silenciosa.
- `--setup-screen` troca a janela pela tela cheia do primeiro logon (`WinProvision.Gui.exe --setup-screen`): etapas, itens, falhas e reinício. É o que a mídia WinPE usa, e a retomada de uma execução com a opção a mantém. O que a tela mostra também fica em `collection-setup.log`, ao lado de `collection-apply.log`. `--progress-pipe <nome>` é a opção interna do botão **Tentar de novo**: publica no canal da tela que já está aberta.
- `collection apply` elevado instala sem elevação os itens por usuário (Microsoft Store e `InstallationScope: "user"`). As dependências de máquina desses itens do WinGet são instaladas antes, com elevação.
- `collection apply` offline instala sem assinatura digital só os pacotes do WinGet, cujo SHA-256 foi conferido com o manifesto na exportação. Os demais continuam exigindo `--allow-unsigned`.
- `offline install` aceita `.zip` ou pasta já extraída; `--yes`, `--allow-unsigned` e `--phase` aplicam-se apenas à instalação offline.

**Exemplos:**

```powershell
winprovision source add --provider installer --name internos --url https://intranet.exemplo.com/pacotes
winprovision pkg-index .\pacotes-internos --json
winprovision export .\estacao.ubundle --include-versions
winprovision offline export .\estacao.ubundle .\estacao-offline.zip
winprovision offline install .\estacao-offline.zip --yes
```

---

## Configuração, agendamento e atualização

As configurações são persistidas em `settings.json` dentro de `%LOCALAPPDATA%\WinProvision`. As tarefas agendadas usam o **Agendador de Tarefas do Windows**, sem manter processos residentes.

### Configuração

```text
winprovision config list [--json]
winprovision config get <chave> [--json]
winprovision config set <chave> <valor>
winprovision config reset
winprovision config export <caminho.json>
winprovision config import <caminho.json>
```

### Agendamento

```text
winprovision schedule list [--json]
winprovision schedule enable <tarefa> [--interval <horas>] [--json]
winprovision schedule disable <tarefa> [--json]
winprovision schedule status [<tarefa>] [--json]
winprovision schedule run <tarefa> [--background] [--json]
```

- **Tarefas válidas**: `CheckUpdates`, `AutoUpdatePackages`, `SelfUpdate`, `CloudBackup`, `CleanupCache`, `LocalBackup`.
- `--interval <horas>` aplica-se apenas a `schedule enable` e aceita valores entre `1` e `720`.
- `--background` aplica-se apenas a `schedule run`.

### Autoatualização

```text
winprovision self-update [--check|--apply] [--json]
```

Consulta o endpoint configurado em `WINPROVISION_RELEASE_API` ou na chave `update.releaseApiUrl`. A verificação de hash **SHA-256** do instalador é obrigatória antes da aplicação. `--check` e `--apply` são mutuamente exclusivos.

**Exemplos:**

```powershell
winprovision config set lan.enabled true
winprovision schedule enable CheckUpdates --interval 6
winprovision schedule status CheckUpdates --json
winprovision self-update --check --json
```

---

## Backup

Suporte a backup local e em até **3 Gists secretos** no GitHub. A sessão OAuth do GitHub é armazenada localmente com proteção **Windows DPAPI**. Consulte [backup-e-sincronizacao.md](../manutencao/backup-e-sincronizacao.md) para detalhes do fluxo de conta e retenção.

```text
winprovision backup local push|list|status [--json]
winprovision backup gist login|logout|list|status [--json]
winprovision backup gist push [--slot <1-3> | --name <nome>] [--json]
winprovision backup gist pull|delete --slot <1-3> [--json]
```

- `backup gist login` inicia o fluxo OAuth do GitHub no navegador.
- Em `backup gist push`, `--name` cria um novo backup e `--slot` (`1`, `2` ou `3`) atualiza um slot existente (são mutuamente exclusivos).
- `backup gist pull` e `backup gist delete` exigem `--slot <1-3>`.

**Exemplos:**

```powershell
winprovision backup local push --json
winprovision backup gist login
winprovision backup gist push --name "estacao-principal"
winprovision backup gist pull --slot 1
```

---

## Distribuição LAN

Descoberta de pares e transferência de instaladores na rede local via protocolo **LocalSend v2**, com validação obrigatória de integridade por **SHA-256**.

```text
winprovision lan peers [--json]
winprovision lan serve [--dir <pasta>] [--port 53317] [--pin <pin>]
winprovision lan send <arquivo|pasta> --to <peer|ip[:porta]> [--pin <pin>] [--json]
winprovision lan pull <arquivo|sha256> --from <peer|ip[:porta]> [--out <pasta>] [--pin <pin>] [--json]
```

- `lan peers` realiza descoberta na rede local por cerca de 3 segundos.
- `lan serve` mantém o servidor ativo até `Ctrl+C`. `--port` aceita `1` a `65535` (padrão `53317`).
- `--pin` aceita de `4` a `16` caracteres (não se aplica a `lan peers`).
- Para consultar o cache LAN antes da internet durante downloads, ative: `winprovision config set lan.enabled true` (desativado por padrão).

**Exemplos:**

```powershell
winprovision lan peers --json
winprovision lan serve --dir .\cache-instaladores --port 53317 --pin 4821
winprovision lan send .\estacao-offline.zip --to 192.168.1.25 --pin 4821
winprovision lan pull estacao-offline.zip --from 192.168.1.10 --out .\downloads
```

---

## Microsoft Office (ODT)

Implantação, download offline, geração de `configuration.xml` e remoção completa do Microsoft Office utilizando o **Office Deployment Tool (ODT)** oficial da Microsoft. Para opções avançadas e catálogo completo, consulte [microsoft-office.md](../provisionamento/microsoft-office.md).

```text
winprovision office install --product <id> [opções] [--json]
winprovision office install --config <arquivo.xml> [--json]
winprovision office download --product <id> --out <pasta> [opções] [--json]
winprovision office download --config <arquivo.xml> [--out <pasta>] [--json]
winprovision office export-xml --product <id> --out <arquivo.xml> [opções]
winprovision office uninstall [--aggressive] [--json]
winprovision office odt status|install [--json]
```

**Opções de plano** (válidas com `--product <id>`; não podem ser combinadas com `--config`):

| Opção | Descrição |
| --- | --- |
| `--arch 64\|32` | Arquitetura da instalação. |
| `--channel <canal>` | Canal de atualização (ex.: `Current`, `MonthlyEnterprise`, `PerpetualVL2024`). |
| `--lang <lista>` | Idiomas separados por vírgula (ex.: `pt-br,en-us,MatchOS`). |
| `--exclude <apps>` | Aplicativos excluídos separados por vírgula: `Word`, `Excel`, `PowerPoint`, `Outlook`, `OneNote`, `Access`, `Publisher`, `Teams`, `OneDrive`. |
| `--add-product <ids>` | Produtos adicionais separados por vírgula. |
| `--version 16.0.x.y` | Fixa a versão específica de implantação. |
| `--remove-msi` | Remove versões MSI anteriores antes de instalar. |
| `--no-updates` | Desativa atualizações automáticas do Office. |
| `--migrate-arch` | Migra a arquitetura de uma instalação existente. |
| `--display none\|full` | Nível de exibição da interface do instalador. |
| `--force-shutdown` | Encerra aplicativos abertos automaticamente. |
| `--pin-taskbar` | Fixa aplicativos na barra de tarefas. |
| `--logging standard\|off` | Modo de registro de log do ODT. |
| `--log-path <pasta>` | Pasta de destino dos logs (exige `--logging`). |
| `--shared-licensing` | Ativa licenciamento de computador compartilhado. |
| `--auto-activate` | Habilita ativação automática. |
| `--update-path <caminho>` | Origem alternativa de atualizações. |
| `--target-version 16.0.x.y` | Define a versão alvo para atualizações. |

**Origem do ODT:** `install` e `download` utilizam o ODT já instalado ou o instalam via WinGet. É possível fixar a origem e o hash com `--odt-url <https> --odt-sha256 <hash>` (ou pelas variáveis de ambiente `WINPROVISION_ODT_*`). Em `export-xml`, essas flags não são aceitas.

**Produtos suportados diretamente:** `O365ProPlusRetail`, `ProPlus2024Volume`, `ProPlus2021Volume`, `HomeBusiness2024Retail`, `VisioPro2024Volume`, `ProjectPro2024Volume`.

**Remoção:** `office uninstall --aggressive` executa a limpeza completa com o `GetHelpCmd` oficial da Microsoft.

**Exemplos:**

```powershell
winprovision office export-xml --product O365ProPlusRetail --arch 64 --lang pt-br,MatchOS --exclude Access,Publisher --out .\office.xml
winprovision office download --product ProPlus2024Volume --arch 64 --lang pt-br --out .\office-offline
winprovision office install --config .\office.xml --json
winprovision office odt status --json
```

---

## Windows Unattend (`autounattend.xml`)

Geração de planos e arquivos de resposta `autounattend.xml`. Consulte [instalacao-automatizada-windows.md](../provisionamento/instalacao-automatizada-windows.md) e [perfis-de-provisionamento.md](../provisionamento/perfis-de-provisionamento.md) para detalhes completos dos presets e do fluxo de provisionamento.

```text
winprovision unattend presets [--json]
winprovision unattend plan <origem> --out <plano.json> [sobrescritas] [--json]
winprovision unattend generate <origem> --out <pasta|arquivo.xml> [sobrescritas] [--not-autounattend] [--json]
winprovision unattend validate <arquivo.xml> [--json]
```

- **Origem** (informe exatamente uma): `--preset <default|corporate|vm>` ou `--plan <plano.json>`. A opção `--from-xml` foi removida e é recusada (código de uso).
- **Sobrescritas**: `--edition <id>`, `--computer-name <nome>`, `--language <pt-BR>`, `--bypass-win11`.
- `--not-autounattend`: gera o arquivo sem o nome automático `autounattend.xml` quando desejado.

**Exemplos:**

```powershell
winprovision unattend presets --json
winprovision unattend generate --preset default --language pt-BR --computer-name ESTACAO-01 --out .\unattend
winprovision unattend validate .\unattend\autounattend.xml --json
```

---

## Provisionamento e diagnóstico

Aplicação de perfis declarativos, verificação de saúde dos motores, comunicação com o aplicativo aberto, gerenciamento de logs e decodificação de erros.

```text
winprovision apply <arquivo.json|pasta|gist:ID|URL do Gist> [--dry-run] [--new-users] [--json]
winprovision profile validate <arquivo.json> [--json]

winprovision doctor [--json]
winprovision health [--check] [--json]
winprovision app status|updates|show [--json]
winprovision logs list [--json]
winprovision logs tail [--source <log>] [--level debug|info|warning|error] [--lines <n>] [--json]
winprovision logs clear [--source <log>]
winprovision logs export <caminho.zip> [--json]
winprovision bootstrap [all|winget|msstore|choco|winps|pwsh|tools] [--force]
winprovision error <código-hex-ou-decimal>
```

**Detalhes operacionais:**

- **`apply`**: aplica um perfil declarativo (`schemaVersion: 3`) com tema, papel de parede e ajustes do sistema, a partir de arquivo local, pasta, `gist:ID` ou URL do Gist. Aceita `--dry-run` (simulação sem alterações) e `--new-users` (desligada por padrão: os ajustes de usuário valem também para [contas criadas depois](../provisionamento/perfis-de-provisionamento.md#novos-usuários)). Programas e Office são do `collection apply`, que também aplica um `profile.json` posto na pasta.
- **`app status|updates|show`**: consulta o **WinProvision Store** aberto por meio de canal local (named pipe) restrito ao próprio usuário. Exige a opção **Permitir que outros programas consultem o app aberto** ativada em **Configurações → Configurações experimentais e opções de desenvolvedor** (ou `winprovision config set interface.backgroundApi true`, reabrindo o aplicativo).
- **`logs export <caminho.zip>`**: exporta os logs em arquivo `.zip` sem aceitar `--source`, `--level` ou `--lines`.
- **`error`**: traduz códigos de erro hexadecimais ou decimais comuns de instaladores e motores (ex.: `0x80070005`, `1603`, `3010`).

**Exemplos:**

```powershell
winprovision profile validate .\perfil.json --json
winprovision apply .\perfil.json --dry-run --json
winprovision apply gist:0123456789abcdef0123456789abcdef
winprovision doctor --json
winprovision app status --json
winprovision logs tail --source winget --level warning --lines 50
winprovision logs export .\diagnostico.zip
winprovision error 0x80070005
```

---

## Códigos de saída

Em operações que combinam múltiplos pacotes ou tarefas, prevalece o código de maior severidade na ordem: `0` < `4` < `3010` < `1` < `2` < `5` < `130`.

| Código | Significado |
| --- | --- |
| `0` | Sucesso total, ou operação idempotente (pacote já instalado/atualizado). |
| `1` | Falha operacional em pacote, tarefa ou comunicação com o aplicativo, ou sobra que `--leftovers remove` não removeu. |
| `2` | Erro de sintaxe, opção inválida, argumento ausente ou perfil malformado. |
| `4` | Aplicação parcial: não houve falhas, mas há itens pulados ou com aviso (`apply` e `collection apply`). |
| `5` | Permissão insuficiente (`ERROR_ACCESS_DENIED` / elevação necessária). |
| `130` | Operação cancelada pelo usuário (`Ctrl+C`). |
| `3010` | Sucesso, porém reinicialização do Windows necessária (`ERROR_SUCCESS_REBOOT_REQUIRED`). |
