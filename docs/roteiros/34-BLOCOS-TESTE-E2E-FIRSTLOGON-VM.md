# BLOCOS 301–303 — Teste E2E completo de `FirstLogon` em VM limpa (VMware)

> **Escopo:** validar de ponta a ponta uma instalação limpa do Windows 11 do zero usando os commits `[BLOCO-295]` a `[BLOCO-300]`, cobrindo:
> - Auto-instalação silenciosa do `WinProvision.Store-2.0.0-x64.msi` a partir da pasta `WinProvision\` no `FirstLogon`.
> - Registro automático da CLI `winprovision` no `PATH` da máquina.
> - Aplicação de um **perfil declarativo** (`winprovision-profile.json`, sem `--phase`).
> - Bootstrap real pós-OOBE de **WinGet** e **Chocolatey** (incluindo checagem/resiliência de rede).
> - `ShowSuperHidden = 0` no modo `ShowHidden` (sem ícones `desktop.ini` na área de trabalho).
> - Tratamento não fatal do `showWidgets: false` caso o `UCPD` bloqueie a chave (código `4`, sem falhar o perfil inteiro).
>
> **Segurança:** não commitar binários temporários, ISOs, logs de VM nem senhas de teste no repositório.

---

## BLOCO-301 — Regerar o MSI `2.0.0` com as últimas correções

**Objetivo:** garantir que o instalador empacote `[BLOCO-295]` a `[BLOCO-300]`.

- Executar:
  ```powershell
  pwsh -File installer/build-msi.ps1 -Version 2.0.0
  ```
- Confirmar geração de:
  - `installer/artifacts/WinProvision.Store-2.0.0-x64.msi`
  - `installer/artifacts/WinProvision.Store-2.0.0-x64.msi.sha256`
- Confirmar que `installer/artifacts/publish/win-x64/winprovision.exe` responde `winprovision 2.0.0` e que `Tools/gsudo/win-x64/WinProvision Elevator.exe` está presente.
- **Critério:** nenhum erro de build; hash SHA-256 conferindo. (Não precisa commitar `installer/artifacts/`.)

---

## BLOCO-302 — Preparar `autounattend.xml` e mídia `WinProvision\`

**Objetivo:** montar a mídia limpa de teste usando exclusivamente o código do próprio produto (`Provisioning.Unattend`), sem modificar a ISO oficial do Windows.

1. Gerar o `autounattend.xml` (e `unattend.iso` via `UnattendIsoWriter`) a partir de `UnattendPresets.Find("vm")`:
   - Conta local com senha de teste (manter apenas na pasta temporária do teste).
   - `Appearance.HiddenFiles = UnattendHiddenFiles.ShowHidden` (para validar `ShowSuperHidden = 0` e ausência de `desktop.ini`).
   - `Appearance.ShowFileExtensions = true`.
   - `UnattendFirstLogonBuilder.InsertWinProvision(plan)` (sem `profileSource`, para exercitar o fluxo zero-touch completo: auto-instalação do MSI + detecção de `winprovision-profile.json` + aplicação declarativa).
   - Confirmar que `UnattendValidator.Validate(plan)` retorna **0 erros**.
2. Montar uma segunda ISO/pasta de apoio (simulando o pendrive) contendo `WinProvision\`:
   - `WinProvision\WinProvision.Store-2.0.0-x64.msi` (gerado no `BLOCO-301`)
   - `WinProvision\winprovision-profile.json` (perfil declarativo completo):
     - `theme`: escuro, cor de destaque e `enableTransparency: false`
     - `wallpaper`: `Single` apontando para `wall.png` ao lado
     - `taskbar`: `alignment: "Left"`, `search: "Hidden"`, `showTaskView: false`, `showWidgets: false`, `showClockSeconds: true`
     - `explorer`: `showFileExtensions: true`, `showHiddenFiles: true`, `openExplorerToThisPc: true`, `powerPlan: "HighPerformance"`
     - `system`: `enableLongPaths: true`, `powerShellExecutionPolicy: "RemoteSigned"`
     - `packages`: pelo menos **1 pacote `winget`** (ex.: `7zip.7zip`) e **1 pacote `choco`** (ex.: `jq`) — exercitando o bootstrap real pós-OOBE.
   - `WinProvision\wall.png`

---

## BLOCO-303 — Instalação limpa em VM nova e verificação de ponta a ponta

**Objetivo:** provar o fluxo real do zero até o fim do `FirstLogon`, sem intervenção manual.

1. Criar uma **VM nova** no VMware Workstation (ex.: `WinProvision-E2E-Clean`, Windows 11 x64, 4 GB RAM, 4 vCPUs, disco novo de 64 GB, rede NAT, `sata0:0` = ISO oficial do Windows, `sata0:1` = `unattend.iso`, `sata0:2` = ISO `WinProvision\`, `sata0:3` = `windows.iso` do VMware Tools).
2. Ligar a VM e aguardar a instalação completa + reboot + logon automático + execução do `FirstLogon`.
3. Coletar `C:\ProgramData\WinProvision\Logs\unattend-first-logon.log` e validar via `vmrun`:
   - [ ] `msi exit code: 0` e `C:\Program Files\WinProvision Store\winprovision.exe` existe.
   - [ ] `PATH` da máquina contém `C:\Program Files\WinProvision Store\`.
   - [ ] `winprovision --version` responde **`2.0.0`** (inclusive em sessão não interativa via `vmrun`, validando `[BLOCO-296]`).
   - [ ] Área de trabalho **sem** ícones `desktop.ini` (`Hidden = 1` e `ShowSuperHidden = 0`).
   - [ ] Tema, papel de parede, Explorador, plano de energia, `LongPathsEnabled = 1`, `RemoteSigned` e ajustes permitidos da barra de tarefas (`TaskbarAl = 0`, `ShowTaskViewButton = 0`, `ShowSecondsInSystemClock = 1`) aplicados.
   - [ ] Widgets (`showWidgets: false`): ou aplicado pela política oficial, ou reportado como **Warning** não fatal (código `4`) mencionando proteção do Windows/`autounattend.xml` (`[BLOCO-297]`).
   - [ ] **Bootstrap real pós-OOBE:** `winget` (`7zip.7zip`) e `choco` (`jq`) instalados com sucesso (ou retry/mensagem clara se houver oscilação de rede).
   - [ ] (Bônus opcional) Repetir `winprovision apply` com a rede desconectada e confirmar que ajustes locais aplicam normalmente enquanto pacotes retornam erro claro `NetworkUnavailable` sem travar.
4. Desligar a VM limpa ao final (`vmrun stop ... soft`).
5. **Relatório final:** listar exatamente o que passou, o que falhou, o código de saída do `FirstLogon` e qualquer ajuste necessário no código (se houver defeito, corrigir em um commit `[BLOCO-30X]` separado com `dotnet test WinProvision.Next.slnx` verde; senão, nenhum commit de artefato temporário).
