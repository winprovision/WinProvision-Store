# Gerador `autounattend.xml` e mídia (`Provisioning.Unattend`)

O módulo `Provisioning.Unattend` gera arquivos de resposta válidos para o Windows Setup, cobrindo os três passes oficiais em sequência: **`windowsPE` → `specialize` → `oobeSystem`**, além de montar pastas *zero-touch* para pendrive e imagens ISO leves.

Para o guia de uso pela interface e pela CLI, consulte [Instalação automatizada do Windows](../../uso/provisionamento/instalacao-automatizada-windows.md).

## Presets disponíveis

| ID | Descrição |
| :--- | :--- |
| `default` | Instalação por script no disco 0 vazio, conta local `Admin`, remoção recomendada de aplicativos pré-instalados e execução do **WinProvision Store** no primeiro logon. |
| `clean` | Foco em privacidade: remove aplicativos recomendados, desativa sugestões, widgets e pesquisa na web, exibe extensões de arquivo e inicia o Explorador em *Este Computador*. |
| `corporate` | Perfil corporativo: expiração de senha (90 dias), bloqueio de conta configurado, caminhos longos habilitados, atualizações com reinício restrito e **WinProvision Store** no primeiro logon. |
| `vm` | Ambiente de testes/VM: formata o disco 0 sem confirmação, ignora requisitos do Windows 11 e de rede, inclui ferramentas de convidado (VirtualBox, VMware, VirtIO e Parallels) e exibe extensões de arquivo. |

## Recursos técnicos e segurança

