# 41 — Desinstalação por tipo de instalador e limpeza de sobras (BLOCOS 388–394)

Status: **BLOCOS 388–393 implementados; 394 pendente.** A remoção de sobras não foi testada em programas reais.
A interface mostra as sobras na página Instalados. Teste real (sem elevação, direto no `LocalUninstaller`): NSIS (Obsidian) e Squirrel (Postman) removidos do
registro. O NSIS retorna antes de terminar e a confirmação do BLOCO-389 esperou corretamente. O Squirrel deixa
`%LOCALAPPDATA%\<app>` para trás (caso para o BLOCO-391). Não testados: InstallShield, Wise, MSI elevado e o
fallback pelo orquestrador.

Ajustes na implementação: NSIS só é reconhecido pela assinatura do executável; Chocolatey, Scoop e Store ficam
com os próprios provedores; o fallback do 390 exige nome (e versão) de uma única entrada no registro.

## 1. Objetivo

Recuperar no app atual o que o WinProvision antigo sabia fazer com instaladores (Inno Setup, MSI/WiX, NSIS,
InstallShield, Wise, Squirrel etc.), sem repetir os riscos daquele código.

Instalar pelo WinGet não muda: o próprio WinGet aplica os parâmetros do manifesto. O ganho está em **desinstalar**
o que o WinGet não remove bem e em **limpar sobras**.

## 2. Situação

| Assunto | App antigo (`UninstallerEngineService`) | App atual (`Core/Storage`) |
| --- | --- | --- |
| Tipos reconhecidos | MSI, Inno, NSIS, InstallShield, Wise, Squirrel, Chocolatey, Steam, Store, Scoop | MSI, Inno, Steam, `QuietUninstallString` |
| Quando é usado | Toda desinstalação local | Só `ARP\`, sem origem, depois de o WinGet falhar |
| Sobras | Pasta de instalação, AppData, registro, serviços, tarefas, menus, atalhos, temporários | Nada |
| Remoção forçada | Sim | Não |

## 3. O que **não** será portado como está

- Casar por **nome** (`*DisplayName*`) para apagar pastas, serviços ou tarefas. Um nome genérico atinge outro programa.
- Apagar sobras automaticamente, sem mostrar a lista.
- Varrer `Program Files` e AppData recursivamente por nome.
- Mandar `/S /VERYSILENT ...` juntos para instalador desconhecido.
- Repetir o desinstalador 3 vezes: ele pode ainda estar rodando.
- Remoção forçada que informa sucesso mesmo sem remover.

## 4. Regras

1. Tipo não reconhecido: não inventar parâmetros. Abrir o desinstalador interativo, ou falhar em modo desassistido.
2. Sucesso de desinstalação é **a entrada sumir do registro**, não só o código de saída. NSIS e InstallShield
   podem retornar antes de terminar.
3. Elevação sempre por `IElevationService`; execução sem `cmd.exe`.
4. Sobras: só o que for **provadamente do pacote** (caminho dentro do `InstallLocation`, ou chave do próprio
   desinstalador). O resto é sugestão desmarcada.
5. Remover sobras exige confirmação; a CLI exige opção explícita.
6. Arquivos vão para a Lixeira quando possível; chaves de registro são exportadas antes de apagar.

## 5. Blocos

### BLOCO-388 — Detecção de tecnologia
`LocalUninstallPlanner`: acrescentar NSIS/Nullsoft (`/S`), InstallShield (`/s /sms`), Wise, Squirrel
(`--uninstall -s`). Detectar pelo comando registrado e, se preciso, pela assinatura do executável.
**Aceite:** testes de tabela com comandos reais de registro; desconhecido continua sem plano silencioso.

### BLOCO-389 — Execução verificada
`LocalUninstaller`: esperar os processos filhos e confirmar que a entrada ARP sumiu; códigos de saída por tecnologia.
**Aceite:** instalador que retorna cedo não é dado como concluído.

### BLOCO-390 — Uso no fluxo do WinGet
Estender o fallback local a pacotes com origem `winget`, quando o WinGet falhar e houver uma única entrada ARP
correspondente. Nunca depois de cancelamento, UAC recusado ou bloqueio por política.
**Aceite:** orquestrador testado com cada motivo de falha.

### BLOCO-391 — Inventário de sobras (somente leitura)
Novo módulo `Platform.Leftovers`: foto antes de desinstalar (pasta, serviços e tarefas cujo executável está na
pasta, atalhos que apontam para ela) e lista do que restou, cada item com o motivo e o nível de certeza.
**Aceite:** pastas protegidas e compartilhadas nunca aparecem.

### BLOCO-392 — Remoção de sobras
Remover só os itens escolhidos, com revalidação na hora, Lixeira e exportação do registro.
**Aceite:** testes com junções/links, caminhos fora da lista permitida e item alterado após o inventário.

### BLOCO-393 — Interface e CLI
Depois de desinstalar: diálogo com a lista de sobras. CLI: `uninstall --leftovers list|remove`.
Padrão: nada é apagado.

### BLOCO-394 — Validação em VM
Um programa real de cada tecnologia: instalar, desinstalar, conferir sobras.

**Ordem:** 388 → 389 → 390 formam a primeira entrega. 391 → 393 formam a segunda. 394 ao final.

## 6. Fora deste plano

- **Remoção forçada** (matar processos e apagar sem o desinstalador): reavaliar depois do 394.
- **Instalar pelo catálogo próprio** (MSI/EXE/portátil/ZIP sem WinGet): depende da API da WinProvision e merece
  plano separado.

## 7. Licenças

A origem é o WinProvision antigo (MIT). Registrar em `THIRD-PARTY-NOTICES.md` o que for adaptado de terceiros.
