# Compilação, Testes e Distribuição

Este guia documenta os pré-requisitos, comandos de compilação e teste, auditorias de integridade, publicação **NativeAOT**, geração do instalador **MSI** com **WiX Toolset 5.0.2** e os fluxos automatizados de CI e release do **WinProvision Store** (`2.0.0`).

---

## Pré-requisitos

- **Sistema operacional**: Windows 10 (1809 / build `10.0.17763.0`) ou Windows 11 (`x64`).
- **.NET SDK 10**: fixado em `global.json` na versão `10.0.401` (`rollForward: latestPatch`, sem pré-lançamentos).
- **Target Framework**: `net10.0-windows10.0.26100.0`, linguagem **C# 14.0**, compilação determinística (`Deterministic=true`).
- **Ferramentas C++ do Visual Studio**: workload *Desktop development with C++* (necessário para a linkagem nativa do compilador **NativeAOT**).
- **Windows SDK**: opcional para builds locais; exigido ao assinar o MSI com `signtool.exe`.
- **WiX Toolset 5.0.2**: restaurado automaticamente via NuGet (`WixToolset.Sdk`, `WixToolset.UI.wixext` e `WixToolset.Util.wixext`), sem instalação global separada.

> Para compilar NativeAOT a partir do PowerShell, certifique-se de que o diretório do `vswhere.exe` esteja no `PATH` (`${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer`).

---

## Restauração, build e testes

Execute a partir da raiz do repositório:

```powershell
# Restaurar dependências da solução
dotnet restore WinProvision.Next.slnx

# Executar todos os testes unitários e de integração
dotnet test WinProvision.Next.slnx
```

Em pipelines e validações de entrega, utilize a configuração `Release` com proteção contra testes travados:

```powershell
dotnet test WinProvision.Next.slnx --configuration Release --no-restore --verbosity minimal --blame-hang-timeout 2m --blame-hang-dump-type none
```

---

## Auditoria do repositório e medição de footprint

### Auditoria de integridade (`Check-Repository.ps1`)

Valida de forma determinística a integridade do repositório (compatível com Windows PowerShell 5.1 e PowerShell 7+):

```powershell
pwsh -File scripts/ci/Check-Repository.ps1
```

