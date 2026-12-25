# Descobrir e instalar pacotes

A página **Descobrir pacotes** reúne a busca em todas as fontes habilitadas no **WinProvision Store** e permite instalar, baixar ou configurar opções avançadas para cada programa. Pela linha de comando, as mesmas ações estão em `search`, `show` e `install`.

## Buscar programas na interface

1. Abra **Descobrir pacotes** na barra lateral (ou pressione `Ctrl+1`).
2. Digite o nome ou identificador do programa na busca central (ou na barra superior com `Ctrl+F`) e pressione `Enter`.
3. Os resultados aparecem à medida que cada fonte responde.

Para refinar o que aparece:

- **Todas as origens** (barra de ferramentas): escolha quais gerenciadores entram na busca antes ou depois de pesquisar.
- **Filtros** (lateral interna): filtre por fonte específica na seção **Fontes** e ajuste **Opções de pesquisa** / **Modo de pesquisa** (*Nome do Pacote*, *ID do Pacote*, *Ambos*, *Correspondência exata* ou *Mostrar pacotes semelhantes*), além das opções *Pesquisa instantânea*, *Diferenciar maiúsculas de minúsculas* e *Ignorar caracteres especiais*.
- **Visualização e ordenação:** alterne entre *Lista*, *Grade* e *Ícones*, classifique (**Classificar por:**) por relevância, nome, ID, versão, origem, tamanho do download, data de lançamento, host do instalador ou preço, e escolha quais colunas exibir.

## Instalar, baixar e opções por pacote

Selecione um ou mais programas e use o botão principal **Instalar seleção** (ou clique com o botão direito em um item):

- **Instalar / Instalar seleção:** instala no modo silencioso quando suportado. Se o pacote não tiver instalação silenciosa conhecida, o app avisa antes.
- **Instalar como administrador:** solicita permissão elevada para a instalação.
- **Instalação interativa:** mostra o assistente do próprio instalador na tela.
- **Ignorar verificações de integridade** (menu do botão principal) / **Ignorar verificação de hash** (menu de contexto): disponível para casos em que você confia na origem e precisa contornar a conferência de hash.
- **Baixar instaladores selecionados** (menu do botão principal) / **Baixar instalador** (menu de contexto): salva o arquivo instalador na pasta configurada em **Configurações → Preferências de operações de pacotes**.
- **Instalação manual:** abre o Windows PowerShell com o comando pronto para você revisar e executar por conta própria.
- **Adicionar seleção à coleção:** envia os itens marcados para a [Coleção de pacotes](colecoes.md).
- **Copiar link:** gera um link `winprovision://package?manager=…&source=…&id=…&name=…` (até 2.048 caracteres, não disponível para programas que existem apenas no registro local) que abre diretamente os detalhes daquele programa no WinProvision Store, sem iniciar instalação.

### Detalhes e opções de instalação

Ao clicar em **Detalhes do pacote** (ou abrir o **Painel de detalhes** — **Mostrar painel de detalhes** / **Ocultar painel de detalhes**), você vê ícone, descrição, **Desenvolvedor**, **Autor**, licença, links, capturas de tela e **Notas da versão:**.

Em **Opções de instalação**, você pode personalizar o comportamento de um pacote específico (marcar *Atualizar este pacote automaticamente* ou *Ignorar futuras atualizações para este pacote*, ou desligar *Seguir as opções padrão ao instalar, atualizar ou desinstalar este pacote* pelo botão **Alterar e desbloquear** para liberar as 5 abas):

- **Geral — Versão:** *Executar como administrador*, *Instalação interativa*, *Ignorar verificação de hash*, *Desinstalar versões anteriores ao atualizar*, *Desinstalar e reinstalar ao atualizar*, *Versão para instalar*, *Ignorar atualizações menores deste pacote* e *Ignorar atualizações de versão principal deste pacote*.
- **Arquitetura — Local e escopo:** definir arquitetura, **Escopo da instalação** (*Padrão*, *Usuário* ou *Computador*) e **Local de instalação**.
- **Linha de comando — Argumentos:** informar *Argumentos de instalação*, *Argumentos de atualização* e *Argumentos de desinstalação* (quando liberado em **Configurações → Direitos de administrador e outras configurações perigosas**).
- **Fechar apps — antes de instalar:** indicar programas que devem ser encerrados antes da operação.
- **Pré-instalação — Pós-instalação:** executar comandos antes ou depois da instalação, atualização ou desinstalação (também sujeitos às regras de segurança).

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
