# Histórico, logs e diagnóstico

Quando quiser saber o que foi instalado, repetir uma operação ou investigar um problema, use as páginas **Histórico de operações** e **Logs** (disponíveis no menu **Mais**) ou os comandos de diagnóstico da CLI.

## Histórico de operações

A tela tem **3 abas**:

1. **Histórico:** tabela com operação, pacote, versão (antes e depois), origem, status e data. Permite filtrar por texto, status, tipo e gerenciador. Em cada linha você pode **Reverter esta operação**, **Executar novamente**, **Ver log completo** (com copiar e salvar `.txt`) ou remover do histórico.
2. **Provisionamento:** lista as execuções de perfis (data/hora, perfil, duração e se foi simulação) com o log da execução selecionada logo abaixo.
3. **Log:** exibe a saída consolidada de todas as operações registradas.

## Logs e pacote de diagnóstico

Na página **Logs**:

- Escolha a **fonte** (aplicativo, linha de comando, provisionamento, cada gerenciador, downloads etc.) e o **nível** (todos, aviso e acima, ou somente erros).
- As linhas já aparecem com padrões comuns de senhas, tokens e caminhos de usuário ocultados.
- Em **Exportar diagnóstico**, informe o caminho de um arquivo `.zip` para gerar um pacote pronto para compartilhar (incluindo logs, diagnóstico e lista das ferramentas incluídas). **Revise sempre o arquivo antes de enviá-lo para terceiros.**

## Informações do aplicativo (Sobre)

No menu **Mais → Sobre**, você encontra 3 abas: **Sobre** (versão instalada e links oficiais), **Notas de versão** e **Licenças de terceiros**.

## Pela linha de comando

```powershell
# Diagnóstico geral do ambiente, gerenciadores e integridade das ferramentas (somente CLI)
winprovision doctor

# Listar, ler, limpar ou exportar logs
winprovision logs list
winprovision logs tail --source winget --level warning --lines 50
winprovision logs clear --source winget
winprovision logs export .\diagnostico.zip

# Traduzir um código de erro hexadecimal ou decimal (somente CLI)
winprovision error 0x80070005

# Consultar o WinProvision Store aberto (somente CLI; exige ativar a API local em Experimentais)
winprovision app status
winprovision app updates
winprovision app show
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Gerenciadores de pacotes e fontes próprias](../pacotes/gerenciadores-e-fontes.md)
- [Manutenção agendada](manutencao-agendada.md)
