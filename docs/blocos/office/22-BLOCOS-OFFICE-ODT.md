# Office no nível do ODT / Office Customization Tool

Objetivo: evoluir o módulo `Provisioning.Office`, a CLI e a página **Office** na GUI para provisionar o ODT automaticamente (WinGet / origem oficial verificada) e suportar as opções reais do *Office Deployment Tool (ODT)* / *Office Customization Tool*.

## Regras gerais
- Seguir integralmente `CLAUDE.md`.
- Manter compatibilidade com NativeAOT (zero reflexão dinâmica).
- Preservar segurança: toda execução elevada passa pelo `IElevationService`; qualquer download direto exige HTTPS e SHA-256.
- Um commit por bloco no formato `[BLOCO-XX] Descrição curta`.

---

## [BLOCO-242] Provisionamento automático do ODT (`OdtLocator` / `OdtProvisioner`)

**Escopo**
1. Criar em `src/Extensions/Provisioning/Provisioning.Office/` um módulo focado em localizar e provisionar o `setup.exe` do ODT:
   - Detectar ODT já instalado no sistema (WinGet `Microsoft.OfficeDeploymentTool` ou caminho local verificado em `Tools/`).
   - Permitir provisionar via WinGet (`Microsoft.OfficeDeploymentTool`) usando o provedor WinGet existente, sem acoplar o domínio diretamente a detalhes internos de CLI/GUI.
   - Manter suporte explícito a `--odt-url <https> --odt-sha256 <hash>` (ou variáveis de ambiente `WINPROVISION_ODT_URL` e `WINPROVISION_ODT_SHA256`) como modo pinado/offline.
2. Ajustar `OfficeInstaller` para usar o `setup.exe` resolvido pelo provisioner quando `--odt-url`/`--odt-sha256` não forem informados.
3. Cobrir resolução, fallback e validação de erro com testes unitários.

**Critério de aceite**
- Não é mais obrigatório passar `--odt-url` e `--odt-sha256` quando o ODT pode ser localizado/instalado via WinGet.
- Modo explícito com URL HTTPS + SHA-256 continua funcionando e validando integridade.
- `dotnet test WinProvision.Next.slnx` passa sem erros.

---

## [BLOCO-243] Expandir o modelo e o gerador de `configuration.xml` (estilo OCT)

**Escopo**
1. Evoluir `OfficeDeploymentPlan` (e criar tipos auxiliares pequenos se necessário) em `Provisioning.Office` mantendo retrocompatibilidade com os construtores/usos atuais:
   - **Múltiplos produtos**: lista adicional de produtos (ex.: Visio/Project junto do Office).
   - **Implantação**: `Version` opcional, `MigrateArch` (32 → 64), `SourcePath` (offline/LAN).
   - **Atualizações**: `Updates/@TargetVersion`, `Updates/@UpdatePath`, `Updates/@Deadline`.
   - **Comportamento**: `DisplayLevel` (`None` / `Full`), `ForceAppShutdown`, `PinIconsToTaskbar`, `Logging` (nível e caminho opcional).
   - **Licenciamento**: `SharedComputerLicensing`, `AutoActivate`, `PidKey` opcional (com validação de formato e sem logar a chave).
   - **Remoção**: manter `RemoveMSI` com opção de `IgnoreProduct`.
2. Atualizar `OfficeConfigurationBuilder.Build(...)` validando todos os tokens/atributos para impedir injeção de XML.
3. Adicionar suporte a execução com arquivo XML pronto (`--config <arquivo.xml>`), validando existência e formato XML antes de invocar o `setup.exe`.
4. Criar testes unitários cobrindo geração do XML, múltiplos produtos, validação de atributos e recusa de valores inválidos.

**Critério de aceite**
- `OfficeConfigurationBuilder` gera XML válido compatível com ODT para todos os novos campos.
- `PidKey` nunca aparece em logs.
- `dotnet test WinProvision.Next.slnx` passa sem erros.

---

## [BLOCO-244] Comandos CLI `office odt` e `--config`

**Escopo**
1. Atualizar `src/WinProvision.Cli/Parsing/CliParser.cs`, `src/WinProvision.Cli/Runtime/CliHelp.cs` e `src/WinProvision.Cli/Commands/OfficeCommands.cs` (ou `CliRunner.cs` se o BLOCO-240 ainda não tiver sido executado):
   - `winprovision office odt status [--json]` — mostra se o ODT está disponível e de onde veio.
   - `winprovision office odt install [--json]` — provisiona o ODT via WinGet (`Microsoft.OfficeDeploymentTool`).
   - Suporte a `--config <arquivo.xml>` em `office install` e `office download` (mutuamente exclusivo com `--product` ou com precedência claramente validada).
   - Expor as novas opções principais (`--version`, `--migrate-arch`, `--display`, `--force-shutdown`, `--logging`, `--shared-licensing`, `--auto-activate`, `--update-path`, `--target-version`).
2. Adicionar testes de parsing e ajuda contextual.

**Critério de aceite**
- `winprovision office odt status` e `winprovision office install --config <arquivo.xml>` funcionam conforme esperado.
- `dotnet test WinProvision.Next.slnx` passa sem erros.

---

## [BLOCO-245] Página **Office** na GUI com cara de Office Deployment Tool

**Escopo**
1. Organizar `src/WinProvision.Gui/Features/Office/` (`OfficePageView.axaml`, `OfficeOptionsView.axaml`, `OfficeViewModel.cs`) em seções claras, inspiradas no *Office Customization Tool*:
   - **ODT**: indicador de status (instalado / ausente) + botão para provisionar via WinGet.
   - **Produto & Arquitetura**: produto principal + produtos adicionais (Visio/Project), arquitetura (64/32), canal, versão opcional e migração de arquitetura.
   - **Idiomas & Aplicativos**: seleção de idiomas e toggles de apps incluídos/excluídos.
   - **Atualizações & Remoção**: habilitar/desabilitar, canal/caminho/versão alvo, `RemoveMSI`.
   - **Licenciamento & Exibição**: `Display Level`, `ForceAppShutdown`, `SharedComputerLicensing`, `AutoActivate`, `PidKey` (campo mascarado).
   - **Preview do XML em tempo real**: painel somente-leitura com o `configuration.xml` gerado, além dos botões *Exportar XML*, *Baixar offline* e *Instalar*.
2. Respeitar os estilos/tokens Fluent existentes do app.

**Critério de aceite**
- A página permite montar a configuração e visualizar o XML em tempo real antes de baixar ou instalar.
- `dotnet test WinProvision.Next.slnx` passa sem erros.
