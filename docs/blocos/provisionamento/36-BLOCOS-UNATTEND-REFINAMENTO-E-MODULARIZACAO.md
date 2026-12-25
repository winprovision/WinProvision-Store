# 36 — Blocos de Refinamento, Correções e Modularização do `Provisioning.Unattend`

> **Sequência**: `BLOCO-326` a `BLOCO-332` (após `[BLOCO-325]`).
> **Escopo**: Correção de bugs reais no `pe.cmd` e `windowsPE`, segurança de credenciais/chaves, melhoria da reimportação/validação, evolução do CLI `unattend` e decomposição modular do `UnattendXmlBuilder.cs` (917 linhas).
> **Regras**: Siga integralmente [CLAUDE.md](../../../CLAUDE.md) — isolamento modular absoluto, zero reflexão dinâmica (NativeAOT), `dotnet test WinProvision.Next.slnx` verde e **um commit Git por bloco** com o ID `[BLOCO-XX]`.

---

## `BLOCO-326` — Correção de `DriverPaths` e seleção de imagem no `pe.cmd`

### Problema atual
Em `src/Extensions/Provisioning/Provisioning.Unattend/UnattendWinPeScriptBuilder.cs`:
1. Linhas **122–131**: o bloco `dism.exe /Add-Driver /Image:W:\ ...` está **dentro** do loop `for %%d in (C..Z)` e **antes** do `diskpart` criar `W:\` (tenta rodar até 22 vezes em um volume inexistente e aninha `if exist (...)` dentro do `for`).
2. Linhas **149–158**: o **mesmo** bloco `/Add-Driver /Image:W:\` é emitido uma segunda vez, ainda antes do `diskpart`.
3. Apenas o terceiro bloco (linhas **297–306**, após `Apply-Image`) é válido.
4. Linha **252**: `set "IMG_PARAM=/Name:"Windows %OS_VERSION% {edition.Name}""` falha se o nome no `install.wim` não bater exatamente (ISOs localizadas, `Home` vs `Core`, etc.) ou em edições com aspas aninhadas no `cmd`.

### Entregas
- Remover as duas emissões prematuras de `dism.exe /Add-Driver /Image:W:\` (linhas 122–131 e 149–158), mantendo apenas:
  - carregamento em tempo de WinPE (`drvload.exe`) antes do `diskpart` (linhas 172–181);
  - injeção na imagem offline (`dism.exe /Add-Driver /Image:W:\`) **uma única vez**, após `Apply-Image` (linhas 297–306).
- Extrair helper privado `AppendExtraDrivers(Action<string> line, IReadOnlyList<string> driverPaths, bool offlineImage)` para eliminar duplicação.
- Tornar a seleção de imagem no `pe.cmd` resiliente: tentar `/Name:` com o nome esperado; se não existir no `install.wim` (via `dism /Get-WimInfo`), fazer fallback seguro para escolha interativa de `/Index:` em vez de abortar com erro.
- **Testes**: adicionar testes em `tests/Provisioning.Unattend.Tests/WinPeTests.cs` garantindo que `/Add-Driver /Image:W:\` aparece **exatamente 1 vez** por `DriverPath` e sempre **após** `/Apply-Image`.

---

## `BLOCO-327` — `LabConfig` completo e preservação de `windowsPE` no modo script PE

### Problema atual
Em `src/Extensions/Provisioning/Provisioning.Unattend/UnattendWinPeBuilder.cs` (linhas **31–48**):
- Quando `PeMode` é `GeneratedScript` ou `CustomScript`, `Build(...)` retorna cedo com apenas os comandos de `pe.cmd`.
- Como consequência, no preset **`VM / Testing`** (`PeMode = GeneratedScript` + `BypassWindows11Requirements = true`), as chaves `LabConfig` **não são gravadas** (ver `tests/Provisioning.Unattend.Tests/Golden/vm.xml`).
- `Microsoft-Windows-International-Core-WinPE` e `Microsoft-Windows-PnpCustomizationsWinPE` também deixam de ser emitidos nesse modo.

### Entregas
- Definir `LabConfig` completo em `UnattendWinPeBuilder.ConsolidatedLabConfigCommand`:
  - `BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck`, `BypassStorageCheck`.
- No caminho `GeneratedScript` / `CustomScript`, **preservar** antes da execução do `pe.cmd`:
  - `LabConfig` quando `BypassWindows11Requirements == true` (primeiro comando em `RunSynchronous`, mantendo ordem válida e dentro do limite de `Path` de 259 caracteres — se passar de 259 caracteres, dividir em 2 comandos curtos).
- Garantir que `UnattendValidator` continue barrando conflito apenas quando o usuário passar `ExtraComponents` para `windowsPE` junto com script PE.
- Atualizar `tests/Provisioning.Unattend.Tests/Golden/vm.xml` e `WinPeTests.cs`.

---

## `BLOCO-328` — Limpeza garantida de credenciais (`Wifi.xml`) e não duplicação de `ProductKey`

### Problema atual
1. Em `src/Extensions/Provisioning/Provisioning.Unattend/UnattendXmlBuilder.cs` (linhas **362–367**), a remoção de `C:\Windows\Setup\Scripts\Wifi.xml` (senha Wi-Fi em texto puro) e das cópias em `C:\Windows\Panther\` só é adicionada quando `Accounts.Mode == LocalAccounts && Accounts.AutoLogon != None`.
   - Em `InteractiveMicrosoft` / `InteractiveLocal` com Wi-Fi configurado (`Configure` ou `ProfileXml`), `Wifi.xml` permanece no disco.
2. Em `src/Extensions/Provisioning/Provisioning.Unattend/UnattendPlanStore.cs` (linhas **38–46**), `WithoutSecrets` zera senhas e `Wifi.ProfileXml`, mas mantém `General.ProductKey` duplicada em `<Extensions><Plan>`.

### Entregas
- Separar a limpeza em `AddAccountSteps()` / `AddWifiSteps()`:
  - Se houver `LocalAccounts` com `AutoLogon`, manter o reset de `AutoLogonCount` e a remoção de `unattend.xml` / `unattend-original.xml` no `FirstLogon`.
  - Se houver `Wifi.xml` embutido (`Configure` ou `ProfileXml`), **sempre** agendar a remoção de `C:\Windows\Setup\Scripts\Wifi.xml` no `FirstLogon` (ou ao final do `Specialize.ps1` após `netsh wlan connect`), independentemente do modo de conta.
- Em `UnattendPlanStore.WithoutSecrets`, zerar `General.ProductKey = ""`.
- Em `UnattendXmlImporter.RestoreSecrets`, restaurar `General.ProductKey` a partir de `windowsPE`/`specialize` quando não for chave genérica de edição nem `00000-...` (aproveitando a lógica já existente em `ApplyStandard`).
- **Testes**: adicionar casos em `XmlBuilderTests.cs` e `ImportAndIsoTests.cs` para `Wifi.xml` com `InteractiveLocal` e round-trip de `ProductKey` sem vazá-la em `<Extensions><Plan>`.

---

## `BLOCO-329` — Reimportação fiel e validação estrutural ampliada

### Objetivo
Deixar `UnattendXmlImporter` e `UnattendXmlValidator` mais completos para XMLs externos ou editados manualmente.

### Entregas
- **`UnattendXmlImporter.cs`**:
  - Detectar bypass Win 11 por qualquer uma das chaves (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck`, `BypassStorageCheck`).
  - Ler `UseConfigurationSet` de `Microsoft-Windows-Setup`.
  - Se `oobeSystem` não tiver `UILanguage`/`InputLocale`, tentar fallback a partir de `Microsoft-Windows-International-Core-WinPE`.
