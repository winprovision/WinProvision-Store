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

## Veja também

- [Perfis de provisionamento](perfis-de-provisionamento.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)
