# Backup e sincronização

Você pode guardar sua lista de programas e configurações em uma pasta local do computador, em até **3 Gists secretos** da sua conta GitHub ou sincronizar perfis, coleções e Office automaticamente em um repositório privado do GitHub.

> Os backups guardam listas de pacotes e opções — **não** incluem os arquivos dos programas, seus dados pessoais nem senhas.

## Backup local (**Backup de pacote local**)

Em **Configurações → Backup do pacote**:

1. Ative **Fazer backup local periodicamente** ou use o cartão **Fazer um backup local agora** (botão **Fazer backup**).
2. Em **Alterar a pasta do backup** (botão **Selecionar**), escolha o destino (por padrão `Documentos\WinProvision`).
3. Em **Opções avançadas do backup local**, se quiser, defina **Nome personalizado para o arquivo de backup** (até **100** caracteres), ative **Manter um arquivo separado para cada backup** (com data e hora no nome) e ajuste **Número máximo de backups locais mantidos** (**0** a **1000**, onde **0** mantém todos; opções rápidas `5`, `10`, `25`, `50` ou **Personalizado...** com **Número máximo personalizado**).

## Backup na nuvem (**Conta do GitHub** e **Backup em Gist Secreto**)

Requer entrar com sua conta GitHub (botão **Conta** no rodapé da barra lateral). Em **Configurações → Backup do pacote**:

- O aplicativo oferece até **3 slots** em Gists secretos.
- Cada slot permite **Atualizar este slot**, **Restaurar** (abre a lista na coleção e aplica opções com conferência de integridade) ou **Excluir**.
- Para criar um novo, preencha **Nome do novo backup**, escolha **O que incluir** (*Completo (configurações e coleção de pacotes)*, *Somente configurações* ou *Somente coleção de pacotes*) e use o cartão **Novo backup** (botão **Fazer backup**).
- Você também pode ativar **Fazer backup na nuvem periodicamente** para manter um slot atualizado.

> Gists secretos não aparecem em buscas públicas, mas qualquer pessoa que tenha o link exato consegue lê-los. Não salve senhas nem dados sensíveis neles.

## Sincronização automática na nuvem privada *(somente interface)*

Ao entrar com sua conta GitHub na interface gráfica, o **WinProvision Store** pode sincronizar automaticamente seus **perfis de provisionamento**, **papéis de parede**, **coleções** e o **arquivo do Office** em um repositório privado chamado `winprovision-data` na sua própria conta do GitHub.

Você pode acompanhar o estado ou acionar **Sincronizar agora** na etapa **Perfis** da aba **Configurações** de **Provisionamento**.

## Pela linha de comando

```powershell
# Backup local
winprovision backup local push
winprovision backup local list
winprovision backup local status

# Conta GitHub e Gists secretos (slots 1 a 3)
winprovision backup gist login
winprovision backup gist list
winprovision backup gist push --name "estacao-principal"
winprovision backup gist pull --slot 1
winprovision backup gist delete --slot 1
winprovision backup gist logout
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Coleção de pacotes](../pacotes/colecoes.md)
- [Manutenção agendada](manutencao-agendada.md)
- [Perfis de provisionamento](../provisionamento/perfis-de-provisionamento.md)
