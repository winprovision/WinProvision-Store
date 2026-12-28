# Instalação automatizada do Windows (`autounattend.xml`)

O **WinProvision Store** ajuda você a gerar o arquivo `autounattend.xml` usado pelo instalador do Windows para automatizar idioma, contas, disco, privacidade e instalação dos seus programas logo na primeira vez que o sistema liga.

## Predefinições

| Interface (**Predefinição**) | CLI (`--preset`) | Indicado para |
| :--- | :--- | :--- |
| **Padrão** | `default` | Uso geral: instala no disco 0 vazio, cria a conta local `Admin`, remove aplicativos pré-instalados recomendados e configura o WinProvision Store no primeiro logon. |
| **Limpo / Privacidade** | `clean` | Foco em privacidade: remove aplicativos recomendados, desativa sugestões, widgets e pesquisa na web, mostra extensões de arquivos e abre o Explorador em *Este Computador*. |
| **Corporativo / TI** | `corporate` | Ambiente de trabalho: regras de expiração e bloqueio de senha, caminhos longos ativados, controle de reinício do Windows Update e WinProvision Store no primeiro logon. |
| **VM / Testes** | `vm` | Máquinas virtuais e testes: formata o disco 0 sem perguntar, ignora requisitos do Windows 11 e de rede, inclui ferramentas de VM (VirtualBox, VMware, VirtIO e Parallels) e mostra extensões de arquivos. |

## Gerar pela interface

1. Ative a extensão **Provisionamento** em **Configurações → Extensões**.
2. Na etapa **Instalação**, escolha uma **Predefinição**, **Idioma**, **Teclado**, **Fuso horário**, **Edição**, **Arquitetura**, **Nome do PC (opcional)**, contas locais em **Gerenciar contas** (incluindo **Login automático** e **Configurar Wi-Fi** se desejar), **Pular requisitos do Windows 11** e **Scripts de implantação**. Você também pode usar **Prévia XML** e **Importar XML**.
3. Na etapa **Disco e WinPE**, defina **Modo de particionamento** (*Perguntar* ou *Automático*), com a proteção opcional **Somente um disco vazio**, e inclua drivers extras em **Drivers do WinPE (opcional)** se necessário.
4. Na etapa **Revisar e Aplicar**, escolha:
   - **Exportar `autounattend.xml`:** salva apenas o arquivo de resposta.
   - **Preparar pendrive / pasta zero-touch:** monta a pasta completa com `autounattend.xml`, perfil, instalador do WinProvision Store, papéis de parede e drivers.
   - **Gerar ISO (`unattend.iso`):** cria uma imagem ISO leve com os arquivos de resposta e o perfil *(disponível na interface gráfica)*.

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

Use `--not-autounattend` se quiser gerar o arquivo sem o nome automático `autounattend.xml`. Para todas as opções (edição, idioma, ignorar requisitos do Windows 11, perguntar disco), consulte a [Referência da CLI](../cli/referencia-cli.md).

> Para detalhes técnicos sobre segurança, drivers WinPE e estrutura da mídia, consulte [docs/desenvolvimento/provisionamento/unattend-e-midia.md](../../desenvolvimento/provisionamento/unattend-e-midia.md).

## Mídia WinPE própria

A página **WinPE** do aplicativo cria uma mídia que instala o Windows 11 (`x64`) pelo próprio WinProvision, sem passar pelo instalador da Microsoft. Ela é independente da extensão **Provisionamento**, mas pode usar o arquivo de resposta do plano salvo lá.

**Requisitos:** Windows ADK e complemento WinPE (a página mostra o estado e oferece **Instalar ou reparar**), permissão de administrador e, no computador de destino, firmware UEFI. Instalações em BIOS/MBR não são suportadas.

1. Escolha o **Modo de execução**:
   - **Autônomo:** instala sem perguntar. Antes de alterar o disco há uma contagem que pode ser cancelada, e a mesma mídia não reinstala um computador que ela já instalou (proteção que vem ligada).
   - **Interativo:** no WinPE você escolhe o sistema, o disco, o que apagar e os extras, revisa e digita `APAGAR`. O que foi definido no aplicativo serve de valor inicial.
2. Defina a imagem: baixar a oficial durante a instalação (exige internet no destino) ou levar na mídia um arquivo `.esd`, `.wim` ou `.swm` (instala sem internet).
3. Ajuste o que precisar: disco e partições, rede e proxy, arquivo de resposta, `$OEM$`, drivers, backup FFU, proteções e ação ao terminar.
4. Em **Arquivo de resposta, `$OEM$`, drivers e pacotes**, deixe marcado **Instalar o WinProvision no Windows novo** para já encontrar o app pronto. Nenhum campo é obrigatório:
   - **Instalador:** em branco, usa o `.msi` que estiver ao lado do app ou baixa a versão mais recente ao gerar a mídia. No computador de destino, o app é instalado sem internet.
   - **Perfil de provisionamento ou coleção de pacotes:** o `.json` de **Exportar perfil (JSON)** ou a coleção exportada em **Coleção de pacotes** (`.ubundle` ou `.json`), aplicado no primeiro logon. Da coleção entram os pacotes do WinGet, do Chocolatey e da Microsoft Store, sempre na versão mais recente e com o escopo escolhido; os demais ficam de fora e aparecem num aviso. Programas do perfil são baixados; sem internet, ficam para quando a rede conectar. Se o arquivo de resposta já aplica um perfil, vale o dele.
   - **Pacote offline:** o `.zip` de **Exportar para uso offline**, instalado sem internet. A cópia do app que vem no ZIP não vai para a mídia, que já leva o instalador. Instaladores sem assinatura digital são pulados, a menos que você marque **Executar instaladores sem assinatura digital**.
5. Em **Saída da mídia**, escolha pendrive (FAT32 + NTFS), imagem ISO ou pasta e use **Gerar mídia WinPE**. Uma ISO que já existe não é substituída: escolha outro nome ou apague o arquivo antes. Se algum driver não puder ser incluído na inicialização, a mídia é gerada e o resultado mostra um aviso.

> [!WARNING]
> Gerar o pendrive apaga **todo** o conteúdo dele. No computador de destino, a instalação apaga o disco do Windows e, se o escopo de limpeza incluir, outros discos internos. Faça cópia do que precisar antes.

Senhas de proxy e de compartilhamento de rede, se preenchidas, ficam em texto claro na mídia. Se a instalação falhar, a tela do WinPE diz o que aconteceu com o disco, permite tentar de novo e salvar os registros em `WinProvision\Logs` no volume escolhido. Numa instalação concluída, os registros ficam em `C:\Windows\Panther`.

O app é instalado antes da tela de logon. Em computadores com chave OEM, o Windows ignora essa etapa (exceto no Enterprise) e a instalação acontece no primeiro logon, que precisa ser de uma conta administradora. O registro fica em `C:\ProgramData\WinProvision\Logs\first-run.log` e o do perfil em `unattend-first-logon.log`, na mesma pasta. Os arquivos usados permanecem em `C:\WinProvision` e podem ser apagados depois.

## Veja também

- [Perfis de provisionamento](perfis-de-provisionamento.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)
