# Instalação automatizada do Windows (`autounattend.xml`)

O **WinProvision Store** gera o arquivo `autounattend.xml` usado pelo instalador do Windows. Ele cuida **só da instalação e do OOBE**: idioma, teclado, fuso, edição, chave, nome do computador, arquitetura, requisitos do Windows 11 e de rede, bloqueio da criptografia automática do dispositivo (BitLocker), contas e logon automático, Wi-Fi, configurações expressas, arquivo de paginação, nomes 8.3, políticas de senha e de bloqueio e scripts de implantação. Ajustes do Windows, aparência, remoção de aplicativos e programas são aplicados pelo aplicativo, com o [perfil](perfis-de-provisionamento.md) e a coleção.

## Predefinições

| Interface (**Predefinição**) | CLI (`--preset`) | Indicado para |
| :--- | :--- | :--- |
| **Padrão** | `default` | Uso geral: conta local `Admin`, configurações expressas desativadas e criptografia automática do dispositivo (BitLocker) impedida. |
| **Corporativo / TI** | `corporate` | Ambiente de trabalho: expiração de senha (90 dias) e bloqueio de conta. |
| **VM / Testes** | `vm` | Máquinas virtuais e testes: ignora requisitos do Windows 11 e de rede e a tela de Wi-Fi. |

## Gerar pela interface

1. Abra **Provisionamento** na barra lateral e a aba **Windows**.
2. Escolha uma **Predefinição**, **Idioma**, **Teclado**, **Fuso horário**, **Edição**, **Arquitetura**, **Nome do PC (opcional)**, contas locais em **Gerenciar contas** (incluindo **Login automático** e **Configurar Wi-Fi** se desejar), **Privacidade expressa**, **Pular requisitos do Windows 11** e **Prevenir criptografia BitLocker automática** (em **Requisitos e modo offline**). O grupo **Avançado** reúne a origem do arquivo de resposta, o SHA-256 esperado, **Ocultar janelas do PowerShell**, o nome `notautounattend.xml`, o **Armazenamento** e os **Scripts de implantação**. Use **Prévia XML** para conferir o arquivo.

   Com contas locais, a primeira é sempre administradora, e o Windows entra uma vez sozinho como ela (ou como o `Administrator` interno, se você escolher).
3. Em **Avançado**, na parte **Armazenamento**, defina se deseja desativar nomes curtos 8.3 e configurar o arquivo de paginação (aplicados no `specialize`). O disco, as partições e a imagem do Windows são escolhidos pelo Instalador do Windows ou pela **mídia WinPE**.
4. Na aba **Gerar mídia**, expanda **Exportações** e use:
   - **Exportar `autounattend.xml`:** salva o arquivo de resposta.

## App e perfil no computador instalado

