# BLOCOS 283–286 — Configurações de Provisionamento (Parte 2): Recursos avançados

> **Escopo:** ativar o 3º e último card hoje desabilitado (*"Em breve"*) em `ProvisioningGeneralView.axaml`: **Recursos avançados**, alinhado à documentação oficial da Microsoft.
> Os 4 itens já previstos no card são:
> 1. **Perfil do Windows Terminal**
> 2. **Variáveis de ambiente personalizadas**
> 3. **Associações de arquivo padrão**
> 4. **Mapeamento de unidade de rede**

## Regras obrigatórias

- **Documentação oficial da Microsoft:** usar apenas mecanismos suportados e seguros (sem hacks de registro para associações protegidas por `UserChoice` hash no Windows 10/11).
- **Modularidade:** modelo e validação em `Provisioning.Profile`, aplicadores em `Provisioning.SystemTweaks` / `Provisioning.Profile` (com suporte a dry-run e testes sem alterar o sistema real), UI em `WinProvision.Gui`.
- **NativeAOT:** `<IsAotCompatible>true</IsAotCompatible>`, JSON source-generated, zero reflexão dinâmica.
- **Sincronização automática:** qualquer edição salva chama `Edited()` -> `Persist()` -> `_sync?.NotifyChanged()`.
- **Segurança:** não armazenar senhas em texto puro no `profile.json` (para unidades de rede, aceitar apenas letra + caminho UNC + opção de reconectar; credenciais ficam a cargo do Windows Credential Manager).

---

## BLOCO-283 — Schema `Provisioning.Profile` para Recursos avançados

**Objetivo:** adicionar campos opcionais e retrocompatíveis ao `ProvisioningProfile`.

- `TerminalProfile` (`object?`):
  - `DefaultProfile` (`string?`, ex.: `PowerShell`, `WindowsPowerShell`, `Cmd`, `Wsl` ou nome/GUID).
  - `ColorScheme` (`string?`, opcional).
  - `FontFace` (`string?`, opcional) e `FontSize` (`int?`, faixa razoável 8–32).
- `EnvironmentVariables` (`List<EnvironmentVariableItem>?`):
  - `Name` (validado: não vazio, sem `=`), `Value`, `Scope` (`User` ou `Machine`).
- `FileAssociations` (`List<FileAssociationItem>?`):
  - `Extension` (ex.: `.txt`, `.json`, normalizada com ponto inicial) e `ProgId` ou caminho de aplicativo; ou caminho para XML exportado via `DISM /Online /Import-DefaultAppAssociations` (que é o método **oficial** da Microsoft para Windows 10/11).
- `NetworkDrives` (`List<NetworkDriveItem>?`):
  - `Letter` (`D:`–`Z:`), `Path` (caminho UNC validado `\\servidor\compartilhamento`), `Persistent` (`bool`, padrão `true`), `Label` (opcional).
  - Sem campo de senha no JSON.
- Atualizar `ProvisioningProfileValidator` e `JsonSerializerContext` NativeAOT.
- **Testes unitários:** round-trip JSON (com e sem campos), validação de UNC, letra de unidade, extensão, nome de variável e tamanho de fonte.
- **Commit:** `[BLOCO-283] Schema Provisioning.Profile para Recursos avançados`.

---

## BLOCO-284 — Aplicadores Windows seguros (com dry-run e checagem de elevação)

**Objetivo:** implementar os 4 aplicadores respeitando as restrições do Windows 10/11.

- **Windows Terminal:** localizar `settings.json` do Windows Terminal (estável/Preview), fazer merge seguro apenas das propriedades definidas (preservando o resto do arquivo do usuário e criando backup `.bak`). Se o Terminal não estiver instalado, reportar aviso amigável.
- **Variáveis de ambiente:** `Environment.SetEnvironmentVariable(name, value, target)`; escopo `User` sem elevação, `Machine` exigindo elevação.
- **Associações de arquivo padrão:** preferir `dism /online /import-defaultappassociations:<xml>` (oficial, exige elevação) quando um XML for fornecido, ou documentar claramente aviso amigável quando o Windows impedir alteração direta de `UserChoice`.
- **Mapeamento de unidade de rede:** `net use <Letra>: <UNC> /persistent:<yes|no>` (escopo do usuário atual, sem senha em linha de comando).
- **Testes unitários:** merge seguro de `settings.json` do Terminal, geração de comandos `net use` e `dism`, comportamento com listas vazias/`null`.
- **Commit:** `[BLOCO-284] Aplicadores Windows para Terminal, variáveis, associações e rede`.

---

## BLOCO-285 — Ativar card Recursos avançados na `ProvisioningGeneralView`

**Objetivo:** substituir os 4 `ToggleSwitch` desabilitados por controles reais e simples na aba Geral.

- Remover `IsEnabled="False"` e o badge *"Em breve"* do card **Recursos avançados**.
- Criar UI enxuta para cada item (sem poluir a tela):
  - **Perfil do Windows Terminal:** `ComboBox` de perfil padrão + campos opcionais (tema, fonte, tamanho).
  - **Variáveis de ambiente:** lista editável compacta (Nome, Valor, Escopo + Adicionar/Remover).
  - **Associações de arquivo padrão:** seletor/lista simples (ou importação de XML oficial de associações).
  - **Mapeamento de unidade de rede:** lista editável compacta (Letra, Caminho UNC, Reconectar + Adicionar/Remover).
- Ligar tudo ao `ProvisioningViewModel` chamando `Edited()`.
- Adicionar strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Commit:** `[BLOCO-285] Ativa card Recursos avançados na UI de Provisionamento`.

---

## BLOCO-286 — Validação final

**Objetivo:** confirmar ausência de regressões.

- Testes de ViewModel para adição/remoção/persistência nos 4 recursos avançados.
- Rodar `dotnet test WinProvision.Next.slnx` e confirmar tudo verde.
- **Commit:** `[BLOCO-286] Validação final dos Recursos avançados de Provisionamento`.
