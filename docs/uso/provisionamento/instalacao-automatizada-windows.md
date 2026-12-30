# Instalação automatizada do Windows (`autounattend.xml`)

O **WinProvision Store** ajuda você a gerar o arquivo `autounattend.xml` usado pelo instalador do Windows para automatizar idioma, contas, disco, privacidade e instalação dos seus programas logo na primeira vez que o sistema liga.

## Predefinições

| Interface (**Predefinição**) | CLI (`--preset`) | Indicado para |
| :--- | :--- | :--- |
| **Padrão** | `default` | Uso geral: cria a conta local `Admin`, remove aplicativos pré-instalados recomendados e configura o WinProvision Store no primeiro logon. |
| **Limpo / Privacidade** | `clean` | Foco em privacidade: remove aplicativos recomendados, desativa sugestões, widgets e pesquisa na web, mostra extensões de arquivos e abre o Explorador em *Este Computador*. |
| **Corporativo / TI** | `corporate` | Ambiente de trabalho: regras de expiração e bloqueio de senha, caminhos longos ativados, controle de reinício do Windows Update e WinProvision Store no primeiro logon. |
| **VM / Testes** | `vm` | Máquinas virtuais e testes: ignora requisitos do Windows 11 e de rede, inclui ferramentas de VM (VirtualBox, VMware, VirtIO e Parallels) e mostra extensões de arquivos. |

## Gerar pela interface

1. Ative a extensão **Provisionamento** em **Configurações → Extensões**.
2. Na etapa **Instalação**, escolha uma **Predefinição**, **Idioma**, **Teclado**, **Fuso horário**, **Edição**, **Arquitetura**, **Nome do PC (opcional)**, contas locais em **Gerenciar contas** (incluindo **Login automático** e **Configurar Wi-Fi** se desejar), **Pular requisitos do Windows 11** e **Scripts de implantação**. Você também pode usar **Prévia XML** e **Importar XML**.
3. Na etapa **Sistema e Privacidade**, abra o expansor **Armazenamento** para definir se deseja desativar nomes curtos 8.3 e configurar o arquivo de paginação (aplicados no `specialize`). O disco, as partições e a imagem do Windows são escolhidos pelo Instalador do Windows ou pelo módulo **WinPE**.
4. Na etapa **Revisar e Aplicar**, escolha:
   - **Exportar `autounattend.xml`:** salva o arquivo de resposta, que no primeiro logon aplica a pasta `WinProvision\App\`.
   - **Preparar pendrive / pasta zero-touch:** monta a pasta completa com `autounattend.xml`, perfil, instalador do WinProvision Store, papéis de parede e drivers.
   - **Gerar ISO (`unattend.iso`):** cria uma imagem ISO leve com o mesmo arquivo de resposta *(disponível na interface gráfica)*.

## Primeiro logon

O `autounattend.xml` com o WinProvision faz uma coisa só no primeiro logon: procura a pasta `WinProvision\App\` no disco do sistema e nas demais unidades (o pendrive de instalação, por exemplo), instala o `WinProvision.Store-*.msi` dela se o aplicativo ainda não estiver instalado e roda `winprovision collection apply` nessa pasta. Sem a pasta, nada acontece. Uma janela mostra o andamento e o resumo; fechá-la não cancela a instalação. Se a rede faltar ou o computador reiniciar, a retomada é da própria aplicação da coleção, com a mesma janela. Ela usa uma cópia local da coleção, então o pendrive pode ser retirado depois do primeiro logon.

Para montar a pasta, use **Coleção de pacotes → Exportar WinProvision\App\** ou `winprovision collection export` e copie-a para o pendrive. O XML não muda quando a coleção muda. Os programas e o Office escolhidos na extensão **Provisionamento** não vão dentro do XML. O registro fica em `C:\ProgramData\WinProvision\Logs\unattend-first-logon.log`.

## Pela linha de comando

```powershell
# Ver os modelos disponíveis
winprovision unattend presets

# Salvar um plano JSON editável (sem senhas nem chave de produto)
winprovision unattend plan --preset corporate --out plano.json

# Gerar o arquivo autounattend.xml
winprovision unattend generate --preset clean --language pt-BR --computer-name ESTACAO-01 --out .\unattend

# Validar um arquivo XML já pronto
winprovision unattend validate .\unattend\autounattend.xml

# Preparar pasta completa para pendrive de instalação
winprovision unattend bundle --preset default --profile .\perfil.json --msi .\WinProvision.Store-2.0.0-x64.msi --drivers .\drivers --out E:\
```

Use `--not-autounattend` se quiser gerar o arquivo sem o nome automático `autounattend.xml`. Para todas as opções (edição, idioma, ignorar requisitos do Windows 11), consulte a [Referência da CLI](../cli/referencia-cli.md).

> Para detalhes técnicos sobre segurança, drivers WinPE e estrutura da mídia, consulte [docs/desenvolvimento/provisionamento/unattend-e-midia.md](../../desenvolvimento/provisionamento/unattend-e-midia.md).

## Mídia WinPE própria

A página **WinPE** do aplicativo cria uma mídia que instala o Windows 11 (`x64`) pelo próprio WinProvision, sem passar pelo instalador da Microsoft. Ela é independente da extensão **Provisionamento**, mas pode usar o arquivo de resposta do plano salvo lá.

**Requisitos:** Windows ADK e complemento WinPE (a página mostra o estado e oferece **Instalar ou reparar**), permissão de administrador e, no computador de destino, firmware UEFI. Instalações em BIOS/MBR não são suportadas.

1. Escolha o **Modo de execução**:
   - **Autônomo:** instala sem perguntar. Antes de alterar o disco há uma contagem que pode ser cancelada, e a mesma mídia não reinstala um computador que ela já instalou (proteção que vem ligada).
   - **Interativo:** no WinPE você escolhe o sistema, o disco, o que apagar e os extras, revisa e digita `APAGAR`. O que foi definido no aplicativo serve de valor inicial.
2. Defina a imagem: baixar a oficial durante a instalação (exige internet no destino) ou levar na mídia um arquivo `.esd`, `.wim` ou `.swm` (instala sem internet).
3. Ajuste o que precisar: disco e partições, rede e proxy, arquivo de resposta, `$OEM$`, drivers, backup FFU, proteções e ação ao terminar.
4. Em **Saída da mídia**, escolha pendrive (FAT32 + NTFS), imagem ISO ou pasta e use **Gerar mídia WinPE**. Uma ISO que já existe não é substituída: escolha outro nome ou apague o arquivo antes. Se algum driver não puder ser incluído na inicialização, a mídia é gerada e o resultado mostra um aviso.

> [!WARNING]
> Gerar o pendrive apaga **todo** o conteúdo dele. No computador de destino, a instalação apaga o disco do Windows e, se o escopo de limpeza incluir, outros discos internos. Faça cópia do que precisar antes.

Senhas de proxy e de compartilhamento de rede, se preenchidas, ficam em texto claro na mídia. Se a instalação falhar, a tela do WinPE diz o que aconteceu com o disco, permite tentar de novo e salvar os registros em `WinProvision\Logs` no volume escolhido. Numa instalação concluída, os registros ficam em `C:\Windows\Panther`.

## Veja também

- [Perfis de provisionamento](perfis-de-provisionamento.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)
