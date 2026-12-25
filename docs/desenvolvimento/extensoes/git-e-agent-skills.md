# Repositórios Git e Agent Skills

Este guia documenta os módulos `Extensions.GitRepositories` e `Extensions.AgentSkills` (compostos apenas na interface gráfica).

## Repositórios Git (`Extensions.GitRepositories`)

Gerenciamento de repositórios locais em um workspace unificado (`git-repositories.json`), composto por `GitWorkspaceService`, `GitHubRepoProvider`, `GitRunner` e `GitRepositoryService`:

- Consulta de status, `fetch`, `pull --ff-only` e `push`.
- *Stage* seletivo de arquivos e criação de commits.
- Clonagem por URL HTTPS, SSH ou integração direta com repositórios GitHub da conta conectada.
- **Limpeza segura de branches e worktrees (`GitBranchCleanup`)**: exibe obrigatoriamente uma prévia dos candidatos elegíveis (branches mescladas sem worktree ativo e worktrees removíveis/mesclados sem alterações locais) e revalida cada item antes da exclusão.

## Agent Skills (`Extensions.AgentSkills`)

Gerenciamento centralizado de *skills* reutilizáveis para agentes de codificação (`AgentSkillsService`), apoiado na biblioteca base em `src/Vendor/Devolutions.AgentSkills` e serviços de plugins (`ClaudePluginService`, `CodexPluginService`, `CursorPluginService`, `CopilotPluginService`):

- Cópia central armazenada em **`~/.agents/skills/<skill>`**, vinculada aos diretórios de cada agente por meio de **junções** de diretório.
- Grupo **Compartilhada** para skills presentes em múltiplos agentes e ação **Adotar** para importar skills existentes para o repositório central.
- **Presets JSON**: exportação e importação de conjuntos de skills e agentes alvo.
- **Fontes locais**: adição de pastas locais e arquivos `.zip` (com validação contra *path traversal* antes da extração).
- **Escopo por projeto**: suporte a gerenciamento de skills aplicadas diretamente à pasta de um projeto.

## Referências

- [Guia de uso — Repositórios Git](../../uso/extensoes/repositorios-git.md)
- [Guia de uso — Agent Skills](../../uso/extensoes/agent-skills.md)
- [Arquitetura](../arquitetura.md)
