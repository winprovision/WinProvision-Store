# Gerenciadores de pacotes e fontes próprias

A página **Gerenciadores de pacotes** concentra o status, o reparo e as fontes de todos os gerenciadores suportados: **WinGet**, **Microsoft Store**, **Chocolatey**, **Windows PowerShell (5.x)**, **PowerShell 7.x** e **Installer packages**.

## Gerenciar e reparar motores

1. Abra **Gerenciadores de pacotes** no rodapé da barra lateral (ou pelo atalho em **Configurações**).
2. Cada gerenciador tem um interruptor para **ativar ou desativar** e um indicador de estado (*Pronto*, *Falhou*, *Não encontrado* ou *Desativado*).
3. Clique em um gerenciador para ver a versão, o caminho do executável (com **Copiar caminho**), abrir os logs dele e usar **Instalar ou reparar**.

Nas preferências de cada gerenciador você pode ajustar:

- **Opções padrão:** instalação interativa, forçar instalação, escopo padrão e argumentos personalizados.
- **Executável personalizado:** definir manualmente o arquivo `.exe` (quando liberado em **Configurações → Direitos de administrador**, exceto Microsoft Store e Installer packages).
- **Notificações:** silenciar avisos de atualização apenas daquele gerenciador.
- **Idade mínima de atualização:** herdar o padrão global, desativar ou esperar entre `0` e `365` dias.

### Opções específicas do WinGet

- Escolher a ferramenta de linha de comando (*Padrão* ou *Pinget*).
- Definir o uso da **API COM do WinGet** (*Padrão*, *Ativado* ou *Desativado*).
- **Redefinir WinGet**, forçar pasta de instalação nas atualizações e baixar o manifesto completo junto com o instalador.
- Definir o limite de tentativas para reter atualizações que repetem sem avançar de versão.

### Integridade dos gerenciadores

A seção **Integridade dos gerenciadores** resume a saúde histórica de cada fonte (*Saudável*, *Com falhas*, *Mau funcionamento*, *Não encontrado*, *Desativado* ou *Ainda não verificado*), com último sucesso, duração média e última falha em busca, instalados e atualizações. Clique em **Verificar novamente** para atualizar o diagnóstico.

## Fontes de pacotes e fontes próprias (Installer packages)

Na maioria dos gerenciadores (exceto Microsoft Store), você pode listar, recarregar, adicionar e remover fontes.

Em **Installer packages**, é possível adicionar suas próprias pastas ou servidores com instaladores `.exe` e `.msi`:

- **Pasta local** (ex.: `D:\Instaladores`).
- **Pasta de rede** (ex.: `\\servidor\instaladores`).
- **Endereço HTTPS** (publicado com um arquivo `index.json` na raiz).

Por padrão, apenas instaladores com assinatura digital válida são aceitos. Se você usa programas internos sem assinatura em uma fonte específica, pode marcar **Permitir instaladores não assinados** apenas para aquela fonte.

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
