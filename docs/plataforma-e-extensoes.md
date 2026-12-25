# Plataforma e Extensões

O **WinProvision Store** organiza seus serviços transversais em módulos independentes sob `src/Platform/`, isolados entre si por contratos em `WinProvision.Contracts`, e oferece extensões dedicadas sob `src/Extensions/`. Essa separação mantém o motor de pacotes enxuto e garante que recursos opcionais só consumam recursos quando ativados.

Consulte também: [Referência da CLI](uso/cli/referencia-cli.md), [Interface Gráfica](interface-grafica.md), [Provisionamento e `autounattend.xml`](provisionamento-e-unattend.md) e [Política de Privacidade](../PRIVACY.md).

---

## Serviços de Plataforma (`src/Platform/`)

### Configurações e segredos (`Platform.Settings`)

- **`settings.json`** (`%LOCALAPPDATA%\WinProvision\settings.json`, limite de 1 MB): persistido com escrita atômica (*write-then-move*) e validação em todas as entradas via `SettingCatalog`.
- **`secure.dat`** (`DpapiSecureSettingsStore`, limite de 256 KB): armazena segredos do usuário em um dicionário JSON cifrado pela API nativa **Windows DPAPI** (escopo `CurrentUser`). Nomes e valores de segredos nunca aparecem em logs ou mensagens de erro.
- **Exportação, importação e redefinição segura**: o pacote de exportação reúne `settings.json` e os arquivos companheiros (`managers.json`, `install-options.json`, `ignored-updates.json`, `schedule.json` e `git-repositories.json`). Segredos, históricos e caches ficam sempre fora da exportação, e a importação não reativa automaticamente argumentos customizados nem comandos de pré/pós-instalação.

### Logs e pacote de diagnóstico (`Platform.Logs`)

- Leitura, filtro por origem/nível e acompanhamento (*tail*) de logs rotacionados (`LogFileLayout`, `LogLineParser`, `LogReaderService`).
- Redação automática de tokens, senhas e chaves por meio do `LogSanitizer`.
- Exportação de pacote `.zip` sanitizado (`DiagnosticsBundleExporter`) contendo `info.txt`, `doctor.json`, arquivos de `logs/*` sanitizados linha a linha e `tools/manifest.txt` (caminho relativo e tamanho dos arquivos em `Tools/`, sem conteúdo binário).

### Notificações (`Platform.Notifications`)

- Notificações nativas leves do Windows com controle por categoria (atualizações, erros, sucessos e progresso) e janela anti-repetição (12 horas para atualizações e 1 minuto para demais categorias).
- Política determinística (`NotificationPolicy`):
  1. Supressão automática em `Session 0`, contexto `SYSTEM` ou sem sessão interativa.
  2. Respeito às preferências do usuário (incluindo modo *somente erros*).
  3. Detecção de tela cheia, modo de apresentação e estado ocupado via `SHQueryUserNotificationState`, silenciando alertas durante apresentações ou jogos.

### Agendador zero-daemon (`Platform.Scheduler`)

- Integração direta com o **Agendador de Tarefas do Windows** sob a pasta `\WinProvision\*`, eliminando qualquer serviço residente em memória.
- Tarefas gerenciadas (`MaintenanceTaskNames`):
  - `CheckUpdates` (intervalo padrão: 24 h)
  - `AutoUpdatePackages` (24 h)
  - `SelfUpdate` (168 h)
  - `CloudBackup` (24 h)
  - `CleanupCache` (168 h)
  - `LocalBackup` (24 h)
- **`BackgroundEfficiencyGuard`**: executado antes de toda tarefa agendada. Aplica modo **EcoQoS** e prioridade `BelowNormal`, adia tarefas pesadas (`SelfUpdate` e `CloudBackup`) quando o computador está na bateria e respeita estados de economia de energia e rede limitada.

### Atualização automática (`Platform.AutoUpdate`)

- **`PackageAutoUpdater`**: verifica e aplica atualizações de pacotes respeitando a lista de atualizações ignoradas e o estado de bloqueio do Windows Installer (MSI).
- **`AppSelfUpdater`**: consulta o feed de GitHub Releases utilizando `ETag` (reduzindo tráfego), exige verificação obrigatória de **SHA-256** do MSI antes da execução e consulta o `IdleSelfUpdateGate` antes e depois do download. A troca de versão só é iniciada quando o sistema está ocioso (`UpdateActivityState.Idle`), agendando `msiexec /i ... /passive /norestart` via `WinProvision Elevator` após o encerramento do aplicativo.

### Conta GitHub, Backup e Sincronização (`Platform.GitHubAuth`, `Platform.CloudBackup`, `Platform.CloudSync`)

- **Login único (`GitHubDeviceAuthService`)**: utiliza o **GitHub OAuth Device Flow** com escopo `read:user gist repo`, sem `client_secret` embutido e sem servidor HTTP local. A sessão é persistida cifrada em DPAPI (`DpapiGitHubSessionStore`).
- **Backup local e em Gist secreto (`Platform.CloudBackup`)**:
  - Backups locais em formato `.ubundle` salvos em `Documentos\WinProvision`.
  - Até **3 slots independentes** em Gists secretos do GitHub (`winprovision-backup-manifest.json` + `winprovision-backup-payload.json`).
  - Na restauração, versão do esquema e SHA-256 são conferidos antes de qualquer alteração local, com gravação automática de um ponto de rollback (`gist-restore-rollback.json`).
