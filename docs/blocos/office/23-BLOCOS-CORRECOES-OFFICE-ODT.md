# Correções no Office / ODT

Objetivo: corrigir os dois problemas reais identificados na revisão pós-BLOCO-245 e no teste em runtime:
1. Falha do `winget install Microsoft.OfficeDeploymentTool` (`APPINSTALLER_CLI_ERROR_NO_APPLICABLE_INSTALLER` / `-1978335216`), trazendo o fallback oficial da Microsoft já usado no projeto anterior (`WinProvision-Store`).
2. Comportamento invertido de `PinIconsToTaskbar` no `configuration.xml` (segundo a documentação oficial da Microsoft, omitir a propriedade equivale a `TRUE`).

## Regras gerais
- Seguir integralmente `CLAUDE.md`.
- Manter compatibilidade com NativeAOT (zero reflexão dinâmica).
- Preservar segurança: nunca executar um binário baixado sem validar HTTPS em `download.microsoft.com`, limite de tamanho e assinatura Authenticode `Microsoft Corporation`.
- Um commit por bloco no formato `[BLOCO-XX] Descrição curta`.

---

## [BLOCO-246] Fallback oficial da Microsoft no `OdtProvisioner`

**Contexto**
O `winget install Microsoft.OfficeDeploymentTool` pode falhar com `-1978335216` (`APPINSTALLER_CLI_ERROR_NO_APPLICABLE_INSTALLER`). No projeto anterior (`OfficeDeploymentToolService.cs`), o app fazia fallback automático para o instalador oficial da Microsoft.

**Escopo**
1. Em `src/Extensions/Provisioning/Provisioning.Office/OdtProvisioner.cs`:
   - Adicionar `%LOCALAPPDATA%\WinProvision\OfficeDeploymentTool\setup.exe` em `DefaultCandidates(...)` (nova origem `OdtOrigin.OfficialDownload`).
   - Quando `Locate()` não encontrar e o `install` via WinGet falhar (ou não retornar `setup.exe` válido), acionar fallback opcional de download oficial da Microsoft.
   - No fallback oficial:
     - Baixar apenas por HTTPS com verificação de host final `download.microsoft.com` (após redirecionamentos).
     - Limitar tamanho máximo (ex.: 64 MB).
     - Verificar assinatura Authenticode (`Microsoft Corporation`) **antes** de extrair o executável.
     - Extrair com `/quiet /extract:<pasta>` para `%LOCALAPPDATA%\WinProvision\OfficeDeploymentTool` e confirmar assinatura do `setup.exe` extraído.
2. Manter o modo explícito `--odt-url` + `--odt-sha256` funcionando normalmente.
3. Adicionar testes unitários cobrindo:
   - fallback oficial acionado quando WinGet retorna falha;
   - recusa se o download/assinatura falhar;
   - detecção do `setup.exe` em `%LOCALAPPDATA%\WinProvision\OfficeDeploymentTool`.

**Critério de aceite**
- Se `winget install Microsoft.OfficeDeploymentTool` falhar com `-1978335216`, o `OdtProvisioner` obtém e valida o ODT oficial da Microsoft sem erro.
- `dotnet test WinProvision.Next.slnx` passa sem erros (com o `WinProvision.Gui` fechado).

---

## [BLOCO-247] Corrigir `PinIconsToTaskbar` no `OfficeConfigurationBuilder`

**Contexto**
Segundo a documentação oficial da Microsoft (*Configuration options for the Office Deployment Tool*), quando `PinIconsToTaskbar` é omitido do `configuration.xml`, o padrão é **`TRUE`**. Em `OfficeConfigurationBuilder.cs`, omitir a tag quando `plan.PinIconsToTaskbar` é `false` faz o Office continuar fixando ícones na barra de tarefas mesmo quando desmarcado.

**Escopo**
1. Em `src/Extensions/Provisioning/Provisioning.Office/OfficeConfigurationBuilder.cs`:
   - Emitir `Property("PinIconsToTaskbar", plan.PinIconsToTaskbar ? "TRUE" : "FALSE")` para respeitar explicitamente a escolha do usuário.
2. Atualizar/adicionar teste unitário em `tests/WinProvision.Providers.Tests/OfficeConfigurationBuilderTests.cs` verificando:
   - `PinIconsToTaskbar = false` gera `<Property Name="PinIconsToTaskbar" Value="FALSE" />`;
   - `PinIconsToTaskbar = true` gera `<Property Name="PinIconsToTaskbar" Value="TRUE" />`.

**Critério de aceite**
- XML gerado reflete explicitamente `TRUE` ou `FALSE` para `PinIconsToTaskbar`.
- `dotnet test WinProvision.Next.slnx` passa sem erros.
