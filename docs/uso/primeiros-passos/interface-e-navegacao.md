# Interface e navegação

A interface gráfica do **WinProvision Store** segue o visual do Windows (com efeito Mica no Windows 11), temas **Claro**, **Escuro** e **Seguir o esquema de cores do sistema**, e está disponível em **português do Brasil** e **inglês**.

## Janela principal e barra lateral

- **Barra lateral personalizável:** recolhível ou fixa, com **Descobrir pacotes**, **Atualizações de software** (com contador), **Pacotes instalados**, **Coleção de pacotes** (com indicador de alterações não salvas) e os três módulos do provisionamento: **WinPE** (instala o Windows; estado e reparo do ADK, complemento WinPE e `oscdimg`), **Unattend** (configura o Windows) e **App** (aplica uma coleção de pacotes e o Office).
- **Rodapé fixo:** botão **Conta**, **Configurações**, **Gerenciadores de pacotes** e **Mais**.
- **Reordenar e fixar páginas:** arraste e solte itens entre a barra lateral e o menu **Mais**, use `Alt+Up`/`Alt+Down`, ou clique com o botão direito para fixar/desafixar e **Restaurar o menu de navegação**.
- **Instância única e bandeja do sistema:** abrir o app de novo traz a janela existente para a frente. Com o modo de segundo plano ligado, fechar a janela mantém o ícone na bandeja com menu rápido (*Descobrir pacotes*, *Atualizações disponíveis*, *Pacotes instalados*, *Mostrar WinProvision Store* e *Sair*).
- **Links `winprovision://` e arquivos `.ubundle`:** o formato do link é `winprovision://package?manager=<gerenciador>&source=<origem>&id=<id>&name=<nome>` (`source` e `name` opcionais; limite de 2.048 caracteres no link e 256 por parâmetro). O link nunca carrega endereço de instalador, argumentos nem opções: abri-lo apenas exibe **Detalhes do pacote** (instalar sempre depende do seu clique). Abrir um `.ubundle` carrega a lista em **Coleção de pacotes**.

## Atalhos de teclado

| Atalho | Ação |
| --- | --- |
| `Ctrl+F` | Focar a busca da página aberta |
| `F5` ou `Ctrl+R` | Recarregar a lista de pacotes |
| `Alt+Left` | Voltar |
| `Ctrl+,` | Abrir **Configurações** |
| `Ctrl+1` a `Ctrl+5` | Ir para **Descobrir pacotes**, **Atualizações de software**, **Pacotes instalados**, **Coleção de pacotes** ou **Unattend** |
| `Esc` | Fechar o painel lateral de detalhes ou o menu sobreposto |

## Painel inferior de operações

Todas as instalações, atualizações, desinstalações, downloads e exportações aparecem na barra inferior, e o progresso geral é refletido no ícone do aplicativo na barra de tarefas do Windows.

- **Ver saída:** clique no cartão de qualquer operação para acompanhar o log ao vivo.
- **Fila paralela:** escolha **1**, **2**, **3**, **4**, **5**, **6**, **8**, **10**, **15** ou **20** operações simultâneas (padrão **1**; ajustável em **Configurações → Preferências de operações de pacotes**).
- **Menu `Mais` de cada cartão:** reordenar na fila (**Executar agora**, **Executar próximo**, **Executar último**), **Cancelar**, **Abrir pasta** (downloads), **Tentar novamente**, **Fechar os programas e tentar novamente**, **Tentar como administrador**, **Tentar de modo interativo**, **Tentar sem verificar o hash** ou **Tentar após reiniciar o computador**.
- **Ações em massa:** **Cancelar tudo**, **Tentar novamente as que falharam**, **Limpar bem-sucedidas**, **Limpar concluídas**, **Desligar ao concluir** e **Reiniciar ao concluir** (com contagem regressiva de 30 segundos).
- **Reinício pendente:** quando algum instalador pedir reinicialização, o botão **Reiniciar (N)** aparece na barra com confirmação antes de reiniciar o Windows.

> Em computadores sem placa de vídeo dedicada (ou em máquinas virtuais), o aplicativo pode alternar automaticamente para renderização por software para evitar falhas de exibição (configurável em **Configurações → Preferências da interface**).

## Veja também

- [Configurações](configuracoes.md)
- [Conta GitHub](conta-github.md)
- [Descobrir e instalar pacotes](../pacotes/descobrir-e-instalar.md)
