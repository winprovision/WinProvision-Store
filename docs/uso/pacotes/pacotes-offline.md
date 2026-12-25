# Pacotes offline

Um **pacote offline** é um arquivo `.zip` que reúne os instaladores e dependências de uma coleção para instalar programas em computadores **sem acesso à internet**.

## Criar um pacote offline

### Pela interface

1. Abra **Coleção de pacotes** com a lista de programas que deseja levar.
2. Clique em **Exportar para uso offline** e escolha onde salvar o arquivo `.zip`.
3. Acompanhe o download e a montagem no painel inferior de operações.

### Pela linha de comando

```powershell
winprovision offline export estacao.ubundle estacao-offline.zip
```

## O que vai dentro do `.zip`

- `offline.json`: índice com a ordem de instalação, dependências e códigos de verificação de integridade.
- `LEIA-ME.txt`: instruções rápidas, programas incluídos e eventuais itens que não puderam ser baixados.
- `instaladores/`: arquivos `.exe` e `.msi` com suas dependências.
- `app/` e `Instalar.cmd` *(quando gerado com a versão completa)*: permitem extrair e executar o `Instalar.cmd` mesmo em um computador onde o **WinProvision Store** ainda não está instalado.

## Instalar sem internet

### Pela interface

1. Em **Coleção de pacotes**, clique em **Instalar pacote offline** e escolha o arquivo `.zip`.
2. Revise a janela **Instalar pacote offline**: ela mostra quem assinou cada instalador, as dependências e quais programas já estão instalados no computador.
3. Clique em **Instalar** para confirmar (ou **Cancelar**). Instaladores sem assinatura digital só são executados se você marcar **Executar instaladores sem assinatura digital**.

### Pela linha de comando

```powershell
# Instalar a partir do .zip ou de uma pasta já extraída
winprovision offline install estacao-offline.zip --yes
```

Antes de rodar o primeiro instalador, o aplicativo confere a integridade de todos os arquivos. Programas já instalados em versão igual ou mais nova são pulados automaticamente, e cada dependência é instalada apenas uma vez.

### Uso em instalação automatizada do Windows (somente CLI)

Ao montar scripts de instalação do Windows, você pode separar programas para todos os usuários e programas por usuário usando `--phase`:

```powershell
# Durante a etapa de sistema (instala itens de máquina e agenda os de usuário)
winprovision offline install C:\Offline\estacao-offline.zip --yes --phase setup-complete

# No primeiro logon do usuário (instala apenas itens por usuário, sem elevação indevida)
winprovision offline install C:\Offline\estacao-offline.zip --yes --phase first-logon
```

> Use caminhos curtos (como `C:\Offline\`) para evitar o limite de tamanho do Windows ao agendar o primeiro logon.

## Veja também

- [Coleção de pacotes](colecoes.md)
- [Gerenciadores e fontes](gerenciadores-e-fontes.md)
- [Detalhes técnicos de pacotes offline](../../desenvolvimento/pacotes/pacotes-offline.md)