- **`UnattendXmlValidator.cs`**:
  - Emitir aviso para `LocalAccount` com nomes duplicados (case-insensitive) em XMLs externos.
  - Emitir aviso quando houver `LocalAccounts` sem nenhuma conta no grupo `Administrators`.
  - Emitir aviso se `Path` de `RunSynchronousCommand` ultrapassar `259` caracteres no `windowsPE` (já existe erro; manter).
- **Helper de validação de mídia**: adicionar `UnattendMediaBundleBuilder.ValidateDirectory(string directory)` (opcional, leve e puro) para conferir integridade do `bundle-manifest.json` (hashes SHA-256) e existência do `pe.cmd` quando referenciado.
- **Testes**: ampliar `ImportAndIsoTests.cs`, `ValidatorTests.cs` e `BundleTests.cs`.

---

## `BLOCO-330` — CLI `unattend` mais flexível (`--plan`, `--from-xml` e sobrescritas rápidas)

### Problema atual
Em `src/WinProvision.Cli/Commands/UnattendCommands.cs`, `generate` e `bundle` aceitam apenas `--preset`.

### Entregas
- Permitir nos comandos `unattend generate` e `unattend bundle`:
  - `--plan <arquivo.json>`: carrega um `UnattendPlan` via `UnattendPlanStore.FromJson` (sem reflexão, usando `UnattendJsonContext`).
  - `--from-xml <arquivo.xml>`: importa um `autounattend.xml` via `UnattendXmlImporter.ImportFile`.
  - Sobrescritas leves (opcionais, aplicadas após carregar preset/plan/xml): `--edition`, `--computer-name`, `--language`, `--bypass-win11`.
