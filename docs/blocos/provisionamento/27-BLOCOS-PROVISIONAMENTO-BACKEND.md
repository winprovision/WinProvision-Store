# Blocos — Backend de Provisionamento (`Provisioning.Profile`)

Objetivo: criar o motor backend modular, testado e compatível com NativeAOT para aplicar perfis declarativos de provisionamento (`profile.json`) via **CLI** (`winprovision apply`), **GUI** (futuro botão *Aplicar agora* e Canvas) e **`FirstLogon`** do `autounattend.xml`.

> **Nota de escopo:** neste documento entra apenas o **backend + CLI + testes**. A interface gráfica (incluindo o Canvas de pré-visualização com barra de tarefas fiel ao Windows 11) será desenhada primeiro e implementada em um doc separado.

Regras gerais:
- Seguir integralmente `CLAUDE.md` (NativeAOT, `<IsAotCompatible>true</IsAotCompatible>`, JSON source-generated, zero reflection dinâmica, isolamento modular).
- Não expor tokens/segredos em logs ou no JSON exportado.
- Commit individual por bloco no formato `[BLOCO-XX]` após `dotnet test WinProvision.Next.slnx`.

---

## [BLOCO-261] Módulo `Provisioning.Profile` — Modelo declarativo e JSON NativeAOT

**Escopo:**
- Novo projeto: `src/Extensions/Provisioning/Provisioning.Profile/` (adicionado à `WinProvision.Next.slnx`)
- `ProvisioningProfile.cs` (schema versionado, ex.: `schemaVersion: 1`):
  - `Metadata`: `Name`, `Description`, `UpdatedAtUtc`
  - `Wallpaper`:
    - `Mode`: `None`, `Single`, `Slideshow`
    - `Fit`: `Fill`, `Fit`, `Stretch`, `Tile`, `Center`, `Span`
    - `Items`: lista de referências de imagem (`RelativePath`, `FileName`, `Sha256?`, `RemoteRef?`) — **sem Base64 embutido**
    - `SlideshowIntervalMinutes` (padrão `30`)
    - `Shuffle` (`bool`)
    - `LockChanges` (`bool` — controla a política `NoChangingWallPaper`)
  - `Theme`:
    - `AppsMode`: `SystemDefault`, `Light`, `Dark`
    - `SystemMode`: `SystemDefault`, `Light`, `Dark`
    - `AccentColorHex` (opcional, `#RRGGBB`)
    - `EnableTransparency` (`bool?`)
  - `Packages`: lista de apps (`Provider`: `winget` / `choco` / `store`, `Id`, `DisplayName?`, `Scope?`)
- `ProvisioningProfileJsonContext.cs` (`JsonSerializerContext` source-generated).
- `ProvisioningProfileValidator.cs` (valida `schemaVersion`, cor hex, paths relativos seguros contra *path traversal*, IDs de pacotes não vazios, intervalo > 0).

---

## [BLOCO-262] Aplicadores Windows e fontes de perfil (Local + GitHub privado)

**Escopo:**
- Aplicadores isolados (interfaces para facilitar testes unitários sem alterar o registro real do host):
  - `WallpaperApplier.cs` — copia imagens para diretório estável local (ex.: `%ProgramData%\WinProvision\Wallpapers\` ou `%LocalAppData%\WinProvision\Wallpapers\`), aplica wallpaper único (`SystemParametersInfo` / `SPI_SETDESKWALLPAPER`) ou configura slideshow via registro/API nativa.
  - `WallpaperLockPolicy.cs` — aplica/reverte `NoChangingWallPaper` em `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop` (totalmente reversível quando `LockChanges == false`).
  - `ThemeApplier.cs` — aplica `AppsUseLightTheme`, `SystemUsesLightTheme`, `EnableTransparency` e cor de destaque em `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` (e `Accent` quando informado).
- Fontes de perfil (`IProfileSource`):
  - `LocalProfileSource.cs` — lê `profile.json` e resolve assets relativos a partir de uma pasta local ou pendrive.
  - `GitHubProfileSource.cs` — contrato limpo para carregar `profile.json` de **Gist secreto** e assets de **repositório privado** (usando o token/cliente OAuth existente sem acoplar à GUI).

---

## [BLOCO-263] Orquestrador `ProvisioningRunner` e integração com `FirstLogon`

**Escopo:**
- `ProvisioningRunner.cs`:
  - Executa em ordem segura: **validação** → **tema** → **papel de parede / slideshow** → **política de bloqueio** → **instalação de pacotes** (via provedores existentes do `WinProvision.Cli` / contratos).
  - Suporta **`dryRun`** (simula e descreve todas as ações sem tocar no registro nem instalar apps).
  - Gera relatório estruturado (`ProvisioningReport`: etapas com `Applied`, `Skipped`, `Failed`, mensagem e duração).
  - Registra log persistente em `C:\ProgramData\WinProvision\provisioning.log` (com fallback para `%LocalAppData%\WinProvision\Logs\`).
- Integração mínima com `UnattendFirstLogonBuilder`:
  - Permitir gerar o snippet de `FirstLogon` já chamando `winprovision apply <fonte>`.

---

## [BLOCO-264] CLI `winprovision apply` / `profile validate` e testes

**Escopo:**
- `src/WinProvision.Cli/Commands/ProfileCommands.cs` (registrado em `CliComposition.cs`):
  - `winprovision apply <arquivo.json | pasta | url/gist> [--dry-run] [--json]`
  - `winprovision profile validate <arquivo.json> [--json]`
- Novo projeto de testes: `tests/Provisioning.Profile.Tests/`
  - Round-trip JSON source-generated (NativeAOT).
  - Validador (rejeita *path traversal*, cor hex inválida, pacote sem ID, slideshow sem imagens).
  - `WallpaperLockPolicy` e `ThemeApplier` com fakes/abstração de registro.
  - `ProvisioningRunner` em modo `dryRun` e com falha parcial em um pacote (não aborta os demais).
- Rodar `dotnet test WinProvision.Next.slnx --no-restore --verbosity minimal` e garantir 100% de aprovação.
