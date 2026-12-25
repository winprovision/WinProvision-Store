# Atualizações de software

A página **Atualizações de software** mostra quais programas instalados têm nova versão disponível em todos os gerenciadores ativos. O número de atualizações pendentes aparece em um contador na barra lateral.

## Atualizar programas na interface

1. Abra **Atualizações de software** (ou pressione `Ctrl+2`).
2. Marque os programas desejados e clique em **Atualizar seleção** (ou clique com o botão direito em um item para atualizar só ele).

Outras opções disponíveis no menu do botão principal e no menu de contexto:

- **Atualizar como administrador**, **Atualização interativa**, **Ignorar verificações de integridade** (menu do botão principal) e **Ignorar verificação de hash** (menu de contexto) — disponíveis para gerenciadores que oferecem essas opções, como WinGet e Chocolatey.
- **Baixar instaladores selecionados** (menu do botão principal) / **Baixar instalador** (menu de contexto) — disponíveis para pacotes do WinGet.
- **Desinstalar o pacote e depois atualizar:** remove a versão atual antes de instalar a nova.
- **Desinstalar pacotes selecionados** (menu do botão principal) / **Desinstalar pacote** (menu de contexto): remove o programa (com confirmação) e oferece a [limpeza de sobras](instalados-e-sobras.md#desinstalar-e-limpar-sobras).
- **Opções de atualização**, **Atualização manual** (abre no PowerShell), **Abrir local de instalação**, **Notas de lançamento** e **Detalhes do pacote**.
- **Exportar para CSV:** salva a lista visível em `atualizacoes.csv`.

## Controlar quais atualizações aparecem

Você pode evitar que um programa ou uma versão específica seja oferecida o tempo todo:

- **Ignorar pacotes selecionados** (barra de ferramentas) / **Ignorar atualizações para este pacote** (menu de contexto): oculta futuras atualizações desse item até você remover a regra.
- **Pular esta versão:** ignora apenas a versão atual e volta a avisar quando sair uma mais nova.
- **Pausar atualizações por:** adia o aviso por **1 dia**, **3 dias**, **1 semana**, **2 semanas**, **4 semanas**, **3 meses**, **6 meses** ou **1 ano**.
- **Gerenciar atualizações ignoradas:** abre a lista **Atualizações ignoradas** para usar **Remover** ou **Redefinir lista**.

### Segurança das atualizações

- **Idade mínima das atualizações:** em **Configurações → Preferências da atualização de pacotes** (ou por gerenciador em **Gerenciadores de pacotes**), é possível esperar um número mínimo de dias após o lançamento (**Idade mínima personalizada (dias)** de `0` a `365`) antes de oferecer a atualização.
- **Avisar quando o endereço do instalador mudar (somente WinGet):** quando o servidor de onde o instalador será baixado muda em relação à versão instalada, o aplicativo alerta e evita aplicar automaticamente sem sua revisão.
- **Atualizações presas:** se uma atualização repetir falhas sem avançar de versão, ela pode ser retida automaticamente para não ficar tentando em ciclo (em **Gerenciadores de pacotes → WinGet**, opção *Parar de oferecer uma atualização que nunca se aplica após este número de tentativas*).

## Pela linha de comando

```powershell
# Listar atualizações disponíveis (adicione --include-suppressed para ver também as ignoradas/retidas)
winprovision updates --source all

# Atualizar um pacote ou todos os elegíveis
winprovision upgrade 7zip.7zip --source winget --silent
winprovision upgrade --all --silent
```

Para todas as opções e códigos de saída, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Descobrir e instalar pacotes](descobrir-e-instalar.md)
- [Pacotes instalados e sobras](instalados-e-sobras.md)
- [Gerenciadores e fontes](gerenciadores-e-fontes.md)