- Manter compatibilidade 100% com o uso atual (`--preset <id>`).
- Atualizar parser/ajuda CLI correspondente em `src/WinProvision.Cli/Parsing/`.
- **Testes**: ampliar `tests/WinProvision.Cli.Tests/UnattendCommandTests.cs`.

---

## `BLOCO-331` — Decomposição modular de `UnattendXmlBuilder.cs`

### Problema atual
`src/Extensions/Provisioning/Provisioning.Unattend/UnattendXmlBuilder.cs` concentra **917 linhas** com múltiplas responsabilidades (estrutura XML, Wi-Fi, contas, remoção de bloatware, tweaks de sistema, aparência, teclado, guest tools, scripts do usuário e extrator).

### Entregas
Quebrar `UnattendXmlBuilder.cs` em módulos especialistas **internos**, estáticos e sem estado compartilhado oculto, mantendo a API pública de `UnattendXmlBuilder` **inalterada**:
- `UnattendXmlBuilder.cs` (orquestrador fino: ~180–220 linhas — estrutura de passes, `Serialize`, `ParseXml`, `Build`, `BuildBytes`).
- `UnattendWifiBuilder.cs` (geração de `WLANProfile` e comandos `WlanSvc` + `netsh`).
- `UnattendBloatwareBuilder.cs` (remoção de `Package`, `Capability`, `OptionalFeature` e casos `Custom`).
- `UnattendSystemTweaksBuilder.cs` (tweaks de sistema, teclado, Lock keys, StickyKeys).
- `UnattendAppearanceBuilder.cs` (Explorer, Taskbar, StartPins, Theme, VisualEffects, DesktopIcons, StartFolders).
- `UnattendGuestToolsBuilder.cs` (VirtualBox, VMware, VirtIO, Parallels).

Regras:
- Todos os helpers ficam `internal static` dentro do namespace `WinProvision.Providers.Provisioning.Unattend`.
- Preservar o aviso de copyright MIT no topo dos arquivos que portam código de `unattend-generator`.
- **Nenhum** comportamento gerado pode mudar: os arquivos em `tests/Provisioning.Unattend.Tests/Golden/` devem passar **sem alteração** neste bloco.

---

## `BLOCO-332` — Limpeza final, documentação e validação de regressão

### Entregas
- Revisar `ClassicContextMenu` em `UnattendPlan.cs`: manter apenas enquanto necessário para compatibilidade de planos antigos e garantir que nenhum preset ou builder emita registro morto para ele.
- Documentar claramente no XML doc de `UnattendIsoWriter` seu escopo intencional (ISO raiz plana leve até 5 MB para `autounattend.xml` + `pe.cmd`; pacotes maiores usam `UnattendMediaBundleBuilder`).
- Garantir que `dotnet test WinProvision.Next.slnx` passa com **0 falhas e 0 avisos de fronteira** (`WinProvision.Architecture.Tests`, `Provisioning.Unattend.Tests`, `WinProvision.Cli.Tests`, `WinProvision.Gui.Tests`).
- Validar `git status` e `git diff` limpos (sem binários/temporários).
