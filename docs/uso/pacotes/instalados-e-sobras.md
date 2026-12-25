# Pacotes instalados e limpeza de sobras

A página **Pacotes instalados** exibe os programas detectados no computador — tanto os gerenciados pelas fontes configuradas quanto programas encontrados no registro do Windows.

## Consultar, atualizar e reinstalar

1. Abra **Pacotes instalados** (ou pressione `Ctrl+3`).
2. Use a busca (`Ctrl+F`) ou os filtros laterais para localizar o programa.

Para programas com origem em um gerenciador, o menu de contexto oferece:

- **Atualizar** (exibido como **Atualizar para a versão {versão}** quando a nova versão é conhecida) e **Atualizar como administrador**.
- **Reinstalar pacote** e **Desinstalar o pacote e depois reinstalar**.
- **Baixar instalador** (no menu do botão principal: **Baixar instaladores selecionados**), quando suportado pelo gerenciador.
- **Ignorar atualizações para este pacote** / **Não ignorar mais as atualizações deste pacote**.
- **Opções de desinstalação**, **Desinstalação manual** (PowerShell), **Abrir local de instalação**, **Detalhes do pacote** e **Copiar link**.

Na barra de ferramentas também estão disponíveis **Ignorar pacotes selecionados**, **Gerenciar atualizações ignoradas**, **Adicionar seleção à coleção** e **Exportar para CSV** (`pacotes-instalados.csv`).

Programas detectados apenas no registro do Windows podem ser desinstalados e inspecionados, mas não têm download, reinstalação ou opções de atualização.

## Desinstalar e limpar sobras

Ao clicar em **Desinstalar seleção** (ou **Desinstalar** em um item), o **WinProvision Store** sempre pede confirmação. Quando o gerenciador oferece suporte, há também **Desinstalar como administrador**, **Desinstalação interativa** e **Desinstalar e remover os dados** (exclusivo do WinGet).

Se o programa já tiver sido removido, a desinstalação termina com sucesso e informa que ele não está mais instalado. Se outra instalação estiver em andamento no Windows, o aplicativo espera, tenta mais uma vez e, se continuar ocupado, pede para tentar de novo depois.

Depois que a desinstalação termina:

- O aplicativo compara o estado anterior e posterior do computador em busca de **sobras** (pastas, atalhos, registros, serviços ou tarefas remanescentes).
- Antes de listar, ele espera alguns segundos, porque muitos desinstaladores ainda apagam arquivos depois de terminar. Você pode continuar usando o aplicativo.
- Se encontrar algo, abre a janela **Sobras** para você marcar o que deseja remover e clicar em **Remover selecionados** (ou clicar em **Manter tudo**).
- **Fechar a janela** adia a decisão: o aplicativo pergunta de novo na próxima vez que abrir. O que não pôde ser removido também volta a ser oferecido. **Manter tudo** encerra a limpeza.
- Se a desinstalação pedir **reinício**, as sobras só são oferecidas depois de reiniciar o Windows, quando ele já apagou o que faltava.
- Se o aplicativo fechar durante a desinstalação, a limpeza continua na próxima abertura, desde que o programa tenha mesmo saído do computador. Limpezas não decididas são descartadas após 30 dias.
- O mesmo vale ao desinstalar por **Atualizações de software** e pelo **Histórico de operações**. **Desinstalar e depois reinstalar** ou **atualizar** não procura sobras.
- Arquivos e pastas removidos vão para a **Lixeira do Windows**. Serviços e tarefas ganham uma cópia de segurança local antes da exclusão.
- Um serviço em execução é parado antes de ser apagado. Um item preso é tentado de novo por alguns segundos.
- Se algo não puder ser removido, a mensagem mostra a causa e, quando possível, o arquivo preso e o programa que o está usando. O que já saiu não gera erro.
- A Lixeira não aceita caminhos com mais de 260 caracteres. Nesse caso, remova a pasta manualmente.

## Gerenciar atalhos da área de trabalho e menu Iniciar

Em **Configurações → Preferências de operações de pacotes** (seção **Gerenciamento de atalhos**), há dois cartões separados:

- **Gerenciar atalhos da área de trabalho** (botão **Gerenciar atalhos**): marque atalhos para remoção permanente ou ative **Excluir automaticamente os novos atalhos da área de trabalho, sem perguntar**.
- **Gerenciar atalhos do menu Iniciar** (botão **Gerenciar atalhos do menu Iniciar**): defina regras de **Pasta por pacote** para organizar atalhos recém-criados em subpastas do menu Iniciar.

## Pela linha de comando

```powershell
# Listar programas instalados com filtro opcional
winprovision list --source all --query "git"

# Desinstalar e listar possíveis sobras sem removê-las
winprovision uninstall 7zip.7zip --source winget --leftovers list

# Desinstalar e remover apenas as sobras identificadas com segurança
winprovision uninstall 7zip.7zip --source winget --leftovers remove
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Descobrir e instalar pacotes](descobrir-e-instalar.md)
- [Atualizações de software](atualizacoes.md)
- [Coleção de pacotes](colecoes.md)
