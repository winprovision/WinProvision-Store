# Interface e navegação

A interface gráfica do **WinProvision Store** segue o visual do Windows (com efeito Mica no Windows 11), temas **claro**, **escuro** e **automático**, e está disponível em **português do Brasil** e **inglês**.

## Janela principal e barra lateral

- **Barra lateral personalizável:** recolhível ou fixa, com **Descobrir pacotes**, **Atualizações de software** (com contador), **Pacotes instalados** e **Coleção de pacotes** (com indicador de alterações não salvas).
- **Rodapé fixo:** botão **Conta**, **Configurações**, **Gerenciadores de pacotes** e **Mais**.
- **Reordenar e fixar páginas:** arraste e solte itens entre a barra lateral e o menu **Mais**, use `Alt+Up`/`Alt+Down`, ou clique com o botão direito para fixar/desafixar e **Restaurar menu de navegação**.
- **Instância única e bandeja do sistema:** abrir o app de novo traz a janela existente para a frente. Com o modo de segundo plano ligado, fechar a janela mantém o ícone na bandeja com menu rápido (*Ir para Descobrir*, *Ir para atualizações disponíveis*, *Ir para pacotes instalados*, *Mostrar WinProvision Store* e *Sair*).
- **Links `winprovision://` e arquivos `.ubundle`:** clicar em um link `winprovision://` abre diretamente os detalhes daquele programa (sem instalar nada); abrir um `.ubundle` carrega a lista em **Coleção de pacotes**.

## Atalhos de teclado

| Atalho | Ação |
| --- | --- |
| `Ctrl+F` | Focar a busca da página aberta |
| `F5` ou `Ctrl+R` | Recarregar a lista de pacotes |
| `Alt+Left` | Voltar |
| `Ctrl+,` | Abrir **Configurações** |
| `Ctrl+1` a `Ctrl+5` | Ir para Descobrir, Atualizações, Instalados, Coleção ou Provisionamento |
| `Esc` | Fechar o painel lateral de detalhes ou o menu sobreposto |

## Painel inferior de operações

Todas as instalações, atualizações, desinstalações, downloads e exportações aparecem na barra inferior, e o progresso geral é refletido no ícone do aplicativo na barra de tarefas do Windows.

- **Ver saída:** clique no cartão de qualquer operação para acompanhar o log ao vivo.
- **Fila paralela:** até **20** operações simultâneas (ajustável em **Configurações → Operações de pacotes**).
- **Menu `Mais` de cada cartão:** reordenar na fila (**Executar agora**, **Executar a seguir**, **Executar por último**), **Cancelar**, **Abrir pasta** (downloads), **Tentar novamente**, **Fechar programas e tentar novamente**, **Tentar como administrador**, **Tentar em modo interativo**, **Tentar sem verificação de hash** ou **Tentar após reiniciar o computador**.
- **Ações em lote:** **Cancelar tudo**, **Tentar novamente as que falharam**, **Limpar bem-sucedidas**, **Limpar concluídas**, **Desligar ao terminar** e **Reiniciar ao terminar** (com contagem regressiva de 30 segundos).
- **Reinício pendente:** quando algum instalador pedir reinicialização, o botão **Reiniciar (N)** aparece na barra com confirmação antes de reiniciar o Windows.

> Em computadores sem placa de vídeo dedicada (ou em máquinas virtuais), o aplicativo pode alternar automaticamente para renderização por software para evitar falhas de exibição (configurável em **Configurações → Preferências da interface**).

## Veja também

- [Configurações](configuracoes.md)
- [Conta GitHub](conta-github.md)
- [Descobrir e instalar pacotes](../pacotes/descobrir-e-instalar.md)
