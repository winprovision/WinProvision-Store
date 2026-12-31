# Conta GitHub, Backup e Sincronização

Este guia documenta os módulos `Platform.GitHubAuth`, `Platform.CloudBackup` e `Platform.CloudSync`.

## Autenticação GitHub (`Platform.GitHubAuth`)

- **Login único (`GitHubDeviceAuthService`)**: utiliza o **GitHub OAuth Device Flow** com escopo `read:user gist repo`, sem `client_secret` embutido e sem servidor HTTP local.
- A sessão é persistida cifrada em **Windows DPAPI** (`DpapiGitHubSessionStore`), vinculada exclusivamente ao usuário atual do Windows.

## Backup local e em Gist secreto (`Platform.CloudBackup`)

- Backups locais em formato `.ubundle` salvos em `Documentos\WinProvision` (ou pasta escolhida pelo usuário).
- Até **3 slots independentes** em Gists secretos do GitHub (`winprovision-backup-manifest.json` + `winprovision-backup-payload.json`).
- Na restauração, versão do esquema e **SHA-256** são conferidos antes de qualquer alteração local, com gravação automática de um ponto de rollback (`gist-restore-rollback.json`).

## Sincronização automática offline-first (`Platform.CloudSync`)

- Opcional e composta apenas na interface gráfica (`GuiComposition.cs`, não em `CliComposition.cs`).
- Baseada em um repositório privado chamado **`winprovision-data`** na conta do usuário.
- Estrutura validada estritamente (`SyncPaths`), bloqueando qualquer caminho fora do padrão ou com `..`:
  - `manifest.json`
  - `profiles/<id>.json`
  - `wallpapers/<sha256>.<ext>` (deduplicados por hash SHA-256): imagens de `appearance.wallpaper.items[]` e `appearance.lockScreen.image` dos perfis. Se algum perfil local for ilegível ou de outra `schemaVersion`, ou faltar uma imagem, nenhuma imagem remota é apagada.
  - `collections/<id>.json`
  - `office/configuration.xml`

## Referências

- [Guia de uso — Backup e sincronização](../../uso/manutencao/backup-e-sincronizacao.md)
- [Política de Privacidade](../../../PRIVACY.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
