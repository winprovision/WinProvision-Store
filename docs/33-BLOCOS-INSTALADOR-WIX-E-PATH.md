# BLOCOS 287–290 — Instalador WiX Toolset (elegante) + CLI no `PATH`

> **Escopo:** criar um instalador MSI profissional e elegante usando **WiX Toolset v4/v5**, empacotando o `WinProvision.Gui` e a CLI `winprovision`, adicionando a CLI ao **`PATH`** do sistema de forma limpa e reversível na desinstalação.
> **Fora de escopo nesta passada:** unificação visual de `autounattend` + `Provisionamento` (aguardando mockups do Gemini).

## Arquitetura acordada

- **Pasta do instalador:** `installer/WinProvision.Installer/` (isolada do código da solução principal).
- **Saída:** `WinProvision.Store-<versão>-x64.msi` (x64, instalação per-machine em `ProgramFiles64Folder\WinProvision Store`, ou per-user opcional futuramente).
- **CLI no `PATH`:** via elemento nativo `<Environment Id="AddCliToPath" Name="PATH" Value="[INSTALLFOLDER]" Permanent="no" Part="last" Action="set" System="yes" />` (garante adição limpa na instalação e remoção automática na desinstalação, sem scripts PowerShell frágeis).
- **Upgrade limpo:** `<MajorUpgrade DowngradeErrorMessage="..." />` com `UpgradeCode` fixo e estável.
- **Visual elegante:** licença/identidade visual própria do WinProvision (banner superior, imagem lateral, ícone oficial `.ico`, textos em pt-BR e opção de atalho na Área de Trabalho e Menu Iniciar).

---

## BLOCO-287 — Estrutura do projeto WiX e metadados do pacote

**Objetivo:** criar a base do instalador WiX v4/v5 no repositório, sem alterar o comportamento do app.

- Criar `installer/WinProvision.Installer/WinProvision.Installer.wixproj` (SDK `WixToolset.Sdk`).
- Criar `Package.wxs` com:
  - `Manufacturer="WinProvision"`, `Name="WinProvision Store"`, `UpgradeCode` GUID fixo, `Version` parametrizável.
  - `MajorUpgrade` configurado para atualizar versões antigas automaticamente.
  - Estrutura de pastas: `ProgramFiles64Folder\WinProvision Store` (`INSTALLFOLDER`).
  - Atalho no Menu Iniciar e componente opcional de atalho na Área de Trabalho.
- Criar `Directory.wxs` / harvesting de arquivos publicados (usando `<Files Include="..." />` nativo do WiX v5 ou Heat no v4).
- **Validação:** `wix build` / `dotnet build` do `.wixproj` (ou checagem de XML/schema se o SDK do WiX não estiver instalado no ambiente).
- **Commit:** `[BLOCO-287] Estrutura base do instalador WiX Toolset`.

---

## BLOCO-288 — Empacotamento da CLI `winprovision` e registro no `PATH`

**Objetivo:** incluir a CLI no pacote e garantir que `winprovision` funcione direto no terminal e no `FirstLogon` do `autounattend.xml`.

- Garantir que o script/pipeline de publish gere **GUI + CLI** na mesma pasta de staging (`publish/win-x64/`) sem sobrescrever arquivos conflitantes.
- Adicionar `<Component Id="CliPathComponent">` em `Package.wxs` usando `<Environment>` para incluir `[INSTALLFOLDER]` (ou `[INSTALLFOLDER]cli`) no `PATH`:
  - `Action="set"`, `Part="last"`, `Permanent="no"` (removido automaticamente ao desinstalar).
  - Não duplicar a entrada no `PATH` em upgrades.
- Documentar comando de verificação pós-instalação: `where winprovision` e `winprovision --version`.
- **Commit:** `[BLOCO-288] Empacota CLI winprovision e adiciona ao PATH via WiX`.

---

## BLOCO-289 — Visual elegante do instalador (pt-BR)

**Objetivo:** dar acabamento profissional ao MSI.

- Configurar UI do WiX (`WixToolset.UI.wixext`) com `WixUI_InstallDir` ou `WixUI_Minimal` customizado:
  - Localização em Português do Brasil (`Culture="pt-BR"` + arquivo `pt-BR.wxl` com textos limpos e amigáveis).
  - Banner superior (`WixUIBannerBmp`, 493×58) e imagem de boas-vindas (`WixUIDialogBmp`, 493×312) com a identidade visual escura/azul do WinProvision.
  - Ícone oficial no Painel de Controle / Programas e Recursos (`ARPPRODUCTICON`).
  - `License.rtf` enxuto com a licença MIT do projeto.
- Checkbox opcional na tela final: **Abrir o WinProvision Store** ao concluir a instalação.
- **Commit:** `[BLOCO-289] Visual elegante em pt-BR e ícones do instalador WiX`.

---

## BLOCO-290 — Script de build reproduzível e checklist de teste (WSB / VM)

**Objetivo:** gerar o MSI com um único comando e preparar o roteiro de teste real.

- Criar `installer/build-msi.ps1`:
  1. Limpa staging `installer/artifacts/`.
  2. Publica `WinProvision.Gui` e `WinProvision.Cli` (`win-x64`, Release).
  3. Compila o `.wixproj` gerando `WinProvision.Store-<versão>-x64.msi`.
  4. Exibe caminho e hash SHA-256 do `.msi`.
- Criar arquivo `installer/WinProvision.wsb` opcional para testar rapidamente no **Windows Sandbox** (montando a pasta do `.msi` em modo somente leitura).
- **Checklist de teste (WSB/VM):**
  - [ ] Instala sem erros em Windows limpo.
  - [ ] `winprovision --help` funciona em um **novo** terminal sem digitar caminho completo.
  - [ ] Atalho no Menu Iniciar abre o `WinProvision.Gui`.
  - [ ] Desinstalar remove arquivos e limpa a entrada do `PATH`.
- **Commit:** `[BLOCO-290] Script build-msi.ps1 e WinProvision.wsb para teste`.