Verificações executadas:
1. Presença dos arquivos obrigatórios da raiz e de `.github/`.
2. Correspondência SHA-256 de todos os binários listados em `Tools/*/tool.json` com `src/Foundation/WinProvision.Core/Tools/ToolPins.cs`.
3. Ausência de pastas `bin/`, `obj/` e `.vs/` na árvore do Git.
4. Varredura contra padrões comuns de segredos em arquivos de texto.
5. *Hardening* de workflows em `.github/workflows/*.yml` (actions fixadas por SHA-1 completo de 40 caracteres e proibição de `pull_request_target`).
6. Integridade de links relativos nos documentos Markdown da raiz, .github/, docs/** e nos READMEs de installer/, samples/ e Tools/.

### Footprint NativeAOT (`Measure-Footprint.ps1`)

Avalia tempo de inicialização, tempo de CPU, pico de RAM (`PeakWorkingSet64`) e ausência de arquivos órfãos criados por comandos somente leitura (`winprovision --help` e `winprovision doctor --json`):

```powershell
pwsh -File scripts/ci/Measure-Footprint.ps1 -Exe artifacts/publish/win-x64/winprovision.exe -Runs 5 -MaxStartupMs 1000 -JsonOut artifacts/footprint.json
```

Limites padrão do script (com opção de sobrescrita por parâmetro):

| Métrica | Limite padrão | Limite usado no CI |
| --- | --- | --- |
| Startup médio | `<= 500 ms` | `<= 1000 ms` |
| Pico de RAM (`--help`) | `<= 25 MB` | `<= 25 MB` |
| Pico de RAM (`doctor --json`) | `<= 35 MB` | `<= 35 MB` |
| Arquivos órfãos em disco | `0` | `0` |

O script retorna `0` quando aprovado, `1` se algum limite for excedido e `2` se o executável não for encontrado.

---

## Publicação NativeAOT

Tanto a CLI quanto a interface gráfica são publicadas com `PublishAot=true`, `IlcTreatWarningsAsErrors=true` e `InvariantGlobalization=true`.

### CLI isolada (`winprovision.exe`)

```powershell
dotnet publish src/Apps/WinProvision.Cli/WinProvision.Cli.csproj -c Release -r win-x64
```

O alvo `WinProvisionCopyPublishAssets` exige `-r win-x64` explícito e copia para o diretório de publicação apenas os manifestos/licenças (`tool.json`, `LICENSE*`, `NOTICE*`), os binários `win-x64` de `Tools/` e os ícones de `Assets/Icons/`.

### Suíte completa: GUI + CLI (`WinProvision.Gui.exe` + `winprovision.exe`)

```powershell
dotnet publish src/Apps/WinProvision.Gui/WinProvision.Gui.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained -o artifacts/publish/win-x64
```

Ao publicar a GUI, o alvo `WinProvisionPublishCliBesideGui` co-publica automaticamente `winprovision.exe` no mesmo diretório, garantindo que `WinProvision.Gui.exe`, `winprovision.exe`, `Tools/`, `Assets/Icons/` e `Languages/` fiquem lado a lado na saída final.

A CLI, por sua vez, publica `winpe-agent.exe` e `winpe-ui.exe` na mesma pasta (alvo `WinProvisionPublishPeAgentBesideCli`); os dois são copiados para a mídia WinPE e também precisam estar na saída.

---

## Instalador MSI (WiX Toolset 5.0.2)

O projeto do instalador fica em `installer/WinProvision.Installer/` (fora da solução principal por depender da publicação NativeAOT prévia). Para detalhes adicionais de verificação, consulte [installer/README.md](../../installer/README.md).

### Gerar o instalador

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

Para assinar o MSI com certificado de assinatura de código instalado no repositório do usuário (SHA-256 + timestamp DigiCert):

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0 -CertificateThumbprint <THUMBPRINT>
```

Saídas geradas em `installer/artifacts/`:
- `WinProvision.Store-<versão>-x64.msi`
- `WinProvision.Store-<versão>-x64.msi.sha256`
- `WinProvision.wsb`, `WinProvision.SmokeTest.wsb` e `WinProvision.CliTest.wsb` (configurados com o caminho absoluto local)

### Comportamento do MSI

- **Instalação por máquina** (`Scope="perMachine"`, cultura `pt-BR`, `UpgradeCode` fixo `{8E1B7C52-3A4F-4D9E-9B61-2F7A5C0D4E13}`) em `%ProgramFiles%\WinProvision Store`, contendo GUI, CLI, `Tools/`, `Assets/Icons/` e `Languages/`.
- **CLI no `PATH` do sistema**: registrada via `<Environment>` com `Permanent="no"` e controlada pela propriedade `ADDTOPATH` (`Secure="yes"`, padrão `1`) — atualizações preservam a preferência salva, não duplicam a entrada e a desinstalação a remove automaticamente.
- **Preservação em upgrades e fechamento limpo**: `MajorUpgrade` usa `MigrateFeatures="yes"` e `AllowSameVersionUpgrades="yes"` (cobrindo upgrades entre pré-releases com o mesmo `X.Y.Z`), preserva `INSTALLFOLDER` e `ADDTOPATH` via registro `HKLM\Software\WinProvision\Installer` e encerra `WinProvision.Gui.exe` (inclusive na bandeja) com `util:CloseApplication` (`CloseMessage` + `EndSessionMessage`) sem forçar reinício.
- **Metadados ARP**: preenche `ARPURLINFOABOUT`, `ARPHELPLINK`, `ARPURLUPDATEINFO` e `ARPCOMMENTS` para auditoria do WinGet e Configurações do Windows.
- **Atalho no Menu Iniciar**: criado sempre na feature principal (`WinProvision Store`).
- **Atalho opcional na Área de Trabalho**: oferecido em feature separada (`DesktopShortcutFeature`, `Level="2"`), desligada por padrão para não recriar atalhos em atualizações silenciosas.
- **Protocolo `winprovision://`**: registrado em `HKLM\Software\Classes\winprovision` apontando para `WinProvision.Gui.exe "%1"`.
- **Opção de abrir ao concluir**: checkbox na tela final de instalação interativa nova.
- **Limpeza de tarefas agendadas na desinstalação**: remove as tarefas `\WinProvision\CheckUpdates`, `\WinProvision\AutoUpdatePackages`, `\WinProvision\SelfUpdate`, `\WinProvision\CloudBackup`, `\WinProvision\CleanupCache` e `\WinProvision\LocalBackup` (apenas em desinstalação real, nunca em upgrade).

### Instalador WiX Burn com interface Avalonia

Além do MSI, o repositório oferece um bundle WiX Burn em `installer/WinProvision.Bundle/` com interface gráfica própria em Avalonia 12 (`installer/WinProvision.Setup.Ui/`, fora da solução principal):

```powershell
pwsh -File installer/build-bundle.ps1 -Version 2.0.0
```

Com `-CertificateThumbprint`, o script assina o MSI, a interface e o `Setup.exe`. No bundle, o motor Burn é assinado em separado e depois o arquivo inteiro, como o WiX exige; rodar `signtool` só no `.exe` final não basta.

O bundle não se registra no Windows (o MSI é um pacote `Permanent`), então há uma única entrada em "Aplicativos instalados", a do MSI, e a autoatualização pelo MSI não deixa resíduo. O reparo é pedido explicitamente ao Burn. A desinstalação pelo `Setup.exe` chama o Windows Installer (`msiexec /x`), porque o Burn não remove pacotes `Permanent`.

O script gera o MSI (ou reaproveita o existente com `-SkipMsiBuild`), publica a interface Avalonia (`win-x64`, self-contained) e produz `WinProvision.Store-<versão>-x64-Setup.exe` e o `.sha256` em `installer/artifacts/`. A interface usa o ícone do aplicativo, tema Fluent com Mica no Windows 11 (com fallback de renderização por software), exige Windows 10 1809+ x64, não exibe logs técnicos na tela, não abre o aplicativo automaticamente ao concluir e oferece **Adicionar ao PATH do sistema** e **Criar ícone na Área de Trabalho** marcados por padrão na instalação interativa. Em modo silencioso (`/quiet` / `/passive`), respeita `InstallFolder=...`, `AddToPath=0|1` e `DesktopShortcut=0|1`, detecta upgrades/downgrades vindos de Burn ou MSI avulso e preserva as preferências existentes.

### Testes em Windows Sandbox

Os scripts `build-msi.ps1` e `build-bundle.ps1` geram quatro arquivos `.wsb` em `installer/artifacts/`:

- **`WinProvision.wsb`**: abre o Windows Sandbox com a pasta do MSI mapeada para validação manual (instalação limpa, `winprovision --help` em novo terminal, atalho do Menu Iniciar e desinstalação limpa).
- **`WinProvision.SmokeTest.wsb`**: instala, valida e desinstala o MSI automaticamente, gravando `result.json`, `summary.txt` e logs em `installer/artifacts/wsb-results/`.
- **`WinProvision.SetupTest.wsb`**: gerado por `build-bundle.ps1`; testa o `Setup.exe` (instalação silenciosa e `/passive`, reparo, desinstalação pelo `Setup.exe` e pelo Windows e entrada única em "Aplicativos instalados"), salvando `installer/artifacts/wsb-results/setup/setup-result.txt` e os logs do Burn.
- **`WinProvision.CliTest.wsb`**: instala o MSI, exercita comandos da CLI, aplica perfis, valida efeitos no Windows e testa os provedores de pacotes (requer acesso à internet), salvando os relatórios em `installer/artifacts/wsb-results/cli/`.

---

## Fluxos de release e publicação no WinGet

### Gerar bundle de release

```powershell
pwsh -File scripts/release/New-ReleaseBundle.ps1 -Version 2.0.0
```

Aceita versões SemVer estáveis (`2.0.0`) ou pré-lançamentos (`2.0.0-beta.1`), gerando em `artifacts/release/`:
- `WinProvision.Store-<versão>-x64.msi` (para pré-lançamentos, o `ProductVersion` interno do WiX usa apenas `X.Y.Z`)
- `WinProvision.Store-<versão>-x64.msi.sha256`
- `WinProvision.Store-<versão>-x64-Setup.exe` e `.sha256`
- `release.json` (UTF-8 sem BOM, com `schemaVersion`, `version`, `msiVersion`, `tag`, `commit`, `generatedUtc`, `upgradeCode`, `productCode` e lista de arquivos com tamanho e SHA-256).

### Gerar e validar manifestos WinGet

```powershell
pwsh -File scripts/release/New-WingetManifest.ps1 -Version 2.0.0 -InstallerPath artifacts/release/WinProvision.Store-2.0.0-x64.msi
```

Cria em `artifacts/winget/WinProvision.Store/<versão>/` os três manifestos YAML no schema `1.12.0` (`version`, `installer` e `locale.pt-BR`) e executa `winget validate` (use `-SkipValidate` para omitir a validação local). Com `-Submit` (exclusivo do repositório oficial `winprovision/WinProvision-Store` em `refs/heads/main`), baixa novamente o instalador público para reconfirmar o SHA-256 e submete o Pull Request via `wingetcreate.exe` v1.12.13.0 (também verificado por SHA-256 fixo).

---

## Workflows do GitHub Actions

Todos os workflows em `.github/workflows/` fixam suas actions por SHA-1 completo de 40 caracteres e aplicam permissões mínimas (`contents: read` por padrão).

| Workflow | Gatilhos | Resumo |
| --- | --- | --- |
| [`ci.yml`](../../.github/workflows/ci.yml) | `push`/`pull_request` em `main`, manual | Executa `Check-Repository.ps1`, restaura e testa a solução em `Release` (`--blame-hang-timeout 2m`), publica GUI + CLI em NativeAOT (`win-x64`), gera o MSI e o `Setup.exe` (`build-bundle.ps1`) usando `<Version>` de `Directory.Build.props`, executa smoke test da CLI (`--version`, `--help` e código `2` para comando inválido), roda `Measure-Footprint.ps1` (`-MaxStartupMs 1000`) e publica `footprint.json`. |
| [`codeql.yml`](../../.github/workflows/codeql.yml) | `push`/`pull_request` em `main`, agendado semanalmente (`23 4 * * 1`), manual | Executa análise de segurança **CodeQL** para `csharp` (`windows-2025`, compilando GUI + CLI) e `actions` (`ubuntu-latest`). |
| [`release.yml`](../../.github/workflows/release.yml) | Manual (`version` e modo `Somente validar` ou `Publicar release`) | Valida SemVer, exige `main` e recusa tag `v<version>` já existente em `Publicar release`, executa `Check-Repository.ps1` e testes em `Release`, gera o bundle (`New-ReleaseBundle.ps1`, com assinatura Authenticode opcional via segredos `CODESIGN_PFX_BASE64` e `CODESIGN_PFX_PASSWORD`), extrai notas de lançamento do `CHANGELOG.md`, confere hashes SHA-256 do MSI, do `Setup.exe`, dos `.sha256` e de `release.json`, gera manifesto WinGet para versões estáveis e, no modo `Publicar release` em `winprovision/WinProvision-Store` (`main`) após aprovação do environment `release`, revalida a integridade e publica o GitHub Release com `--notes-file`. |
| [`winget-publication.yml`](../../.github/workflows/winget-publication.yml) | Manual (`version` estável `X.Y.Z` e `submit`) | Valida versão `X.Y.Z` (e a presença do segredo `WINGET_CREATE_GITHUB_TOKEN` quando `submit=true`), baixa o MSI e o `.sha256` da release pública, valida o hash, gera e valida os manifestos WinGet com `New-WingetManifest.ps1` e, quando `submit=true`, abre o Pull Request no repositório oficial do WinGet. |
| [`check-windows-releases.yml`](../../.github/workflows/check-windows-releases.yml) | Agendado semanalmente (`0 9 * * 1`), manual (`release_version` e `download_center_id`) | Executa `scripts/ci/Check-WindowsReleases.ps1` para testar todos os catálogos de `data/windows-releases.json`, detectar novas versões gerais do Windows 11 no Microsoft Learn (ignorando versões restritas a dispositivos novos como a `26H1`) e abrir um PR (quando recebe o ID do Download Center) ou atualizar uma única issue de acompanhamento. Nunca faz merge nem publica automaticamente. |

### Configuração necessária no GitHub para `check-windows-releases.yml`

De acordo com a documentação oficial do GitHub Actions:

1. **Permissão para criar Pull Requests:** o workflow precisa de `contents: write`, `pull-requests: write` e `issues: write`, e o repositório deve ter habilitada a opção **Settings → Actions → General → Workflow permissions → "Allow GitHub Actions to create and approve pull requests"**.
2. **Disparo do CI em PRs abertos com `GITHUB_TOKEN`:** pull requests abertos ou atualizados pelo `GITHUB_TOKEN` disparam `on: pull_request` (`ci.yml`) em estado **pendente de aprovação** (*approval-required*), exigindo que um mantenedor clique em *"Approve workflows to run"* no PR (a menos que um PAT ou GitHub App seja usado).
3. **Agendamento e inatividade:** gatilhos `on: schedule` só executam na **branch padrão (`main`)** e são **desativados automaticamente após 60 dias de inatividade** em repositórios públicos (precisando ser reativados na aba Actions ou por novo commit).
