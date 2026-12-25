# Pacotes Offline (`Extensions.OfflinePackage`)

O módulo `Extensions.OfflinePackage` empacota uma coleção `.ubundle` inteira em um arquivo `.zip` autoverificável para instalação em computadores sem conexão com a internet.

Para o guia passo a passo de uso, consulte [docs/uso/pacotes/pacotes-offline.md](../../uso/pacotes/pacotes-offline.md).

## Exportação

Pela **GUI** (página *Coleção de pacotes* → exportar para uso offline) ou pela **CLI**:

```powershell
winprovision offline export <colecao.ubundle> <saida.zip>
```

Cada instalador e suas dependências são baixados, convertidos para o formato de manifesto `.json` ao lado do binário (`WinGetSidecar`, quando oriundos de manifestos YAML do WinGet) e organizados em pastas individuais. Se nenhum pacote puder ser preparado, nenhum `.zip` é gravado.

## Estrutura interna do `.zip`

Os instaladores e manifestos são gravados **sem compressão** (`NoCompression`, pois binários de instalação já chegam compactados e isso acelera a geração e leitura). Apenas a pasta opcional `app/` utiliza compressão `Optimal`.

```text
<pacote>.zip
├── offline.json                        # Índice com versão, data, ordem, dependências, SHA-256 e itens excluídos
├── LEIA-ME.txt                         # Instruções de uso, lista incluída e eventuais itens ignorados
├── instaladores/
│   └── 0001/
│       ├── <binario>.exe|.msi          # Instalador principal
│       ├── <binario>.json              # Manifesto lateral com metadados e argumentos
│       └── Dependencies/               # Dependências em subpastas numeradas (instaladas antes do pacote)
│           └── 01/
│               ├── <dep>.exe|.msi
│               └── <dep>.json
├── app/                                # Modo autônomo (presente quando empacotado com build NativeAOT)
│   ├── winprovision.exe                # CLI NativeAOT (roda sem runtime .NET instalado)
│   └── Tools/gsudo/                    # WinProvision Elevator.exe (MIT)
└── Instalar.cmd                        # Atalho do modo autônomo (repassa --yes e --allow-unsigned)
```

No **modo autônomo**, o destinatário só precisa extrair o ZIP em uma pasta e executar `Instalar.cmd`, mesmo que o **WinProvision Store** não esteja instalado no computador.

## Instalação e garantias (`winprovision offline install`)

```powershell
winprovision offline install <zip|pasta> [--yes] [--allow-unsigned] [--phase setup-complete|first-logon|interactive]
```

- **Validação prévia de integridade**: todos os hashes **SHA-256** registrados em `offline.json` são verificados antes de executar o primeiro instalador.
- **Proteção contra *path traversal***: caminhos relativos do índice e da extração são validados para impedir escrita fora do diretório de trabalho.
- **Conferência de assinatura Authenticode**: antes da execução, cada instalador e dependência tem seu assinante exibido. Itens sem assinatura são pulados, a menos que o usuário confirme interativamente ou informe `--allow-unsigned`.
- **Ordem de dependências**: cada dependência é instalada uma única vez (mesmo quando compartilhada por vários pacotes). Se uma dependência falhar, os pacotes que dependem dela são pulados sem interromper os demais itens independentes.
- **Idempotência**: o inspetor compara cada arquivo com os programas já instalados no computador e pula pacotes já presentes em versão igual ou superior.
- **Tratamento de reinicialização (`3010`)**: o código de saída `3010` é reconhecido como sucesso com reinicialização pendente, preservando o agendamento dos itens restantes.

## Execução por fases offline

Em implantações automatizadas do Windows, a instalação offline separa itens de máquina e itens por usuário:

| Fase | Contexto | Comportamento |
| :--- | :--- | :--- |
| **`setup-complete`** | `SYSTEM` | Instala dependências e pacotes de máquina (ou sem escopo explícito). Antes do primeiro instalador, agenda os pacotes `per-user` em `HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce` (respeitando o limite de 260 caracteres do Windows). |
| **`first-logon`** | Usuário | Instala exclusivamente pacotes por usuário. Como o `RunOnce` da máquina inicia elevado em contas administradoras, o comando cria e dispara a tarefa agendada `\WinProvision\OfflineFirstLogon` (`FirstLogonTask`) com `RunLevel = LeastPrivilege` e `LogonType = InteractiveToken` (adicionando `--relaunched`), garantindo que instaladores por usuário não herdem privilégios de administrador. |
| **`interactive`** (ou omitida) | Sessão atual | Executa todos os itens aplicáveis na ordem planejada (com confirmação interativa se `--yes` não for informado). |

> Em caminhos muito extensos que ultrapassem o limite de 260 caracteres do `RunOnce`, extraia o pacote offline em uma pasta mais curta (por exemplo, `C:\Offline\`).

## Referências

- [Installer Packages](installer-packages.md)
- [Motores e Tools](motores-e-tools.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Provisionamento e `autounattend.xml`](../provisionamento/unattend-e-midia.md)
