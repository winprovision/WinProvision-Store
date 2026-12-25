# Histórico, logs e diagnóstico

Quando quiser saber o que foi instalado, repetir uma operação ou investigar um problema, use as páginas **Histórico de operações** e **Logs** (disponíveis no menu **Mais**) ou os comandos de diagnóstico da CLI.

## Histórico de operações

A tela tem **3 abas**:

1. **Histórico:** tabela com operação, pacote, versão (antes e depois), origem, status e data. Permite filtrar por texto, **Filtrar por status**, **Filtrar por tipo** e **Filtrar por gerenciador**. Em cada linha você pode **Reverter esta operação**, **Executar esta operação novamente**, **Ver log completo** (com **Copiar para a área de transferência** e **Exportar para um arquivo**) ou **Remover do histórico**.
2. **Provisionamento:** lista as execuções de perfis (data/hora, perfil, duração e badge *Simulação*) com **Log da execução selecionada** logo abaixo.
3. **Registro:** exibe a saída consolidada de todas as operações registradas.

## Logs e pacote de diagnóstico

Na página **Logs**:

- Escolha a **fonte** (*Todas as fontes*, *Provisionamento*, *Aplicativo*, *Linha de comando*, *SetupComplete*, *Primeiro logon*, *Agendador*, gerenciadores e *Downloads*) e o **nível** (*Todos os níveis*, *Aviso e acima* ou *Somente erros*), com botão **Atualizar**.
- As linhas já aparecem com padrões comuns de senhas, tokens e caminhos de usuário ocultados.
- Em **Exportar diagnóstico**, informe o caminho de um arquivo `.zip` para gerar um pacote pronto para compartilhar (incluindo logs, diagnóstico e lista das ferramentas incluídas). **Revise sempre o arquivo antes de enviá-lo para terceiros.**

## Informações do aplicativo (**Sobre o WinProvision Store**)

No menu **Mais → Sobre**, você encontra 3 abas: **Sobre** (versão instalada e links oficiais), **Notas de lançamento** (no menu **Mais**, o atalho se chama **Notas de versão**) e **Licenças de terceiros**.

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

# Consultar o WinProvision Store aberto (somente CLI; exige ativar "Permitir que outros programas consultem o app aberto" em Configurações → Configurações experimentais e opções de desenvolvedor)
winprovision app status
winprovision app updates
winprovision app show
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Gerenciadores de pacotes e fontes próprias](../pacotes/gerenciadores-e-fontes.md)
- [Manutenção agendada](manutencao-agendada.md)
