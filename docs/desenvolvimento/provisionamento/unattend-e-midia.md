# Gerador `autounattend.xml` e mídia (`Provisioning.Unattend`)

O módulo `Provisioning.Unattend` gera arquivos de resposta válidos para o Windows Setup, cobrindo os três passes oficiais em sequência: **`windowsPE` → `specialize` → `oobeSystem`**.

Para o guia de uso pela interface e pela CLI, consulte [Instalação automatizada do Windows](../../uso/provisionamento/instalacao-automatizada-windows.md).

## Presets disponíveis

| ID | Descrição |
| :--- | :--- |
| `default` | Conta local `Admin`, remoção recomendada de aplicativos pré-instalados e execução do **WinProvision Store** no primeiro logon. |
| `clean` | Foco em privacidade: remove aplicativos recomendados, desativa sugestões, widgets e pesquisa na web, exibe extensões de arquivo e inicia o Explorador em *Este Computador*. |
| `corporate` | Perfil corporativo: expiração de senha (90 dias), bloqueio de conta configurado, caminhos longos habilitados, atualizações com reinício restrito e **WinProvision Store** no primeiro logon. |
| `vm` | Ambiente de testes/VM: ignora requisitos do Windows 11 e de rede e exibe extensões de arquivo. |

## Recursos técnicos e segurança