- **Codificação de senhas (`UnattendPasswordEncoder`)**: aplica o formato oficial aceito pelo Windows Setup quando `PlainText=false`, codificando em Base64 a string UTF-16LE da senha concatenada ao sufixo do elemento (`Password` ou `AdministratorPassword`). Trata-se de ofuscação de compatibilidade do Setup, não de criptografia.
- **`LabConfig` completo**: quando a opção de ignorar requisitos do Windows 11 está ativa, o arquivo grava as cinco chaves oficiais (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck` e `BypassStorageCheck`) em dois comandos compactos dentro de `windowsPE` para respeitar o limite de tamanho por comando do Setup.
- **Script `pe.cmd` e drivers WinPE**: os drivers adicionais configurados são carregados em duas etapas — primeiro com `drvload.exe` antes da execução do `diskpart` (permitindo enxergar controladoras NVMe/RAID/virtuais durante o particionamento) e depois integrados à imagem instalada com `dism.exe /Add-Driver /Image:W:\` após a aplicação da imagem (`Apply-Image`). Entradas interativas no `pe.cmd` são validadas em arquivo auxiliar sem expansão direta de caracteres especiais do `cmd`.
- **Limpeza de `Wifi.xml`**: perfis Wi-Fi embutidos temporariamente para configuração de rede são removidos após a importação para não permanecerem gravados em disco.
- **Validação e importação anti-XXE**: todo XML gerado ou importado passa pelo `UnattendValidator` e por parser com `DtdProcessing = DtdProcessing.Prohibit` e limite de 5 MB (`UnattendXmlImporter`), bloqueando ataques de entidades externas (XXE). Arquivos gerados pelo **WinProvision Store** são reimportados integralmente; arquivos externos ou editados manualmente são interpretados pelos elementos padrão, emitindo avisos quando necessário.
- **Exportação de planos editáveis**: `winprovision unattend plan` grava um JSON editável omitindo segredos (chave de produto, senhas e XML de Wi-Fi), para que sejam adicionados apenas no momento da geração.

## Mídia de instalação e ISO leve

A geração de mídia *zero-touch* (`UnattendMediaBundleBuilder` / `winprovision unattend bundle`) monta uma estrutura pronta para pendrive de instalação ou gravação em ISO leve (`UnattendIsoWriter`, disponível pela GUI):

```text
<raiz-da-midia>/
├── autounattend.xml
├── pe.cmd                              (quando o modo de script WinPE está ativo)
├── $WinPEDriver$/                      (pastas de drivers locais, quando informadas)
└── WinProvision/
    ├── winprovision-profile.json       (perfil declarativo v2 embutido)
    ├── bundle-manifest.json            (inventário completo com tamanho e SHA-256)
    ├── WinProvision.Store-installer.msi (instalador do aplicativo para o primeiro logon)
    └── <assets>                        (wallpapers, XML do Office e anexos referenciados)
```

O `bundle-manifest.json` registra o caminho relativo, o tamanho em bytes e o hash SHA-256 de cada arquivo exportado. Durante o `FirstLogon`, o instalador configura o **WinProvision Store**, aplica o perfil embutido e aciona a retomada automática caso a conexão com a internet ainda não esteja disponível.

## Referências

- [Perfis declarativos e receitas por fase](perfis-e-fases.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)

## Mídia WinPE própria

`UnattendWinPeMedia` entrega o `pe.cmd`, que vai dentro do `boot.wim`, e um `autounattend.xml` sem comandos no `windowsPE`: o `wpeinit` lê o arquivo e executaria o script uma segunda vez.

### Geração da mídia

O `boot.wim` já com componentes, idioma e fuso fica em cache quando não há drivers injetados. A chave inclui o SHA-256 do `winpe.wim` do ADK e se o pacote `pt-BR` está mesmo disponível, então reparar ou atualizar o ADK gera outro modelo. O arquivo só recebe o nome definitivo depois de copiado por inteiro; um modelo que não monta é descartado e refeito a partir do `winpe.wim`. Falha ao gravar o cache vira aviso.

`/Set-AllIntl` só é usado com `en-US` ou com `pt-BR` instalado na imagem; para outros idiomas mudam apenas os formatos regionais e o teclado. Uma montagem deixada por uma geração interrompida é descartada e, se estiver inacessível, remontada antes de nova tentativa.

Um driver recusado pelo DISM, ou uma pasta de drivers sem `.inf`, vira aviso no resultado e a mídia é gerada assim mesmo. Se o DISM esgotar o tempo nessa etapa, a geração falha, porque a imagem pode ter ficado pela metade.

A imagem local vai para `sources` com o nome de `image.local.fileName` ou, sem ele, como `install` mais a extensão da origem. As partes de um `.swm` são renomeadas em sequência (`install.swm`, `install2.swm`...). São recusados, antes de construir o `boot.wim`, o nome `boot.wim`, uma extensão diferente da origem e `expectedSha256` com `.swm`. O `expectedSha256` de `.wim` e `.esd` é conferido antes da cópia.

Só uma geração roda por vez: a pasta protegida `%ProgramData%\WinProvision-WinPeWork` fica reservada por um arquivo aberto, que o Windows solta mesmo se o processo cair. Sem isso, a limpeza de sobras apagaria a pasta de outra geração. Se a mídia ficou pronta e só a limpeza falhou, o resultado é sucesso com aviso.

### WinProvision no Windows instalado

Com `bootstrap.includeWinProvision`, a interface envia em `BootstrapFiles` o que vai para `WinProvision\` na mídia: o MSI, `winprovision-profile.json` e seus anexos, `offline.zip` e os scripts de `FirstRun\` (`UnattendFirstRunBuilder`). O MSI vem do campo da tela, da pasta extra, da pasta do app ou do release mais recente, com o SHA-256 publicado (`ReleaseInstallerSource`). Sem MSI, a mídia não é gerada.

O campo do perfil também aceita uma coleção de pacotes (`.ubundle` ou `winget export`): `CollectionProfile` a converte num perfil só com `software.packages`. O pacote offline é copiado sem `app/`, `Instalar.cmd` e `LEIA-ME.txt` (`OfflinePackageBuilder.CopyWithoutApplicationAsync`); se a cópia falhar, vai o ZIP original.

O agente copia a pasta para `C:\WinProvision` e `WinPeFirstRunHooks` liga dois gatilhos no Windows aplicado:

| Gatilho | Contexto | O que faz |
| :--- | :--- | :--- |
| `Windows\Setup\Scripts\SetupComplete.cmd` | `SYSTEM`, antes do logon | Instala o MSI e os itens de máquina do `offline.zip`. |
| `FirstLogonCommands` em `Panther\unattend.xml` | Primeiro logon, elevado para administradores | Faz o que o primeiro não fez, instala os itens por usuário do `offline.zip` e aplica o perfil. |

O segundo gatilho existe porque o Windows [desativa o `SetupComplete.cmd` com chave OEM](https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup), exceto no Enterprise e no Server; comandos do arquivo de resposta funcionam com ela. O perfil fica sempre para o logon, porque altera `HKCU`. Um mutex impede que os dois rodem juntos.

Um `SetupComplete.cmd` vindo do `$OEM$` é mantido como `SetupComplete.original.cmd` e chamado em seguida. No arquivo de resposta, o comando entra em primeiro lugar e os demais são renumerados; sem arquivo de resposta, é criado um só com esse comando. Quando o arquivo já traz o trecho do app que aplica um perfil, o script recebe `-SkipProfile`. Falha ao preparar um gatilho vira aviso. Mídias sem a pasta `FirstRun` funcionam como antes.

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

A interface gráfica (`winpe-ui`) lê o arquivo opcional `WinProvision\pe-ui-profile.json` da mídia. Ele muda só o que aparece: nomes das etapas, edições oferecidas (entre as que o catálogo ou a imagem têm) e campos da revisão. O que faltar usa o padrão; um arquivo inválido ou com campo desconhecido é ignorado com aviso. `OsDisk` e `WipedDisks` precisam aparecer sempre.

```json
{
  "schemaVersion": 1,
  "steps": { "system": "Windows" },
  "editions": [ { "id": "Professional", "label": "Pro" } ],
  "reviewRight": [ { "field": "FfuBackup", "when": "FfuEnabled" }, { "field": "FinalAction" } ]
}
```

Campos: `System`, `Language`, `OsDisk`, `WipedDisks`, `KeptDisks`, `AnswerFile`, `Oem`, `Drivers`, `FfuBackup` e `FinalAction`, em `reviewLeft` ou `reviewRight`. Condições (`when`): `Always`, `FfuEnabled`, `OemEnabled`, `DriversPresent` e `DownloadImage`.
