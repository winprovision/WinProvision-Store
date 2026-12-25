# Pacotes instalados e limpeza de sobras

A página **Pacotes instalados** exibe os programas detectados no computador — tanto os gerenciados pelas fontes configuradas quanto programas encontrados no registro do Windows.

## Consultar, atualizar e reinstalar

1. Abra **Pacotes instalados** (ou pressione `Ctrl+3`).
2. Use a busca (`Ctrl+F`) ou os filtros laterais para localizar o programa.

Para programas com origem em um gerenciador, o menu de contexto oferece:

- **Atualizar** / **Atualizar como administrador** (quando existe nova versão).
- **Reinstalar pacote** e **Desinstalar e reinstalar**.
- **Baixar instalador** (quando suportado pelo gerenciador).
- **Ignorar / Parar de ignorar atualizações** e **Gerenciar atualizações ignoradas**.
- **Opções de desinstalação**, **Desinstalação manual** (PowerShell), **Abrir local de instalação**, **Detalhes do pacote** e **Copiar link**.
- **Adicionar seleção à coleção** e **Exportar para CSV** (`pacotes-instalados.csv`).

Programas detectados apenas no registro do Windows podem ser desinstalados e inspecionados, mas não têm download, reinstalação ou opções de atualização.

## Desinstalar e limpar sobras

Ao clicar em **Desinstalar seleção** (ou **Desinstalar** em um item), o **WinProvision Store** sempre pede confirmação. Quando o gerenciador oferece suporte, há também **Desinstalar como administrador**, **Desinstalação interativa** e **Desinstalar e remover os dados** (exclusivo do WinGet).

Depois que a desinstalação termina:

- O aplicativo compara o estado anterior e posterior do computador em busca de **sobras** (pastas, atalhos, registros, serviços ou tarefas remanescentes).
- Se encontrar algo, abre a janela **Sobras** para você marcar o que deseja remover ou manter tudo.
- Arquivos e pastas removidos vão para a **Lixeira do Windows** e uma cópia de segurança dos itens removidos fica guardada localmente antes da exclusão.

## Gerenciar atalhos da Área de Trabalho e Menu Iniciar

Em **Configurações → Operações de pacotes**, você pode configurar a pergunta sobre atalhos criados por instaladores e abrir **Gerenciar atalhos**:

- **Área de Trabalho:** marque atalhos para remoção permanente ou ative a exclusão automática dos itens configurados.
- **Menu Iniciar:** defina regras de **Pasta por pacote** para organizar atalhos recém-criados em subpastas do Menu Iniciar.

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
