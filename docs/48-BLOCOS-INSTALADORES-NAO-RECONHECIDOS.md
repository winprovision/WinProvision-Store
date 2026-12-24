# 48 — Instaladores não reconhecidos (BLOCO-458 a 461)

**Situação: BLOCO-458 implementado; 459 a 461 pendentes.**

## Problema

No Installer packages, um `.exe` sem parâmetros silenciosos conhecidos não entra na lista (`FeedReader.ScanFolder`). O motivo
só aparece no log e no `pkg-index`. Foi o que aconteceu com o `hydra-installer.exe`.

## Ordem de decisão dos parâmetros

1. `.json` ao lado do instalador (sempre vence).
2. Hash SHA-256 presente no índice assinado do R2.
3. Tipo detectado no próprio arquivo.
4. Nada: o pacote aparece mesmo assim, só para instalação com janela.

Parâmetros nunca são testados por tentativa e erro.

---

## BLOCO-458 — Mostrar o instalador não reconhecido (etapa 1)

- `InstallerFile`: parâmetros desconhecidos deixam de ser erro; o pacote sai com `InstallArguments` nulo.
- `FeedReader` e orquestrador: o pacote entra na lista, marcado como "sem instalação silenciosa".
- Instalação pela interface: avisa e abre a janela do instalador (`Silent=false`).
- CLI, atualização em lote e qualquer execução desassistida: recusam com mensagem que indica o `.json`.
- Interface: aviso nos detalhes do pacote, com textos em en e pt-BR.
- Continuam fora da lista: arquivo ilegível ou sem versão (o motivo passa a aparecer em **Gerenciar fontes**).
- `pkg-index` e feeds https não mudam.
- A assinatura digital continua exigida, salvo se a fonte permitir sem assinatura.

**Pronto quando:** o Hydra aparece sem `.json`, abre a própria janela ao instalar e a CLI desassistida o recusa. Testes sem falhas.

## BLOCO-459 — Mais detectores (etapa 2)

- Candidatos: Squirrel, InstallShield, Advanced Installer e pacotes autoextraíveis 7-Zip.
- Cada um só entra com a fonte oficial dos parâmetros conferida e um teste com amostra mínima; sem isso, fica no item 4.
- InstallShield varia entre Basic MSI e InstallScript: só recebe parâmetros quando for possível distinguir.
- Portable fica fora: exige copiar, criar atalho e registrar para remover.
- Porte do `winget-cli` ou do UniGetUI entra em `THIRD-PARTY-NOTICES.md`.

**Pronto quando:** cada detector acrescentado tem teste positivo e negativo.

## BLOCO-460 — Índice por hash no R2 (etapa 3, repositório `winprovision-catalog`)

- Gerado de **todas** as versões do `winget-pkgs`, e não só das recentes que o catálogo publica.
- Por hash: tipo, parâmetros silenciosos, elevação, escopo, `ProductCode`, id e versão.
- 256 blocos pelo prefixo do hash, listados com SHA-256 em uma raiz assinada (ECDSA P-256, como o catálogo v3), com
  `sequence` contra retrocesso.
- Hash com parâmetros diferentes em manifestos diferentes: fica de fora.
- Só argumentos e metadados; nenhum instalador é copiado.

**Medir antes de publicar:** quantidade de hashes únicos, tamanho dos blocos e número de gravações no R2.

**Atenção:** a cópia local do `winget-pkgs` é parcial (`blob:none`, 84 dos 208.808 manifestos de instalador no disco). O
gerador precisa baixar o restante.

## BLOCO-461 — Consulta no aplicativo (etapa 3)

- Submódulo novo de consulta ao índice, com contrato em `WinProvision.Core`; `InstallerPackages` não referencia
  `WinProvisionCatalog`. A composição liga os dois.
- Baixa o bloco pelo prefixo e compara localmente: o arquivo e o hash completo não saem do computador.
- O hash é calculado para pacotes não reconhecidos e na instalação, com cache por tamanho e data do arquivo.
- Sem rede ou com assinatura inválida: segue para a detecção local.
- Acerto traz também o `ProductCode`, usado para reconhecer o programa instalado.

**Pronto quando:** um instalador presente no WinGet recebe os parâmetros certos, e um alterado em um byte não recebe.

---

## Decisões para revisar

| Pergunta | Proposta |
| --- | --- |
| Instalar o não reconhecido com janela | Sim, só pela interface |
| Índice por hash antes da 2.0.0 | Não; 458 antes, o resto depois |
| Consulta ao índice ligada por padrão | Sim, por não enviar o hash completo |
