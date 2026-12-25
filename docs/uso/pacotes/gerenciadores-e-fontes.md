# Gerenciadores de pacotes e fontes próprias

A página **Gerenciadores de pacotes** concentra o status, o reparo e as fontes de todos os gerenciadores suportados: **WinGet**, **Microsoft Store**, **Chocolatey**, **PowerShell 5.x**, **PowerShell 7.x** e **Installer packages**.

## Gerenciar e reparar motores

1. Abra **Gerenciadores de pacotes** no rodapé da barra lateral (ou por **Configurações → Preferências do gerenciador de pacotes**).
2. Cada gerenciador tem um interruptor para **ativar ou desativar** e um indicador de estado (*Pronto*, *Falhou*, *Não encontrado* ou *Desativado*).
3. Clique em um gerenciador para ver a versão, o caminho do executável (com **Copiar caminho**), usar **Ver registros do `<gerenciador>`** e **Instalar ou reparar o `<gerenciador>`**.

Instalar o Chocolatey ou o PowerShell 7 exige administrador: o Windows pede a confirmação do UAC durante o reparo.

Nas preferências de cada gerenciador você pode ajustar:

- **Opções de instalação padrão dos pacotes do `<gerenciador>`:** *Instalação interativa*, *Forçar a instalação*, *Escopo de instalação* (*Padrão*, *Usuário atual* ou *Toda a máquina*) e *Argumentos personalizados*.
- **Caminho personalizado do executável do `<gerenciador>`:** botões **Selecionar** e **Restaurar** (quando liberado em **Configurações → Direitos de administrador e outras configurações perigosas**, exceto Microsoft Store e Installer packages).
- **Notificações:** **Ignorar pacotes do `<gerenciador>` ao notificar atualizações**.
- **Idade mínima das atualizações** (seção **Segurança das atualizações**): *Usar o padrão global*, *Sem mínimo*, `1`, `3`, `7`, `14`, `30` dias ou *Personalizado...* (**Idade mínima personalizada (dias)** de `0` a `365`).

### Opções específicas do WinGet

- **Ferramenta de linha de comando do WinGet:** *Padrão* ou *Pinget*.
- **API COM do WinGet:** *Padrão*, *Ativado* ou *Desativado*.
- **Redefinir o WinGet** (botão **Redefinir**), **Forçar o local de instalação ao atualizar pacotes com local personalizado** e **Baixar o manifesto completo do pacote junto com o instalador**.
- **Parar de oferecer uma atualização que nunca se aplica após este número de tentativas**.

### Integridade dos gerenciadores

A seção **Integridade dos gerenciadores** resume a saúde histórica de cada fonte (*Em bom estado*, *Apresentando falhas*, *Com mau funcionamento*, *Não encontrado*, *Desativado* ou *Ainda não verificado*), com último sucesso, duração média e última falha em *Pesquisar*, *Pacotes instalados* e *Atualizações*. Clique em **Verificar novamente** para atualizar o diagnóstico.

## Fontes de pacotes e fontes próprias (Installer packages)

Na maioria dos gerenciadores (exceto Microsoft Store), você pode usar **Gerenciar fontes do `<gerenciador>`** (**Adicionar fonte**, **Recarregar fontes** e **Remover fonte**).

Em **Installer packages**, é possível adicionar suas próprias pastas ou servidores com instaladores `.exe` e `.msi`:

- **Pasta local** (ex.: `D:\Instaladores`).
- **Pasta de rede** (ex.: `\\servidor\instaladores`).
- **Endereço HTTPS** (publicado com um arquivo `index.json` na raiz).

Por padrão, apenas instaladores com assinatura digital válida são aceitos. Se você usa programas internos sem assinatura em uma fonte específica, pode marcar **Permitir instaladores sem assinatura** apenas para aquela fonte.

> Para detalhes técnicos sobre o arquivo `.json` ao lado de cada instalador e como o aplicativo trata instaladores desconhecidos, consulte [docs/desenvolvimento/pacotes/installer-packages.md](../../desenvolvimento/pacotes/installer-packages.md).

## Pela linha de comando

```powershell
# Listar fontes configuradas
winprovision source list --provider winget

# Adicionar uma fonte própria de instaladores
winprovision source add --provider installer --name internos --url https://intranet.exemplo.com/pacotes

# Gerar o index.json de uma pasta local para publicar via HTTPS (somente CLI)
winprovision pkg-index .\pacotes-internos

# Conferir saúde dos gerenciadores ou reparar um motor
winprovision health --check
winprovision bootstrap winget
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Pacotes offline](pacotes-offline.md)
- [Descobrir e instalar pacotes](descobrir-e-instalar.md)
- [Histórico, logs e diagnóstico](../manutencao/historico-logs-e-diagnostico.md)
