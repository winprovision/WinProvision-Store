# Perfis de exemplo

## `workstation-profile.json`

Perfil de provisionamento de estação de trabalho (esquema v1) utilizado pelo harness `scripts/dev/Test-ProvisioningPhases.ps1`.
Este arquivo é **JSON puro** (sem comentários): a descrição de cada campo está abaixo.

| Campo | Significado |
| :--- | :--- |
| `schemaVersion` | Versão do esquema. Deve ser `1`. |
| `tweaks[]` | Ajustes de registro do tipo `DWORD`. |
| `tweaks[].id` | Identificador livre, usado em logs e relatórios. |
| `tweaks[].scope` | `Machine` grava em `HKLM` e executa no `SetupComplete` (`SYSTEM`). `User` grava em `HKCU` e executa no `FirstLogon`. |
| `tweaks[].subKey` / `valueName` / `value` | Chave, nome e valor `DWORD`. Caminhos inseguros são recusados pelo motor. |
| `appxCleanup.scope` | `Provisioned` remove pacotes provisionados (executa no `SetupComplete`). `CurrentUser` remove pacotes do usuário (executa no `FirstLogon`). |
| `appxCleanup.packages[]` | Nomes de família de pacote. A allowlist de proteção de pacotes do sistema é sempre respeitada. |
| `packages[]` | Lista de pacotes a instalar durante o provisionamento. |
| `packages[].provider` | Provedor do pacote (`winget`, `choco`, `msstore`, etc.). |
| `packages[].id` | Identificador exato do pacote no provedor informado (ex.: `Git.Git`, `7zip`, `9N0DX20HK701`). |
| `packages[].scope` | Escopo opcional de instalação (`Machine`, `User` ou `Default`). |
| `office` | Opcional (omitido neste exemplo). Quando presente, exige `productId`, `odtUrl` (HTTPS) e `odtSha256`. |

### O que este perfil faz

- **`machine-telemetry` (`Machine`):** define `AllowTelemetry = 1` em `HKLM`. Executa no `SetupComplete`.
- **`user-tips` (`User`):** desativa dicas de conteúdo em `HKCU`. Executado no `FirstLogon`.
- **`appxCleanup` (`Provisioned`):** remove o pacote `Microsoft.BingWeather_8wekyb3d8bbwe`. **Este passo é destrutivo:** o aplicativo é removido da imagem. Remova o bloco se não desejar essa alteração.
- **`packages[]`:** instala `Git.Git` via `winget` (escopo `Machine`), `7zip` via `choco` (escopo `Default`) e `9N0DX20HK701` via `msstore`.

### Ciclo de fases (`SetupComplete` → `FirstLogon`)

1. **`winprovision apply samples/workstation-profile.json --phase setup-complete`** (`SYSTEM`, no `SetupComplete`): aplica os itens de máquina e grava o manifesto residual em `C:\ProgramData\WinProvision\Pending\first-logon.json`, registrando uma entrada `RunOnce` em `HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce`.
2. **`winprovision apply C:\ProgramData\WinProvision\Pending\first-logon.json --phase first-logon`** (usuário, no primeiro logon): aplica os itens de usuário e remove o manifesto pendente quando todas as etapas forem concluídas sem falhas.

Para simular o ciclo completo em uma VM descartável (como Administrador), execute:

```powershell
pwsh -File scripts/dev/Test-ProvisioningPhases.ps1 -Live
```

Para detalhes do **perfil declarativo v2** (tema, papel de parede, pacotes, Office e geração de `autounattend.xml`), consulte [docs/uso/provisionamento/perfis-de-provisionamento.md](../docs/uso/provisionamento/perfis-de-provisionamento.md).