- **Codificação de senhas (`UnattendPasswordEncoder`)**: aplica o formato oficial aceito pelo Windows Setup quando `PlainText=false`, codificando em Base64 a string UTF-16LE da senha concatenada ao sufixo do elemento (`Password` ou `AdministratorPassword`). Trata-se de ofuscação de compatibilidade do Setup, não de criptografia.
- **`LabConfig` completo**: quando a opção de ignorar requisitos do Windows 11 está ativa, o arquivo grava as cinco chaves oficiais (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck` e `BypassStorageCheck`) em dois comandos compactos dentro de `windowsPE` para respeitar o limite de tamanho por comando do Setup.
- **Limpeza de `Wifi.xml`**: perfis Wi-Fi embutidos temporariamente para configuração de rede são removidos após a importação para não permanecerem gravados em disco.
- **Validação e importação anti-XXE**: todo XML gerado ou importado passa pelo `UnattendValidator` e por parser com `DtdProcessing = DtdProcessing.Prohibit` e limite de 5 MB (`UnattendXmlImporter`), bloqueando ataques de entidades externas (XXE). Arquivos gerados pelo **WinProvision Store** são reimportados integralmente; arquivos externos ou editados manualmente são interpretados pelos elementos padrão, emitindo avisos quando necessário.
- **Nomes 8.3 e arquivo de paginação no `specialize`:** `Disable8Dot3Names`, `PagingFile`, `PagingInitialMb` e `PagingMaximumMb` ficam em `UnattendSystemSection` e são aplicados pelo próprio XML no pass `specialize`, independentemente do modo WinPE.
- **Exportação de planos editáveis**: `winprovision unattend plan` grava um JSON editável omitindo segredos (chave de produto, senhas e XML de Wi-Fi), para que sejam adicionados apenas no momento da geração.

## Primeiro logon

O módulo grava só o arquivo de resposta; a mídia é do **WinPE** (ou o pendrive oficial do Windows) e a pasta `WinProvision\App\` é do **App** (`winprovision collection export`), que pode levar também o `profile.json` e as imagens dele. Durante o `FirstLogon`, o script procura essa pasta no disco do sistema e nas demais unidades, instala o MSI dela se preciso e roda só `winprovision collection apply <pasta> --yes` (`UnattendFirstLogonBuilder`); sem a pasta, não faz nada. A retomada após reinício ou falta de rede é do App (`CollectionResumePlanner`).

## Referências

- [Perfis declarativos](perfis-e-fases.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)

## Mídia WinPE própria

A mídia WinPE própria é gerada pelo módulo `Extensions.WinPe`, com `winpe-config.json` (`schemaVersion: 2`) e `winpe-manifest.json` em `WinProvision\WinPE\`, `autounattend.xml` em `WinProvision\Unattend\` e os arquivos do app em `WinProvision\App\`. Quando o arquivo de resposta vem do Provisionamento, ele é gerado sem o pass `windowsPE` para evitar execução dupla pelo `wpeinit`.

### WinProvision no Windows instalado

A pasta App levada na mídia (campo **Pasta App do WinProvision para o Windows novo**, `bootstrapSourceDirectory`) precisa ter o `WinProvision.Store-*.msi`; sem ele a mídia não é gerada. Depois de aplicar a imagem, o agente copia `WinProvision\App\` para `C:\WinProvision\App` (falha na cópia é falha da instalação), grava `Windows\Setup\Scripts\WinProvisionFirstRun.ps1` e liga dois gatilhos (`WinPeFirstRunHooks`):

| Gatilho | Contexto | O que faz |
| :--- | :--- | :--- |
| `Windows\Setup\Scripts\SetupComplete.cmd` | `SYSTEM` | Só instala o MSI. |
| `FirstLogonCommands` em `Panther\unattend.xml` | Primeiro logon, elevado para administradores | Instala o MSI se faltar, roda `collection apply C:\WinProvision\App --yes --new-users` e abre o aplicativo sem elevação (tarefa temporária `WinProvision Open App`). |

O segundo gatilho existe porque o Windows [ignora o `SetupComplete.cmd`](https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup) com chave OEM, exceto no Enterprise e no Server. Um `SetupComplete.cmd` do `$OEM$` é chamado depois do nosso, e os comandos do arquivo de resposta são mantidos, e o do WinProvision entra como `Order` 1 nos [`FirstLogonCommands`](https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands). Sem arquivo de resposta, é criado um só com esse comando, para o OOBE continuar perguntando tudo. O trecho `# WinProvision zero-touch` que o Unattend embute é retirado, para haver um disparo só.

Um arquivo de trava impede duas instalações do MSI ao mesmo tempo. Se a instalação falhar no primeiro logon, uma mensagem aparece na tela; os registros ficam em `C:\ProgramData\WinProvision\Logs\first-run.log` e `first-run-msi-*.log`.

### Geração da mídia

O `boot.wim` já com componentes e idioma fica em cache (chave `v3`) quando não há drivers injetados. A chave inclui o SHA-256 do `winpe.wim` do ADK e se o pacote `pt-BR` está mesmo disponível, então reparar ou atualizar o ADK gera outro modelo. O arquivo só recebe o nome definitivo depois de copiado por inteiro; um modelo que não monta é descartado e refeito a partir do `winpe.wim`. Falha ao gravar o cache vira aviso.

`/Set-AllIntl` só é usado com `en-US` ou com `pt-BR` instalado na imagem; para outros idiomas mudam apenas os formatos regionais e o teclado. Uma montagem deixada por uma geração interrompida é descartada e, se estiver inacessível, remontada antes de nova tentativa.

Um driver recusado pelo DISM, ou uma pasta de drivers sem `.inf`, vira aviso no resultado e a mídia é gerada assim mesmo. Se o DISM esgotar o tempo nessa etapa, a geração falha, porque a imagem pode ter ficado pela metade.

A imagem local vai para `sources` com o nome de `image.local.fileName` ou, sem ele, como `install` mais a extensão da origem. As partes de um `.swm` são renomeadas em sequência (`install.swm`, `install2.swm`...). São recusados, antes de construir o `boot.wim`, o nome `boot.wim`, uma extensão diferente da origem e `expectedSha256` com `.swm`. O `expectedSha256` de `.wim` e `.esd` é conferido antes da cópia.

Só uma geração roda por vez: a pasta protegida `%ProgramData%\WinProvision-WinPeWork` fica reservada por um arquivo aberto, que o Windows solta mesmo se o processo cair. Sem isso, a limpeza de sobras apagaria a pasta de outra geração. Se a mídia ficou pronta e só a limpeza falhou, o resultado é sucesso com aviso.

### Modo interativo e perfil da interface

Na página **WinPE** do app, o modo é a primeira escolha. No interativo, origem, versão, idioma, edição e escopo de limpeza são só valores iniciais, e as opções que o WinPE ignora (política e desempate de disco, mídia desconhecida, disco vazio, contagem e pausa antes de apagar) ficam ocultas e são gravadas com o padrão.

No modo interativo a pessoa escolhe no WinPE o sistema (baixar ou imagem local, versão, idioma e edição), o disco, o que apagar e os extras, pode voltar um passo por vez e atualizar os discos até a revisão e só apaga depois de digitar `APAGAR`. As travas de reinstalação e de disco vazio valem para o modo autônomo; no interativo, a instalação anterior pela mesma mídia vira aviso no disco. Depois de uma falha, a interface permite tentar de novo: os discos são sondados outra vez, uma `WP_STAGE` válida é retomada e um backup FFU já feito não se repete.

Versão, idioma e edição do download vêm do catálogo oficial; a imagem local mostra as edições que ela contém. A rede só é testada quando o catálogo é consultado, então a imagem local continua disponível sem internet. Na tela de extras aparece só o que a mídia tem (backup FFU, arquivo de resposta, `$OEM$` e drivers para o Windows instalado), além da ação ao terminar. No assistente de terminal (`winpe-agent` sem a interface), só a edição do download é perguntada e os extras ficam como a mídia os definiu.

No modo interativo, a primeira tela abre enquanto os drivers da mídia carregam; o topo mostra o estado deles e o da rede. A sondagem dos discos e o que usa a rede esperam os drivers terminarem. A rede só é testada de antemão quando a mídia está configurada para baixar a imagem.

O andamento segue a ordem do plano. Enquanto as partições são alteradas, a instalação não pode ser cancelada. Numa falha, a tela mostra o motivo e o que aconteceu com o disco, guarda a mensagem completa em "Detalhes técnicos" e copia os registros para o volume escolhido, em `WinProvision\Logs`.

Depois de cada alteração no disco, o motor relê os discos até confirmar as partições e as letras esperadas, inclusive a partição EFI, por até 10 tentativas com intervalo de 1 segundo, porque o Windows monta os volumes de forma assíncrona. O bloqueio dos volumes antigos antes da exclusão seletiva também é repetido, 10 vezes a cada 500 ms. A criação do pendrive usa a mesma espera.

Quando o `diskpart` falha em um script que começa em `CLEAN` (disco do Windows ou de dados), o motor confere de novo o número de série, o modelo e o tamanho do disco e repete o script, até 3 tentativas no total. Tempo esgotado e scripts que encolhem ou preservam partições não são repetidos.

Quando a mídia inicia de novo e encontra uma `WP_STAGE` íntegra, a instalação continua a partir dela, sem baixar a imagem outra vez. Isso vale também quando a energia caiu depois de apagar as partições antigas e antes de criar as novas, caso em que só a `WP_STAGE` resta no disco. A imagem e o `stage-state.json` são descarregados do cache para o disco antes de apagar qualquer partição. Uma `WP_STAGE` que não pode ser aproveitada gera um aviso com o motivo.

O espaço antes da `WP_STAGE` precisa comportar EFI, MSR e 20 GiB para o Windows. O planejador descarta partições que não atendem e o motor confere a posição real antes de apagar qualquer partição. Em discos com setor nativo de 4 KB, a partição EFI tem no mínimo 300 MB: um valor menor é elevado e a revisão mostra um aviso.

Se a remoção da `WP_STAGE`, a extensão do volume ou a criação da Recovery falhar depois de o Windows ter sido aplicado, e o volume do Windows continuar presente, a instalação prossegue até a inicialização e termina com um aviso. Nesse caso o `winre.wim` fica em `Windows\System32\Recovery`.

A interface gráfica (`winpe-ui`) lê o arquivo opcional `WinProvision\WinPE\pe-ui-profile.json` da mídia. Ele muda só o que aparece: nomes das etapas, edições oferecidas (entre as que o catálogo ou a imagem têm) e campos da revisão. O que faltar usa o padrão; um arquivo inválido ou com campo desconhecido é ignorado com aviso. `OsDisk` e `WipedDisks` precisam aparecer sempre.

```json
{
  "schemaVersion": 1,
  "steps": { "system": "Windows" },
  "editions": [ { "id": "Professional", "label": "Pro" } ],
  "reviewRight": [ { "field": "FfuBackup", "when": "FfuEnabled" }, { "field": "FinalAction" } ]
}
```

Campos: `System`, `Language`, `OsDisk`, `WipedDisks`, `KeptDisks`, `AnswerFile`, `Oem`, `Drivers`, `FfuBackup` e `FinalAction`, em `reviewLeft` ou `reviewRight`. Condições (`when`): `Always`, `FfuEnabled`, `OemEnabled`, `DriversPresent` e `DownloadImage`.
