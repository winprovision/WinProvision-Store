# 49 — Pacote offline em ZIP (BLOCO-463 a 468)

**Situação: BLOCO-463 a 468 implementados; instalação sem rede testada em 2026-12-24. As fases do 468 foram testadas em VM em 2026-12-24.**

## Objetivo

Levar uma coleção de programas para um computador sem internet: um ZIP com os instaladores, um `.json` por instalador e um
índice do pacote. A 1.0.18 faz isso (`OfflineCollectionExportService`); a 2.0.0, que a substitui, ainda não.

A instalação reaproveita o Installer packages. Não há segundo motor.

## Formato

```text
colecao.zip
  offline.json                       índice: itens, ordem, dependências, SHA-256 de cada arquivo, itens que ficaram de fora
  instaladores/0001/app.exe
  instaladores/0001/app.json         manifesto do Installer packages
  LEIA-ME.txt
```

## Origem de cada dado

`winget download` já entrega o instalador, as dependências e o manifesto `.yaml` mesclado. Desse manifesto saem tipo,
parâmetros silenciosos, escopo, elevação, `ProductCode`, nome em "Aplicativos instalados", códigos de sucesso e SHA-256.
Os pacotes do Installer packages já têm o próprio `.json`.

---

## BLOCO-463 — Manifesto WinGet para `.json`

- Conversão do `.yaml` para o manifesto do Installer packages, sem reflexão (NativeAOT).
- `uninstallKey` recebe o `ProductCode`; `displayName`, o de `AppsAndFeaturesEntries`.
- Campos novos no manifesto: `successCodes` e `rebootCodes`.
- Tipos aceitos: `msi`, `wix`, `burn`, `inno`, `nullsoft`, `exe` com parâmetro declarado. `portable`, `zip`, `msix` e
  `appx` ficam de fora, com o motivo.

**Pronto quando:** manifestos reais de cada tipo aceito geram o `.json` certo nos testes.

## BLOCO-464 — Montar o ZIP

- Entrada: uma coleção (`.ubundle`). Saída: o ZIP.
- Baixa em pasta temporária, confere o SHA-256 e só inclui o que passou. Uma falha não derruba os demais.
- Relatório do que ficou de fora, em `offline.json` e na tela.
- CLI: `winprovision offline export <colecao.ubundle> <saida.zip>`.
- Compactação sem compressão (instalador já vem comprimido).

**Pronto quando:** o ZIP é gerado com um item de cada tipo aceito e um item recusado aparece no relatório.

## BLOCO-465 — Instalar o ZIP

- `winprovision offline install <arquivo.zip>`; extrai em pasta própria e recusa caminhos que saiam dela.
- Confere o SHA-256 de todos os arquivos antes de executar o primeiro.
- Mostra a lista e pede confirmação (`--yes` para execução desassistida).
- Dependências primeiro; pula o que já está instalado; relatório ao final.
- Não cadastra a pasta como fonte permanente.

**Pronto quando:** instala em uma VM sem rede. **Feito** em 2026-12-24, com o ZIP do OpenSSL e do Visual C++.

## BLOCO-466 — Interface

- Coleção de pacotes: **Exportar para uso offline (ZIP)**, com progresso, cancelamento e relatório.
- Abrir um ZIP offline: lista, confirmação e instalação na fila normal.
- Textos em en e pt-BR.

## BLOCO-467 — Instalar sem o aplicativo

- O ZIP leva a CLI (`winprovision.exe` e o que ela exige em `Tools/`) e um `Instalar.cmd` que chama o `offline install`.
- Substitui o script PowerShell do app antigo: uma só lógica de instalação.
- **Medido:** vão só `winprovision.exe` (26 MB, nativo) e `Tools/gsudo` (4 MB), compactados em `app/`; o resto de `Tools/`
  fica de fora. Funcionou no teste sem rede de 2026-12-24.
- O `offline install` também aceita a pasta extraída. Compilação comum (não nativa) gera o ZIP sem o `Instalar.cmd`.

## BLOCO-468 — Provisionamento

- `SetupComplete` e `FirstLogon` chamam o `offline install` sobre um ZIP ou pasta já extraída.
- Itens por usuário ficam para o `FirstLogon`.
- Atualizar `docs/45` (perfis hoje não aceitam o Installer packages).
- **Como ficou:** `offline install <pacote> --phase setup-complete --yes` instala o que não é por usuário e agenda o
  resto em `HKLM\...\RunOnce`; o pacote precisa continuar no mesmo caminho até o primeiro logon. Log em `setup-complete.log`
  e `first-logon.log`.
- **Testado:** instalação nova do Windows 11 em VM sem rede, com o `SetupComplete.cmd` de verdade: os dois itens de
  máquina instalaram como SYSTEM e o por usuário só no primeiro logon, na conta do usuário.
- **Sem elevação:** o `RunOnce` da máquina chega elevado numa conta administradora. A CLI então cria a tarefa
  `\WinProvision\OfflineFirstLogon` (nível limitado, apagada pelo Windows depois de expirar) e instala por ela.
  Confirmado em VM: `elevado=False`. Os perfis de provisionamento ainda usam só o `RunOnce`.
- **Interface:** andamento e resultado ficam no painel de operações; a única janela é a confirmação da instalação. Aparece um passo de cada vez (cada download e só depois a exportação; na instalação, cada programa); o passo concluído dá lugar ao seguinte e as falhas continuam na tela. Cancelar um download cancela a exportação inteira.
- **Já instalado não reinstala:** vale também o mesmo programa em versão igual ou mais nova com outro código de produto.

---

## Segurança

- O SHA-256 dentro do ZIP detecta arquivo corrompido, **não adulteração**: quem altera o instalador altera o índice.
- Um ZIP traz programas e argumentos que serão executados. Ele é tratado como não confiável: confirmação obrigatória,
  publicador e assinatura Authenticode visíveis, e instalador sem assinatura só com aceite explícito.

## Fora do escopo

| Item | Motivo |
| --- | --- |
| Microsoft Store | Não fornece instalador exportável |
| Chocolatey | Os scripts do pacote podem baixar arquivos na instalação |
| Office | Módulo próprio; a 1.0.18 o incluía |
| Portable e `zip` | O Installer packages ainda não os instala |

## Decisões para revisar

| Pergunta | Proposta |
| --- | --- |
| O que entra antes da 2.0.0 | 463 a 466 |
| 467 e 468 | Depois, salvo se você instalar em máquinas sem o app |
| Chocolatey e Office, que a 1.0.18 exportava | Ficam para depois; avisar nas notas da 2.0.0 |
| Instalador sem assinatura | Entra no ZIP e exige aceite ao instalar |
