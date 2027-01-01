# Perfis de provisionamento

A aba **Configurações** da página **Provisionamento** permite montar um perfil com ajustes do Windows e aparência para aplicar no computador atual. Programas e Microsoft Office não entram no perfil: eles são da [coleção de pacotes](../pacotes/colecoes.md) e do `office.xml` gerado na [página Office](microsoft-office.md).

## Abrir na interface

**Provisionamento** fica na barra lateral e abre também pelo atalho `Ctrl+5`, na última aba usada (na primeira vez, **Configurações**).

## O assistente em 4 etapas

O editor guia todas as escolhas em sequência. O rodapé fica fixo, com **Voltar** e o botão da etapa (**Próximo** ou **Aplicar neste PC agora**). Cada seção mostra quantas alterações tem, isto é, o que difere de **Não alterar** ou do padrão:

1. **Perfis:** use **+ Novo perfil**, **Importar JSON**, **Editar perfil** (no menu de contexto) ou **Excluir perfil** (enviado para a Lixeira do Windows). Quando conectado à sua conta GitHub, você também pode sincronizar perfis pelo cartão **Sincronização na nuvem** (**Nuvem privada**, botão **Sincronizar agora**).
2. **Sistema e Privacidade:** reúne **Caminhos longos (Long Paths)**, **Scripts do PowerShell**, plano de energia, DNS, tempos de tela e suspensão, data/hora, informações do fabricante, **Ajustes do Windows no perfil** (**Ajustes do Windows** e **Remover bloatware**, com busca) e, no grupo **Opções avançadas**, **Num Lock, Caps Lock, Scroll Lock e teclas de aderência**, **Desativar Isolamento de Núcleo**, Windows Terminal, variáveis de ambiente, associações de arquivos e unidades de rede (sem salvar senhas). O nome do computador é escolhido na aba **Windows**; o valor vai para o perfil e **Aplicar neste PC** o usa.
3. **Personalização:** ajusta tema (**Claro**, **Escuro** ou **Sistema**), cor de destaque, transparência (**Não alterar**, **Sim** ou **Não**, como os widgets, a Visão de Tarefas, os segundos do relógio e ocultar a barra), papel de parede (galeria, **Arquivo local** ou **Slideshow (múltiplos)**, com opção **Bloquear alteração**), **Barra de tarefas**, **Explorador de Arquivos**, **Opções avançadas de aparência** (arquivos do sistema, **Finalizar tarefa**, aplicativos fixados no Iniciar, resultados do Bing, efeitos visuais, ícones da Área de Trabalho e pastas do Iniciar) e **Tela de bloqueio** (imagem e desligar dicas e anúncios), com **Prévia da área de trabalho** ao vivo.
4. **Revisar e Aplicar:** mostra os cartões clicáveis de **Sistema e Privacidade** e **Personalização** (a instalação é resumida em **Gerar mídia**) e as opções finais:
   - **Aplicar neste PC agora** (pode ser cancelado em andamento), com a caixa **Aplicar também a novos usuários**, desmarcada por padrão.
   - Atalhos para **Ver histórico** e **Ver logs** da execução.

As exportações (**Exportar `autounattend.xml`**, **Exportar perfil (JSON)** e **Copiar comando FirstLogon**) ficam na aba **Gerar mídia**, em **Exportações**.

## Ajustes do Windows, bloatware e tela de bloqueio

