# Plataforma e Extensões

O **WinProvision Store** organiza seus serviços transversais em módulos independentes sob `src/Platform/`, isolados entre si por contratos em `WinProvision.Contracts`, e oferece extensões dedicadas sob `src/Extensions/`. Essa separação mantém o motor de pacotes enxuto e garante que recursos opcionais só consumam recursos quando ativados.

Consulte também: [Referência da CLI](uso/cli/referencia-cli.md), [Interface Gráfica](interface-grafica.md), [Provisionamento](uso/provisionamento/perfis-de-provisionamento.md) e [Política de Privacidade](../PRIVACY.md).

---

## Serviços de Plataforma (`src/Platform/`)

A documentação técnica dos serviços de plataforma foi dividida em guias próprios:

- [Configurações, logs, notificações, opções e localização](desenvolvimento/plataforma/configuracoes-logs-e-notificacoes.md)
- [Agendador e autoatualização](desenvolvimento/plataforma/agendador-e-autoatualizacao.md)
- [Conta GitHub, backup e sincronização](desenvolvimento/plataforma/nuvem-e-github.md)
- [Ícones, saúde dos gerenciadores, sobras e ativos de interface](desenvolvimento/plataforma/icones-e-interface.md)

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
