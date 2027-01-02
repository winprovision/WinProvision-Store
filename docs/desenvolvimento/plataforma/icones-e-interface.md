# Ícones, saúde dos gerenciadores, sobras e ativos de interface

Este guia cobre `Platform.Icons`, `CanvasAssetCache`, `Platform.ManagerHealth` e `Platform.Leftovers`.

## Catálogo e cache de ícones (`Platform.Icons`)

- **Ícones semânticos**: todos os controles da interface referenciam ícones vetoriais padronizados (Microsoft Fluent UI System Icons, MIT) via manifestos e recursos embutidos em `src/Platform/Platform.Icons/Assets/Icons/` (`icon-manifest.json`).
- **Cache limitado de ícones (`BoundedIconCache`)**: os ícones de pacotes baixados (WinGet / Microsoft Store) são armazenados em disco com nomes derivados do **SHA-256** da chave, gravação atômica por arquivo `.part-*`, limite padrão de **2 MB por entrada** e teto total de **50 MB** com remoção automática **LRU** (menos usados recentemente). A limpeza manual fica em **Configurações → Interface → Cache de ícones**.
- **Coleta local e base remota**: `LocalIconCollector` coleta ícones localmente (periodicidade de 7 dias) e `PackageMediaDatabase` lê o esquema de base de ícones e capturas sem embutir base externa.

## Pré-visualização da barra de tarefas (`CanvasAssetCache`)

Na aba **Configurações** de **Provisionamento**, o controle `DesktopPreviewCanvas` baixa os PNGs da barra de tarefas sob demanda do R2 (`https://cdn.winprovisionstore.com.br/v3/windows/barra-de-tarefas/`) via `CanvasAssetCache`:

- Os do Windows 10 ficam na subpasta `windows-10/`; os da raiz do prefixo são os do Windows 11.
- Nada é distribuído com o aplicativo.
- Os arquivos validam assinatura PNG, ficam em cache em disco e em memória e falhas devolvem `null` para nova tentativa futura.
- Os ícones só aparecem quando todos os do tema atual (`dark`/`light`) foram carregados, mantendo **fallback vetorial offline** quando não há conexão com a internet.

A galeria de papéis de parede (`OemWallpaperCatalog`) vem de `v3/windows/wallpaper/windows-10/` e `windows-11/`, conforme o seletor do topo. As imagens na raiz de `v3/windows/wallpaper/` atendem a versão 2.0.0 e não podem ser removidas enquanto ela for usada.

## Saúde dos gerenciadores (`Platform.ManagerHealth`)

Avalia e persiste a saúde operacional dos gerenciadores de pacotes em `managers.json` (`Healthy`, `Failing`, `Malfunctioning`, `Disabled`, `NotFound`), alimentando o comando `health` na CLI e o painel **Integridade dos gerenciadores** na GUI.

## Limpeza de sobras (`Platform.Leftovers`)

Varredura e remoção opcional de resíduos deixados por programas desinstalados (pastas de instalação, dados em `AppData`/`ProgramData`, atalhos, serviços e tarefas agendadas), com regras declarativas e confirmação explícita. Arquivos e pastas vão para a **Lixeira do Windows**; serviços e tarefas ganham antes uma cópia de segurança em `%LOCALAPPDATA%\WinProvision\Backup\Leftovers`.

A pasta de instalação vem do registro pela entrada única com o nome do pacote, inclusive quando o nome registrado termina com a versão (`ArpRegistryReader.FindUninstallId`).

Na remoção (`LeftoverRemover`):

- **Idempotência:** item que já não existe conta como removido, inclusive serviço marcado para exclusão (1072).
- **Item preso:** até cinco tentativas, com esperas de 250 ms, 500 ms, 1 s e 2 s. Persistindo, o erro traz o código do Windows, o arquivo preso, de qualquer tipo, e os programas que o seguram (`FindLockAsync`).
- **Elevação:** fora do perfil do usuário, a falha por permissão é repetida em um único processo elevado por `IElevationService`, sem caixas de erro e com limite de 5 minutos.
- **Serviços:** são parados antes de apagar, com espera de até 30 segundos. Se não pararem, não são apagados.
- **Limite:** a Lixeira (`SHFileOperation`) não aceita caminhos acima de 260 caracteres; o erro informa isso e não há nova tentativa.

`LeftoverCleanup` conduz o fluxo na interface (foto, oferta e retomada) e `PendingLeftoverStore` guarda as limpezas não decididas em `%LOCALAPPDATA%\WinProvision\pending-leftovers.json`, compartilhado com a CLI. Uma foto guardada só é usada quando o programa não está mais registrado, nem pelo nome nem pela pasta, e a pasta dele passa de novo por `LeftoverRules`.

## Referências

- [Desempenho e recursos](../desempenho-e-recursos.md)
- [Motores e Tools](../pacotes/motores-e-tools.md)
- [Guia de uso — Pacotes instalados e sobras](../../uso/pacotes/instalados-e-sobras.md)
