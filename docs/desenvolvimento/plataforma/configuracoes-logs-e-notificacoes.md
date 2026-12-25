# Configurações, logs, notificações, opções e localização

Este guia reúne os detalhes técnicos dos serviços de base em `src/Platform/`.

## Configurações e segredos (`Platform.Settings`)

- **`settings.json`** (`%LOCALAPPDATA%\WinProvision\settings.json`, limite de 1 MB): persistido com escrita atômica (*write-then-move*) e validação em todas as entradas via `SettingCatalog`.
- **`secure.dat`** (`DpapiSecureSettingsStore`, limite de 256 KB): armazena segredos do usuário em um dicionário JSON cifrado pela API nativa **Windows DPAPI** (escopo `CurrentUser`). Nomes e valores de segredos nunca aparecem em logs ou mensagens de erro.
- **Exportação, importação e redefinição segura**: o pacote de exportação reúne `settings.json` e os arquivos companheiros (`managers.json`, `install-options.json`, `ignored-updates.json`, `schedule.json` e `git-repositories.json`). Segredos, históricos e caches ficam sempre fora da exportação, e a importação não reativa automaticamente argumentos customizados nem comandos de pré/pós-instalação.

## Logs e pacote de diagnóstico (`Platform.Logs`)

- Leitura, filtro por origem/nível e acompanhamento (*tail*) de logs rotacionados (`LogFileLayout`, `LogLineParser`, `LogReaderService`).
- Redação automática de tokens, senhas e chaves por meio do `LogSanitizer`.
- Exportação de pacote `.zip` sanitizado (`DiagnosticsBundleExporter`) contendo `info.txt`, `doctor.json`, arquivos de `logs/*` sanitizados linha a linha e `tools/manifest.txt` (caminho relativo e tamanho dos arquivos em `Tools/`, sem conteúdo binário).

## Notificações (`Platform.Notifications`)

- Notificações nativas leves do Windows com controle por categoria (atualizações, erros, sucessos e progresso) e janela anti-repetição (12 horas para atualizações e 1 minuto para demais categorias).
- Política determinística (`NotificationPolicy`):
  1. Supressão automática em `Session 0`, contexto `SYSTEM` ou sem sessão interativa.
  2. Respeito às preferências do usuário (incluindo modo *somente erros*).
  3. Detecção de tela cheia, modo de apresentação e estado ocupado via `SHQueryUserNotificationState`, silenciando alertas durante apresentações ou jogos.

## Opções de instalação (`Platform.InstallOptions`)

Persistência e expansão de variáveis de ambiente para opções granulares de instalação por pacote e por motor (`install-options.json`).

## Localização (`Platform.Localization`)

Carregamento recursivo dos arquivos JSON de tradução em `src/Languages/<idioma>/` (`en/` e `pt-BR/`, copiados com suas subpastas para `Languages/` ao lado dos executáveis) e formatação regional (`LanguageEngine`, `Localizer`).

Cada idioma segue a mesma árvore de arquivos:
- `_language.json`: metadado na raiz da pasta do idioma com `{ "name": "<nome de exibição>" }`, lido por `LanguageEngine.GetDisplayName` (não entra nas chaves de tradução; se ausente ou inválido, o rótulo recai para o código da pasta).
- `Common.json`: chaves usadas em mais de uma área ou em camadas fora da GUI (`Platform`, `Providers`, `Foundation`).
- `Shared.json` e `Shell.json`: chaves exclusivas de `WinProvision.Gui/Shared` e `WinProvision.Gui/Shell` (ou raiz da GUI).
- `Features/*.json`, `Features/Extensions/*.json` e `Features/Settings/*.json`: chaves exclusivas de cada tela ou página de configurações (sem o sufixo `Page`).
- `Modules/AgentSkills.json` e `Modules/Provisioning.json`: chaves exclusivas de `src/Extensions/Extensions.AgentSkills` e `src/Extensions/Provisioning`.
- `Unmapped.json`: chaves preservadas sem uso literal exato encontrado no código.

Ao acrescentar uma chave nova, coloque-a no mesmo caminho relativo em todos os idiomas: no arquivo da área que a utiliza ou em `Common.json` quando compartilhada entre áreas.

Para acrescentar um novo idioma sem alterar código: copie a pasta `src/Languages/en/` com o código do novo locale (ex.: `es/`), traduza apenas os valores preservando as chaves e marcadores (`{0}`, `{1}`...) e ajuste o campo `"name"` em `_language.json`.

## Referências

- [Agendador e autoatualização](agendador-e-autoatualizacao.md)
- [Nuvem e GitHub](nuvem-e-github.md)
- [Ícones e interface](icones-e-interface.md)
- [Guia de uso — Histórico, logs e diagnóstico](../../uso/manutencao/historico-logs-e-diagnostico.md)