- **Sincronização automática offline-first (`Platform.CloudSync`)**:
  - Opcional e baseada em um repositório privado chamado **`winprovision-data`** na conta do usuário.
  - Estrutura validada estritamente (`SyncPaths`), bloqueando qualquer caminho fora do padrão ou com `..`:
    - `manifest.json`
    - `profiles/<id>.json`
    - `wallpapers/<sha256>.<ext>` (deduplicados por hash SHA-256)
    - `collections/<id>.json`
    - `office/configuration.xml`

### Outros serviços de plataforma

| Módulo | Responsabilidade |
| :--- | :--- |
| **`Platform.ManagerHealth`** | Avalia e persiste a saúde operacional dos gerenciadores de pacotes (`managers.json`). |
| **`Platform.Leftovers`** | Varredura e remoção opcional de resíduos deixados por programas desinstalados, com regras declarativas e confirmação explícita. |
| **`Platform.Icons`** | Catálogo, normalização, índice local e cache limitado (`BoundedIconCache`) de ícones de pacotes para exibição instantânea na GUI. |
| **`Platform.Localization`** | Carregamento de traduções e formatação regional (`LanguageEngine`, `Localizer`). |
| **`Platform.InstallOptions`** | Persistência e expansão de variáveis de ambiente para opções de instalação por pacote (`install-options.json`). |

---

## Distribuição LAN (`Platform.LanDistribution`)

O módulo de distribuição em rede local implementa o **protocolo LocalSend v2** (HTTP e HTTPS em LAN). O recurso vem **desativado por padrão** e é restrito à rede local.

### Descoberta e rotas

- **Descoberta**: anúncio UDP multicast em **`224.0.0.167:53317`** com fallback HTTP em `/api/localsend/v2/register`.
- **Rotas suportadas** (prefixo `/api/localsend/v2`):
  - `/info` — metadados e capacidades do peer.
  - `/register` — registro direto de presença.
  - `/prepare-upload` — negociação de sessão e lista de arquivos.
  - `/upload` — transferência de conteúdo.
  - `/cancel` — cancelamento de sessão ativa.
  - `/download` — download sob demanda em modo Seed.
  - `/seeds` — extensão do **WinProvision Store** que expõe o catálogo de seeds disponíveis na rede local.

### Segurança e cache LAN

- **Proteção por PIN (`LanPinGuard`)**: quando um PIN é configurado, requisições sem PIN retornam `401`; após **3 tentativas inválidas** do mesmo endereço IP, o servidor passa a responder **`429`** até ser reiniciado.
- **Proteção contra *path traversal***: `LanProtocol.IsSafeFileName` recusa separadores de caminho, `..`, caracteres inválidos do Windows, espaços/pontos nas extremidades e nomes reservados (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`).
- **Integridade obrigatória**: todo arquivo transferido tem seu **SHA-256** verificado antes de ser aceito.
- **Cache LAN opcional (`ILanPeerCache`)**: quando habilitado, o motor pode consultar seeds na rede local antes de baixar instaladores da internet.

Comandos disponíveis na CLI: `winprovision lan peers`, `winprovision lan serve`, `winprovision lan send` e `winprovision lan pull`.

---

## Extensões (`src/Extensions/`)

### Repositórios Git (`Extensions.GitRepositories`)

Gerenciamento de repositórios locais em um workspace unificado:

- Consulta de status, `fetch`, `pull --ff-only` e `push`.
- *Stage* seletivo de arquivos e criação de commits.
- Clonagem por URL HTTPS, SSH ou integração direta com repositórios GitHub da conta conectada.
- **Limpeza segura de branches e worktrees (`GitBranchCleanup`)**: exibe obrigatoriamente uma prévia dos candidatos elegíveis (branches mescladas sem worktree ativo e worktrees removíveis/mesclados sem alterações locais) e revalida cada item antes da exclusão.

### Agent Skills (`Extensions.AgentSkills`)

Gerenciamento centralizado de *skills* reutilizáveis para agentes de codificação:

- Cópia central armazenada em **`~/.agents/skills/<skill>`**, vinculada aos diretórios de cada agente por meio de **junções** de diretório.
- Grupo **Compartilhada** para skills presentes em múltiplos agentes e ação **Adotar** para importar skills existentes para o repositório central.
- **Presets JSON**: exportação e importação de conjuntos de skills e agentes alvo.
- **Fontes locais**: adição de pastas locais e arquivos `.zip` (com validação contra *path traversal* antes da extração).
- **Escopo por projeto**: suporte a gerenciamento de skills aplicadas diretamente à pasta de um projeto.

### Windows Update e Drivers (`Extensions.WindowsUpdate`, `Extensions.Drivers`)

Ambos os módulos integram-se diretamente ao **Windows Update Agent (WUA)** nativo do Windows para varredura, listagem, download e instalação de atualizações do sistema operacional e drivers recomendados, sem depender de agentes de terceiros.
