# Desempenho e Recursos

O **WinProvision Store** foi projetado para operar com baixo consumo de CPU, memória RAM e disco, mantendo tempos de inicialização previsíveis tanto na CLI (`winprovision.exe`) quanto na interface desktop (`WinProvision.Gui.exe`).

## Compilação NativeAOT e Zero Reflexão

Os executáveis oficiais são publicados com compilação nativa antecipada (**NativeAOT**) no .NET 10:

| Propriedade | `winprovision.exe` (CLI) | `WinProvision.Gui.exe` (GUI) |
| --- | --- | --- |
| `PublishAot` | `true` | `true` |
| `IlcTreatWarningsAsErrors` | `true` | `true` |
| `InvariantGlobalization` | `true` | `true` |
| `CsWinRTAotOptimizerEnabled` | `true` | `true` |
| `System.GC.ConserveMemory` | `5` | `9` |
| `ServerGarbageCollection` | Padrão workstation | `false` (`ConcurrentGarbageCollection=true`) |

Benefícios práticos dessa configuração:

- **Sem JIT em tempo de execução**: inicialização imediata da CLI sem sobrecarga de compilação dinâmica.
- **Zero reflexão para JSON**: todos os contratos persistidos e saídas `--json` utilizam `JsonSerializerContext` gerado em tempo de compilação (*source-generated*), garantindo compatibilidade integral com trimming e AOT.
- **Interop Win32/WinRT sem overhead dinâmico**: chamadas nativas (como DXGI, Restart Manager e mutexes do Windows Installer) usam `[LibraryImport]` e `StrategyBasedComWrappers` com marshaling gerado em compilação.

## Streaming e Tetos de Memória

A execução de ferramentas externas e processos instaladores é feita via `ProcessRunner` (`WinProvision.Core`):

- **Leitura assíncrona linha a linha**: `stdout` e `stderr` são processados em streaming por callbacks (`OnStandardOutput` e `OnStandardError`), sem esperar o término do processo nem carregar dezenas de MB na RAM.
- **Buffer limitado por fluxo**: o resultado consolidado retido em memória usa `BoundedTextBuffer` com teto rígido (`MaxBufferedChars = 4 * 1024 * 1024` caracteres por fluxo). Se uma ferramenta gerar saída volumosa, o streaming entrega tudo em tempo real enquanto o buffer retém apenas o trecho final.
- **Fechamento controlado de entrada padrão**: suporte opcional a `CloseStandardInput` e envio UTF-8 sem BOM para evitar bloqueios em CLIs interativas.

## Estratégias de Cache

Para evitar consultas repetidas aos motores e tráfego desnecessário em disco ou rede:

- **`SnapshotCache<T>`** (`WinProvision.Engine.Base`): cache em memória de snapshot único com **TTL configurável** (padrão de 5 minutos) e relógio injetável (`TimeProvider`). Apenas carregamentos bem-sucedidos são armazenados, e chamadores concorrentes compartilham a mesma operação em andamento por meio de deduplicação com `SemaphoreSlim`.
- **`InstalledAppxIndex`** (`MicrosoftStore.Inventory`): indexa em memória os pacotes AppModel/Appx instalados para acelerar correlação com itens da Microsoft Store sem enumerar o sistema repetidamente.
- **`BoundedIconCache`** (`Platform.Icons`): cache de ícones em disco com política **LRU** (*Least Recently Used*), teto padrão de **50 MB** no total e **2 MB** por entrada. Os arquivos usam nomes derivados do **SHA-256** da chave (impedindo *path traversal*) e são gravados atomicamente via arquivos temporários `.part-*`, removidos automaticamente na inicialização caso tenham ficado incompletos.
- **Cache de catálogo estático** (`WinProvisionCatalog`): armazenamento em disco com teto configurado e verificação de integridade SHA-256 antes do uso.

## Concorrência e Locks Determinísticos

Operações de instalação, atualização e remoção no Windows disputam recursos globais. O **WinProvision Store** coordena esses acessos de forma determinística:

- **`OperationQueue`** (`WinProvision.Orchestration`): controla a execução paralela das mutações com limite configurável de **`1` a `20`** operações simultâneas (padrão `1`). Provedores que não suportam mutações concorrentes (como a Microsoft Store) rodam estritamente uma operação por vez. A fila prioriza pedidos iniciados pelo usuário sobre tarefas em segundo plano e expõe reordenação explícita:
  - `RunNow`: inicia imediatamente, mesmo acima do limite.
  - `RunNext`: move o item para a frente dos que aguardam.
  - `RunLast`: envia o item para o fim da fila.
