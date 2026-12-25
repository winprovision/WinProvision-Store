# BLOCOS 279–282 — Configurações de Provisionamento (Parte 1): Ambiente, Explorador, Rede e Sistema

> **Escopo (Parte 1 — seguro e alinhado à documentação da Microsoft):**
> Ativar os 2 primeiros cards já desenhados (hoje desabilitados como *"Em breve"*) em `ProvisioningGeneralView.axaml`:
> 1. **Ambiente e Explorador**
> 2. **Rede e sistema**
>
> **Fora de escopo nesta passada:**
> - **Menu de contexto clássico** (omitido intencionalmente: incompatível/instável nos updates recentes do Windows 11).
> - Card **Recursos avançados** (Windows Terminal, variáveis de ambiente, associações de arquivo e unidades de rede) — ficará para a Parte 2.

## Regras obrigatórias

- **Documentação oficial da Microsoft:** usar apenas chaves/APIs suportadas e documentadas; nenhuma gambiarra de registro sem documentação ou que dependa de build específica.
- **Compatibilidade com `desktop.ini`:** ao ativar *"Mostrar arquivos e pastas ocultos"* (`Hidden = 1`), **garantir `ShowSuperHidden = 0`** (*Ocultar arquivos protegidos do sistema operacional*).
- **Modularidade:** modelo e serialização em `Provisioning.Profile`, aplicação em `Provisioning.SystemTweaks` / `Provisioning.Profile` (com suporte a dry-run/testes sem tocar no registro real) e UI em `WinProvision.Gui`.
- **NativeAOT:** `<IsAotCompatible>true</IsAotCompatible>`, JSON source-generated, zero reflexão dinâmica.
- **Sincronização automática:** qualquer alteração salva deve disparar `_sync?.NotifyChanged()` normalmente via `Persist()`.

---

## BLOCO-279 — Schema `Provisioning.Profile` para Ambiente, Explorador, Rede e Sistema

**Objetivo:** adicionar ao `ProvisioningProfile` os campos declarativos opcionais (compatíveis com perfis antigos) para os 2 primeiros cards.

- **Ambiente e Explorador:**
  - `ShowFileExtensions` (`bool?`) — `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced` -> `HideFileExt` (`0` = mostrar, `1` = ocultar).
  - `ShowHiddenFiles` (`bool?`) — `Hidden` (`1` = mostrar, `2` = ocultar) e **sempre `ShowSuperHidden = 0`** quando ativado.
  - `OpenExplorerToThisPc` (`bool?`) — `LaunchTo` (`1` = Este Computador, `2` = Acesso Rápido/Início).
  - `PowerPlan` (`enum?`: `Balanced`, `HighPerformance`, `PowerSaver`) — via `powercfg /setactive <GUID oficial>` (somente se o plano existir na máquina).
- **Rede e sistema:**
  - `DnsPreset` (`enum?`: `Automatic`, `Cloudflare`, `Google`, `Quad9`, `Custom`) + campos opcionais `DnsPrimary`/`DnsSecondary` (validados como IPv4/IPv6 quando `Custom`).
  - `EnableLongPaths` (`bool?`) — `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem` -> `LongPathsEnabled` (`1`).
  - `PowerShellExecutionPolicy` (`bool?` ou `enum?`: `RemoteSigned`) — `Set-ExecutionPolicy RemoteSigned -Scope CurrentUser` (evitando alterar `LocalMachine` desnecessariamente, ou documentando claramente o escopo).
- Atualizar `ProvisioningProfileValidator` (validação de IPs para DNS customizado) e `JsonSerializerContext` NativeAOT.
- **Testes unitários:** round-trip JSON com e sem os novos campos (retrocompatibilidade), validação de IPs DNS inválidos/válidos.
- **Commit:** `[BLOCO-279] Schema Provisioning.Profile para Ambiente, Explorador, Rede e Sistema`.

---

## BLOCO-280 — Aplicadores Windows seguros (com dry-run e checagem de elevação)

**Objetivo:** implementar a aplicação real e testável das novas opções seguindo a documentação da Microsoft.

- Explorador (`HideFileExt`, `Hidden`, `ShowSuperHidden = 0`, `LaunchTo`): escopo `HKCU`, não exige elevação; notificar Explorer ou documentar que o refresh ocorre ao reabrir/reiniciar o Explorer.
- Plano de energia: mapear apenas GUIDs padrão do Windows (`381b4222-...`, `8c5e7fda-...`, `a1841308-...`) e validar existência via `powercfg /list` antes de aplicar (no Windows 11 com Modern Standby, planos podem não estar ativos — retornar aviso amigável em vez de erro fatal).
- `LongPathsEnabled` (`HKLM`): exigir elevação (reaproveitando o fluxo de Elevator existente) ou reportar claramente no relatório se aplicado sem admin.
- DNS (`Set-DnsClientServerAddress` / `netsh` apenas em adaptadores físicos ativos com gateway): suportar `Automatic` (DHCP) e presets conhecidos; exigir elevação.
- `PowerShellExecutionPolicy` (`CurrentUser` -> `RemoteSigned`): seguro, sem exigir elevação.
- **Testes unitários:** geração de ações/comandos esperados, `ShowSuperHidden = 0` garantido, comportamento com `null` (não tocar no sistema), fallback quando plano de energia não está disponível.
- **Commit:** `[BLOCO-280] Aplicadores Windows para Explorador, energia, DNS, LongPaths e PowerShell`.

---

## BLOCO-281 — Ativar os 2 primeiros cards na `ProvisioningGeneralView`

**Objetivo:** habilitar na interface os controles já desenhados, substituindo os `ToggleSwitch` inadequados por `ComboBox`.

- Remover `IsEnabled="False"` e o badge *"Em breve"* dos cards **Ambiente e Explorador** e **Rede e sistema**.
- Trocar **Plano de energia** de `ToggleSwitch` para `ComboBox` (*Não alterar*, *Equilibrado*, *Alto desempenho*, *Economia*).
- Trocar **DNS padrão** de `ToggleSwitch` para `ComboBox` (*Não alterar*, *Automático (DHCP)*, *Cloudflare*, *Google*, *Quad9*, *Personalizado* — exibindo campos Primário/Secundário apenas quando *Personalizado*).
- Ligar todos os `ToggleSwitch` e `ComboBox` ao `ProvisioningViewModel`, chamando `Edited()` (que já persiste e notifica o `CloudSyncService`).
- Atualizar/remover o texto desatualizado que mencionava *"menu clássico"*.
- Manter o card **Recursos avançados** desabilitado (*"Em breve"*).
- Adicionar strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Commit:** `[BLOCO-281] Ativa cards Ambiente/Explorador e Rede/Sistema na UI de Provisionamento`.

---

## BLOCO-282 — Validação final

**Objetivo:** confirmar que tudo compila e passa sem regressões.

- Garantir testes de ViewModel para binding e persistência das novas opções da aba Geral.
- Executar `dotnet test WinProvision.Next.slnx` e confirmar tudo verde.
- **Commit:** `[BLOCO-282] Validação final das configurações de Provisionamento (Parte 1)`.
