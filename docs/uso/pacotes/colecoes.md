# Coleção de pacotes

A página **Coleção de pacotes** permite montar, salvar e reaproveitar listas de programas para instalar tudo em outro computador — ideal após formatar ou para padronizar estações de trabalho.

Os formatos suportados são **`.ubundle`** e **`.json` do WinGet** (até 16 MB).

## Criar, abrir e salvar coleções

1. Abra **Coleção de pacotes** (ou pressione `Ctrl+4`).
2. Adicione itens a partir de **Descobrir pacotes** ou **Pacotes instalados** (usando **Adicionar seleção à coleção**), ou abra um arquivo existente pelo botão **Abrir** (ou abrindo o `.ubundle` diretamente com o aplicativo).
3. Use a barra de ferramentas para:
   - **Novo:** começar uma coleção vazia.
   - **Salvar como:** gravar em `.ubundle` ou `.json` (mostrando o arquivo no Explorador ao terminar).
   - **Criar script `.ps1`:** gerar um script PowerShell para executar a instalação da lista.
   - **Remover seleção da coleção** e **Detalhes do pacote**.

Quando há alterações ainda não salvas, um ponto indicador aparece no ícone da página na barra lateral, e o aplicativo pergunta antes de fechar.

## Instalar uma coleção e segurança ao importar

Você pode instalar a coleção inteira ou apenas os itens selecionados (incluindo **Pular verificações de integridade** no menu do botão principal, **Pular verificação de hash** no menu de contexto, **Baixar instaladores selecionados** / **Baixar instalador**, e **Remover da lista** no menu de contexto).

Antes de abrir uma coleção importada que contenha opções fora do padrão — como argumentos de linha de comando personalizados ou comandos antes/depois da instalação — o **WinProvision Store** exibe um **Relatório de segurança da coleção** detalhando o que foi encontrado e pede confirmação explícita nos casos de alto risco.

## Exportar ou instalar sem internet

Na mesma página, você também pode gerar um arquivo `.zip` com os instaladores da coleção (**Exportar para uso offline**) ou instalar um pacote `.zip` já preparado (**Instalar pacote offline**). Veja o passo a passo completo em [Pacotes offline](pacotes-offline.md).

## Aba Programas

A aba **Programas** da página **Provisionamento** define o que será instalado junto com o Windows ou aplicado neste computador:

- **Coleção (opcional):** a que está aberta na página **Coleção de pacotes** entra sozinha. **Escolher arquivo...** troca por um `.ubundle`, um `.json` do WinGet ou um `.zip` offline; **Remover** tira a coleção daqui sem apagá-la do app, e **Usar a do app** a traz de volta.
- **Office (opcional):** os aplicativos marcados na [página Office](../provisionamento/microsoft-office.md) (com atalho **Configurar Office...**) entram sozinhos, com as opções de lá; não é preciso exportar o XML. O que a página marca sozinha por já estar instalado neste PC só vai se você mexer na seleção ou usar **Usar o do app**. **Escolher office.xml...** troca por um arquivo, e **Remover** tira o Office daqui. Visio e Project em um canal diferente do da suíte vão em um segundo XML (`office-2.xml`). A seleção não é gravada: vale enquanto o app está aberto.
- **Perfil de configurações:** por padrão usa o perfil aberto na aba **Configurações**. Também é possível escolher **Não aplicar perfil** ou **Escolher outro arquivo JSON...**.
- **Modo na mídia:** **Online** (padrão: o Windows novo baixa os programas durante a instalação) ou **Offline** (os pacotes são baixados ao gerar e levados em `collection.zip`; o Office continua sendo baixado na instalação).
- **Aplicar neste PC:** depois da sua confirmação, pede administrador uma vez e roda `winprovision collection apply`, que aplica as configurações, depois os programas e por fim o Office. Uma janela mostra o andamento e o resumo; se a rede faltar ou o computador reiniciar, a instalação é retomada. É preciso estar numa conta de administrador; numa conta comum o botão não instala nada, mesmo que você tenha a senha de um administrador.

Para **levar para outra máquina**, abra a aba **Gerar mídia**, expanda **Exportações**, escolha o MSI do WinProvision Store e use **Exportar online** ou **Exportar offline (ZIP)**. A pasta `WinProvision\App\` leva o perfil, a coleção e o Office escolhidos na aba **Programas** e é aplicada no primeiro logon pela [mídia WinPE](../provisionamento/instalacao-automatizada-windows.md#winprovision-no-windows-novo). Um `.zip` já é offline e só permite a segunda. Sem coleção, com o perfil, o Office ou os dois, use **Exportar online**. **Gerar mídia** também leva sozinho o que está nas abas, com a escolha **Online** ou **Offline** para os programas.

## Pela linha de comando

```powershell
# Exportar programas instalados para .ubundle (ou .json)
winprovision export estacao.ubundle --include-versions

# Instalar os programas de uma coleção em outro computador
winprovision import estacao.ubundle --ignore-unavailable
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Pacotes offline](pacotes-offline.md)
- [Descobrir e instalar pacotes](descobrir-e-instalar.md)
- [Backup e sincronização](../manutencao/backup-e-sincronizacao.md)