- **`WindowsInstallerLock`** (`WinProvision.Core`): monitora o mutex global `Global\_MSIExecute` do Windows Installer. Antes de repetir uma instalação ou remoção MSI após erro de concorrência (código 1618), aguarda acomodação inicial (5 s) e verifica em intervalos de 2 s até confirmar duas sondagens consecutivas livres (ou aplica *backoff* seguro em estado indeterminado), com teto máximo de 5 minutos.
- **`RestartManagerLockDetector` e `LockingProcessFinder`** (`WinProvision.Core`): usam a API Restart Manager do Windows para identificar processos que mantêm arquivos bloqueados durante atualizações ou remoções.
- **Persistência de recuperação**:
  - `StuckUpgradeStore`: registra tentativas de atualizações travadas para impedir laços infinitos.
  - `PendingRebootStore`: rastreia operações que retornaram necessidade de reinicialização (ex.: códigos 3010 e 1641).
  - `RetryAfterRestartStore`: mantém operações agendadas para retomada após reiniciar o sistema.

## Eficiência da Interface Gráfica

Na `WinProvision.Gui.exe`, o consumo de recursos acompanha o estado real da janela:

- **Conservação de memória do GC**: configurada com `System.GC.ConserveMemory=9` e coleta concorrente (`ConcurrentGarbageCollection=true`) em modo workstation (`ServerGarbageCollection=false`).
- **`IdleResourceGovernor`**: monitora o estado de trabalho, visibilidade da janela e interações do usuário:
  - Após um período de silêncio (`QuietPeriod` de **3 s** ao concluir trabalho ou ocultar a janela; `InteractionQuietPeriod` de **10 s** após o último clique, tecla ou rolagem — típico intervalo de 10–20 s de ociosidade real), executa a liberação controlada de memória em segundo plano.
  - Quando a janela está minimizada ou oculta e sem tarefas ativas, ativa o modo **EcoQoS** do Windows (respeitando a opção experimental que permite desabilitá-lo).
- **Virtualização nas listas**: grades e listagens de pacotes criam células sob demanda, evitando instanciar controles visuais para itens fora da área visível.
- **`RenderingPolicy`**: antes da inicialização do Avalonia, consulta os adaptadores gráficos via **DXGI** (`CreateDXGIFactory1` / `IDXGIAdapter1`). Caso não exista GPU de hardware disponível (ou apenas o *Microsoft Basic Render Driver*), alterna automaticamente para renderização por software quando `interface.autoSoftwareRendering` está habilitado (padrão).

## Execução em Segundo Plano sem Daemon

O **WinProvision Store** não mantém serviço residente ou processo oculto em memória entre execuções. Tarefas recorrentes são registradas no **Agendador de Tarefas do Windows** (`Platform.Scheduler`) e invocadas sob demanda com `--background`.

Antes de executar qualquer tarefa agendada, o `BackgroundEfficiencyGuard` avalia o ambiente:

- Aplica prioridade **`BelowNormal`** e modo **EcoQoS** ao processo via `IProcessEfficiencyController`.
- Consulta a fonte de energia (`IPowerStatusProbe`): se o computador estiver na **bateria**, tarefas pesadas são adiadas (`DeferredOnBattery`).
- Respeita políticas de economia de energia e redes limitadas na execução de rotinas de manutenção em segundo plano.

## Medição Reproduzível de Footprint

O script `scripts/ci/Measure-Footprint.ps1` automatiza a verificação de startup, CPU, pico de RAM e ausência de arquivos órfãos em disco no executável NativeAOT publicado:

```powershell
pwsh -File scripts/ci/Measure-Footprint.ps1 -Exe .\publish\winprovision.exe -Runs 10 -JsonOut .\footprint.json
```

O script executa séries repetidas (após aquecimento inicial) de `winprovision --help` e `winprovision doctor --json`, validando:

| Métrica | Limite padrão |
| --- | --- |
| Pico de Working Set (`--help`) | `<= 25 MB` (`-MaxRamMB`) |
| Pico de Working Set (`doctor --json`) | `<= 35 MB` (`-MaxDoctorRamMB`) |
| Tempo médio de startup | `<= 500 ms` (`-MaxStartupMs`) |
| Arquivos órfãos em disco | `0` em `%ProgramData%\WinProvision`, `%LOCALAPPDATA%\WinProvision` e na pasta do executável |

O comando retorna código `0` quando todos os limites são atendidos, `1` se algum limite falhar e `2` se o executável não for encontrado.
