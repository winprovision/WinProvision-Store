# Office: Detecção detalhada e remoção completa (padrão + GetHelpCmd)

Objetivo: trazer para o `WinProvision.Next` a detecção detalhada de produtos Office Click-to-Run instalados e a remoção completa em duas camadas (padrão + fallback agressivo com `GetHelpCmd`), reescritos de forma mais leve, modular, segura e compatível com NativeAOT.

**Referência do projeto anterior:**
- `C:\Users\Gabriel\Downloads\WinProvision-Store\src\WinProvision.Core\Services\Office\OfficeInstalledProductsDetector.cs`
- `C:\Users\Gabriel\Downloads\WinProvision-Store\src\WinProvision.Core\Services\Office\OfficeUninstallService.cs`

## Regras gerais
- Seguir integralmente `CLAUDE.md`.
- Não copiar código legado literalmente: simplificar, desacoplar e reutilizar serviços já existentes do `WinProvision.Next` (`IElevationService`, `IDownloadService`, `IProcessRunner`, `AuthenticodeVerifier`).
- Manter compatibilidade com NativeAOT (zero reflexão dinâmica).
- Toda execução elevada passa pelo `IElevationService`.
- Downloads de `GetHelpCmd` devem validar HTTPS em `download.microsoft.com` (após redirecionamentos) e assinatura Authenticode `Microsoft Corporation`.
- Um commit por bloco no formato `[BLOCO-XX] Descrição curta`.

---

## [BLOCO-248] Detecção detalhada de Office Click-to-Run instalado

**Escopo**
1. Em `src/Extensions/Provisioning/Provisioning.Office/`, evoluir `OfficeInventory.cs` (ou criar um helper pequeno e focado) para ler, somente leitura, `HKLM\SOFTWARE\Microsoft\Office\ClickToRun\Configuration`:
   - `ProductReleaseIds` (separados por vírgula)
   - `VersionToReport` (fallback `ClientVersionToReport`)
   - `Platform` (`x64`/`x86`)
   - `ClientCulture` (fallback `ScenarioCulture`)
   - `<ProductId>.ExcludedApps`
2. Não ler nem alterar chaves de licenciamento/ativação.
3. Adicionar testes unitários usando uma fonte de leitura abstraída (sem depender do registro real da máquina).

**Critério de aceite**
- Retorna lista estruturada de produtos instalados (incluindo versão, arquitetura, idioma e apps excluídos).
- `dotnet test WinProvision.Next.slnx` passa sem erros.

---

## [BLOCO-249] Remoção completa do Office (padrão + fallback `GetHelpCmd`) + CLI/GUI

**Escopo**
1. Criar em `src/Extensions/Provisioning/Provisioning.Office/` um `OfficeUninstaller.cs` enxuto e desacoplado:
   - **Camada padrão**: detecta `UninstallString` de instalações Click-to-Run (`OfficeClickToRun.exe`) e executa a remoção elevada.
   - **Camada agressiva (fallback)**: se a padrão falhar ou sobrar instalação detectada, baixa o `GetHelpCmd` oficial da Microsoft (cache local com renovação em ~60 dias, pois expira em 90 dias), valida HTTPS em `download.microsoft.com` e assinatura Microsoft antes de executar.
2. Expor o comando na CLI (`winprovision office uninstall [--aggressive] [--json]`) com atualização em `CliParser.cs`, `CliHelp.cs` e `OfficeCommands.cs`.
3. Expor na página **Office** da GUI (`Features/Office/`):
   - Exibição dos produtos instalados detectados no BLOCO-248.
   - Ação de **Remover Office** (com confirmação explícita e opção de limpeza completa/agressiva).
4. Adicionar testes unitários cobrindo:
   - nenhum Office instalado (`NotInstalled`);
   - remoção bem-sucedida pela camada padrão;
   - acionamento do fallback agressivo quando a padrão falha;
   - recusa se o download/assinatura do `GetHelpCmd` falhar.

**Critério de aceite**
- Remoção funciona em duas camadas com elevação e validação de segurança.
- CLI e GUI exibem os produtos instalados e permitem acionar a remoção.
- `dotnet test WinProvision.Next.slnx` passa sem erros.