O `autounattend.xml` não instala o WinProvision nem aplica o perfil. Quem faz isso é a [mídia WinPE própria](#mídia-winpe-própria), que leva a pasta `WinProvision\App\`. Uma mídia da Microsoft só com o `autounattend.xml` instala apenas o Windows.

## Pela linha de comando

```powershell
# Ver os modelos disponíveis
winprovision unattend presets

# Salvar um plano JSON editável (sem senhas nem chave de produto)
winprovision unattend plan --preset corporate --out plano.json

# Gerar o arquivo autounattend.xml
winprovision unattend generate --preset default --language pt-BR --computer-name ESTACAO-01 --out .\unattend

# Validar um arquivo XML já pronto
winprovision unattend validate .\unattend\autounattend.xml
```

Use `--not-autounattend` se quiser gerar o arquivo sem o nome automático `autounattend.xml`. Para todas as opções (edição, idioma, ignorar requisitos do Windows 11), consulte a [Referência da CLI](../cli/referencia-cli.md).

> Para detalhes técnicos sobre segurança e sobre a mídia WinPE, consulte [docs/desenvolvimento/provisionamento/unattend-e-midia.md](../../desenvolvimento/provisionamento/unattend-e-midia.md).

## Mídia WinPE própria

A página **Provisionamento** separa a configuração do sistema de instalação (aba **WinPE**) da conferência e geração (aba **Gerar Mídia**). O seletor único no topo define **Sistema**, **Versão** e **Edição** para todas as abas (somente `x64`): **Windows 11** (`24H2`, `25H2` ou `26H2` — padrão na versão mais recente para PCs em geral) ou **Windows 10** (`22H2`). O suporte padrão do Windows 10 22H2 encerrou em 14/10/2025 (ESU e LTSC seguem calendários próprios). A mídia gerada grava um snapshot da lista de versões (`WinProvision\WinPE\windows-releases.json`) e o `winpe-config.json` (`schemaVersion: 3`, sem leitura de versões anteriores), para funcionar no WinPE sem depender do GitHub.

Na seção **Imagem do Windows e localidade** da aba **WinPE**, há três origens: **Baixar no WinPE** (baixa durante a instalação), **Baixar e incluir na mídia** (baixa para `%LocalAppData%\WinProvision\Cache\WindowsImages`, antes do UAC, grava em `sources\install.esd` fora do `boot.wim`, inclui a imagem no tamanho estimado e oferece botões para **Abrir pasta** e **Limpar cache**) e **Usar arquivo local** (`.esd`, `.wim` ou `.swm`). Para arquivos ou ISOs de 4 GB ou mais, o destino deve ser NTFS ou exFAT (no pendrive USB a partição de dados já é NTFS; recomenda-se 16 GB ou mais).

Na aba **WinPE** ficam o estado do Windows ADK, **Carregar/Salvar config**, o modo de execução, a origem da imagem (download ESD ou arquivo local), idioma e teclado (com opção de seguir o Arquivo de Resposta), disco e partições, rede/proxy/NTP, a seção única de **`$OEM$`, drivers e pacotes MSU** (incluindo injetar drivers no `boot.wim`), backup FFU, proteções e opções da imagem WinPE. O controle de `$OEM$` fica só nessa aba: quando ligado com uma pasta escolhida, o `autounattend.xml` gerado também sai com `UseConfigurationSet = true`.

Na aba **Gerar Mídia**, quatro cartões (**WinPE**, **Arquivo de Resposta**, **Configurações** e **Programas**) mostram o resumo com o botão **Editar**, e a linha com erro fica marcada; abaixo delas, **Exportações avulsas**. À direita ficam a **Saída da mídia** (pendrive, ISO ou pasta) e o cartão **Instalador MSI e pasta App** (com expansor opcional para pasta App manual). Abaixo do instalador aparece o que impede gerar; o rodapé mostra o tamanho estimado e o botão **Gerar mídia**.

**Requisitos:** Windows ADK e complemento WinPE (a aba mostra o estado e oferece **Instalar ou reparar**), permissão de administrador e, no computador de destino, firmware UEFI. Instalações em BIOS/MBR não são suportadas.

1. Escolha o **Modo de execução**:
   - **Autônomo:** instala sem perguntar. Antes de alterar o disco há uma contagem que pode ser cancelada, e a mesma mídia não reinstala um computador que ela já instalou (proteção que vem ligada).
   - **Interativo:** no WinPE você escolhe o sistema, o disco, o que apagar, os extras e a ação final, revisa e digita `APAGAR`. O aplicativo mostra só o que o WinPE não pergunta: versão e edição aparecem no seletor apenas quando a imagem vai incluída na mídia, e a limpeza, o disco do Windows, o índice da edição e a ação final ficam ocultos.
2. Defina a imagem: baixar a oficial durante a instalação (exige internet no destino) ou levar na mídia um arquivo `.esd`, `.wim` ou `.swm` (instala sem internet).
3. Ajuste o que precisar: disco e partições, rede e proxy, arquivo de resposta, `$OEM$`, drivers, backup FFU, proteções e ação ao terminar. Em **Origem e integridade**, a origem é **Automático** (o que está montado na aba), **Importar** (abre o Explorer) ou **Nenhum**. Um XML importado é conferido ao ser escolhido e antes de gerar a mídia: passes de configuração, arquitetura dos componentes, ordem e tamanho dos comandos, codificação das senhas e contas. Erros bloqueiam a geração. Os ajustes dentro de cada componente não são conferidos; isso só o Windows SIM faz, com o catálogo da imagem.
4. Em **Saída da mídia**, escolha pendrive (FAT32 + NTFS), imagem ISO ou pasta e use **Gerar mídia**, no rodapé. Uma ISO que já existe não é substituída: escolha outro nome ou apague o arquivo antes. Se algum driver não puder ser incluído na inicialização, a mídia é gerada e o resultado mostra um aviso.

> [!WARNING]
> Gerar o pendrive apaga **todo** o conteúdo dele. No computador de destino, a instalação apaga o disco do Windows e, se o escopo de limpeza incluir, outros discos internos. Faça cópia do que precisar antes.

### WinProvision no Windows novo

Para o computador instalado já sair com o WinProvision, **Gerar mídia** monta a pasta `WinProvision\App\` sozinho quando há o que levar:

- o perfil aberto na aba **Configurações**, se tiver alguma alteração (o perfil escolhido na aba **Programas** não vale aqui);
- a coleção (a aberta no app ou a de um arquivo) e o Office (os aplicativos marcados na página Office ou um `office.xml`) da aba **Programas**. Em **Programas**, na aba **Gerar mídia**, escolha **Online** (padrão) ou **Offline** (veja abaixo);
- o MSI escolhido em **Exportações**. Sem escolha, o da [release oficial no GitHub](https://github.com/winprovision/WinProvision-Store/releases) com a mesma versão do aplicativo em execução, conferido pelo SHA-256 publicado nela. Se não der para obtê-lo, a mídia não é gerada. Até a versão 2.0.0 não há download, porque essa release não aplica a pasta App: escolha o MSI em **Exportações**.

Sem perfil alterado, coleção nem Office, a mídia sai sem a pasta App. Um perfil escolhido só na aba **Programas** não vai, e a tela avisa.

- **Online:** a mídia leva a lista de pacotes e o Windows novo os baixa na instalação. Se a coleção escolhida for um `.zip` offline, vai só a lista dele, sem os instaladores.
- **Offline:** os pacotes são baixados ao gerar e vão na mídia em `collection.zip` (um `.zip` já escolhido vai como está). Se algum pacote ou dependência não puder ser baixado, a coleção não tiver pacotes ou faltar espaço em disco, a mídia não é gerada (versão diferente da pedida não impede); dá para cancelar durante o download. O Office não vai no modo offline e é baixado durante a instalação. Os instaladores offline não entram no tamanho estimado. Pacotes que não são do WinGet e não têm assinatura digital são recusados na instalação offline (veja [Pacotes offline](../pacotes/pacotes-offline.md)).

Com **Offline** e imagem local, a mídia sai sem **Testar conectividade de rede antes de formatar discos** (e, portanto, sem sincronizar o relógio no WinPE), mesmo com a opção marcada; a escolha continua na tela e no JSON exportado. O teste continua quando há uma pasta App escolhida à mão (ela pode levar uma coleção online), quando a imagem é baixada durante a instalação ou quando o backup FFU vai para um compartilhamento de rede (os endereços de teste padrão exigem internet). O Office continua precisando de internet no Windows novo, e a configuração inicial do Windows (OOBE) pode exigir rede sem a opção **Instalar sem internet** da aba **Windows**.

Uma pasta informada em **Pasta App do WinProvision para o Windows novo** (seção 4) tem prioridade e vai no lugar do que está nas abas. Ela pode ser montada em **Exportações**, no topo da aba **Gerar mídia**. Sem o MSI na pasta, ou se a pasta for um link ou junção (a cópia não os segue), a mídia não é gerada.

No primeiro logon do computador instalado, com ou sem arquivo de resposta e também em máquinas com chave OEM, o WinProvision é instalado, aplica a pasta (valendo também para novos usuários) e é aberto. Se a instalação do aplicativo falhar, uma mensagem aparece na tela e o registro fica em `C:\ProgramData\WinProvision\Logs\first-run.log`. A primeira conta precisa ser de administrador: se não for, nada da pasta é instalado e a instalação continua no logon de um administrador. Com o aplicativo já instalado, a tela avisa, oferece **Sair da conta** e pede o UAC uma vez para registrar essa continuação. Sem o aplicativo (chave OEM), a conta comum vê só uma caixa de mensagem, e o logon de um administrador mostra um aviso e pede o UAC para instalar e aplicar a pasta; se o UAC for recusado, o pedido volta no próximo logon de administrador.

#### Tela do primeiro logon

A aplicação começa sozinha, logo depois que a área de trabalho aparece, numa tela cheia, **Preparando seu computador**, no idioma do Windows. Ela mostra quantos itens já foram concluídos, as etapas **Preparação**, **Configurações**, **Programas** e **Resumo** (etapa sem itens não aparece) e o andamento de cada item, com até 3 tentativas. Sem internet, os itens ficam em **Aguardando** e a instalação retoma sozinha.

Como a tela é aberta por uma tarefa agendada, no primeiro minuto ela mesma busca o primeiro plano, o que fecha o menu Iniciar que o Windows 11 abre no primeiro logon. Ela só o toma da barra, do Iniciar e da pesquisa, nunca de outro programa. Se o Windows recusar, ela sobe acima da barra de tarefas sem tomar o foco, e um clique nela a ativa.

Para o menu Iniciar nem abrir, a mídia com a pasta App grava `StartShownOnUpgrade = 1` no perfil Default do Windows aplicado. A Microsoft não documenta esse valor ([fonte da comunidade](https://oofhours.com/2024/04/27/new-tweak-added-to-autopilot-branding/)). Ele é apagado do perfil Default e da conta cerca de um minuto depois que a área de trabalho aparece ou, se a preparação ainda estiver em andamento, quando ela termina, mesmo que falhe. Numa conta administradora, se o computador reiniciar antes, sai no logon seguinte. Um valor que já estava na imagem não é alterado. Numa conta comum há uma única tentativa, que o apaga só da conta; o do perfil Default sai na limpeza de inicialização registrada pelo `SetupComplete` e, onde o Windows não o executa (chave OEM) e nenhum administrador entra pela preparação, continua lá.

No fim, o resumo diz se o computador está pronto, pede para reiniciar (**Reiniciar agora** ou **Depois**) ou lista as falhas, com **Tentar de novo**. O computador só reinicia pelo botão. **Minimizar** e **Concluir** não cancelam nem desfazem nada, e **Ver log** abre o registro. O WinProvision Store é aberto por trás da tela. A retomada depois de um reinício ou da volta da rede usa a mesma tela. Se o computador reiniciar no meio, ela continua no próximo logon.

O Windows não pergunta se o computador pode ser descoberto na rede: ela fica como pública, sem descoberta.

Senhas de proxy e de compartilhamento de rede, se preenchidas, ficam em texto claro na mídia. Se a instalação falhar, a tela do WinPE diz o que aconteceu com o disco, permite tentar de novo e salvar os registros em `WinProvision\Logs` no volume escolhido. Numa instalação concluída, os registros ficam em `C:\Windows\Panther`.

## Veja também

- [Perfis de provisionamento](perfis-de-provisionamento.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)
