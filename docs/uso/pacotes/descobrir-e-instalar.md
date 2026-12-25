# Descobrir e instalar pacotes

A página **Descobrir pacotes** reúne a busca em todas as fontes habilitadas no **WinProvision Store** e permite instalar, baixar ou configurar opções avançadas para cada programa. Pela linha de comando, as mesmas ações estão em `search`, `show` e `install`.

## Buscar programas na interface

1. Abra **Descobrir pacotes** na barra lateral (ou pressione `Ctrl+1`).
2. Digite o nome ou identificador do programa na busca central (ou na barra superior com `Ctrl+F`) e pressione `Enter`.
3. Os resultados aparecem à medida que cada fonte responde.

Para refinar o que aparece:

- **Todas as origens** (barra de ferramentas): escolha quais gerenciadores entram na busca antes ou depois de pesquisar.
- **Painel de filtros** (lateral interna): filtre por fonte específica e ajuste o modo de pesquisa (*Nome do pacote*, *ID do pacote*, *Ambos*, *Correspondência exata* ou *Mostrar pacotes semelhantes*), além das opções *Pesquisa instantânea*, *Diferenciar maiúsculas/minúsculas* e *Ignorar caracteres especiais*.
- **Visualização e ordenação:** alterne entre *Lista*, *Grade* e *Ícones*, ordene por relevância, nome, identificador, versão, origem, tamanho do download, data de lançamento, endereço do instalador ou preço, e escolha quais colunas exibir.

## Instalar, baixar e opções por pacote

Selecione um ou mais programas e use o botão principal **Instalar seleção** (ou clique com o botão direito em um item):

- **Instalar / Instalar seleção:** instala no modo silencioso quando suportado. Se o pacote não tiver instalação silenciosa conhecida, o app avisa antes.
- **Instalar como administrador:** solicita permissão elevada para a instalação.
- **Instalação interativa:** mostra o assistente do próprio instalador na tela.
- **Ignorar verificações de integridade / hash:** disponível para casos em que você confia na origem e precisa contornar a conferência de hash.
- **Baixar instaladores:** salva o arquivo instalador na pasta configurada em **Configurações → Operações**.
- **Instalação manual:** abre o Windows PowerShell com o comando pronto para você revisar e executar por conta própria.
- **Adicionar seleção à coleção:** envia os itens marcados para a [Coleção de pacotes](colecoes.md).
- **Copiar link:** gera um link `winprovision://` que abre diretamente os detalhes daquele programa no WinProvision Store (sem iniciar instalação).

### Detalhes e opções de instalação

Ao clicar em **Detalhes do pacote** (ou abrir o painel lateral de detalhes), você vê ícone, descrição, publicador, licença, links, capturas de tela e notas de versão.

Em **Opções de instalação**, você pode personalizar o comportamento de um pacote específico (marcar *Ignorar atualizações* ou *Atualizar automaticamente*, ou desligar *Seguir opções padrão* para liberar as 5 abas):

- **Geral:** executar como administrador, modo interativo, ignorar hash, desinstalar versão anterior, desinstalar antes de atualizar, escolher versão e pular atualizações secundárias ou principais.
- **Arquitetura, escopo e local:** definir arquitetura, escopo (usuário ou máquina) e pasta de instalação personalizada.
- **Argumentos de CLI personalizados:** informar parâmetros extras para instalar, atualizar e desinstalar (quando liberado em **Configurações → Direitos de administrador**).
- **Fechar aplicativos antes de instalar:** indicar programas que devem ser encerrados antes da operação.
- **Comandos pré/pós:** executar comandos antes ou depois da instalação, atualização ou desinstalação (também sujeitos às regras de segurança).

## Pela linha de comando

```powershell
# Buscar em todas as fontes ou em uma fonte específica
winprovision search "7-zip" --source winget --limit 5

# Ver informações detalhadas e versões disponíveis
winprovision show 7zip.7zip --source winget --versions

# Instalar um pacote (sem --source, usa winget)
winprovision install Git.Git --source winget --scope machine --silent
```

Para todas as opções e formato `--json`, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Atualizações de software](atualizacoes.md)
- [Pacotes instalados e sobras](instalados-e-sobras.md)
- [Coleção de pacotes](colecoes.md)
- [Gerenciadores e fontes](gerenciadores-e-fontes.md)