Cada ajuste e cada aplicativo removido aparece como um item próprio no resultado; a falha de um não impede os demais. O que vale para a máquina pede administrador, uma única vez para o lote inteiro; o que é do usuário vale para a **conta que aplicou o perfil** e, se você pedir, também para as [contas criadas depois](#novos-usuários). Alguns itens só valem depois de reiniciar ou de entrar de novo.

Aparecem como aviso, sem alteração ou alterados em parte:

- **Remover o Teams:** os pacotes são removidos, mas o Windows pode proteger a chave que bloqueia a instalação automática do Teams Chat.
- **Área de Trabalho Remota:** não existe no Windows Home.
- **Imagem da tela de bloqueio:** só no Windows Enterprise, Education e Server.
- **Apagar Windows.old:** só a pasta vazia; com conteúdo, use a Limpeza de Disco.
- **Remover os aplicativos fixados no Iniciar** e **pastas do Iniciar:** só no Windows 11. A remoção é uma política de todas as contas, e o Windows pode reaplicá-la, desfazendo o que for fixado depois.
- **Desligar teclas (Num Lock, Caps Lock, Scroll Lock):** se o PC já tem um remapeamento de teclado (`Scancode Map`), ele é mantido.

**Desativar Isolamento de Núcleo** exige reiniciar e não desliga o que estiver travado no firmware (UEFI lock).

**Desativar a Restauração do Sistema** pode apagar os pontos de restauração que já existem na unidade do sistema.

Se você recusar o pedido de administrador, ele não é repetido: os itens seguintes que precisam dele falham, e os do usuário continuam.

Remover um aplicativo não tem volta pelo perfil. Reinstale pelos recursos opcionais do Windows ou pela origem do aplicativo; a própria Microsoft Store está na lista, e sem ela a reinstalação por lá não é possível. O `autounattend.xml` não remove aplicativos nem leva estes ajustes.

## Novos usuários

Com **Aplicar também a novos usuários** marcada (na CLI, `--new-users`), os ajustes de usuário também são gravados no perfil Default do Windows (`C:\Users\Default\NTUSER.DAT`), com um pedido de administrador. Vale para contas criadas **depois**; contas que já existem não mudam. Cada item aparece no resultado como `newUsers:<item>`.

- Ficam gravados no perfil Default: ajustes e remoções do catálogo, dicas da tela de bloqueio, resultados do Bing, teclas de aderência e de bloqueio, bloqueio do papel de parede, política do PowerShell e variáveis de ambiente do usuário.
- São aplicados no **primeiro logon** de cada conta nova, porque o Windows os sobrescreve ao criar a conta: tema, barra de tarefas, Explorador, ícones da Área de Trabalho, pastas do Iniciar, efeitos visuais, estado das teclas, papel de parede (imagem única), sons do sistema, atalho do Edge, Copilot e unidades de rede. Quando há ajuste visual (tema, barra de tarefas ou Explorador), o Explorador reinicia uma vez nesse logon; se outros programas ainda estiverem na fila de primeiro logon, ele não é reiniciado e o ajuste vale a partir da próxima entrada. Falhas ficam em `%TEMP%\WinProvision-NewUser.log` da conta.
- Unidades de rede não levam credenciais: sem uma credencial salva na conta nova, o mapeamento falha.

Não vão para contas novas, e saem como aviso:

- **Apresentação de slides** (e, com ela, o bloqueio do papel de parede).
- **Ocultar a barra de tarefas automaticamente**.
- **Windows Terminal:** o `settings.json` só existe depois que a conta o abre.
- **Widgets:** o ajuste é tentado no primeiro logon, mas o Windows pode recusar.

Desmarcar a caixa não desfaz o que já foi gravado para novos usuários. Reaplicar com ela marcada substitui o script de primeiro logon pelo do último perfil; se ele não tiver nada para o primeiro logon, o script anterior é removido.

## Segurança ao compartilhar perfis

Para que você possa salvar e compartilhar perfis com segurança, o arquivo JSON **não guarda** senhas de usuário ou de rede, chaves de produto, tokens nem imagens embutidas.

## Pela linha de comando

```powershell
# Conferir se um perfil está válido antes de aplicar
winprovision profile validate .\perfil.json

# Simular o que seria alterado neste computador (não muda nada)
winprovision apply .\perfil.json --dry-run

# Aplicar também os ajustes de usuário às contas criadas depois
winprovision apply .\perfil.json --new-users

# Aplicar um perfil local ou salvo em Gist do GitHub
winprovision apply .\perfil.json
winprovision apply gist:0123456789abcdef0123456789abcdef
```

Perfis de versões anteriores (`schemaVersion` 1 ou 2) não são lidos e precisam ser recriados (o arquivo não é apagado). Para instalar programas, use `winprovision collection apply`, que também aplica o perfil (`profile.json`) que estiver na mesma pasta.

O perfil **não vai dentro** do `autounattend.xml`, que cuida só da instalação e do OOBE. Ele segue na pasta `WinProvision\App\` (**Exportações**, na aba **Gerar mídia**, ou `collection export --profile`), aplicada no primeiro logon pela [mídia WinPE própria](instalacao-automatizada-windows.md#mídia-winpe-própria).

> Para detalhes técnicos sobre formatos de arquivo e segurança, consulte [docs/desenvolvimento/provisionamento/perfis-e-fases.md](../../desenvolvimento/provisionamento/perfis-e-fases.md).

## Veja também

- [Instalação automatizada do Windows (`autounattend.xml`)](instalacao-automatizada-windows.md)
- [Microsoft Office (ODT)](microsoft-office.md)
- [Coleção de pacotes](../pacotes/colecoes.md)
- [Referência da CLI](../cli/referencia-cli.md)
