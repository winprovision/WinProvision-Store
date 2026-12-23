# Tela Descobrir: backend ausente ou incompleto em relação ao UniGetUI

A interface de `Descobrir` segue o `UniGetUI` (`Views/SoftwarePages`, `MainWindow`, `SidebarView`, MIT).
Este documento lista o que a tela do `UniGetUI` faz e o WinProvision.Next ainda não entrega.
Referências do `UniGetUI` são relativas a `C:\Users\Gabriel\Documents\UniGetUI-main\src`.

## Funções de backend

| # | Função na tela | Situação hoje | O que implementar | Referência no UniGetUI |
|---|---|---|---|---|
| 1 | Ícone do pacote na lista | Concluído (`PackageIcons` + `BoundedIconCache` com LRU e carga sob demanda) | — | `UniGetUI.Avalonia/Views/Controls/PackageIconLoader.cs` |
| 2 | Selo no ícone (instalado, atualizável, em fila, falhou) | Concluído (`PackageRow.State` e `TagIconVisible` ligados ao estado das linhas) | — | `UniGetUI.PackageEngine.PackageClasses/PackageWrapper` |
| 3 | "Todas as origens": escolher onde pesquisar antes da busca | Concluído (`DiscoverPackagesService.SelectedProviders` e menu antes da busca — BLOCO-375) | — | `UniGetUI.Avalonia/Views/Controls/SearchSourceSelector.cs` |
| 4 | Resultados chegando por gerenciador, com progresso | Concluído (`SearchByPriorityAsync` incremental via `IAsyncEnumerable`) | — | `UniGetUI.PackageEngine.PackageLoader/DiscoverablePackagesLoader` |
| 5 | "Copiar link" (menu de contexto) | Concluído via `Homepage` (BLOCO-376) | Opcional: deep link `winprovision://` com registro de protocolo e abertura direta | `PackageLink` |
| 6 | "Instalação manual" | Concluído (`ManualOperations` com comando real e diálogo) | — | `ManualInstallHelper` |
| 7 | "Adicionar seleção à coleção" | Concluído (coleção aberta em memória compartilhada com a página Coleções) | — | `PackageBundlesLoader.AddPackagesAsync` |
| 8 | "Instalar como administrador / interativa / ignorar hash" habilitados conforme o gerenciador | Concluído (`Capabilities` por provedor) | — | `IPackageManager.Capabilities` |
| 9 | Colunas "Origem do instalador", "Tamanho do download", "Data de lançamento" e "Preço" | Parcial: `Origem do instalador`, `Tamanho do download` (BLOCO-376, sob demanda com cache LRU 256) e `Data de lançamento` concluídas; falta `Preço` | Suporte à coluna `Preço` (quando algum provedor expor valor comercial) | `PackageRowValueLoader.cs` |
| 10 | Preferências da página (ordenação, colunas, larguras, modo de exibição, largura dos filtros, navegação recolhida) | Pendente | Persistir layout e preferências em `Platform.Configuration` (previsto para o BLOCO-377) | `PackageListColumnLayout.cs`, `Settings.K` |
| 11 | Menu de ações "baixar instaladores selecionados" | Concluído (download registrado como operação) | — | `AvaloniaPackageOperationHelper.DownloadSelectedAsync` |

## Diferenças de interface que continuam

- Página **Provisionamento** na barra lateral: exclusiva do WinProvision, mantida depois de Coleções.
- Itens do `UniGetUI` sem equivalente: Catálogo de software, Repositórios Git, Agent Skills, Drivers, avatar do usuário.
- Reordenação de itens da barra lateral concluída; permanece sem menu de mostrar/ocultar itens.
- A pílula de seleção desliza, sem o efeito de esticar do `UniGetUI`; o painel sobreposto abre sem a transição de opacidade.
- Sem lembrança de tamanho e posição da janela (abre em 1450 x 900).
- Atalhos globais além de `Ctrl+F` não foram portados.

## Ícones

Os ícones desta tela são do Microsoft Fluent UI System Icons (MIT, `@fluentui/svg-icons` 1.1.341),
em `src/WinProvision.Gui/Assets/Icons/Symbols/`, com a licença na mesma pasta.
